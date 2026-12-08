using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GpuEnhancer.Engine;

public enum ImageFormat { Png, Jpg, WebP }

public sealed record ImageInfo(int Width, int Height, bool HasAlpha, ImageFormat Format);

/// Tightly packed RGBA8 pixels: Pixels.Length == Width * Height * 4.
public sealed record RgbaImage(int Width, int Height, byte[] Pixels);

/// Reads and writes PNG, JPG and WebP through ffprobe and ffmpeg.
public static class ImageIo
{
    public static ImageInfo Probe(string path, CancellationToken cancel = default)
    {
        string fullPath = RequireFile(path);
        string ffprobe = FfmpegLocator.Find("ffprobe.exe");

        string? json = null;
        // The first frame's side data carries the rotation (EXIF orientation); reading one frame is cheap.
        FfmpegRunner.Run(ffprobe, new[]
        {
            "-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1",
            "-show_entries", "stream=codec_name,width,height,pix_fmt:frame_side_data=rotation",
            "-of", "json", fullPath,
        }, cancel, readStdout: s =>
        {
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            json = reader.ReadToEnd();
        });

        return ParseProbe(json ?? "", fullPath);
    }

    /// The first frame's rotation as ffprobe reports it, for MediaProbe.Inspect (its own call does not read frames).
    internal static string ProbeRotationJson(string fullPath, CancellationToken cancel)
    {
        string ffprobe = FfmpegLocator.Find("ffprobe.exe");
        string? json = null;
        FfmpegRunner.Run(ffprobe, new[]
        {
            "-v", "error", "-select_streams", "v:0", "-read_intervals", "%+#1",
            "-show_entries", "frame_side_data=rotation", "-of", "json", fullPath,
        }, cancel, readStdout: s =>
        {
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            json = reader.ReadToEnd();
        });
        return json ?? "";
    }

    public static RgbaImage Decode(string path, CancellationToken cancel = default)
    {
        ImageInfo info = Probe(path, cancel);
        return Decode(path, info, cancel);
    }

    /// Decodes with an ImageInfo already obtained from Probe, to avoid probing twice.
    public static RgbaImage Decode(string path, ImageInfo info, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        string fullPath = RequireFile(path);
        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");

        long expected = (long)info.Width * info.Height * 4;
        if (expected > int.MaxValue)
            throw new EngineException(EngineText.Get("Err_ImageTooLarge"));

        byte[] pixels = new byte[expected];
        FfmpegRunner.Run(ffmpeg, new[]
        {
            "-v", "error", "-i", fullPath, "-frames:v", "1",
            "-f", "rawvideo", "-pix_fmt", "rgba", "-",
        }, cancel, readStdout: s => FfmpegRunner.ReadExactly(s, pixels));

        return new RgbaImage(info.Width, info.Height, pixels);
    }

    /// Writes to "<path>.tmp-<guid>" in the same folder and renames it when done. The output format
    /// is the format parameter, not the extension of path. keepAlpha selects the pixel format of PNG and WebP.
    /// JPG never keeps alpha: the caller composites it over white first.
    /// fastPng writes a PNG with light compression (the pixels are the same; the file is larger).
    /// lossless writes WebP without loss (the compression is not used); PNG and JPG ignore it.
    /// iccProfile, when given, is written into the file (see IccProfile). The pixels are not converted.
    public static void Encode(string path, RgbaImage image, ImageFormat format, int compression, bool keepAlpha,
        CancellationToken cancel = default, bool fastPng = false, bool lossless = false, byte[]? iccProfile = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (compression < 1 || compression > 100)
            throw new EngineException(EngineText.Get("Err_CompressionRange"));
        long expected = (long)image.Width * image.Height * 4;
        if (image.Pixels.Length != expected)
            throw new EngineException(EngineText.Get("Err_PixelBufferMismatch"));

        string fullPath = Path.GetFullPath(path);
        string? folder = Path.GetDirectoryName(fullPath);
        if (folder is null || !Directory.Exists(folder))
            throw new EngineException(EngineText.Format("Err_OutputFolderMissing", folder));

        string temp = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");
            var args = EncoderArguments(image.Width, image.Height, format, compression, keepAlpha, temp, fastPng, lossless);
            FfmpegRunner.Run(ffmpeg, args, cancel,
                writeStdin: s => s.Write(image.Pixels, 0, image.Pixels.Length));

            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new EngineException(EngineText.Get("Err_FfmpegNoOutput"));

            if (iccProfile is not null)
                IccProfile.Embed(temp, format, iccProfile, image.Width, image.Height);

            File.Move(temp, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    internal static List<string> EncoderArguments(int width, int height, ImageFormat format, int compression,
        bool keepAlpha, string outputPath, bool fastPng = false, bool lossless = false)
    {
        var a = new List<string>
        {
            "-v", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "rgba",
            "-s", string.Create(CultureInfo.InvariantCulture, $"{width}x{height}"),
            "-i", "-",
            "-frames:v", "1",
            "-f", "image2", "-update", "1",
        };

        switch (format)
        {
            case ImageFormat.Png:
                a.AddRange(["-c:v", "png", "-pix_fmt", keepAlpha ? "rgba" : "rgb24"]);
                if (fastPng)
                    a.AddRange(["-compression_level", "1"]);
                break;
            case ImageFormat.Jpg:
                a.AddRange(["-c:v", "mjpeg", "-q:v", JpegQuality(compression).ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "yuvj420p"]);
                break;
            case ImageFormat.WebP when lossless:
                // Lossless keeps every pixel: rgb24 or rgba, never yuv420p, which would lose the colour.
                a.AddRange(["-c:v", "libwebp", "-lossless", "1", "-pix_fmt", keepAlpha ? "rgba" : "rgb24"]);
                break;
            case ImageFormat.WebP:
                a.AddRange(["-c:v", "libwebp", "-quality", compression.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", keepAlpha ? "rgba" : "yuv420p"]);
                break;
            default:
                throw new EngineException(EngineText.Get("Err_UnsupportedOutputFormat"));
        }

        a.Add(outputPath);
        return a;
    }

    // Compression 100 maps to mjpeg quality 2 (best), 1 maps to 31 (worst), linear in between.
    private static int JpegQuality(int compression) =>
        (int)Math.Round(2 + (100 - compression) * 29.0 / 99.0, MidpointRounding.AwayFromZero);

    /// Reads the picture's properties from ffprobe's JSON: the first video stream, or the first stream when the
    /// JSON does not say what each stream is. The size is the displayed size: a quarter turn (EXIF orientation 5-8)
    /// swaps the sides. rotationJson is the JSON of ProbeRotationJson when json has no frame data; null reads json.
    internal static ImageInfo ParseProbe(string json, string fullPath, string? rotationJson = null)
    {
        int width;
        int height;
        string codec;
        string pixFmt;
        int rotation;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("streams", out JsonElement streams) || streams.GetArrayLength() == 0)
                throw new EngineException(EngineText.Format("Err_NoImageFound", fullPath));

            JsonElement stream = streams[0];
            foreach (JsonElement candidate in streams.EnumerateArray())
            {
                if (candidate.TryGetProperty("codec_type", out JsonElement type) && type.GetString() == "video")
                {
                    stream = candidate;
                    break;
                }
            }
            width = stream.GetProperty("width").GetInt32();
            height = stream.GetProperty("height").GetInt32();
            codec = stream.GetProperty("codec_name").GetString() ?? "";
            pixFmt = stream.TryGetProperty("pix_fmt", out JsonElement pf) ? pf.GetString() ?? "" : "";
            rotation = RotationOf(doc.RootElement);
            if (rotationJson is not null)
            {
                using JsonDocument rotationDoc = JsonDocument.Parse(rotationJson);
                rotation = RotationOf(rotationDoc.RootElement);
            }
        }
        catch (JsonException)
        {
            throw new EngineException(EngineText.Format("Err_FfprobeInvalidOutput", fullPath));
        }
        catch (KeyNotFoundException)
        {
            throw new EngineException(EngineText.Format("Err_FfprobeNoImageData", fullPath));
        }

        if (width < 1 || height < 1)
            throw new EngineException(EngineText.Format("Err_InvalidDimensions", fullPath));

        ImageFormat format = codec switch
        {
            "png" => ImageFormat.Png,
            "mjpeg" => ImageFormat.Jpg,
            "webp" => ImageFormat.WebP,
            _ => throw new EngineException(EngineText.Format("Err_UnsupportedCodec", codec, fullPath)),
        };

        // A decode with the automatic rotation (ffmpeg's default) gives the frame turned by this angle.
        if (Math.Abs(rotation) % 180 == 90)
            (width, height) = (height, width);

        return new ImageInfo(width, height, PixFmtHasAlpha(pixFmt), format);
    }

    // The rotation in degrees of the first frame's side data, 0 when there is none.
    private static int RotationOf(JsonElement root)
    {
        if (!root.TryGetProperty("frames", out JsonElement frames) || frames.ValueKind != JsonValueKind.Array
            || frames.GetArrayLength() == 0)
            return 0;

        if (!frames[0].TryGetProperty("side_data_list", out JsonElement list) || list.ValueKind != JsonValueKind.Array)
            return 0;

        foreach (JsonElement data in list.EnumerateArray())
        {
            if (data.TryGetProperty("rotation", out JsonElement degrees) && degrees.TryGetInt32(out int value))
                return value;
        }
        return 0;
    }

    private static bool PixFmtHasAlpha(string pixFmt)
    {
        // Palette images may carry transparency in their palette entries.
        if (pixFmt == "pal8") return true;
        if (pixFmt.StartsWith("gray", StringComparison.Ordinal) || pixFmt.StartsWith("mono", StringComparison.Ordinal))
            return false;
        return pixFmt.Contains('a', StringComparison.Ordinal);
    }

    private static string RequireFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new EngineException(EngineText.Format("Err_FileNotFound", path));
        return Path.GetFullPath(path);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: the temporary file is named uniquely and is not the user's file.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, as above.
        }
    }
}
