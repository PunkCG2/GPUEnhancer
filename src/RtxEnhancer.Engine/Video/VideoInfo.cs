namespace RtxEnhancer.Engine;

public enum VideoCodec { Hevc, H264, Av1 }

/// What the engine knows about a source video, from ffprobe.
public sealed record VideoInfo(
    int Width, int Height,              // as displayed, after applying rotation
    int FpsNum, int FpsDen,             // constant frame rate the pipeline will use
    bool IsVariableFrameRate,
    TimeSpan Duration, long EstimatedFrames,
    string VideoCodec, string PixelFormat,
    ColorSpace ColorSpace, bool IsHdr, int Rotation,
    bool HasAudio, string? AudioCodec);
