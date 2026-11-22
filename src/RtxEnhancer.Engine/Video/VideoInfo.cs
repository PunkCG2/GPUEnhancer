namespace RtxEnhancer.Engine;

public enum VideoCodec { Hevc, H264, Av1 }

/// What the engine knows about a source video, from ffprobe.
public sealed record VideoInfo(
    int Width, int Height,              // as displayed: after the pixel aspect ratio and the rotation
    int FpsNum, int FpsDen,             // constant frame rate the pipeline will use
    bool IsVariableFrameRate,
    TimeSpan Duration, long EstimatedFrames,
    string VideoCodec, string PixelFormat,
    ColorSpace ColorSpace, bool IsHdr, int Rotation,
    bool HasAudio, string? AudioCodec,
    bool IsInterlaced = false,          // field order is not progressive: the decoder deinterlaces
    int CodedWidth = 0, int CodedHeight = 0);   // the stored size, before the aspect ratio and the rotation; 0 = not known, as displayed
