namespace GpuEnhancer.App.Services;

public enum MediaKind { Image, Video }

public enum ImageFormatChoice { Same, Png, Jpg, WebP }

public enum CodecChoice { Hevc, H264, Av1 }

// What happens to the audio of a video: copied or converted, or left out.
public enum AudioChoice { Original, Aac, None }

public enum ScaleKind { Factor, Exact, None }

// How the frames are enlarged: the native VSR of the driver, the generative model, or both blended (Mixed).
public enum MethodChoice { Vsr, Generative, Mixed }

public sealed record ScaleChoice(ScaleKind Kind, double Factor = 1, int Width = 0, int Height = 0);

// SDR to HDR10 conversion of a video, the last step of its job. Contrast and saturation 0..200 (100 neutral),
// middle grey 10..100 (50), maximum brightness 400..2000 nits (1000). The engine checks the ranges.
public sealed record HdrChoice(int Contrast = 100, int Saturation = 100, int MiddleGray = 50, int MaxNits = 1000);

public sealed record StartupInfo(string GpuName, string Driver, bool VsrAvailable, string? VsrReason,
    bool FrucAvailable, string? FrucReason, double MaxScale, int MaxDimension,
    bool GenerativeAvailable = false, string? GenerativeReason = null,
    bool FfmpegMissing = false,      // no usable ffmpeg here: the window offers its download
    bool HdrAvailable = false, string? HdrReason = null);   // the HDR conversion of the core (videos only)

// Where the ffmpeg download comes from (host name only, for the panel) and how big it is.
public sealed record DownloadSource(string Host, long SizeBytes);

public sealed record MediaInfo(MediaKind Kind, string Path, int Width, int Height, long FileBytes,
    string FormatName,                       // "PNG", "JPG", "WebP", or the video codec ("H.264")
    bool HasAlpha,                           // images
    double Fps, bool IsVariableFps, TimeSpan Duration, long Frames, string? AudioCodec,   // video
    bool IsInterlaced = false);              // video: the source is deinterlaced before anything else

public sealed record JobRequest(MediaInfo Media, string OutputPath, ScaleChoice Scale, int Quality,
    ImageFormatChoice ImageFormat, int Compression, CodecChoice Codec, int? TargetFps, bool Overwrite,
    MethodChoice Method = MethodChoice.Vsr,
    int EncodeQuality = 80,                  // video: 10, 20, ..., 100
    bool Lossless = false,                   // WebP pictures only
    AudioChoice Audio = AudioChoice.Original,   // video
    int AudioBitrateKbps = 192,              // video, with AudioChoice.Aac only
    int MixIntensity = 50,                   // Mixed only: 10, 20, ..., 90, the share of the generative result
    HdrChoice? Hdr = null);                  // video: null = SDR output; a preview never carries it

public readonly record struct ProgressInfo(long Done, long Total, double FramesPerSecond, TimeSpan Elapsed);

public sealed record ProcessResult(string OutputPath, int Width, int Height, TimeSpan Elapsed,
    long InterpolatedFrames, long RepeatedFrames, IReadOnlyList<string> Notices);

// SideBySidePath (videos only): one clip with the original on the left half and the result on the right half.
public sealed record PreviewResult(string OriginalPath, string ProcessedPath, bool IsVideo,
    TimeSpan Start, TimeSpan Length, string? SideBySidePath = null);

// How the audio of the slow sections of an edit is handled: silence, the pitch drop, or time stretching.
public enum SlowAudioChoice { Silence, Pitch, Stretch }

// An edit export: one segment of a video, cropped, with slow sections and a volume. Scale and fps are not changed.
// Slow: Factor 2 or 4; CpuFrames picks ffmpeg's minterpolate on the CPU instead of the FRUC interpolator.
// Crop: null = no crop. Volume: percent, 100 = as it is.
public sealed record EditRequest(MediaInfo Media, string OutputPath, TimeSpan Start, TimeSpan Duration,
    IReadOnlyList<(TimeSpan Start, TimeSpan End, int Factor, bool CpuFrames)> Slow, SlowAudioChoice SlowAudio,
    (int X, int Y, int W, int H)? Crop, int Volume, CodecChoice Codec, int EncodeQuality,
    AudioChoice Audio, int AudioBitrateKbps, bool Overwrite);

// A message for the user, in the language of the window when it was raised. TechnicalDetail is the raw text of the
// core or of ffmpeg, shown apart when present.
public sealed class ServiceException(string message, string? technicalDetail = null) : Exception(message)
{
    public string? TechnicalDetail { get; } = technicalDetail;
}
