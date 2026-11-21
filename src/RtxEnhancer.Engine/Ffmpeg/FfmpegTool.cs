namespace RtxEnhancer.Engine;

/// Runs ffmpeg for callers outside the engine.
public static class FfmpegTool
{
    /// Runs ffmpeg with "-v error -y" and the given arguments, without input. The process is killed when cancelled;
    /// a non-zero exit code is an EngineException whose technical detail holds the last lines of stderr.
    public static void Run(IReadOnlyList<string> arguments, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        FfmpegRunner.Run(FfmpegLocator.Find("ffmpeg.exe"), ["-v", "error", "-y", .. arguments], cancel);
    }
}
