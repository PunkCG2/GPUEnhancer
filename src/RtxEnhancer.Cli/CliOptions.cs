using System.Globalization;
using RtxEnhancer.Engine;

namespace RtxEnhancer.Cli;

/// Wrong or contradictory command line. The message is shown to the user in Spanish; the exit code is 2.
public sealed class UsageException(string message) : Exception(message);

public sealed record CliOptions(string Command, string? Input, string? Output, ScaleRequest Scale,
    int Quality, ImageFormat? Format, int Compression, bool Overwrite)
{
    private static readonly double[] AllowedScales = [1, 1.5, 2, 3, 4];

    // Parses the arguments after the executable. Throws UsageException on any invalid or contradictory argument.
    public static CliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
            throw new UsageException("Falta el comando. Use 'info' o 'image'.");

        return args[0] switch
        {
            "info" => ParseInfo(args),
            "image" => ParseImage(args),
            _ => throw new UsageException($"Comando desconocido: '{args[0]}'. Use 'info' o 'image'."),
        };
    }

    // Default output name: <input folder>\<name>_<label>.<ext>, label = factor ("2x", "1.5x") or resulting size.
    public static string DefaultOutputPath(string input, int outWidth, int outHeight,
        ScaleRequest scale, ImageFormat format)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(scale);

        string label = scale switch
        {
            ScaleRequest.Factor f => f.Value.ToString("0.###", CultureInfo.InvariantCulture) + "x",
            ScaleRequest.Exact => $"{outWidth.ToString(CultureInfo.InvariantCulture)}x{outHeight.ToString(CultureInfo.InvariantCulture)}",
            _ => throw new UsageException("Tipo de escala no admitido."),
        };

        string extension = format switch
        {
            ImageFormat.Png => "png",
            ImageFormat.Jpg => "jpg",
            ImageFormat.WebP => "webp",
            _ => throw new UsageException("Formato de salida no admitido."),
        };

        string folder = Path.GetDirectoryName(input) ?? "";
        string name = Path.GetFileNameWithoutExtension(input) + "_" + label + "." + extension;
        return Path.Combine(folder, name);
    }

    private static CliOptions ParseInfo(string[] args)
    {
        if (args.Length > 1)
            throw new UsageException("'info' no admite argumentos.");

        return new CliOptions("info", null, null, new ScaleRequest.Factor(2), 4, null, 92, false);
    }

    private static CliOptions ParseImage(string[] args)
    {
        string? input = null;
        string? output = null;
        ScaleRequest? scale = null;
        ScaleRequest? size = null;
        int quality = 4;
        ImageFormat? format = null;
        int compression = 92;
        bool overwrite = false;

        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 1; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith('-'))
            {
                if (input is not null)
                    throw new UsageException($"Demasiados argumentos: '{arg}'.");
                input = arg;
                continue;
            }

            if (arg is not ("-o" or "--scale" or "--size" or "--quality" or "--format" or "--compression" or "--overwrite"))
                throw new UsageException($"Opción desconocida: '{arg}'.");

            if (!seen.Add(arg))
                throw new UsageException($"La opción '{arg}' aparece más de una vez.");

            switch (arg)
            {
                case "-o":
                    output = NextValue(args, ref i, arg);
                    break;
                case "--scale":
                    scale = ParseScale(NextValue(args, ref i, arg));
                    break;
                case "--size":
                    size = ParseSize(NextValue(args, ref i, arg));
                    break;
                case "--quality":
                    quality = ParseRange(NextValue(args, ref i, arg), 1, 4,
                        "La calidad debe estar entre 1 y 4.");
                    break;
                case "--format":
                    format = ParseFormat(NextValue(args, ref i, arg));
                    break;
                case "--compression":
                    compression = ParseRange(NextValue(args, ref i, arg), 1, 100,
                        "La compresión debe estar entre 1 y 100.");
                    break;
                case "--overwrite":
                    overwrite = true;
                    break;
            }
        }

        if (input is null)
            throw new UsageException("Falta la imagen de entrada.");
        if (scale is not null && size is not null)
            throw new UsageException("--scale y --size son excluyentes; use solo una.");

        return new CliOptions("image", input, output, size ?? scale ?? new ScaleRequest.Factor(2),
            quality, format, compression, overwrite);
    }

    private static string NextValue(string[] args, ref int i, string flag)
    {
        if (i + 1 >= args.Length)
            throw new UsageException($"La opción '{flag}' necesita un valor.");
        i++;
        return args[i];
    }

    private static ScaleRequest ParseScale(string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || Array.IndexOf(AllowedScales, value) < 0)
            throw new UsageException("La escala debe ser 1, 1.5, 2, 3 o 4.");
        return new ScaleRequest.Factor(value);
    }

    private static ScaleRequest ParseSize(string text)
    {
        string[] parts = text.Split(['x', 'X']);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int height)
            || width < 1 || height < 1)
            throw new UsageException("El tamaño debe tener la forma <ancho>x<alto>, por ejemplo 3840x2160.");
        return new ScaleRequest.Exact(width, height);
    }

    private static int ParseRange(string text, int min, int max, string message)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value < min || value > max)
            throw new UsageException(message);
        return value;
    }

    private static ImageFormat? ParseFormat(string text) => text.ToLowerInvariant() switch
    {
        "same" => null,
        "png" => ImageFormat.Png,
        "jpg" => ImageFormat.Jpg,
        "webp" => ImageFormat.WebP,
        _ => throw new UsageException("El formato debe ser same, png, jpg o webp."),
    };
}
