using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class FfmpegProviderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gpuenh-prov-" + Guid.NewGuid().ToString("N"));
    private readonly string _app;
    private readonly string _local;

    // The encoder list a build with NVENC and AAC prints, and one without NVENC.
    private const string FullEncoders =
        " V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)\n" +
        " V....D hevc_nvenc           NVIDIA NVENC hevc encoder (codec hevc)\n" +
        " A....D aac                  AAC (Advanced Audio Coding)\n";

    private const string NoNvencEncoders =
        " A....D aac                  AAC (Advanced Audio Coding)\n" +
        " V....D libx264              libx264 H.264 / AVC\n";

    public FfmpegProviderTests()
    {
        _app = Path.Combine(_root, "app");
        _local = Path.Combine(_root, "local");
        Directory.CreateDirectory(_app);
        Directory.CreateDirectory(_local);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    private string Folder(string name)
    {
        string dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Tool(string dir, string exe)
    {
        File.WriteAllText(Path.Combine(dir, exe), "not really an executable");
    }

    private static void BothTools(string dir)
    {
        Tool(dir, "ffmpeg.exe");
        Tool(dir, "ffprobe.exe");
    }

    private static FfmpegLocation? Find(string app, string? path, string local, Func<string, string?> encodersOf) =>
        FfmpegProvider.FindUsable(app, path, local, encodersOf);

    [Fact]
    public void Path_usable_wins_over_the_application_copy()
    {
        string onPath = Folder("onpath");
        BothTools(onPath);
        string own = Path.Combine(_app, "ffmpeg");
        Directory.CreateDirectory(own);
        BothTools(own);

        FfmpegLocation? found = Find(_app, onPath, _local, _ => FullEncoders);

        Assert.NotNull(found);
        Assert.Equal(onPath, found.Directory);
        Assert.Equal(Path.Combine(onPath, "ffmpeg.exe"), found.FfmpegPath);
        Assert.Equal(Path.Combine(onPath, "ffprobe.exe"), found.FfprobePath);
    }

    [Fact]
    public void Path_copy_without_nvenc_is_skipped_for_the_application_copy()
    {
        string onPath = Folder("onpath");
        BothTools(onPath);
        string own = Path.Combine(_app, "ffmpeg");
        Directory.CreateDirectory(own);
        BothTools(own);

        FfmpegLocation? found = Find(_app, onPath, _local,
            path => path.StartsWith(onPath, StringComparison.OrdinalIgnoreCase) ? NoNvencEncoders : FullEncoders);

        Assert.NotNull(found);
        Assert.Equal(own, found.Directory);
    }

    [Fact]
    public void Only_ffmpeg_without_ffprobe_does_not_count()
    {
        string onPath = Folder("onpath");
        Tool(onPath, "ffmpeg.exe");
        string own = Path.Combine(_app, "ffmpeg");
        Directory.CreateDirectory(own);
        Tool(own, "ffmpeg.exe");

        Assert.Null(Find(_app, onPath, _local, _ => FullEncoders));
    }

    [Fact]
    public void Nothing_usable_gives_null()
    {
        string onPath = Folder("onpath");
        BothTools(onPath);

        Assert.Null(Find(_app, onPath, _local, _ => NoNvencEncoders));
        Assert.Null(Find(_app, onPath, _local, _ => null));
        Assert.Null(Find(_app, "", _local, _ => FullEncoders));
    }

    [Fact]
    public void Local_appdata_copy_is_the_last_place()
    {
        string localCopy = Path.Combine(_local, "GpuEnhancer", "ffmpeg");
        Directory.CreateDirectory(localCopy);
        BothTools(localCopy);

        FfmpegLocation? found = Find(_app, "", _local, _ => FullEncoders);

        Assert.NotNull(found);
        Assert.Equal(localCopy, found.Directory);
    }

    [Fact]
    public void Rtx_enhancer_1_0_copy_is_found_when_the_other_places_have_none()
    {
        // The folder 1.0.x downloaded into: found as an existing copy, after the GpuEnhancer folder.
        string oldCopy = Path.Combine(_local, "RtxEnhancer", "ffmpeg");
        Directory.CreateDirectory(oldCopy);
        BothTools(oldCopy);

        FfmpegLocation? found = Find(_app, "", _local, _ => FullEncoders);

        Assert.NotNull(found);
        Assert.Equal(oldCopy, found.Directory);
    }

    [Fact]
    public void Real_ffmpeg_on_this_machine_is_usable()
    {
        // The real check: runs the ffmpeg found in PATH and reads its encoder list. This machine has NVENC.
        string? pathValue = Environment.GetEnvironmentVariable("PATH");
        string? folder = (pathValue ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.Trim().Trim('"'))
            .Where(d => Path.IsPathFullyQualified(d) && File.Exists(Path.Combine(d, "ffmpeg.exe")) && File.Exists(Path.Combine(d, "ffprobe.exe")))
            .FirstOrDefault();
        Assert.NotNull(folder);

        FfmpegLocation? found = FfmpegProvider.FindUsable(_app, pathValue, _local);

        Assert.NotNull(found);
        Assert.Equal(Path.GetFullPath(folder), Path.GetFullPath(found.Directory));
    }

    [Fact]
    public void Install_directory_is_the_application_folder_when_writable()
    {
        Assert.Equal(Path.Combine(_app, "ffmpeg"), FfmpegProvider.InstallDirectory(_app, _local));
    }

    [Fact]
    public void Install_directory_falls_back_to_localappdata_when_the_application_folder_cannot_be_written()
    {
        // A file named "ffmpeg" where the folder should go: the folder cannot be created there.
        File.WriteAllText(Path.Combine(_app, "ffmpeg"), "blocks the folder");

        Assert.Equal(Path.Combine(_local, "GpuEnhancer", "ffmpeg"), FfmpegProvider.InstallDirectory(_app, _local));
    }

    [Fact]
    public void Spec_is_the_pinned_gyan_archive()
    {
        DownloadSpec spec = FfmpegProvider.Spec;

        Assert.Equal("https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
            spec.Url.AbsoluteUri);
        Assert.Equal("b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd", spec.Sha256Hex);
        Assert.Equal(["/bin/ffmpeg.exe", "/bin/ffprobe.exe", "/LICENSE"], spec.Entries.Select(e => e.EntrySuffix));
        Assert.Equal(["ffmpeg.exe", "ffprobe.exe", "LICENSE.txt"], spec.Entries.Select(e => e.TargetName));
    }
}
