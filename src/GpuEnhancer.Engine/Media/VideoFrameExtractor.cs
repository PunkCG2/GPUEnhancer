using System.Globalization;

namespace GpuEnhancer.Engine;

/// Writes one frame of a video as a PNG, through ffmpeg.
public static class VideoFrameExtractor
{
    /// Writes one frame at the given time as PNG, scaled down to fit maxSide (never up). Rotation applied.
    /// A time past the end gives the last frame. The PNG is written under a temporary name and renamed when
    /// complete; on failure nothing is left behind.
    public static void ExtractPng(string videoPath, TimeSpan time, string pngPath, int maxSide,
        CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pngPath);
        if (maxSide < 2) throw new ArgumentOutOfRangeException(nameof(maxSide), EngineText.Get("Err_MaxSideMin"));

        string videoFull = Path.GetFullPath(videoPath);
        if (!File.Exists(videoFull))
            throw new EngineException(EngineText.Format("Err_VideoInputNotFound", videoFull));

        string pngFull = Path.GetFullPath(pngPath);
        string? folder = Path.GetDirectoryName(pngFull);
        if (folder is null || !Directory.Exists(folder))
            throw new EngineException(EngineText.Format("Err_OutputFolderMissing", folder));

        VideoInfo info = VideoProbe.Probe(videoFull, cancel);
        TimeSpan at = ClampTime(time, info);
        (int width, int height) = FfmpegArguments.EncodedSize(info.Width, info.Height, maxSide);

        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");
        string temp = pngFull + ".tmp-" + Guid.NewGuid().ToString("N") + ".png";
        try
        {
            IReadOnlyList<string> args = Arguments(videoFull, info, at, width, height, temp);
            FfmpegRunner.Run(ffmpeg, args, cancel);

            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new EngineException(EngineText.Get("Err_FfmpegNoFrameImage"));

            File.Move(temp, pngFull, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    // The arguments of one frame: the source filters (deinterlace, square pixels) first, then the scale to width x
    // height when that differs from the displayed size, in one -vf chain.
    internal static IReadOnlyList<string> Arguments(string videoFull, VideoInfo info, TimeSpan at, int width, int height,
        string temp)
    {
        var args = new List<string>
        {
            "-v", "error", "-y",
            "-ss", at.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture),
            "-i", videoFull,
            "-map", "0:v:0",
            "-frames:v", "1",
        };
        var filters = new List<string>(FfmpegArguments.SourceFilters(info));
        if (width != info.Width || height != info.Height)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"scale={width}:{height}:flags=lanczos"));
        if (filters.Count > 0)
            args.AddRange(["-vf", string.Join(',', filters)]);
        args.AddRange(["-pix_fmt", "rgb24", "-c:v", "png", "-f", "image2", "-update", "1", temp]);
        return args;
    }

    // Keeps the time inside the video: not before zero, and not after the last frame. The last frame is taken
    // half a frame early so that the seek lands on it.
    private static TimeSpan ClampTime(TimeSpan time, VideoInfo info)
    {
        if (time < TimeSpan.Zero) time = TimeSpan.Zero;

        double frameSeconds = info.FpsDen / (double)info.FpsNum;
        double lastByDuration = info.Duration.TotalSeconds - frameSeconds;
        double last = lastByDuration;
        if (info.EstimatedFrames > 0)
            last = Math.Min(last, (info.EstimatedFrames - 1) * frameSeconds - frameSeconds / 2);
        last = Math.Max(0, last);

        return time.TotalSeconds > last ? TimeSpan.FromSeconds(last) : time;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the temporary name is unique and is not the user's file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, as above.
        }
    }
}
