namespace RtxEnhancer.Engine;

/// Order of the two stages when both upscaling and interpolation are asked.
/// InterpolateFirst: interpolate at the source size, then upscale each output frame.
/// UpscaleFirst: upscale the source frames, then interpolate at the output size.
public enum FrameOrder { InterpolateFirst = 0, UpscaleFirst = 1 }

/// Scale is null when the job only changes the frame rate. TargetFps is null (keep the rate) or 60 / 120; a
/// target needs Worker, the FRUC worker command line.
public sealed record VideoJob(string InputPath, string OutputPath, ScaleRequest? Scale, int Quality,
    VideoCodec Codec = VideoCodec.Hevc,
    TimeSpan? Start = null, TimeSpan? Duration = null,   // process only this segment
    bool Overwrite = false,
    int? TargetFps = null,
    FrameOrder Order = FrameOrder.InterpolateFirst,
    WorkerCommand? Worker = null,
    int? EncodeMaxSide = null,    // when set, the finished frames are scaled down to fit this side before encoding
    bool IncludeAudio = true,     // false: the output has no audio track (previews)
    UpscaleMethod Method = UpscaleMethod.Vsr,
    string? ModelDirectory = null,    // Generative only: folder of the model; null = the default folder
    int EncodeQuality = 80,           // 10, 20, ..., 100; the -cq of the codec comes from EncoderQuality
    AudioMode Audio = AudioMode.Original,
    int AudioBitrateKbps = 192,       // used with AudioMode.Aac only; one of AudioBitrates.Allowed
    int MixIntensity = 50,            // Mixed only: 10, 20, ..., 90, the share of the generative result
    HdrSettings? Hdr = null,          // null = SDR output; otherwise HDR10 (HEVC or AV1, 10 bits), the last step
    CropRect? Crop = null,            // null = no crop; otherwise applied to the displayed frames
    IReadOnlyList<SlowSection>? Slow = null,   // null or empty = no slow-motion section
    int Volume = 100,                 // audio volume in percent: 100 keeps the audio as it is
    SlowAudio SlowAudio = SlowAudio.Silence);  // how the audio of the slow sections is handled

/// What happens to the audio of the source. Original copies what the MP4 container takes and encodes the rest to AAC
/// at 192 kbps; Aac encodes every source audio to AAC at the job's bitrate; None writes no audio at all.
public enum AudioMode { Original, Aac, None }

/// The AAC bitrates (kbps) an export may ask for.
public static class AudioBitrates
{
    public static IReadOnlyList<int> Allowed { get; } = [96, 128, 160, 192, 256, 320];
}

public readonly record struct VideoProgress(long FramesDone, long FramesTotal, double FramesPerSecond, TimeSpan Elapsed);

/// Frames counts output frames. InterpolatedFrames are those produced by the interpolator (the copies of the last
/// source frame are not counted); RepeatedFrames counts the interpolations the library reported as repeated.
/// CopiesReplaced counts the repeated source frames (copies) that were skipped and whose output frame is now an
/// interpolated one: the hole they sit in is closed by the next real frame.
public sealed record VideoResult(string OutputPath, int Width, int Height, long Frames, TimeSpan Elapsed,
    bool AudioReencoded, bool FrameRateNormalized,
    long InterpolatedFrames = 0, long RepeatedFrames = 0, int OutFpsNum = 0, int OutFpsDen = 0,
    long CopiesReplaced = 0);
