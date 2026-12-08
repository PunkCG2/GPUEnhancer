using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GpuEnhancer.App.Controls;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.ViewModels;
using Xunit;
using WpfDispatcher = System.Windows.Threading.Dispatcher;

namespace GpuEnhancer.App.Tests;

// The window's placement of its four panels, on one STA thread (WPF needs one). The window is shown off screen;
// no GPU is used: the queue runs on the fake service.
public sealed class LayoutPlacementTests
{
    private const double LandscapeWidth = 1280;
    private const double LandscapeHeight = 760;
    private const double UltrawideWidth = 2100;
    private const double UltrawideHeight = 880;
    private const double PortraitWidth = 600;
    private const double PortraitHeight = 1000;

    [Fact]
    public void Columns_landscape()
    {
        StaHost.Run(() =>
        {
            MainWindow window = Open(LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);

            Assert.Equal(3, window.Board.ColumnDefinitions.Count);
            Assert.Equal(280, window.Board.ColumnDefinitions[0].Width.Value);
            Assert.True(window.Board.ColumnDefinitions[1].Width.IsStar);
            Assert.Equal(340, window.Board.ColumnDefinitions[2].Width.Value);
            Assert.Equal(1, Grid.GetColumn(Panel<PreviewPanel>(window)));
        });
    }

    [Fact]
    public void Columns_ultrawide()
    {
        StaHost.Run(() =>
        {
            MainWindow window = Open(UltrawideWidth, UltrawideHeight, LayoutMode.Ultrawide);

            Assert.Equal(3, window.Board.ColumnDefinitions.Count);
            Assert.Equal(340, window.Board.ColumnDefinitions[0].Width.Value);
            Assert.True(window.Board.ColumnDefinitions[1].Width.IsStar);
            Assert.Equal(620, window.Board.ColumnDefinitions[2].Width.Value);
            Assert.Equal(LayoutMode.Ultrawide, Panel<QueueList>(window).Mode);
        });
    }

    [Fact]
    public void Rows_portrait()
    {
        StaHost.Run(() =>
        {
            MainWindow window = Open(PortraitWidth, PortraitHeight, LayoutMode.Portrait);

            Assert.Single(window.Board.ColumnDefinitions);
            Assert.Equal(5, window.Board.RowDefinitions.Count);
            // 84 px strip of file cards plus 40 px for the Add / Remove buttons above it.
            Assert.Equal(84, window.Board.RowDefinitions[1].Height.Value);
            PreviewPanel preview = Panel<PreviewPanel>(window);
            int row = Grid.GetRow(preview);
            Assert.Equal(2, row);
            Assert.True(window.Board.RowDefinitions[row].Height.IsStar);
            // 220 px for the picture plus 140 px for the controls under it; the minimum is on the star row,
            // because a star row does not grow for its child's MinHeight.
            Assert.Equal(360, window.Board.RowDefinitions[2].MinHeight);
            Assert.Equal(360, preview.MinHeight);
        });
    }

    // Changing the mode moves the same four panel instances (and the header): no control is created again.
    [Fact]
    public void Same_instances()
    {
        StaHost.Run(() =>
        {
            MainWindow window = Open(LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);
            UIElement[] before = window.Board.Children.Cast<UIElement>().ToArray();

            Resize(window, PortraitWidth, PortraitHeight, LayoutMode.Portrait);
            Resize(window, UltrawideWidth, UltrawideHeight, LayoutMode.Ultrawide);
            Resize(window, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);

            UIElement[] after = window.Board.Children.Cast<UIElement>().ToArray();
            Assert.Equal(before.Length, after.Length);
            foreach (UIElement element in before)
            {
                Assert.Contains(after, other => ReferenceEquals(other, element));
            }
        });
    }

    // In every mode exactly one row and one column are star-sized, and both belong to the preview.
    [Fact]
    public void Only_preview_star()
    {
        StaHost.Run(() =>
        {
            MainWindow window = Open(LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);
            PreviewPanel preview = Panel<PreviewPanel>(window);

            foreach ((double width, double height, LayoutMode mode) in new[]
                     {
                         (LandscapeWidth, LandscapeHeight, LayoutMode.Landscape),
                         (UltrawideWidth, UltrawideHeight, LayoutMode.Ultrawide),
                         (PortraitWidth, PortraitHeight, LayoutMode.Portrait),
                     })
            {
                Resize(window, width, height, mode);
                var starRows = window.Board.RowDefinitions.Select((r, i) => (r, i)).Where(x => x.r.Height.IsStar).ToArray();
                var starColumns = window.Board.ColumnDefinitions.Select((c, i) => (c, i)).Where(x => x.c.Width.IsStar).ToArray();

                Assert.Single(starRows);
                Assert.Single(starColumns);
                Assert.Equal(starRows[0].i, Grid.GetRow(preview));
                Assert.Equal(starColumns[0].i, Grid.GetColumn(preview));
            }
        });
    }

    // Loading App.xaml creates the App object, and WPF then calls App.OnStartup from the message loop. Without the
    // guard that started the whole program inside the test process: its own window on screen, the user's settings
    // and a second native core, whose NGX initialization broke VSR for the GPU tests (NGX 0xBAD0000B).
    [Fact]
    public void Hosting_the_resources_does_not_start_the_program()
    {
        StaHost.Run(() =>
        {
            Open(LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);
            DateTime until = DateTime.UtcNow.AddMilliseconds(500);
            PumpUntil(() => DateTime.UtcNow > until, "espera");

            // Every window of the tests is placed off screen; the program's own window would not be.
            Assert.All(Application.Current.Windows.OfType<Window>(), w => Assert.Equal(-20000, w.Left));
        });
    }

    // While ffmpeg is downloaded, the panel covers the whole window in every layout and the rest is disabled.
    [Fact]
    public void Download_panel_covers_the_window_in_every_mode()
    {
        StaHost.Run(() =>
        {
            var fake = Samples.NewFake();
            fake.Startup = fake.Startup with { FfmpegMissing = true };
            var queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(),
                new FakeShell(), TimeSpan.FromMilliseconds(10));
            _ = queue.InitializeAsync();
            PumpUntil(() => queue.Download.IsVisible, "la descarga");
            MainWindow window = Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);

            foreach ((double width, double height, LayoutMode mode) in new[]
                     {
                         (LandscapeWidth, LandscapeHeight, LayoutMode.Landscape),
                         (UltrawideWidth, UltrawideHeight, LayoutMode.Ultrawide),
                         (PortraitWidth, PortraitHeight, LayoutMode.Portrait),
                     })
            {
                Resize(window, width, height, mode);
                window.UpdateLayout();

                var content = (FrameworkElement)window.Content;
                DownloadPanel panel = window.Overlay;
                Assert.Equal(Visibility.Visible, panel.Visibility);
                Rect panelBounds = new(panel.TranslatePoint(new Point(0, 0), content), new Size(panel.ActualWidth, panel.ActualHeight));
                Rect contentBounds = new(new Point(0, 0), new Size(content.ActualWidth, content.ActualHeight));
                Assert.Equal(contentBounds, panelBounds);
                Assert.False(window.Board.IsEnabled);
            }
        });
    }

    // The Edit tab with a video open, at the minimum height of the window in each layout: the export button can be
    // brought into view and lies inside the window. The widths are those where each layout is chosen.
    [Fact]
    public void Edit_export_button_is_reachable_in_each_layout()
    {
        StaHost.Run(() =>
        {
            var fake = Samples.NewFake();
            var queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(),
                new FakeShell(), TimeSpan.FromMilliseconds(10));
            EditorViewModel editor = NewEditor(queue, fake);
            _ = editor.OpenAsync(new[] { Samples.Clip });
            PumpUntil(() => editor.Media is not null, "el video");

            MainWindow window = Open(queue, 520, 600, LayoutMode.Portrait, editor);
            window.SelectedTab = AppTab.Edit;

            foreach ((double width, double height, LayoutMode mode) in new[]
                     {
                         (520.0, 600.0, LayoutMode.Portrait),
                         (800.0, 600.0, LayoutMode.Landscape),
                         (1400.0, 600.0, LayoutMode.Ultrawide),
                     })
            {
                Resize(window, width, height, mode);

                System.Windows.Controls.Button export = Descendants<System.Windows.Controls.Button>(Panel<EditPanel>(window))
                    .Single(button => ReferenceEquals(button.Command, editor.ExportCommand));
                export.BringIntoView();
                window.UpdateLayout();

                Assert.True(export.IsVisible, mode.ToString());
                Rect bounds = export.TransformToAncestor(window).TransformBounds(new Rect(0, 0, export.ActualWidth, export.ActualHeight));
                Assert.True(bounds.Left >= -0.5 && bounds.Top >= -0.5, $"{mode}: {bounds}");
                Assert.True(bounds.Right <= window.ActualWidth + 0.5 && bounds.Bottom <= window.ActualHeight + 0.5, $"{mode}: {bounds}");
            }
        });
    }

    // ---------- helpers ----------

    internal static MainWindow Open(double width, double height, LayoutMode expected) =>
        Open(new QueueViewModel(new FakeEnhancerService(), new FakeOutputPlanner(), new FakeSettingsStore(),
            new FakeShell(), TimeSpan.FromMilliseconds(10)), width, height, expected);

    internal static MainWindow Open(QueueViewModel queue, double width, double height, LayoutMode expected,
        EditorViewModel? editor = null)
    {
        var window = new MainWindow(queue, (path, time) => Task.FromResult(path), editor ?? NewEditor(queue));
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        window.ShowInTaskbar = false;
        window.Width = width;
        window.Height = height;
        window.Show();
        PumpUntil(() => window.Layout == expected, expected.ToString());
        return window;
    }

    internal static void Resize(MainWindow window, double width, double height, LayoutMode expected)
    {
        window.Width = width;
        window.Height = height;
        window.UpdateLayout();
        PumpUntil(() => window.Layout == expected, expected.ToString());
    }

    internal static T Panel<T>(MainWindow window) where T : UIElement =>
        window.Board.Children.OfType<T>().Single();

    // An editor for the window tests, on the thread of the test: its service is the given fake (a new one by default).
    internal static EditorViewModel NewEditor(QueueViewModel queue, FakeEnhancerService? service = null) =>
        new(service ?? new FakeEnhancerService(), new GpuWorkGate(), queue.Localizer, () => false,
            (path, time) => Task.FromResult(path), _ => true, TimeSpan.FromMilliseconds(10));

    // Every visual below the element, in tree order.
    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }
            foreach (T nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    // Runs the message loop until the condition holds, with a time limit.
    internal static void PumpUntil(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Tiempo agotado (5 s) esperando el modo {what}.");
            }
            var frame = new DispatcherFrame();
            WpfDispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            WpfDispatcher.PushFrame(frame);
        }
    }
}

// One STA thread with a running dispatcher, shared by the placement tests. The application is created on it once.
internal static class StaHost
{
    private static readonly Lazy<WpfDispatcher> Thread = new(Start);

    public static void Run(Action action) => Thread.Value.Invoke(() =>
    {
        EnsureApplication();
        action();
    });

    private static WpfDispatcher Start()
    {
        WpfDispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new System.Threading.Thread(() =>
        {
            dispatcher = WpfDispatcher.CurrentDispatcher;
            ready.Set();
            WpfDispatcher.Run();
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    // The application resources (styles, converters, the theme) come from App.xaml, as in the running program.
    private static void EnsureApplication()
    {
        if (Application.Current is not null)
        {
            return;
        }
        GpuEnhancer.App.App.ResourcesOnly = true;
        Application.LoadComponent(new Uri("/GpuEnhancer;component/App.xaml", UriKind.Relative));
    }
}
