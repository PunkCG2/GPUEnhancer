using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RtxEnhancer.App.Controls;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.ViewModels;
using Xunit;
using WpfDispatcher = System.Windows.Threading.Dispatcher;

namespace RtxEnhancer.App.Tests;

// The window in each language, on the STA thread (WPF needs one). The window is shown off screen; the queue runs on the
// fake service, so no GPU is used.
public sealed class WindowLanguageTests
{
    private const double LandscapeWidth = 1500;
    private const double LandscapeHeight = 844;
    private const double PortraitWidth = 560;
    private const double PortraitHeight = 996;

    private static readonly string[] Files = [Samples.Photo, Samples.Clip, Samples.Text];

    [Fact]
    public void Selector_present_and_switches_the_texts_live()
    {
        StaHost.Run(() =>
        {
            var queue = NewQueue(AppLanguage.Es);
            MainWindow window = Open(queue, LandscapeWidth, LandscapeHeight);

            ComboBox selector = Descendants(window).OfType<ComboBox>().Single(c => ReferenceEquals(c.ItemsSource, queue.Languages));
            Assert.Equal(Localizer.GetFor(AppLanguage.Es, "Header_LanguageName"), AutomationProperties.GetName(selector));
            Assert.Equal(new[] { "Español", "English", "Português (Brasil)" },
                queue.Languages.Select(l => l.NativeName));

            Button process = ProcessButton(window, queue);
            Assert.Equal("Procesar cola", process.Content);

            queue.SelectedLanguage = queue.Languages.Single(l => l.Language == AppLanguage.En);
            PumpUntil(() => (string?)ProcessButton(window, queue).Content == "Process queue", "Process queue");
            Assert.Equal("Process queue", ProcessButton(window, queue).Content);
            Assert.Equal(queue.Languages[1], selector.SelectedItem);
        });
    }

    [Fact]
    public void English_and_portuguese_show_no_spanish_text()
    {
        StaHost.Run(() =>
        {
            foreach (AppLanguage language in new[] { AppLanguage.En, AppLanguage.PtBr })
            {
                var queue = NewQueue(AppLanguage.Es);
                MainWindow window = Open(queue, LandscapeWidth, LandscapeHeight);
                AddFiles(queue);
                queue.SelectedLanguage = queue.Languages.Single(l => l.Language == language);
                PumpUntil(() => ProcessButton(window, queue).Content is string text && text != "Procesar cola",
                    language.ToString());

                HashSet<string> spanishOnly = Spanish().Where(pair => Localizer.GetFor(language, pair.Key) != pair.Value)
                    .Select(pair => pair.Value).ToHashSet(StringComparer.Ordinal);
                string[] shown = VisibleTexts(window).ToArray();
                Assert.Contains(Localizer.GetFor(language, "Footer_Process"), shown);   // the scan does see the captions
                string[] leftovers = shown.Where(spanishOnly.Contains).Distinct().ToArray();

                Assert.True(leftovers.Length == 0, $"{language}: Spanish text still shown: {string.Join(" | ", leftovers)}");
            }
        });
    }

    [Fact]
    public void Texts_fit_the_fixed_columns_in_each_language()
    {
        StaHost.Run(() =>
        {
            foreach (AppLanguage language in new[] { AppLanguage.Es, AppLanguage.En, AppLanguage.PtBr })
            {
                foreach ((double width, double height) in new[] { (LandscapeWidth, LandscapeHeight), (PortraitWidth, PortraitHeight) })
                {
                    var queue = NewQueue(language);
                    MainWindow window = Open(queue, width, height);
                    AddFiles(queue);
                    window.UpdateLayout();

                    var outside = new List<string>();
                    foreach (FrameworkElement element in Descendants(window).OfType<FrameworkElement>()
                                 .Where(e => (e is Button || e is TextBlock) && e.IsVisible && e.ActualWidth > 0))
                    {
                        Point origin = element.TransformToAncestor(window).Transform(new Point(0, 0));
                        if (origin.X < -0.5 || origin.X + element.ActualWidth > window.ActualWidth + 0.5)
                        {
                            outside.Add($"{element.GetType().Name} '{(element as TextBlock)?.Text ?? (element as Button)?.Content}'");
                        }
                    }

                    Assert.True(outside.Count == 0, $"{language} {width}x{height}: outside the window: {string.Join("; ", outside)}");
                }
            }
        });
    }

    // Every literal text of the views is in the catalogue: the XAML has no visible text of its own (only bindings).
    [Fact]
    public void Xaml_has_no_literal_visible_text()
    {
        string root = FindRepositoryRoot();
        // Whole attribute names only: SizeToContent="Height" is not a Content attribute.
        var pattern = new Regex("(?<![\\w.])(Text|Content|ToolTip|Header|Title|AutomationProperties\\.Name)=\"(?![{])[^\"]*\"");
        var offenders = new List<string>();
        foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src", "RtxEnhancer.App"), "*.xaml", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            foreach (Match match in pattern.Matches(File.ReadAllText(file)))
            {
                offenders.Add($"{Path.GetFileName(file)}: {match.Value}");
            }
        }
        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    // With no row selected, the controls that need a row are collapsed: their bindings go through the null selection.
    [Fact]
    public void Empty_queue_hides_the_controls_that_need_a_selected_row()
    {
        StaHost.Run(() =>
        {
            var queue = NewQueue(AppLanguage.Es);
            _ = queue.InitializeAsync();
            PumpUntil(() => queue.IsReady, "queue ready");
            MainWindow window = Open(queue, LandscapeWidth, LandscapeHeight);

            // The panels themselves are shown, so the buttons below are hidden by their own bindings.
            Assert.True(Descendants(window).OfType<PreviewPanel>().Single().IsVisible);
            Assert.True(Descendants(window).OfType<SettingsPanel>().Single().IsVisible);
            Button generate = Descendants(window).OfType<Button>()
                .Single(b => b.Content as string == Localizer.GetFor(AppLanguage.Es, "Preview_Generate"));
            Button requeue = Descendants(window).OfType<Button>()
                .Single(b => b.Content as string == Localizer.GetFor(AppLanguage.Es, "Settings_Requeue"));
            Assert.False(generate.IsVisible);
            Assert.False(requeue.IsVisible);

            // The settings of a row are hidden too: only the hint is shown.
            TextBlock method = Descendants(window).OfType<TextBlock>()
                .First(t => t.Text == Localizer.GetFor(AppLanguage.Es, "Settings_Method"));
            Assert.False(method.IsVisible);
        });
    }

    // The window closes even when the disposal of the queue fails: the failure goes to the dispatcher, and the next
    // close goes through.
    [Fact]
    public void A_failed_disposal_does_not_keep_the_window_open()
    {
        StaHost.Run(() =>
        {
            var fake = Samples.NewFake();
            fake.DisposeException = new InvalidOperationException("El núcleo no se pudo liberar.");
            var queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(), new FakeShell(),
                TimeSpan.FromMilliseconds(10), new Localizer(AppLanguage.Es), CultureInfo.GetCultureInfo("es-ES"),
                AppLanguage.Es);
            MainWindow window = Open(queue, LandscapeWidth, LandscapeHeight);

            // The test takes the exception of the failed disposal as handled, as the app's dispatcher does.
            DispatcherUnhandledExceptionEventHandler handler = (_, args) => args.Handled = true;
            WpfDispatcher.CurrentDispatcher.UnhandledException += handler;
            try
            {
                window.Close();
                PumpUntil(() => !window.IsVisible, "la ventana se cierra");
            }
            finally
            {
                WpfDispatcher.CurrentDispatcher.UnhandledException -= handler;
            }
        });
    }

    // ---------- helpers ----------

    private static QueueViewModel NewQueue(AppLanguage language) =>
        new(Samples.NewFake(), new FakeOutputPlanner(), new FakeSettingsStore(), new FakeShell(),
            TimeSpan.FromMilliseconds(10), new Localizer(language), CultureInfo.GetCultureInfo("es-ES"), language);

    // Starts the queue the way the window does (GPU detection, then the files), and waits until it is settled.
    private static void AddFiles(QueueViewModel queue)
    {
        _ = queue.InitializeAsync();
        _ = queue.AddAsync(Files);
        PumpUntil(() => queue.IsReady && queue.Items.Count == Files.Length
                        && queue.Items.All(i => i.State != QueueItemState.Probing), "queue ready");
    }

    private static MainWindow Open(QueueViewModel queue, double width, double height)
    {
        var window = new MainWindow(queue, (path, time) => Task.FromResult(path), LayoutPlacementTests.NewEditor(queue));
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        window.ShowInTaskbar = false;
        window.Width = width;
        window.Height = height;
        window.Show();
        window.UpdateLayout();
        return window;
    }

    private static Button ProcessButton(MainWindow window, QueueViewModel queue) =>
        Descendants(window).OfType<Button>().Single(b => ReferenceEquals(b.Command, queue.ProcessCommand));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject grandchild in Descendants(child))
            {
                yield return grandchild;
            }
        }
    }

    // The texts a user can read: text blocks, button captions, tooltips and automation names of the visible elements.
    private static IEnumerable<string> VisibleTexts(MainWindow window)
    {
        yield return window.Title;
        foreach (DependencyObject d in Descendants(window))
        {
            if (d is not UIElement { IsVisible: true })
            {
                continue;
            }
            if (d is TextBlock { Text.Length: > 0 } text)
            {
                yield return text.Text;
            }
            if (d is Button { Content: string caption } && caption.Length > 0)
            {
                yield return caption;
            }
            if (d is FrameworkElement { ToolTip: string tip } && tip.Length > 0)
            {
                yield return tip;
            }
            string name = AutomationProperties.GetName(d);
            if (name.Length > 0)
            {
                yield return name;
            }
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> Spanish() =>
        Localizer.Keys.Select(key => new KeyValuePair<string, string>(key, Localizer.GetFor(AppLanguage.Es, key)));

    private static string FindRepositoryRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "RtxEnhancer.sln")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        return dir ?? throw new DirectoryNotFoundException("RtxEnhancer.sln not found above the test output.");
    }

    // Runs the message loop until the condition holds, with a time limit.
    private static void PumpUntil(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Tiempo agotado (5 s) esperando: {what}.");
            }
            var frame = new DispatcherFrame();
            WpfDispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            WpfDispatcher.PushFrame(frame);
        }
    }
}
