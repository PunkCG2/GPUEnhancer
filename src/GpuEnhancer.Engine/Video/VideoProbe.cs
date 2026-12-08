using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GpuEnhancer.Engine;

/// Reads the properties of a video with a single ffprobe call.
public static class VideoProbe
{
    public static VideoInfo Probe(string path, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new EngineException(EngineText.Format("Err_VideoInputNotFound", fullPath));

        string json = RunFfprobe(fullPath, countPackets: false, cancel);

        // Some containers (MKV, often screen recordings) carry no average frame rate. Then the average
        // comes from the packet count, one packet per frame, instead of being treated as constant.
        if (AverageRateMissing(json))
            json = RunFfprobe(fullPath, countPackets: true, cancel);

        return Parse(json, fullPath);
    }

    private static string RunFfprobe(string fullPath, bool countPackets, CancellationToken cancel)
    {
        string ffprobe = FfmpegLocator.Find("ffprobe.exe");
        var args = new List<string> { "-v", "error" };
        if (countPackets) args.Add("-count_packets");
        args.AddRange(["-of", "json", "-show_format", "-show_streams", fullPath]);

        string? json = null;
        FfmpegRunner.Run(ffprobe, args, cancel, readStdout: s =>
        {
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            json = reader.ReadToEnd();
        });
        return json ?? "";
    }

    /// True when the JSON has no usable average frame rate: the packets must then be counted (see Probe).
    internal static bool AverageRateMissing(string json)
    {
        JsonElement video = FirstVideoStream(ParseRoot(json, "")) ?? default;
        if (video.ValueKind != JsonValueKind.Object) return false;
        (int num, int den) = ParseRate(GetString(video, "avg_frame_rate"));
        return num <= 0 || den <= 0;
    }

    private static JsonElement ParseRoot(string json, string path)
    {
        try
        {
            return JsonDocument.Parse(json).RootElement;
        }
        catch (JsonException)
        {
            throw new EngineException(EngineText.Format("Err_FfprobeNoData", path));
        }
    }

    private static JsonElement? FirstVideoStream(JsonElement root)
    {
        if (!root.TryGetProperty("streams", out JsonElement streams) || streams.ValueKind != JsonValueKind.Array)
            return null;
        foreach (JsonElement stream in streams.EnumerateArray())
        {
            if (GetString(stream, "codec_type") == "video") return stream;
        }
        return null;
    }

    /// Reads the video's properties from ffprobe's JSON (-show_format -show_streams, with or without -count_packets).
    internal static VideoInfo Parse(string json, string path)
    {
        JsonElement root = ParseRoot(json, path);

        JsonElement? video = null;
        JsonElement? audio = null;
        if (root.TryGetProperty("streams", out JsonElement streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stream in streams.EnumerateArray())
            {
                string? type = GetString(stream, "codec_type");
                if (type == "video" && video is null) video = stream;
                if (type == "audio" && audio is null) audio = stream;
            }
        }

        JsonElement format = root.TryGetProperty("format", out JsonElement f) ? f : default;
        string formatName = GetString(format, "format_name") ?? "";
        if (video is null || IsImageContainer(formatName))
            throw new EngineException(EngineText.Format("Err_NotVideo", path));

        JsonElement v = video.Value;
        int rotation = ReadRotation(v);
        int codedWidth = GetInt(v, "width");
        int codedHeight = GetInt(v, "height");
        // The pixel aspect ratio stretches the stored picture to its displayed shape; the rotation comes after it.
        (int shapedWidth, int shapedHeight) = ApplyPixelAspect(codedWidth, codedHeight, GetString(v, "sample_aspect_ratio"));
        bool swap = rotation == 90 || rotation == 270;
        int width = swap ? shapedHeight : shapedWidth;
        int height = swap ? shapedWidth : shapedHeight;
        if (width < 1 || height < 1)
            throw new EngineException(EngineText.Format("Err_VideoDimensions", path));

        double seconds = ParseSeconds(GetString(format, "duration"));
        if (seconds <= 0) seconds = ParseSeconds(GetString(v, "duration"));
        if (seconds <= 0)
            throw new EngineException(EngineText.Format("Err_VideoNoDuration", path));
        TimeSpan duration = TimeSpan.FromSeconds(seconds);

        (int rNum, int rDen) = ParseRate(GetString(v, "r_frame_rate"));
        (int aNum, int aDen) = ParseRate(GetString(v, "avg_frame_rate"));
        if (rNum <= 0 && aNum <= 0)
            throw new EngineException(EngineText.Format("Err_VideoNoFrameRate", path));
        if (aNum <= 0 || aDen <= 0)
        {
            // Average from the packet count (see Probe); without it the average is taken as the declared rate.
            long packets = ParseLong(GetString(v, "nb_read_packets"));
            if (packets > 0)
            {
                aNum = (int)Math.Max(1, Math.Round(packets * 1000.0, MidpointRounding.AwayFromZero));
                aDen = (int)Math.Max(1, Math.Round(seconds * 1000.0, MidpointRounding.AwayFromZero));
            }
        }
        if (rNum <= 0) (rNum, rDen) = (aNum, aDen);
        (int fpsNum, int fpsDen, bool variable) = FrameRate.Resolve(rNum, rDen, aNum, aDen);

        long estimated = variable ? 0 : ParseLong(GetString(v, "nb_frames"));
        if (estimated <= 0)
            estimated = (long)Math.Round(seconds * fpsNum / fpsDen, MidpointRounding.AwayFromZero);

        string? colorSpaceTag = GetString(v, "color_space");
        string pixelFormat = GetString(v, "pix_fmt") ?? "";
        // The untagged guess uses the height as it was read before pixel aspect ratios existed here (turned, not
        // stretched), so that no video changes its colours with this version.
        int guessHeight = swap ? codedWidth : codedHeight;
        ColorMatrix matrix = colorSpaceTag switch
        {
            "bt709" => ColorMatrix.Bt709,
            "smpte170m" or "bt470bg" => ColorMatrix.Bt601,
            _ => guessHeight >= 720 ? ColorMatrix.Bt709 : ColorMatrix.Bt601,
        };
        bool fullRange = GetString(v, "color_range") == "pc" || pixelFormat.StartsWith("yuvj", StringComparison.Ordinal);
        string? transfer = GetString(v, "color_transfer");
        bool isHdr = transfer is "smpte2084" or "arib-std-b67";

        return new VideoInfo(
            Width: width,
            Height: height,
            IsInterlaced: IsInterlacedOrder(GetString(v, "field_order")),
            CodedWidth: codedWidth,
            CodedHeight: codedHeight,
            FpsNum: fpsNum,
            FpsDen: fpsDen,
            IsVariableFrameRate: variable,
            Duration: duration,
            EstimatedFrames: estimated,
            VideoCodec: GetString(v, "codec_name") ?? "",
            PixelFormat: pixelFormat,
            ColorSpace: new ColorSpace(matrix, fullRange),
            IsHdr: isHdr,
            Rotation: rotation,
            HasAudio: audio is not null,
            AudioCodec: audio is null ? null : GetString(audio.Value, "codec_name"));
    }

    // The stored size stretched by the pixel aspect ratio "n:d" (ffprobe's sample_aspect_ratio). Only a ratio that
    // changes the shape counts: a missing one, 1:1, 0:1 or anything unparsable leaves the size as it is. The side
    // that changes is rounded to the nearest even number, as the encoders need even sides.
    internal static (int Width, int Height) ApplyPixelAspect(int width, int height, string? ratio)
    {
        if (width < 1 || height < 1 || string.IsNullOrEmpty(ratio)) return (width, height);
        string[] parts = ratio.Split(':');
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) ||
            n <= 0 || d <= 0 || n == d)
            return (width, height);

        if (n > d) return (NearestEven(width * (double)n / d), height);
        return (width, NearestEven(height * (double)d / n));
    }

    // The nearest even whole number, never below 2.
    private static int NearestEven(double value) =>
        Math.Max(2, (int)(Math.Round(value / 2, MidpointRounding.AwayFromZero) * 2));

    // Field order of an interlaced picture: top or bottom field first, in either pairing. Anything else is progressive.
    private static bool IsInterlacedOrder(string? fieldOrder) =>
        fieldOrder is "tt" or "bb" or "tb" or "bt";

    // Still images read as video (image2, *_pipe demuxers) are not videos.
    private static bool IsImageContainer(string formatName) =>
        formatName.Contains("image2", StringComparison.Ordinal) || formatName.EndsWith("_pipe", StringComparison.Ordinal);

    // Clockwise display rotation, normalized to 0, 90, 180 or 270. ffprobe reports the display matrix
    // counter-clockwise, so its value is negated; the rotate tag is already clockwise.
    private static int ReadRotation(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out JsonElement sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in sideData.EnumerateArray())
            {
                if (entry.TryGetProperty("rotation", out JsonElement rotation) &&
                    rotation.ValueKind == JsonValueKind.Number && rotation.TryGetDouble(out double degrees))
                    return NormalizeQuarterTurns(-degrees);
            }
        }

        if (stream.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Object)
        {
            string? tag = GetString(tags, "rotate");
            if (tag is not null && double.TryParse(tag, NumberStyles.Float, CultureInfo.InvariantCulture, out double degrees))
                return NormalizeQuarterTurns(degrees);
        }

        return 0;
    }

    private static int NormalizeQuarterTurns(double degrees)
    {
        int quarters = (int)Math.Round(degrees / 90.0, MidpointRounding.AwayFromZero) * 90;
        return ((quarters % 360) + 360) % 360;
    }

    private static (int Num, int Den) ParseRate(string? text)
    {
        if (string.IsNullOrEmpty(text)) return (0, 0);
        string[] parts = text.Split('/');
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int num)) return (0, 0);
        int den = 1;
        if (parts.Length == 2 && !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out den))
            return (0, 0);
        return den <= 0 ? (0, 0) : (num, den);
    }

    private static double ParseSeconds(string? text) =>
        !string.IsNullOrEmpty(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            && double.IsFinite(v) ? v : 0;

    private static long ParseLong(string? text) =>
        !string.IsNullOrEmpty(text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;

    private static int GetInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement v) &&
        v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;

    private static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.String) return null;
        return v.GetString();
    }
}
