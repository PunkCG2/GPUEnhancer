using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace GpuEnhancer.Engine;

public sealed record FfmpegLocation(string Directory, string FfmpegPath, string FfprobePath);

public static class FfmpegProvider
{
    private const string SpecUrl =
        "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip";
    private const string SpecSha256 = "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd";
    private const long SpecSizeBytes = 119_467_219;   // as served by GitHub on 2026-11-21

    // The encoder list of each ffmpeg path, read once per process. FfmpegLocator.Reset clears it.
    private static readonly ConcurrentDictionary<string, string?> EncoderLists = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan EncoderTimeout = TimeSpan.FromSeconds(10);

    public static DownloadSpec Spec { get; } = new(
        new Uri(SpecUrl),
        SpecSizeBytes,
        SpecSha256,
        [
            new ArchiveEntry("/bin/ffmpeg.exe", "ffmpeg.exe"),
            new ArchiveEntry("/bin/ffprobe.exe", "ffprobe.exe"),
            new ArchiveEntry("/LICENSE", "LICENSE.txt"),
        ]);

    /// PATH first, then "<appDirectory>\ffmpeg", then "%LOCALAPPDATA%\GpuEnhancer\ffmpeg", then the copy of 1.0.x
    /// in "%LOCALAPPDATA%\RtxEnhancer\ffmpeg" (old folder name; never a download target). A place counts only when
    /// ffmpeg.exe and ffprobe.exe are both there and "ffmpeg -hide_banner -encoders" lists h264_nvenc, hevc_nvenc
    /// and aac. null when none is usable.
    public static FfmpegLocation? FindUsable(string appDirectory, string? pathValue, string localAppData) =>
        FindUsable(appDirectory, pathValue, localAppData, EncodersOf);

    /// As FindUsable, with the encoder list of an ffmpeg path given by the caller (null when it cannot run).
    internal static FfmpegLocation? FindUsable(string appDirectory, string? pathValue, string localAppData,
        Func<string, string?> encodersOf)
    {
        ArgumentNullException.ThrowIfNull(appDirectory);
        ArgumentNullException.ThrowIfNull(localAppData);

        foreach (string rawDir in (pathValue ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            // Same rule as FfmpegLocator: a relative PATH entry would run whatever sits in the current folder.
            string dir = rawDir.Trim().Trim('"');
            if (dir.Length == 0) continue;
            try
            {
                if (!Path.IsPathFullyQualified(dir)) continue;
                FfmpegLocation? onPath = Usable(dir, encodersOf);
                if (onPath is not null) return onPath;
            }
            catch (ArgumentException)
            {
                // Invalid PATH entry: skip it.
            }
        }

        FfmpegLocation? own = Usable(Path.Combine(appDirectory, "ffmpeg"), encodersOf);
        if (own is not null) return own;

        FfmpegLocation? local = Usable(Path.Combine(localAppData, "GpuEnhancer", "ffmpeg"), encodersOf);
        if (local is not null) return local;

        // "RtxEnhancer" is the folder of 1.0.x (the app was called RTX Enhancer): only an existing copy is used.
        return Usable(Path.Combine(localAppData, "RtxEnhancer", "ffmpeg"), encodersOf);
    }

    /// "<appDirectory>\ffmpeg" when that folder can be created and written, else "%LOCALAPPDATA%\GpuEnhancer\ffmpeg".
    public static string InstallDirectory(string appDirectory, string localAppData)
    {
        string own = Path.Combine(appDirectory, "ffmpeg");
        try
        {
            Directory.CreateDirectory(own);
            string probe = Path.Combine(own, "write-test-" + Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return own;
        }
        catch (UnauthorizedAccessException)
        {
            // Not writable here: use the per-user folder.
        }
        catch (IOException)
        {
            // Not writable here (or a file is in the way): use the per-user folder.
        }
        return Path.Combine(localAppData, "GpuEnhancer", "ffmpeg");
    }

    /// Downloads the pinned archive into InstallDirectory, verifies it and checks that the copy is usable. The
    /// folder of an unusable copy is removed again.
    public static async Task<FfmpegLocation> DownloadAsync(string appDirectory, string localAppData,
        IProgress<DownloadProgress>? progress, CancellationToken cancel)
    {
        string folder = InstallDirectory(appDirectory, localAppData);
        await VerifiedDownload.FetchAsync(Spec, folder, progress, cancel);

        FfmpegLocator.Reset();
        var location = new FfmpegLocation(folder, Path.Combine(folder, "ffmpeg.exe"), Path.Combine(folder, "ffprobe.exe"));
        if (!File.Exists(location.FfprobePath) || !ListsRequiredEncoders(EncodersOf(location.FfmpegPath)))
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // Left in place; the next start reports it as unusable again.
            }
            throw new EngineException(EngineText.Get("Err_FfmpegUnusableAfterDownload"));
        }
        return location;
    }

    /// Forgets the encoder lists found so far. FfmpegLocator.Reset calls it after a download.
    internal static void ClearCaches() => EncoderLists.Clear();

    private static FfmpegLocation? Usable(string dir, Func<string, string?> encodersOf)
    {
        string ffmpeg = Path.Combine(dir, "ffmpeg.exe");
        string ffprobe = Path.Combine(dir, "ffprobe.exe");
        if (!File.Exists(ffmpeg) || !File.Exists(ffprobe)) return null;
        return ListsRequiredEncoders(encodersOf(ffmpeg)) ? new FfmpegLocation(dir, ffmpeg, ffprobe) : null;
    }

    // Internal for EncoderProbe, which reads the same list.
    internal static string? EncodersOf(string ffmpegPath) =>
        EncoderLists.GetOrAdd(ffmpegPath, RunEncoders);

    private static bool ListsRequiredEncoders(string? encoders) =>
        encoders is not null
        && ListsEncoder(encoders, "h264_nvenc")
        && ListsEncoder(encoders, "hevc_nvenc")
        && ListsEncoder(encoders, "aac");

    // An encoder line looks like " V....D h264_nvenc   NVIDIA NVENC H.264 encoder": six flag characters, then the name.
    internal static bool ListsEncoder(string encoders, string name) =>
        Regex.IsMatch(encoders, @"^\s*[A-Z.]{6}\s+" + Regex.Escape(name) + @"\s", RegexOptions.Multiline);

    /// Runs "ffmpeg -hide_banner -encoders" with no window and returns its output; null when it cannot run or times out.
    private static string? RunEncoders(string ffmpegPath)
    {
        try
        {
            using var process = new Process { StartInfo = PipedProcess.StartInfo(ffmpegPath, ["-hide_banner", "-encoders"]) };
            if (!process.Start()) return null;

            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit((int)EncoderTimeout.TotalMilliseconds))
            {
                FfmpegRunner.Kill(process);
                return null;
            }
            return output.Wait(EncoderTimeout) ? output.Result : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or AggregateException)
        {
            // Not an executable, or it could not be started: the place is not usable.
            return null;
        }
    }
}
