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
    private static readonly TimeSpan HandOffTimeout = TimeSpan.FromSeconds(5);
    private const int AnyProcess = -1;

    private SingleInstance? _instance;

    // Lets the running program take the foreground when this one asks it to.
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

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

        // One program per user. A second one hands its files to the first, which comes to the front, and exits.
        string[] startPaths = ExistingPaths(Arguments(e.Args));
        _instance = SingleInstance.TryAcquire(SingleInstance.DefaultName);
        if (_instance is null)
        {
            AllowSetForegroundWindow(AnyProcess);
            SingleInstance.Send(SingleInstance.DefaultName, startPaths, HandOffTimeout);
            Shutdown(0);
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
        if (startPaths.Length > 0)
        {
            _ = queue.AddAsync(startPaths);
        }

        // A later program: its window is this one. The paths come from another process, so they are checked again.
        _instance.Listen(received => Dispatcher.BeginInvoke(() =>
        {
            BringToFront(window);
            string[] added = ExistingPaths(received);
            if (added.Length > 0)
            {
                _ = queue.AddAsync(added);
            }
        }));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    // The arguments that are files or folders that exist, as full paths. Options ("--x") are dropped.
    private static string[] ExistingPaths(IEnumerable<string> arguments)
    {
        var paths = new List<string>();
        foreach (string argument in arguments)
        {
            if (argument.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }
            try
            {
                string full = Path.GetFullPath(argument);
                if (File.Exists(full) || Directory.Exists(full))
                {
                    paths.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Not a path: dropped.
            }
        }
        return paths.ToArray();
    }

    private static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
        // Windows may only flash the taskbar button; a short topmost toggle puts the window above the others.
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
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
