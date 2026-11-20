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
                       [--quality 1-4] [--format same|png|jpg|webp] [--compression 1-100] [--overwrite]

        Valores por defecto: --scale 2, --quality 4, --format same, --compression 92.
        """;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        NativeLibrary.SetDllImportResolver(typeof(ImageIo).Assembly, ResolveNative);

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
            return options.Command == "info" ? RunInfo() : RunImage(options, cancel.Token);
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
        Console.WriteLine("FRUC: " + (caps.FrucAvailable ? "disponible" : "no disponible"));
        Console.WriteLine("ffmpeg: " + FindFfmpeg());
        return ExitOk;
    }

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
        using var core = new NativeCore(AppContext.BaseDirectory);
        CoreCapabilities caps = core.Capabilities;

        string output = options.Output ?? DefaultOutput(input, options, caps);

        var job = new ImageJob(input, output, options.Scale, options.Quality,
            options.Format, options.Compression, options.Overwrite);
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
        (int width, int height) = SizeCalculator.Compute(info.Width, info.Height, options.Scale,
            caps.VsrMaxScale, caps.MaxDimension, requireEven: false);
        return CliOptions.DefaultOutputPath(input, width, height, options.Scale, format);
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
}
