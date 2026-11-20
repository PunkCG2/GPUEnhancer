namespace RtxEnhancer.Engine;

public sealed record VideoJob(string InputPath, string OutputPath, ScaleRequest Scale, int Quality,
    VideoCodec Codec = VideoCodec.Hevc,
    TimeSpan? Start = null, TimeSpan? Duration = null,   // process only this segment
    bool Overwrite = false);

public readonly record struct VideoProgress(long FramesDone, long FramesTotal, double FramesPerSecond, TimeSpan Elapsed);

public sealed record VideoResult(string OutputPath, int Width, int Height, long Frames, TimeSpan Elapsed,
    bool AudioReencoded, bool FrameRateNormalized);
