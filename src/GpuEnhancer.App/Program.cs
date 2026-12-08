using System.Runtime.CompilerServices;
using GpuEnhancer.Engine;

namespace GpuEnhancer.App;

// Entry point of the application. The FRUC lane process is this same program started with 'fruc-worker': that branch
// returns before any WPF type is used, so it creates no window and takes no single-instance mutex.
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == FrucWorkerProgram.Argument)
        {
            return RunFrucWorker(args);
        }

        return RunApplication();
    }

    // Kept apart from RunApplication: the worker never loads the WPF assemblies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunFrucWorker(string[] args) => FrucWorkerProgram.Run(args, AppContext.BaseDirectory);

    // App.xaml is the application definition; this is the same start the generated Main would do.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApplication()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
