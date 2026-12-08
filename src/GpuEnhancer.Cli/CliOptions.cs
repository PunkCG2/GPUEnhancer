using System.Globalization;
using GpuEnhancer.Engine;

namespace GpuEnhancer.Cli;

/// Wrong or contradictory command line. The message is shown to the user in Spanish; the exit code is 2.
public sealed class UsageException(string message) : Exception(message);

// Scale is null only with --no-upscale (video); image always has one.
public sealed record CliOptions(string Command, string? Input, string? Output, ScaleRequest? Scale,
    int Quality, ImageFormat? Format, int Compression, bool Overwrite,
    VideoCodec Codec = VideoCodec.Hevc, TimeSpan? Start = null, TimeSpan? Duration = null,
    int? Fps = null, FrameOrder Order = FrameOrder.InterpolateFirst, bool NoUpscale = false,
    UpscaleMethod Method = UpscaleMethod.Vsr,
    int EncodeQuality = 80, AudioMode Audio = AudioMode.Original, int AudioBitrateKbps = 192,   // video
    bool Lossless = false,                                                                  // image, WebP only
    int MixIntensity = 50,                                                                  // mixed only: 10..90 in steps of 10
    HdrSettings? Hdr = null,                                                                // video: null = SDR output, else HDR10
    CropRect? Crop = null,                                                                  // video: null = no crop
    IReadOnlyList<SlowSection>? Slow = null,                                                // video: null or empty = no slow section
    int Volume = 100,                                                                       // video: percent, 100 = unchanged
    SlowAudio SlowAudio = SlowAudio.Silence)                                                // video: audio of the slow sections
{
    private static readonly double[] AllowedScales = [1, 1.5, 2, 3, 4];
    private static readonly int[] AllowedFps = [60, 120];
    private const int MaxSlowSections = 3;

    // True when the job changes the video in some way besides scale, frame rate or HDR (trim, crop, slow, volume).
    public bool HasEdits => Crop is not null || Slow is { Count: > 0 } || Volume != 100
        || Start is not null || Duration is not null;

    // Options shared by 'image' and 'video'.
    private static readonly string[] SharedOptions = ["-o", "--scale", "--size", "--quality", "--overwrite", "--method", "--intensity", "--preset"];
    private static readonly string[] ImageOnlyOptions = ["--format", "--compression", "--lossless"];
    private static readonly string[] VideoOnlyOptions =
        ["--codec", "--start", "--duration", "--fps", "--order", "--no-upscale", "--encode-quality", "--audio", "--audio-bitrate",
         "--hdr", "--hdr-contrast", "--hdr-saturation", "--hdr-middle-gray", "--hdr-max-nits",
         "--crop", "--slow", "--slow-audio", "--volume"];
    // The four HDR settings: each one needs '--hdr'.
    private static readonly string[] HdrSettingOptions =
        ["--hdr-contrast", "--hdr-saturation", "--hdr-middle-gray", "--hdr-max-nits"];
    // Options that '--preset' sets itself: they are refused together with it.
    private static readonly string[] PresetConflictOptions = ["--method", "--quality", "--intensity", "--no-upscale"];

    // Parses the arguments after the executable. Throws UsageException on any invalid or contradictory argument.
    public static CliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
            throw new UsageException("Falta el comando. Use 'info', 'image', 'video' o 'probe'.");

        return args[0] switch
        {
            "info" => ParseInfo(args),
            "image" => ParseMedia(args, "image"),
            "video" => ParseMedia(args, "video"),
            "probe" => ParseProbe(args),
            _ => throw new UsageException($"Comando desconocido: '{args[0]}'. Use 'info', 'image', 'video' o 'probe'."),
        };
    }

    // Default output name: <input folder>\<name>_<label>.<ext>, label = factor ("2x", "1.5x") or resulting size.
    public static string DefaultOutputPath(string input, int outWidth, int outHeight,
        ScaleRequest scale, ImageFormat format)
    {
        ArgumentNullException.ThrowIfNull(input);

        string extension = format switch
        {
            ImageFormat.Png => "png",
            ImageFormat.Jpg => "jpg",
            ImageFormat.WebP => "webp",
            _ => throw new UsageException("Formato de salida no admitido."),
        };

        return WithLabel(input, outWidth, outHeight, scale, extension);
    }

    // Default video output name: always MP4, same label rules as the images. rate is the output frame rate
    // when frames are interpolated (label "60fps", "59.94fps"); scale is null with --no-upscale.
    // With hdr the name ends in "_hdr", after the scale and the rate labels. An edit-only job (trim, crop, slow,
    // volume, no scale and no rate) is named "_edit", so it does not need a scale to get a name.
    public static string DefaultVideoOutputPath(string input, int outWidth, int outHeight, ScaleRequest? scale,
        (int Num, int Den)? rate = null, bool hdr = false, bool edited = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        return WithLabel(input, outWidth, outHeight, scale, "mp4", rate, hdr, edited);
    }

    private static string WithLabel(string input, int outWidth, int outHeight, ScaleRequest? scale, string extension,
        (int Num, int Den)? rate = null, bool hdr = false, bool edited = false)
    {
        var parts = new List<string>();
        if (scale is not null)
        {
            parts.Add(scale switch
            {
                ScaleRequest.Factor f => f.Value.ToString("0.###", CultureInfo.InvariantCulture) + "x",
                ScaleRequest.Exact => $"{outWidth.ToString(CultureInfo.InvariantCulture)}x{outHeight.ToString(CultureInfo.InvariantCulture)}",
                _ => throw new UsageException("Tipo de escala no admitido."),
            });
        }
        if (rate is { } r)
        {
            double fps = r.Num / (double)r.Den;
            parts.Add(fps.ToString("0.##", CultureInfo.InvariantCulture) + "fps");
        }
        if (hdr) parts.Add("hdr");
        if (edited && parts.Count == 0) parts.Add("edit");
        if (parts.Count == 0)
            throw new UsageException("Nada que hacer: indique una escala o unos fotogramas por segundo.");

        string folder = Path.GetDirectoryName(input) ?? "";
        string name = Path.GetFileNameWithoutExtension(input) + "_" + string.Join("_", parts) + "." + extension;
        return Path.Combine(folder, name);
    }

    private static CliOptions ParseInfo(string[] args)
    {
        if (args.Length > 1)
            throw new UsageException("'info' no admite argumentos.");

        return new CliOptions("info", null, null, new ScaleRequest.Factor(2), 4, null, 92, false);
    }

    private static CliOptions ParseProbe(string[] args)
    {
        if (args.Length < 2)
            throw new UsageException("Falta el video de entrada.");
        if (args[1].StartsWith('-'))
            throw new UsageException($"Opción desconocida: '{args[1]}'.");
        if (args.Length > 2)
            throw new UsageException($"Demasiados argumentos: '{args[2]}'.");

        return new CliOptions("probe", args[1], null, new ScaleRequest.Factor(2), 4, null, 92, false);
    }

    // 'image' and 'video' take the same kind of arguments; each one rejects the options of the other.
    private static CliOptions ParseMedia(string[] args, string command)
    {
        bool video = command == "video";
        string[] own = video ? VideoOnlyOptions : ImageOnlyOptions;
        string[] other = video ? ImageOnlyOptions : VideoOnlyOptions;
        string otherCommand = video ? "image" : "video";

        string? input = null;
        string? output = null;
        ScaleRequest? scale = null;
        ScaleRequest? size = null;
        int quality = 4;
        ImageFormat? format = null;
        int compression = 92;
        bool overwrite = false;
        VideoCodec codec = VideoCodec.Hevc;
        TimeSpan? start = null;
        TimeSpan? duration = null;
        int? fps = null;
        FrameOrder order = FrameOrder.InterpolateFirst;
        bool noUpscale = false;
        UpscaleMethod method = UpscaleMethod.Vsr;
        int encodeQuality = 80;
        AudioMode audio = AudioMode.Original;
        int audioBitrate = 192;
        bool lossless = false;
        int mixIntensity = 50;
        bool hdrOn = false;
        int hdrContrast = 100;
        int hdrSaturation = 100;
        int hdrMiddleGray = 50;
        int hdrMaxNits = 1000;
        CropRect? crop = null;
        var slow = new List<SlowSection>();
        int volume = 100;
        SlowAudio slowAudio = SlowAudio.Silence;
        QualityPreset? preset = null;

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

            if (!SharedOptions.Contains(arg) && !own.Contains(arg))
            {
                if (other.Contains(arg))
                    throw new UsageException($"La opción '{arg}' solo se admite con '{otherCommand}'.");
                throw new UsageException($"Opción desconocida: '{arg}'.");
            }

            // '--slow' repeats (up to MaxSlowSections); every other option appears once.
            if (!seen.Add(arg) && arg != "--slow")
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
                case "--codec":
                    codec = ParseCodec(NextValue(args, ref i, arg));
                    break;
                case "--start":
                    start = ParseSeconds(NextValue(args, ref i, arg), allowZero: true,
                        "El inicio debe ser un número de segundos mayor o igual que 0.");
                    break;
                case "--duration":
                    duration = ParseSeconds(NextValue(args, ref i, arg), allowZero: false,
                        "La duración debe ser un número de segundos mayor que 0.");
                    break;
                case "--fps":
                    fps = ParseFps(NextValue(args, ref i, arg));
                    break;
                case "--order":
                    order = ParseOrder(NextValue(args, ref i, arg));
                    break;
                case "--no-upscale":
                    noUpscale = true;
                    break;
                case "--method":
                    method = ParseMethod(NextValue(args, ref i, arg));
                    break;
                case "--preset":
                    preset = ParsePreset(NextValue(args, ref i, arg));
                    break;
                case "--encode-quality":
                    encodeQuality = ParseEncodeQuality(NextValue(args, ref i, arg));
                    break;
                case "--audio":
                    audio = ParseAudio(NextValue(args, ref i, arg));
                    break;
                case "--audio-bitrate":
                    audioBitrate = ParseAudioBitrate(NextValue(args, ref i, arg));
                    break;
                case "--lossless":
                    lossless = true;
                    break;
                case "--intensity":
                    mixIntensity = ParseIntensity(NextValue(args, ref i, arg));
                    break;
                case "--hdr":
                    hdrOn = true;
                    break;
                case "--hdr-contrast":
                    hdrContrast = ParseRange(NextValue(args, ref i, arg), 0, 200,
                        "La opción '--hdr-contrast' debe estar entre 0 y 200.");
                    break;
                case "--hdr-saturation":
                    hdrSaturation = ParseRange(NextValue(args, ref i, arg), 0, 200,
                        "La opción '--hdr-saturation' debe estar entre 0 y 200.");
                    break;
                case "--hdr-middle-gray":
                    hdrMiddleGray = ParseRange(NextValue(args, ref i, arg), 10, 100,
                        "La opción '--hdr-middle-gray' debe estar entre 10 y 100.");
                    break;
                case "--hdr-max-nits":
                    hdrMaxNits = ParseRange(NextValue(args, ref i, arg), 400, 2000,
                        "La opción '--hdr-max-nits' debe estar entre 400 y 2000.");
                    break;
                case "--crop":
                    crop = ParseCrop(NextValue(args, ref i, arg));
                    break;
                case "--slow":
                    if (slow.Count == MaxSlowSections)
                        throw new UsageException($"La opción '--slow' admite como máximo {MaxSlowSections} veces.");
                    slow.Add(ParseSlow(NextValue(args, ref i, arg)));
                    break;
                case "--slow-audio":
                    slowAudio = ParseSlowAudio(NextValue(args, ref i, arg));
                    break;
                case "--volume":
                    volume = ParseVolume(NextValue(args, ref i, arg));
                    break;
            }
        }

        if (input is null)
            throw new UsageException(video ? "Falta el video de entrada." : "Falta la imagen de entrada.");
        if (scale is not null && size is not null)
            throw new UsageException("--scale y --size son excluyentes; use solo una.");
        if (seen.Contains("--order") && fps is null)
            throw new UsageException("La opción '--order' necesita '--fps'.");
        // The HDR settings are refused without '--hdr'.
        foreach (string option in HdrSettingOptions)
        {
            if (seen.Contains(option) && !hdrOn)
                throw new UsageException($"La opción '{option}' necesita '--hdr'.");
        }

        // A preset sets the method, quality and intensity itself, so it is refused with the options that set them.
        if (preset is { } chosen)
        {
            foreach (string option in PresetConflictOptions)
            {
                if (seen.Contains(option))
                    throw new UsageException($"La opción '--preset' no se combina con '{option}'.");
            }
            QualityPresetSettings settings = QualityPresets.Settings(chosen);
            method = settings.Method;
            quality = settings.Quality;
            mixIntensity = settings.MixIntensity;
        }

        if (noUpscale)
        {
            // HDR alone is a job, and so is a trim, crop, slow section or volume change: without a frame rate,
            // --no-upscale is valid with any of them.
            bool edits = crop is not null || slow.Count > 0 || seen.Contains("--volume")
                || seen.Contains("--start") || seen.Contains("--duration");
            if (fps is null && !hdrOn && !edits)
                throw new UsageException("La opción '--no-upscale' necesita '--fps'.");
            if (seen.Contains("--scale") || seen.Contains("--size") || seen.Contains("--quality"))
                throw new UsageException("La opción '--no-upscale' no se combina con '--scale', '--size' ni '--quality'.");
        }

        if (seen.Contains("--audio-bitrate") && audio != AudioMode.Aac)
            throw new UsageException("La opción '--audio-bitrate' solo se admite con '--audio aac'.");
        // Lossless is WebP only; '--format same' keeps the input format, so it is refused too.
        if (lossless && seen.Contains("--format") && format != ImageFormat.WebP)
            throw new UsageException("La opción '--lossless' solo se admite con '--format webp'.");
        // The intensity is the share of the mixed method only: it is refused with any other method, even the default.
        if (seen.Contains("--intensity") && method != UpscaleMethod.Mixed)
            throw new UsageException("La opción '--intensity' solo se admite con '--method mixed'.");

        // Without '--order', each method takes the order that suits it.
        if (!seen.Contains("--order"))
            order = UpscaleMethods.DefaultOrder(method);

        ScaleRequest? effectiveScale = noUpscale ? null : size ?? scale ?? new ScaleRequest.Factor(2);
        HdrSettings? hdr = hdrOn ? new HdrSettings(hdrContrast, hdrSaturation, hdrMiddleGray, hdrMaxNits) : null;
        return new CliOptions(command, input, output, effectiveScale,
            quality, format, compression, overwrite, codec, start, duration, fps, order, noUpscale, method,
            encodeQuality, audio, audioBitrate, lossless, mixIntensity, hdr,
            crop, slow.Count > 0 ? slow : null, volume, slowAudio);
    }

    // x,y,w,h: four integers. The engine checks the ranges.
    private static CropRect ParseCrop(string text)
    {
        string[] parts = text.Split(',');
        if (parts.Length != 4
            || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
            || !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int height))
            throw new UsageException("El recorte debe tener la forma x,y,ancho,alto, con cuatro números enteros.");
        return new CropRect(x, y, width, height);
    }

    // start-end:factor[:cpu], seconds with a dot, factor 2 or 4. ':cpu' makes the extra frames with ffmpeg on the CPU
    // instead of the FRUC interpolator. The engine checks the rest.
    private static SlowSection ParseSlow(string text)
    {
        const string message = "La opción '--slow' debe tener la forma inicio-fin:factor[:cpu], por ejemplo 3.5-5:4:cpu, con factor 2 o 4.";
        string[] parts = text.Split(':');
        if (parts.Length is not (2 or 3))
            throw new UsageException(message);
        string[] bounds = parts[0].Split('-');
        if (bounds.Length != 2
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int factor)
            || factor is not (2 or 4))
            throw new UsageException(message);
        SlowFrames frames = SlowFrames.Fruc;
        if (parts.Length == 3)
        {
            if (parts[2] != "cpu")
                throw new UsageException(message);
            frames = SlowFrames.Ffmpeg;
        }

        TimeSpan start = ParseSeconds(bounds[0], allowZero: true, message);
        TimeSpan end = ParseSeconds(bounds[1], allowZero: true, message);
        if (end <= start)
            throw new UsageException(message);
        return new SlowSection(start, end, factor, frames);
    }

    private static SlowAudio ParseSlowAudio(string text) => text.ToLowerInvariant() switch
    {
        "silence" => SlowAudio.Silence,
        "pitch" => SlowAudio.Pitch,
        "stretch" => SlowAudio.Stretch,
        _ => throw new UsageException("La opción '--slow-audio' debe ser silence, pitch o stretch."),
    };

    // Whole number of percent. The engine checks the range (0 to 200, steps of 10).
    private static int ParseVolume(string text)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            throw new UsageException("La opción '--volume' debe ser un número entero de por ciento.");
        return value;
    }

    // 10, 20, ..., 90: the share of the generative result in the mixed method.
    private static int ParseIntensity(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value < 10 || value > 90 || value % 10 != 0)
            throw new UsageException("La opción '--intensity' debe estar entre 10 y 90 y ser múltiplo de 10.");
        return value;
    }

    // 10, 20, ..., 100: the steps the encoder takes.
    private static int ParseEncodeQuality(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value < 10 || value > 100 || value % 10 != 0)
            throw new UsageException("La opción '--encode-quality' debe estar entre 10 y 100 y ser múltiplo de 10.");
        return value;
    }

    private static AudioMode ParseAudio(string text) => text.ToLowerInvariant() switch
    {
        "original" => AudioMode.Original,
        "aac" => AudioMode.Aac,
        "none" => AudioMode.None,
        _ => throw new UsageException("La opción '--audio' debe ser original, aac o none."),
    };

    private static int ParseAudioBitrate(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || !AudioBitrates.Allowed.Contains(value))
            throw new UsageException("La opción '--audio-bitrate' debe ser 96, 128, 160, 192, 256 o 320.");
        return value;
    }

    // Vsr is the default; generative uses the ONNX model next to the executable; mixed runs both and blends them.
    private static UpscaleMethod ParseMethod(string text) => text.ToLowerInvariant() switch
    {
        "vsr" => UpscaleMethod.Vsr,
        "generative" => UpscaleMethod.Generative,
        "mixed" => UpscaleMethod.Mixed,
        _ => throw new UsageException("El método debe ser vsr, generative o mixed."),
    };

    // fast, balanced or quality: see QualityPresets for what each one sets.
    private static QualityPreset ParsePreset(string text) =>
        QualityPresets.TryParse(text, out QualityPreset preset)
            ? preset
            : throw new UsageException("La opción '--preset' debe ser fast, balanced o quality.");

    private static int ParseFps(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || Array.IndexOf(AllowedFps, value) < 0)
            throw new UsageException("Los fotogramas por segundo deben ser 60 o 120.");
        return value;
    }

    private static FrameOrder ParseOrder(string text) => text.ToLowerInvariant() switch
    {
        "interp-first" => FrameOrder.InterpolateFirst,
        "upscale-first" => FrameOrder.UpscaleFirst,
        _ => throw new UsageException("El orden debe ser interp-first o upscale-first."),
    };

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

    private static VideoCodec ParseCodec(string text) => text.ToLowerInvariant() switch
    {
        "hevc" => VideoCodec.Hevc,
        "h264" => VideoCodec.H264,
        "av1" => VideoCodec.Av1,
        _ => throw new UsageException("El códec debe ser hevc, h264 o av1."),
    };

    // Seconds with a decimal point, read with the invariant culture. Larger values than a TimeSpan holds are refused here.
    private static TimeSpan ParseSeconds(string text, bool allowZero, string message)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            || !double.IsFinite(value)
            || value < 0 || (value == 0 && !allowZero)
            || value > TimeSpan.MaxValue.TotalSeconds)
            throw new UsageException(message);
        try
        {
            return TimeSpan.FromSeconds(value);
        }
        catch (OverflowException)
        {
            // Just under the limit, FromSeconds can still overflow after its rounding.
            throw new UsageException(message);
        }
    }
}
