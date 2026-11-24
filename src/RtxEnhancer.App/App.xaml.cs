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

    // Set once the localizer exists; the crash dialog reads its texts from here.
    private Localizer? _localizer;

    // True while the crash dialog is open: an error during it only writes its log.
    private bool _crashDialogOpen;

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

        // Registered first, so that an error at any later point leaves a crash log.
        // The self-test has no window and must never wait for a dialog.
        bool selfTest = e.Args.Contains(SelfTestSwitch, StringComparer.Ordinal);
        DispatcherUnhandledException += (_, args) =>
        {
            // Handled: the window stays open. The log is written before anything else can fail.
            args.Handled = true;
            string? path = LogCrash(args.Exception, "Dispatcher");
            if (!selfTest && !_crashDialogOpen)
            {
                ShowCrashDialog(path);
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            // The process ends after this handler, so there is no dialog.
            LogCrash(args.ExceptionObject as Exception ?? new InvalidOperationException("Unknown exception object."), "AppDomain");
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogCrash(args.Exception, "Task");
            args.SetObserved();
        };

        // Self-test: no window is ever created. The result is the exit code.
        if (selfTest)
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
        _localizer = localizer;
        var engine = new EnhancerService(localizer);
        // One GPU gate for the queue and the editor: a queue run and an export never use the GPU at the same time.
        var gpu = new GpuWorkGate();
        var shell = new WindowsShell(localizer);
        var queue = new QueueViewModel(engine, new OutputPlannerAdapter(localizer), new SettingsStoreAdapter(),
            shell, PreviewDebounce, localizer, CultureInfo.CurrentUICulture, forced, gpu);
        Func<string, TimeSpan, Task<string>> frameAt = (path, time) => engine.ExtractFrameAsync(path, time, CancellationToken.None);
        // The Edit tab passes its debounce token: a seek that replaces the request stops the extraction it started.
        Func<string, TimeSpan, CancellationToken, Task<string>> editFrameAt =
            (path, time, cancel) => engine.ExtractFrameAsync(path, time, cancel);
        // The "open the folder when done" setting is the queue's, so the Edit tab shares it.
        var editor = new EditorViewModel(engine, gpu, localizer, () => queue.Av1Available, editFrameAt, ConfirmReplace,
            openFolder: folder => shell.OpenFolder(folder),
            getOpenWhenDone: () => queue.OpenFolderWhenDone,
            setOpenWhenDone: value => queue.OpenFolderWhenDone = value);
        queue.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QueueViewModel.OpenFolderWhenDone))
            {
                editor.RefreshOpenFolderWhenDone();
            }
            else if (e.PropertyName == nameof(QueueViewModel.Av1Available))
            {
                editor.RefreshCodecs();
            }
        };
        var window = new MainWindow(queue, frameAt, editor);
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

    // Writes the crash log for the exception. Returns its path, or null when it could not be written.
    private static string? LogCrash(Exception exception, string source)
    {
        string? version = typeof(App).Assembly.GetName().Version?.ToString();
        return CrashLog.Write(CrashLog.DefaultFolder, exception, source, version, DateTime.Now);
    }

    // Shows the one crash dialog. Its owner is the main window when that is open.
    private void ShowCrashDialog(string? path)
    {
        _crashDialogOpen = true;
        try
        {
            string text = path is null ? Text("Err_Unexpected") : Text("Err_UnexpectedLogged", path);
            string title = Text("Header_AppName");
            Window? owner = MainWindow is { IsVisible: true } window ? window : null;
            if (owner is null)
            {
                MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            _crashDialogOpen = false;
        }
    }

    // Asked before the open edit, with changes, is replaced by another video. True: replace it.
    private bool ConfirmReplace(string message)
    {
        Window? owner = MainWindow is { IsVisible: true } window ? window : null;
        string title = Text("Header_AppName");
        MessageBoxResult answer = owner is null
            ? MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
            : MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
        return answer == MessageBoxResult.Yes;
    }

    // A text in the current language. Before the localizer exists, the Spanish text.
    private string Text(string key, params object?[] args) => _localizer is { } localizer
        ? localizer.Format(key, args)
        : string.Format(CultureInfo.InvariantCulture, Localizer.GetFor(AppLanguage.Es, key), args);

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
