using System.IO;
using System.Threading;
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

        // Created on the UI thread: the view models capture its synchronization context.
        var engine = new EnhancerService();
        var queue = new QueueViewModel(engine, new OutputPlannerAdapter(), new SettingsStoreAdapter(),
            new WindowsShell(), PreviewDebounce);
        var window = new MainWindow(queue, (path, time) => engine.ExtractFrameAsync(path, time, CancellationToken.None));
        MainWindow = window;
        window.Show();
        _ = queue.InitializeAsync();

        // Files and folders given on the command line are added to the queue at start.
        string[] paths = e.Args
            .Where(arg => !arg.StartsWith("--", StringComparison.Ordinal))
            .Select(Path.GetFullPath)
            .Where(path => File.Exists(path) || Directory.Exists(path))
            .ToArray();
        if (paths.Length > 0)
        {
            _ = queue.AddAsync(paths);
        }
    }
}
