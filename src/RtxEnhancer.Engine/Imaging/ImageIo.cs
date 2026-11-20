using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RtxEnhancer.Engine;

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
        FfmpegRunner.Run(ffprobe, new[]
        {
            "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=codec_name,width,height,pix_fmt",
            "-of", "json", fullPath,
        }, cancel, readStdout: s =>
        {
            using var reader = new StreamReader(s, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            json = reader.ReadToEnd();
        });

        return ParseProbe(json ?? "", fullPath);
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
            throw new EngineException("La imagen es demasiado grande para decodificarla.");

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
    public static void Encode(string path, RgbaImage image, ImageFormat format, int compression, bool keepAlpha,
        CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (compression < 1 || compression > 100)
            throw new EngineException("La compresión debe estar entre 1 y 100.");
        long expected = (long)image.Width * image.Height * 4;
        if (image.Pixels.Length != expected)
            throw new EngineException("El búfer de píxeles no coincide con el tamaño de la imagen.");

        string fullPath = Path.GetFullPath(path);
        string? folder = Path.GetDirectoryName(fullPath);
        if (folder is null || !Directory.Exists(folder))
            throw new EngineException($"La carpeta de salida no existe: {folder}");

        string temp = fullPath + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");
            var args = EncoderArguments(image.Width, image.Height, format, compression, keepAlpha, temp);
            FfmpegRunner.Run(ffmpeg, args, cancel,
                writeStdin: s => s.Write(image.Pixels, 0, image.Pixels.Length));

            if (!File.Exists(temp) || new FileInfo(temp).Length == 0)
                throw new EngineException("ffmpeg no generó el archivo de salida.");

            File.Move(temp, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static List<string> EncoderArguments(int width, int height, ImageFormat format, int compression,
        bool keepAlpha, string outputPath)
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
                break;
            case ImageFormat.Jpg:
                a.AddRange(["-c:v", "mjpeg", "-q:v", JpegQuality(compression).ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", "yuvj420p"]);
                break;
            case ImageFormat.WebP:
                a.AddRange(["-c:v", "libwebp", "-quality", compression.ToString(CultureInfo.InvariantCulture),
                    "-pix_fmt", keepAlpha ? "rgba" : "yuv420p"]);
                break;
            default:
                throw new EngineException("Formato de salida no admitido.");
        }

        a.Add(outputPath);
        return a;
    }

    // Compression 100 maps to mjpeg quality 2 (best), 1 maps to 31 (worst), linear in between.
    private static int JpegQuality(int compression) =>
        (int)Math.Round(2 + (100 - compression) * 29.0 / 99.0, MidpointRounding.AwayFromZero);

    private static ImageInfo ParseProbe(string json, string fullPath)
    {
        int width;
        int height;
        string codec;
        string pixFmt;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("streams", out JsonElement streams) || streams.GetArrayLength() == 0)
                throw new EngineException($"No se encontró ninguna imagen en: {fullPath}");

            JsonElement stream = streams[0];
            width = stream.GetProperty("width").GetInt32();
            height = stream.GetProperty("height").GetInt32();
            codec = stream.GetProperty("codec_name").GetString() ?? "";
            pixFmt = stream.TryGetProperty("pix_fmt", out JsonElement pf) ? pf.GetString() ?? "" : "";
        }
        catch (JsonException)
        {
            throw new EngineException($"ffprobe devolvió una salida no válida para: {fullPath}");
        }
        catch (KeyNotFoundException)
        {
            throw new EngineException($"ffprobe no devolvió datos de imagen para: {fullPath}");
        }

        if (width < 1 || height < 1)
            throw new EngineException($"Dimensiones no válidas en: {fullPath}");

        ImageFormat format = codec switch
        {
            "png" => ImageFormat.Png,
            "mjpeg" => ImageFormat.Jpg,
            "webp" => ImageFormat.WebP,
            _ => throw new EngineException(
                $"Formato no admitido (códec '{codec}') en: {fullPath}. Solo se admiten PNG, JPG y WebP."),
        };

        return new ImageInfo(width, height, PixFmtHasAlpha(pixFmt), format);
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
            throw new EngineException($"No existe el archivo: {path}");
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
