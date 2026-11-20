using System.IO;
using System.Windows;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App;

public partial class App : Application
{
    private const string SelfTestSwitch = "--selftest";
    private static readonly TimeSpan PreviewDebounce = TimeSpan.FromMilliseconds(300);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Self-test: no window is ever created. The result is the exit code.
        if (e.Args.Contains(SelfTestSwitch, StringComparer.Ordinal))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await Task.Run(() => SelfTest.RunAsync(e.Args)).ConfigureAwait(true);
            Shutdown(code);
            return;
        }

        var engine = new EnhancerService();
        var viewModel = new MainViewModel(engine, File.Exists, PreviewDebounce);
        var window = new MainWindow(viewModel, engine);
        MainWindow = window;
        window.Show();
        _ = viewModel.InitializeAsync();

        // "Open with": a file given on the command line is loaded at start.
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            _ = viewModel.OpenAsync(Path.GetFullPath(e.Args[0]));
    }
}
