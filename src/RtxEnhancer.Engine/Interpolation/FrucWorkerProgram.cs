namespace RtxEnhancer.Engine;

/// The FRUC lane process: 'RtxEnhancer.exe fruc-worker' (and 'rtxenh.exe fruc-worker' in the console). It speaks the
/// binary protocol on stdin/stdout and writes diagnostics to stderr only.
public static class FrucWorkerProgram
{
    /// The first argument that starts the lane process.
    public const string Argument = "fruc-worker";

    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;

    /// args[0] is Argument. nativeDirectory is the folder that holds the native core (rtxenh.dll and nvngx_vsr.dll for
    /// the core's session). Returns the process exit code. 'fruc-worker --probe' creates and destroys one 640x360
    /// instance and exits 0, or exits 1 with the reason.
    public static int Run(string[] args, string nativeDirectory)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(nativeDirectory);

        bool probe = args.Length == 2 && args[1] == "--probe";
        if (args.Length > 1 && !probe)
        {
            Console.Error.WriteLine("Error: opción desconocida para fruc-worker: '" + args[1] + "'.");
            return ExitUsage;
        }

        try
        {
            // A lane only interpolates: skipping VSR saves the ~2.7 s that NGX takes to initialise.
            using var core = new NativeCore(nativeDirectory, enableVsr: false);
            if (probe)
            {
                using IFruc probeInstance = core.CreateFruc(640, 360, PixelFormat.Nv12,
                    new ColorSpace(ColorMatrix.Bt709, FullRange: false));
                return ExitOk;
            }

            using Stream input = Console.OpenStandardInput();
            using Stream output = Console.OpenStandardOutput();
            return FrucWorkerHost.Run(input, output,
                (width, height, format, colorSpace) => core.CreateFruc(width, height, format, colorSpace));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return ExitFailure;
        }
    }
}
