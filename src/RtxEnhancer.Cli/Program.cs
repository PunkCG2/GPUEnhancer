using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using RtxEnhancer.Engine;

namespace RtxEnhancer.Cli;

internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;

    private const string Help =
        """
        Uso:
          rtxenh info
          rtxenh image <entrada> [-o <salida>] [--scale 1|1.5|2|3|4 | --size <ancho>x<alto>]
                       [--quality 1-4] [--format same|png|jpg|webp] [--compression 1-100] [--lossless] [--overwrite]
                       [--method vsr|generative|mixed] [--intensity 10-90] [--preset fast|balanced|quality]
          rtxenh video <entrada> [-o <salida.mp4>] [--scale 1|1.5|2|3|4 | --size <ancho>x<alto>]
                       [--quality 1-4] [--codec hevc|h264|av1] [--start <segundos>] [--duration <segundos>] [--overwrite]
                       [--fps 60|120] [--order interp-first|upscale-first] [--no-upscale]
                       [--method vsr|generative|mixed] [--intensity 10-90] [--preset fast|balanced|quality]
                       [--encode-quality 10-100] [--audio original|aac|none]
                       [--audio-bitrate 96|128|160|192|256|320]
                       [--hdr [--hdr-contrast 0-200] [--hdr-saturation 0-200] [--hdr-middle-gray 10-100] [--hdr-max-nits 400-2000]]
                       [--crop <x,y,ancho,alto>] [--slow <inicio-fin>:2|4[:cpu] (hasta 3 veces, segundos con punto)]
                       [--slow-audio silence|pitch|stretch] [--volume 0-200]
          rtxenh probe <entrada>

        Valores por defecto: image --scale 2, --quality 4, --format same, --compression 92, --method vsr;
                             video --scale 2, --quality 4, --codec hevc, --method vsr,
                           --order interp-first (upscale-first con --method generative o mixed),
                           --intensity 50 (solo con --method mixed; 10, 20, ..., 90),
                           --encode-quality 80, --audio original, --audio-bitrate 192 (solo con --audio aac),
                           --hdr-contrast 100, --hdr-saturation 100, --hdr-middle-gray 50, --hdr-max-nits 1000
                           (solo con --hdr; HDR necesita --codec hevc o av1),
                           --slow-audio silence, --volume 100 (porcentaje, pasos de 10).
                           --slow ... :cpu hace los fotogramas extra con ffmpeg (minterpolate) en lugar de FRUC.
                           --preset fast = --method vsr --quality 4; balanced = --method mixed --quality 4 --intensity 50; quality = --method generative (no se combina con --method, --quality, --intensity ni --no-upscale).
        """;

    private static int Main(string[] args)
    {
        NativeLibrary.SetDllImportResolver(typeof(ImageIo).Assembly, ResolveNative);

        // The worker's stdout carries protocol bytes only, so it skips the console setup below.
        if (args.Length > 0 && args[0] == FrucWorkerProgram.Argument)
            return FrucWorkerProgram.Run(args, AppContext.BaseDirectory);

        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        // Asking for help is not an error: the text goes to stdout and the exit code is 0.
        if (args.Length > 0 && args[0] is "--help" or "-h" or "help")
        {
            Console.WriteLine(Help);
            return ExitOk;
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };

        CliOptions options;
        try
        {
            options = CliOptions.Parse(args);
        }
        catch (UsageException ex)
        {
            return Usage(ex.Message);
        }

        try
        {
            return options.Command switch
            {
                "info" => RunInfo(),
                "image" => RunImage(options, cancel.Token),
                "video" => RunVideo(options, cancel.Token),
                _ => RunProbe(options, cancel.Token),
            };
        }
        catch (UsageException ex)
        {
            return Usage(ex.Message);
        }
        catch (EngineException ex)
        {
            return Fail(ex.Message);
        }
        catch (OperationCanceledException)
        {
            return Fail("operación cancelada.");
        }
        catch (Exception ex)
        {
            return Fail("fallo inesperado: " + ex.Message);
        }
    }

    private static int RunInfo()
    {
        using var core = new NativeCore(AppContext.BaseDirectory);
        CoreCapabilities caps = core.Capabilities;

        Console.WriteLine($"GPU: {caps.GpuName}");
        Console.WriteLine("Driver: " + caps.DriverMajor.ToString(CultureInfo.InvariantCulture) + "."
                          + caps.DriverMinor.ToString("00", CultureInfo.InvariantCulture));
        Console.WriteLine("VSR: " + (caps.VsrAvailable ? "disponible" : "no disponible"));
        string fruc = FrucLaneInterpolator.IsAvailable(FrucWorker(), out string reason)
            ? "disponible"
            : $"no disponible ({reason})";
        Console.WriteLine("FRUC: " + fruc);
        string generative = GenerativeUpscaler.IsAvailable(GenerativeUpscaler.DefaultModelDirectory, out string generativeReason)
            ? "disponible"
            : $"no disponible ({generativeReason})";
        Console.WriteLine("Generativo: " + generative);
        Console.WriteLine("Conversión a HDR: " + (caps.HdrAvailable ? "disponible" : "no disponible"));
        Console.WriteLine("ffmpeg: " + FindFfmpeg());
        return ExitOk;
    }

    // The FRUC lane processes are this same executable started with 'fruc-worker' (see FrucWorkerProgram).
    private static WorkerCommand FrucWorker() =>
        new(Path.Combine(AppContext.BaseDirectory, "rtxenh.exe"), [FrucWorkerProgram.Argument]);

    private static string FindFfmpeg()
    {
        try
        {
            return FfmpegLocator.Find("ffmpeg.exe");
        }
        catch (EngineException)
        {
            return "no encontrado";
        }
    }

    private static int RunImage(CliOptions options, CancellationToken cancel)
    {
        string input = Path.GetFullPath(options.Input!);
        // The generative method never uses VSR: skipping it saves the ~2.5 s NGX takes to initialise.
        // The mixed method runs VSR too, so only the generative one skips it.
        using var core = new NativeCore(AppContext.BaseDirectory, enableVsr: options.Method != UpscaleMethod.Generative);
        CoreCapabilities caps = core.Capabilities;

        string output = options.Output ?? DefaultOutput(input, options, caps);

        var job = new ImageJob(input, output, options.Scale!, options.Quality,
            options.Format, options.Compression, options.Overwrite, Method: options.Method, Lossless: options.Lossless,
            MixIntensity: options.MixIntensity);
        ImageResult result = new ImageProcessor(core).Process(job, cancel);

        string seconds = result.Elapsed.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture);
        Console.WriteLine($"Listo: {result.OutputPath} ({result.Width}x{result.Height}, {seconds} s)");
        return ExitOk;
    }

    // Output name uses the size the core will actually produce, so the file name matches the result.
    private static string DefaultOutput(string input, CliOptions options, CoreCapabilities caps)
    {
        ImageInfo info = ImageIo.Probe(input);
        ImageFormat format = options.Format ?? info.Format;
        (float maxScale, int maxDimension) = Limits(options, caps);
        (int width, int height) = SizeCalculator.Compute(info.Width, info.Height, options.Scale!,
            maxScale, maxDimension, requireEven: false);
        return CliOptions.DefaultOutputPath(input, width, height, options.Scale!, format);
    }

    // Largest scale and side of the chosen method. The generative model is always 4x. Mixed needs both methods,
    // so it takes the smaller limit of each (as the engine does).
    private static (float MaxScale, int MaxDimension) Limits(CliOptions options, CoreCapabilities caps) =>
        options.Method switch
        {
            UpscaleMethod.Generative => (GenerativeUpscaler.Factor, GenerativeUpscaler.MaxOutputSide),
            UpscaleMethod.Mixed => (Math.Min(caps.VsrMaxScale, GenerativeUpscaler.Factor),
                Math.Min(caps.MaxDimension, GenerativeUpscaler.MaxOutputSide)),
            _ => (caps.VsrMaxScale, caps.MaxDimension),
        };

    private static int RunVideo(CliOptions options, CancellationToken cancel)
    {
        string input = Path.GetFullPath(options.Input!);
        // Without upscaling the job never touches VSR: skipping it saves the ~2.7 s NGX takes to initialise.
        // The generative method never uses VSR either, so it is skipped for that method as well (mixed runs VSR).
        // HDR is the exception: the core learns whether its converter is there while it initialises NGX, so HDR keeps NGX on.
        using var core = new NativeCore(AppContext.BaseDirectory,
            enableVsr: options.Hdr is not null || (options.Scale is not null && options.Method != UpscaleMethod.Generative));
        CoreCapabilities caps = core.Capabilities;

        VideoInfo info = VideoProbe.Probe(input, cancel);
        string output = options.Output ?? DefaultVideoOutput(input, info, options, caps);

        // Added frames and slow-motion sections both interpolate; the lanes run in this same executable.
        WorkerCommand? worker = options.Fps is null && options.Slow is not { Count: > 0 } ? null : FrucWorker();
        var job = new VideoJob(input, output, options.Scale, options.Quality, options.Codec,
            options.Start, options.Duration, options.Overwrite, options.Fps, options.Order, worker,
            Method: options.Method, EncodeQuality: options.EncodeQuality, Audio: options.Audio,
            AudioBitrateKbps: options.AudioBitrateKbps, MixIntensity: options.MixIntensity, Hdr: options.Hdr,
            Crop: options.Crop, Slow: options.Slow, Volume: options.Volume, SlowAudio: options.SlowAudio);
        using var progress = new VideoProgressWriter();
        VideoResult result = new FfmpegPipePipeline(core).Run(job, progress, cancel);
        progress.Finish();

        if (result.FrameRateNormalized)
            Console.WriteLine($"Aviso: fotogramas por segundo variables; se normalizó a {info.FpsNum.ToString(CultureInfo.InvariantCulture)}/{info.FpsDen.ToString(CultureInfo.InvariantCulture)}.");
        if (result.AudioReencoded)
            Console.WriteLine("Aviso: el audio se recodificó a AAC.");
        if (options.Fps is not null || options.Slow is { Count: > 0 })
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Fotogramas interpolados: {result.InterpolatedFrames} ({result.RepeatedFrames} repetidos por baja confianza, {result.CopiesReplaced} copias del original sustituidas)"));
            // More than 10 % of the interpolated frames repeated: the material is probably not suited to FRUC.
            if (result.InterpolatedFrames > 0 && result.RepeatedFrames * 10 > result.InterpolatedFrames)
                Console.WriteLine("Aviso: FRUC repitió muchos fotogramas; el movimiento puede verse menos fluido en este material.");
        }

        double seconds = result.Elapsed.TotalSeconds;
        double fps = seconds > 0 ? result.Frames / seconds : 0;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Listo: {result.OutputPath} ({result.Width}x{result.Height}, {result.Frames} fotogramas, {seconds:0.00} s, {fps:0.0} fps)"));
        return ExitOk;
    }

    // Output name uses the size the pipeline will actually produce: the crop when there is one (taken as it is),
    // else the displayed size rounded down to even; then the scale rules of the core.
    private static string DefaultVideoOutput(string input, VideoInfo info, CliOptions options, CoreCapabilities caps)
    {
        int inWidth = options.Crop?.Width ?? info.Width - info.Width % 2;
        int inHeight = options.Crop?.Height ?? info.Height - info.Height % 2;
        int width = inWidth;
        int height = inHeight;
        if (options.Scale is { } scale)
        {
            (float maxScale, int maxDimension) = Limits(options, caps);
            (width, height) = SizeCalculator.Compute(inWidth, inHeight, scale,
                maxScale, maxDimension, requireEven: true);
        }

        // The rate label is the one the schedule produces; a source already at the target fails here with the same message.
        (int Num, int Den)? rate = null;
        if (options.Fps is { } fps)
        {
            FrameSchedule schedule = FrameSchedule.Create(info.FpsNum, info.FpsDen, fps);
            rate = (schedule.OutNum, schedule.OutDen);
        }
        return CliOptions.DefaultVideoOutputPath(input, width, height, options.Scale, rate,
            hdr: options.Hdr is not null, edited: options.HasEdits);
    }

    private static int RunProbe(CliOptions options, CancellationToken cancel)
    {
        VideoInfo info = VideoProbe.Probe(Path.GetFullPath(options.Input!), cancel);

        string rate = (info.FpsNum / (double)info.FpsDen).ToString("0.###", CultureInfo.InvariantCulture);
        string seconds = info.Duration.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture);
        string matrix = info.ColorSpace.Matrix == ColorMatrix.Bt709 ? "BT.709" : "BT.601";
        string range = info.ColorSpace.FullRange ? "completo" : "limitado";

        Console.WriteLine($"Resolución: {info.Width.ToString(CultureInfo.InvariantCulture)}x{info.Height.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"FPS: {rate}{(info.IsVariableFrameRate ? " (variable)" : "")}");
        Console.WriteLine($"Duración: {seconds} s");
        Console.WriteLine($"Fotogramas: {info.EstimatedFrames.ToString(CultureInfo.InvariantCulture)}");
        Console.WriteLine($"Códec: {info.VideoCodec}");
        Console.WriteLine($"Color: {matrix}, {range}");
        Console.WriteLine($"Rotación: {info.Rotation.ToString(CultureInfo.InvariantCulture)}°");
        Console.WriteLine($"Entrelazado: {(info.IsInterlaced ? "sí" : "no")}");
        Console.WriteLine($"Audio: {(info.HasAudio ? info.AudioCodec ?? "desconocido" : "sin audio")}");
        Console.WriteLine($"HDR: {(info.IsHdr ? "sí" : "no")}");
        return ExitOk;
    }

    // The managed assembly of this program is also named rtxenh.dll, so the native core is loaded
    // from the native subfolder. Any other library name uses the default lookup.
    private static nint ResolveNative(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != "rtxenh")
            return nint.Zero;

        string path = Path.Combine(AppContext.BaseDirectory, "native", "rtxenh.dll");
        return File.Exists(path) ? NativeLibrary.Load(path) : nint.Zero;
    }

    private static int Usage(string message)
    {
        Console.Error.WriteLine("Error: " + message);
        Console.Error.WriteLine();
        Console.Error.WriteLine(Help);
        return ExitUsage;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine("Error: " + message);
        return ExitFailure;
    }

    /// Progress on stderr: one line rewritten in place with '\r', or, when stderr is redirected, a new line every 5 s.
    private sealed class VideoProgressWriter : IProgress<VideoProgress>, IDisposable
    {
        private static readonly TimeSpan RedirectedInterval = TimeSpan.FromSeconds(5);

        private readonly bool inPlace = !Console.IsErrorRedirected;
        private readonly Stopwatch sinceLine = Stopwatch.StartNew();
        private int lastLength;
        private bool linePending;
        private bool reportedAny;

        public void Report(VideoProgress progress)
        {
            bool done = progress.FramesTotal > 0 && progress.FramesDone >= progress.FramesTotal;
            if (inPlace)
            {
                string text = Format(progress);
                Console.Error.Write("\r" + text.PadRight(lastLength));
                lastLength = text.Length;
                linePending = true;
                return;
            }

            if (!reportedAny || done || sinceLine.Elapsed >= RedirectedInterval)
            {
                Console.Error.WriteLine(Format(progress));
                sinceLine.Restart();
                reportedAny = true;
            }
        }

        // Ends the in-place line so the next message starts on its own line.
        public void Finish()
        {
            if (!linePending) return;
            Console.Error.WriteLine();
            linePending = false;
        }

        public void Dispose() => Finish();

        private static string Format(VideoProgress p)
        {
            long total = Math.Max(p.FramesTotal, p.FramesDone);
            int percent = total > 0 ? (int)Math.Clamp(p.FramesDone * 100.0 / total, 0, 100) : 0;
            string fps = p.FramesPerSecond.ToString("0.0", CultureInfo.InvariantCulture);

            string eta = "--:--";
            if (p.FramesPerSecond > 0 && total > p.FramesDone)
            {
                var remaining = TimeSpan.FromSeconds((total - p.FramesDone) / p.FramesPerSecond);
                eta = remaining.TotalHours >= 1
                    ? remaining.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                    : remaining.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            }

            return string.Create(CultureInfo.InvariantCulture,
                $"  {percent,3} %  {p.FramesDone}/{total} fotogramas  {fps} fps  quedan {eta}");
        }
    }
}
