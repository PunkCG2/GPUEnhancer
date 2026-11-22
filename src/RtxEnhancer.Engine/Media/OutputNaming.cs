using System.Globalization;

namespace RtxEnhancer.Engine;

/// Output file names with the same labels as the console: "<name>_2x.png", "<name>_1.5x_60fps.mp4".
public static class OutputNaming
{
    /// "<name>_<label>.<ext>" next to the input. The label is the scale ("2x", "1.5x", or the exact "<w>x<h>").
    public static string ForImage(string inputPath, int outWidth, int outHeight, ScaleRequest scale, ImageFormat format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        ArgumentNullException.ThrowIfNull(scale);

        string extension = format switch
        {
            ImageFormat.Png => "png",
            ImageFormat.Jpg => "jpg",
            ImageFormat.WebP => "webp",
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        return Build(inputPath, [ScaleLabel(scale, outWidth, outHeight)], extension);
    }

    /// Always MP4. Parts: the scale label (absent when scale is null), the frame rate label when a rate is given
    /// ("60fps"; "59.94fps" when the denominator is not 1), and "hdr" last when hdr is true. At least one of the
    /// scale, the rate and hdr must be present.
    public static string ForVideo(string inputPath, int outWidth, int outHeight, ScaleRequest? scale,
        int? outFpsNum, int? outFpsDen, bool hdr = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);

        var parts = new List<string>();
        if (scale is not null) parts.Add(ScaleLabel(scale, outWidth, outHeight));
        if (outFpsNum is { } num && outFpsDen is { } den)
        {
            if (num <= 0 || den <= 0) throw new ArgumentOutOfRangeException(nameof(outFpsDen));
            parts.Add(RateLabel(num, den));
        }
        if (parts.Count == 0 && !hdr)
            throw new ArgumentException(EngineText.Get("Err_NothingToName"));
        if (hdr) parts.Add("hdr");

        return Build(inputPath, parts, "mp4");
    }

    /// Returns path when nothing exists there; otherwise " (2)", " (3)"... is added before the extension
    /// until the name is free.
    public static string MakeUnique(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Exists(path)) return path;

        string? folder = Path.GetDirectoryName(path);
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int n = 2; ; n++)
        {
            string name = $"{stem} ({n.ToString(CultureInfo.InvariantCulture)}){extension}";
            string candidate = folder is { Length: > 0 } ? Path.Combine(folder, name) : name;
            if (!Exists(candidate)) return candidate;
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string ScaleLabel(ScaleRequest scale, int outWidth, int outHeight) => scale switch
    {
        ScaleRequest.Factor f => f.Value.ToString("0.###", CultureInfo.InvariantCulture) + "x",
        ScaleRequest.Exact => string.Create(CultureInfo.InvariantCulture, $"{outWidth}x{outHeight}"),
        _ => throw new ArgumentOutOfRangeException(nameof(scale)),
    };

    private static string RateLabel(int num, int den)
    {
        if (den == 1) return num.ToString(CultureInfo.InvariantCulture) + "fps";
        return ((double)num / den).ToString("0.00", CultureInfo.InvariantCulture) + "fps";
    }

    private static string Build(string inputPath, IReadOnlyList<string> parts, string extension)
    {
        // The folder is taken as given, like the console does; the comparison uses full paths.
        string? folder = Path.GetDirectoryName(inputPath);
        string name = Path.GetFileNameWithoutExtension(inputPath) + "_" + string.Join('_', parts) + "." + extension;
        string output = folder is { Length: > 0 } ? Path.Combine(folder, name) : name;

        if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(inputPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El nombre de salida coincide con el de entrada.");
        return output;
    }
}
