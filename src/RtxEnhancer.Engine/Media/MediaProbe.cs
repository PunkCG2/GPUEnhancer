using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RtxEnhancer.Engine;

/// What a media file is: a still image or a video.
public enum MediaKind { Image, Video }

/// Tells images from videos by the content of the file (ffprobe), never by its extension.
public static class MediaProbe
{
    private const string Unsupported = "El archivo no es una imagen ni un video admitido";

    /// Image when the first video stream is a still picture (PNG, JPG or WebP with one frame, or no duration);
    /// video when it has more than one frame. Animated WebP is refused. Anything else throws EngineException.
    public static MediaKind Detect(string path, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new EngineException($"No existe el archivo: {fullPath}");

        string json = RunFfprobe(fullPath, cancel);
        return Classify(json, fullPath);
    }

    private static string RunFfprobe(string fullPath, CancellationToken cancel)
    {
        string ffprobe = FfmpegLocator.Find("ffprobe.exe");
        string? json = null;
        try
        {
            FfmpegRunner.Run(ffprobe,
                new[] { "-v", "error", "-count_packets", "-of", "json", "-show_format", "-show_streams", fullPath },
                cancel, readStdout: s =>
                {
                    using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                        leaveOpen: true);
                    json = reader.ReadToEnd();
                });
        }
        catch (EngineException)
        {
            // ffprobe rejects files it cannot read at all: that is an unsupported file, not a tool failure.
            throw new EngineException($"{Unsupported}: {fullPath}");
        }
        return json ?? "";
    }

    private static MediaKind Classify(string json, string fullPath)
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
        if (video is null) throw new EngineException($"{Unsupported}: {fullPath}");

        JsonElement v = video.Value;
        string codec = GetString(v, "codec_name") ?? "";
        long frames = ParseLong(GetString(v, "nb_read_packets"));
        if (frames <= 0) frames = ParseLong(GetString(v, "nb_frames"));

        JsonElement format = root.TryGetProperty("format", out JsonElement f) ? f : default;
        double seconds = ParseSeconds(GetString(format, "duration"));
        if (seconds <= 0) seconds = ParseSeconds(GetString(v, "duration"));

        // ffprobe names animated WebP "webp_anim" (older builds: "webp" with several frames and a duration).
        bool animatedWebp = codec == "webp_anim" && frames > 1 || codec == "webp" && frames > 1 && seconds > 0;
        if (animatedWebp)
            throw new EngineException(
                $"Los WebP animados no se admiten. Use un video o una imagen fija: {fullPath}");

        bool still = codec is "png" or "mjpeg" or "webp" or "webp_anim";
        if (still && (frames <= 1 || seconds <= 0)) return MediaKind.Image;

        if (frames > 1) return MediaKind.Video;

        throw new EngineException($"{Unsupported}: {fullPath}");
    }

    private static JsonDocument ParseOrThrow(string json, string fullPath)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new EngineException($"{Unsupported}: {fullPath}");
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
