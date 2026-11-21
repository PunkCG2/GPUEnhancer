using System.Globalization;

namespace RtxEnhancer.Engine;

// Builds the two ffmpeg command lines of the pipeline. Pure logic: nothing is started here.
// Visible to the tests through InternalsVisibleTo.
internal static class FfmpegArguments
{
    // Audio codecs the MP4 container takes without re-encoding.
    private static readonly HashSet<string> CopyableAudio = new(StringComparer.OrdinalIgnoreCase)
    {
        "aac", "mp3", "ac3", "eac3", "opus",
    };

    /// Decoder: raw NV12 frames on stdout, at the displayed size rounded down to even, at the constant frame rate.
    public static IReadOnlyList<string> Decoder(string inputPath, VideoInfo info, TimeSpan? start, TimeSpan? duration)
    {
        var a = new List<string> { "-v", "error" };
        AddSegment(a, start, duration);
        a.AddRange(["-i", inputPath, "-map", "0:v:0"]);

        var filters = new List<string>();
        if (info.IsVariableFrameRate)
            filters.Add(string.Create(CultureInfo.InvariantCulture, $"fps={info.FpsNum}/{info.FpsDen}"));
        if (info.Width % 2 != 0 || info.Height % 2 != 0)
            filters.Add("crop=trunc(iw/2)*2:trunc(ih/2)*2");
        if (filters.Count > 0)
            a.AddRange(["-vf", string.Join(',', filters)]);

        a.AddRange(["-pix_fmt", "nv12", "-f", "rawvideo", "-"]);
        return a;
    }

    /// Encoder: raw NV12 frames on stdin (input 0) and the audio of the source (input 1), to a temporary MP4.
    /// outRate is the frame rate of the raw frames on stdin; null means the constant rate of the source.
    /// encodeMaxSide, when set, scales the frames down to fit that side just before encoding (see EncodedSize).
    public static IReadOnlyList<string> Encoder(string inputPath, VideoInfo info, int outWidth, int outHeight,
        VideoCodec codec, string outputPath, TimeSpan? start, TimeSpan? duration, (int Num, int Den)? outRate = null,
        int? encodeMaxSide = null, bool includeAudio = true)
    {
        (int rateNum, int rateDen) = outRate ?? (info.FpsNum, info.FpsDen);
        bool bt601 = info.ColorSpace.Matrix == ColorMatrix.Bt601;
        string matrix = bt601 ? "smpte170m" : "bt709";
        string primaries = bt601 ? "smpte170m" : "bt709";
        string transfer = bt601 ? "smpte170m" : "bt709";
        string range = info.ColorSpace.FullRange ? "pc" : "tv";

        var a = new List<string>
        {
            "-v", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "nv12",
            "-s", string.Create(CultureInfo.InvariantCulture, $"{outWidth}x{outHeight}"),
            "-r", string.Create(CultureInfo.InvariantCulture, $"{rateNum}/{rateDen}"),
            "-colorspace", matrix, "-color_range", range,
            "-i", "-",
        };

        AddSegment(a, start, duration);
        // The source is the second input: its audio (unless left out) and its metadata.
        a.AddRange(["-i", inputPath, "-map", "0:v:0"]);
        if (includeAudio)
            a.AddRange(["-map", "1:a?"]);

        (int encWidth, int encHeight) = EncodedSize(outWidth, outHeight, encodeMaxSide);
        if (encWidth != outWidth || encHeight != outHeight)
            a.AddRange(["-vf", string.Create(CultureInfo.InvariantCulture, $"scale={encWidth}:{encHeight}:flags=lanczos")]);

        bool hevc = codec == VideoCodec.Hevc;
        // NVENC takes NV12 as it arrives. Asking for yuv420p made ffmpeg convert every frame on the CPU first, for the
        // same picture and the same 4:2:0 stream (measured: half the CPU time of the encoder process, same speed).
        a.AddRange(["-c:v", hevc ? "hevc_nvenc" : "h264_nvenc",
            "-preset", "p5", "-rc", "vbr", "-cq", "20", "-b:v", "0", "-pix_fmt", "nv12",
            "-colorspace", matrix, "-color_primaries", primaries, "-color_trc", transfer, "-color_range", range]);
        if (hevc)
            a.AddRange(["-tag:v", "hvc1"]);

        a.AddRange(includeAudio ? AudioArguments(info) : ["-an"]);

        a.AddRange(["-sn", "-map_metadata", "1", "-movflags", "+faststart", "-f", "mp4", outputPath]);
        return a;
    }

    /// Size of the encoded frames. The given size when maxSide is null or the size already fits in it; otherwise
    /// scaled down to fit a maxSide square, aspect kept, both sides even.
    internal static (int Width, int Height) EncodedSize(int width, int height, int? maxSide)
    {
        if (maxSide is not { } limit || Math.Max(width, height) <= limit) return (width, height);

        double scale = limit / (double)Math.Max(width, height);
        return (Even((int)Math.Floor(width * scale)), Even((int)Math.Floor(height * scale)));
    }

    private static int Even(int value) => Math.Max(2, value - value % 2);

    /// True when the audio of the source is copied; false when it is re-encoded to AAC (or absent).
    public static bool AudioIsCopied(VideoInfo info) =>
        info.HasAudio && info.AudioCodec is not null && CopyableAudio.Contains(info.AudioCodec);

    private static IReadOnlyList<string> AudioArguments(VideoInfo info)
    {
        if (!info.HasAudio || info.AudioCodec is null) return [];
        return AudioIsCopied(info) ? ["-c:a", "copy"] : ["-c:a", "aac", "-b:a", "192k"];
    }

    private static void AddSegment(List<string> a, TimeSpan? start, TimeSpan? duration)
    {
        if (start is { } s) a.AddRange(["-ss", FormatSeconds(s)]);
        if (duration is { } d) a.AddRange(["-t", FormatSeconds(d)]);
    }

    private static string FormatSeconds(TimeSpan t) => t.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);
}
