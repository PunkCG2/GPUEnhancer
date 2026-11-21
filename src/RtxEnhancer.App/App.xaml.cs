using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App;

public partial class App : Application
{
    private const string SelfTestSwitch = "--selftest";
    private static readonly TimeSpan PreviewDebounce = TimeSpan.FromMilliseconds(300);

    // Set by a host that only wants the resources of App.xaml (the window tests): the program is then not started.
    // WPF calls OnStartup from the message loop for any App object, including one created by loading App.xaml.
    public static bool ResourcesOnly { get; set; }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (ResourcesOnly)
        {
            return;
        }

        // Self-test: no window is ever created. The result is the exit code.
        if (e.Args.Contains(SelfTestSwitch, StringComparer.Ordinal))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int code = await Task.Run(() => SelfTest.RunAsync(e.Args)).ConfigureAwait(true);
            Shutdown(code);
            return;
        }

        // --lang es|en|pt-BR forces the language of this run only: it is not saved in the settings.
        AppLanguage? forced = ForcedLanguage(e.Args);

        // Created on the UI thread: the view models capture its synchronization context.
        var localizer = new Localizer(AppLanguage.Es);
        var engine = new EnhancerService(localizer);
        var queue = new QueueViewModel(engine, new OutputPlannerAdapter(localizer), new SettingsStoreAdapter(),
            new WindowsShell(localizer), PreviewDebounce, localizer, CultureInfo.CurrentUICulture, forced);
        var window = new MainWindow(queue, (path, time) => engine.ExtractFrameAsync(path, time, CancellationToken.None));
        MainWindow = window;
        window.Show();
        _ = queue.InitializeAsync();

        // Files and folders given on the command line are added to the queue at start (not the value of --lang).
        string[] paths = Arguments(e.Args)
            .Where(arg => !arg.StartsWith("--", StringComparison.Ordinal))
            .Select(Path.GetFullPath)
            .Where(path => File.Exists(path) || Directory.Exists(path))
            .ToArray();
        if (paths.Length > 0)
        {
            _ = queue.AddAsync(paths);
        }
    }

    // The language of "--lang <code>", or null when it is missing or not one of the three.
    private static AppLanguage? ForcedLanguage(string[] args)
    {
        int index = Array.IndexOf(args, "--lang");
        return index >= 0 && index + 1 < args.Length ? LanguageDetector.Parse(args[index + 1]) : null;
    }

    // The arguments without "--lang" and its value.
    private static IEnumerable<string> Arguments(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--lang")
            {
                i++;
                continue;
            }
            yield return args[i];
        }
    }
}
