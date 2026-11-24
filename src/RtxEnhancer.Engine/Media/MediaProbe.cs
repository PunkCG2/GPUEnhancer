using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RtxEnhancer.Engine;

/// What a media file is: a still image or a video.
public enum MediaKind { Image, Video }

/// What a file is, with its properties: Image is set for a picture, Video for a video.
public sealed record MediaDescription(MediaKind Kind, ImageInfo? Image, VideoInfo? Video);

/// Tells images from videos by the content of the file (ffprobe), never by its extension.
public static class MediaProbe
{
    /// What ffprobe is asked for. Plain reads the headers only: the cheap call a normal file needs.
    /// CountPackets also reads every packet (nb_read_packets). CountPacketsAndFrames adds the frames, so that a
    /// still picture gets its count and its rotation in one call.
    internal enum ProbeMode { Plain, CountPackets, CountPacketsAndFrames }

    /// Detect and the properties of the file. A normal video costs one ffprobe call, without counting packets;
    /// a normal picture two (the second one reads its rotation). Counting packets reads the whole file, so it is
    /// only done when the headers do not decide what the file is.
    public static MediaDescription Inspect(string path, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = RequireFile(path);
        return InspectWith(fullPath, mode => RunFfprobe(fullPath, mode, cancel),
            () => ImageIo.ProbeRotationJson(fullPath, cancel));
    }

    /// Image or video, from the same decision as Inspect, without the rotation or the video properties.
    public static MediaKind Detect(string path, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = RequireFile(path);
        return Decide(fullPath, mode => RunFfprobe(fullPath, mode, cancel)).Kind;
    }

    /// The ffprobe arguments for one mode. Only the counting modes have -count_packets; only the last has frames.
    internal static List<string> ProbeArguments(string fullPath, ProbeMode mode)
    {
        var args = new List<string> { "-v", "error" };
        if (mode != ProbeMode.Plain) args.Add("-count_packets");
        args.AddRange(["-of", "json", "-show_format", "-show_streams"]);
        if (mode == ProbeMode.CountPacketsAndFrames) args.Add("-show_frames");
        args.Add(fullPath);
        return args;
    }

    /// The whole decision and the properties, with the probe and the rotation read given by the caller
    /// (the tests count them).
    internal static MediaDescription InspectWith(string fullPath, Func<ProbeMode, string> probe,
        Func<string> rotationProbe)
    {
        (MediaKind kind, string json, ProbeMode mode) = Decide(fullPath, probe);

        if (kind == MediaKind.Image)
        {
            // A combined call already read the frames, so its JSON carries the rotation; otherwise one more call reads it.
            string? rotationJson = mode == ProbeMode.CountPacketsAndFrames ? null : rotationProbe();
            return new MediaDescription(kind, ImageIo.ParseProbe(json, fullPath, rotationJson), null);
        }

        // Some containers (MKV, often screen recordings) carry no average frame rate: then the packets are counted.
        if (mode == ProbeMode.Plain && VideoProbe.AverageRateMissing(json))
            json = probe(ProbeMode.CountPackets);

        return new MediaDescription(kind, null, VideoProbe.Parse(json, fullPath));
    }

    /// The kind, and the JSON it came from with the mode that produced it.
    private static (MediaKind Kind, string Json, ProbeMode Mode) Decide(string fullPath,
        Func<ProbeMode, string> probe)
    {
        string json = probe(ProbeMode.Plain);
        Shape shape = ReadShape(json, fullPath, counted: false);
        MediaKind? decided = Triage(shape, fullPath);
        if (decided is { } kind) return (kind, json, ProbeMode.Plain);

        // The headers do not decide: count the packets. A still picture also needs its frames for the rotation,
        // so it gets them in this same call.
        ProbeMode mode = IsStill(shape.Codec) ? ProbeMode.CountPacketsAndFrames : ProbeMode.CountPackets;
        json = probe(mode);
        return (Classify(json, fullPath), json, mode);
    }

    internal static string RunFfprobe(string fullPath, ProbeMode mode, CancellationToken cancel)
    {
        string ffprobe = FfmpegLocator.Find("ffprobe.exe");
        string? json = null;
        try
        {
            FfmpegRunner.Run(ffprobe, ProbeArguments(fullPath, mode), cancel, readStdout: s =>
            {
                using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                    leaveOpen: true);
                json = reader.ReadToEnd();
            });
        }
        catch (EngineException)
        {
            // ffprobe rejects files it cannot read at all: that is an unsupported file, not a tool failure.
            throw new EngineException(EngineText.Format("Err_UnsupportedMedia", fullPath));
        }
        return json ?? "";
    }

    /// The facts the decision uses. Frames is nb_read_packets when counted, otherwise nb_frames (0 when absent).
    private readonly record struct Shape(string Codec, long Frames, double Seconds);

    private static Shape ReadShape(string json, string fullPath, bool counted)
    {
        using JsonDocument doc = ParseOrThrow(json, fullPath);
        JsonElement root = doc.RootElement;

        JsonElement? video = null;
        if (root.TryGetProperty("streams", out JsonElement streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement stream in streams.EnumerateArray())
            {
                if (GetString(stream, "codec_type") == "video")
                {
                    video = stream;
                    break;
                }
            }
        }
        if (video is null) throw new EngineException(EngineText.Format("Err_UnsupportedMedia", fullPath));

        JsonElement v = video.Value;
        long frames = ParseLong(GetString(v, "nb_frames"));
        if (counted)
        {
            long packets = ParseLong(GetString(v, "nb_read_packets"));
            if (packets > 0) frames = packets;
        }

        JsonElement format = root.TryGetProperty("format", out JsonElement f) ? f : default;
        double seconds = ParseSeconds(GetString(format, "duration"));
        if (seconds <= 0) seconds = ParseSeconds(GetString(v, "duration"));

        return new Shape(GetString(v, "codec_name") ?? "", frames, seconds);
    }

    /// The kind when the headers decide it, null when the packets must be counted. Refuses what cannot be used.
    private static MediaKind? Triage(Shape s, string fullPath)
    {
        RefuseAnimatedWebp(s, fullPath);

        if (IsStill(s.Codec))
        {
            // An animated WebP has neither a frame count nor a duration in its headers, so it is counted.
            if (s.Codec == "webp_anim")
                return s.Frames == 1 ? MediaKind.Image : null;
            if (s.Seconds <= 0 || s.Frames == 1) return MediaKind.Image;
            if (s.Frames > 1) return MediaKind.Video;
            return null;
        }

        // A video codec with a duration is a video. One frame is not decided here: it is counted.
        if (s.Seconds > 0 && s.Frames != 1) return MediaKind.Video;
        return null;
    }

    /// The kind from the counted packets. Used when the headers did not decide.
    private static MediaKind Classify(string json, string fullPath)
    {
        Shape s = ReadShape(json, fullPath, counted: true);
        RefuseAnimatedWebp(s, fullPath);

        if (IsStill(s.Codec) && (s.Frames <= 1 || s.Seconds <= 0)) return MediaKind.Image;
        if (s.Frames > 1) return MediaKind.Video;

        throw new EngineException(EngineText.Format("Err_UnsupportedMedia", fullPath));
    }

    // ffprobe names animated WebP "webp_anim" (older builds: "webp" with several frames and a duration).
    private static void RefuseAnimatedWebp(Shape s, string fullPath)
    {
        bool animated = s.Codec == "webp_anim" && s.Frames > 1 || s.Codec == "webp" && s.Frames > 1 && s.Seconds > 0;
        if (animated)
            throw new EngineException(EngineText.Format("Err_AnimatedWebp", fullPath));
    }

    private static bool IsStill(string codec) => codec is "png" or "mjpeg" or "webp" or "webp_anim";

    private static string RequireFile(string path)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new EngineException(EngineText.Format("Err_FileNotFound", fullPath));
        return fullPath;
    }

    private static JsonDocument ParseOrThrow(string json, string fullPath)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new EngineException(EngineText.Format("Err_UnsupportedMedia", fullPath));
        }
    }

    private static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        if (!element.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.String) return null;
        return v.GetString();
    }

    private static long ParseLong(string? text) =>
        !string.IsNullOrEmpty(text) && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)
            ? v
            : 0;

    private static double ParseSeconds(string? text) =>
        !string.IsNullOrEmpty(text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            && double.IsFinite(v)
            ? v
            : 0;
}
