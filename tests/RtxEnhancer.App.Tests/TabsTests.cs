using System.Windows;
using System.Windows.Controls;
using RtxEnhancer.App.Controls;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The Enhance / Edit tabs of the window, on the STA thread the placement tests use. The window is shown off screen;
// the queue runs on the fake service, so no GPU is used.
public sealed class TabsTests
{
    private const double LandscapeWidth = 1280;
    private const double LandscapeHeight = 760;

    private static readonly ProcessResult Done = new(@"C:\x\out\salida", 3840, 2160, TimeSpan.Zero, 0, 0, []);

    // The three layouts, as in LayoutPlacementTests.
    private static readonly (double Width, double Height, LayoutMode Mode)[] Layouts =
    [
        (1280, 760, LayoutMode.Landscape),
        (2100, 880, LayoutMode.Ultrawide),
        (600, 1000, LayoutMode.Portrait),
    ];

    [Fact]
    public void Opens_on_enhance_with_the_four_panels_visible_and_the_edit_panel_collapsed()
    {
        StaHost.Run(() =>
        {
            MainWindow window = LayoutPlacementTests.Open(LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);

            Assert.Equal(AppTab.Enhance, window.SelectedTab);
            UserControl[] panels = FourPanels(window);
            Assert.Equal(4, panels.Length);
            Assert.All(panels, p => Assert.Equal(Visibility.Visible, p.Visibility));
            Assert.Equal(Visibility.Visible, QueueButtons(window).Visibility);
            Assert.Equal(Visibility.Collapsed, LayoutPlacementTests.Panel<EditPanel>(window).Visibility);
        });
    }

    // One window goes through the three layouts in Edit: the state holds in each of them.
    [Fact]
    public void Edit_collapses_the_four_panels_and_the_queue_buttons_in_each_layout()
    {
        StaHost.Run(() =>
        {
            MainWindow window = LayoutPlacementTests.Open(LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);
            window.SelectedTab = AppTab.Edit;

            foreach ((double width, double height, LayoutMode mode) in Layouts)
            {
                LayoutPlacementTests.Resize(window, width, height, mode);

                Assert.All(FourPanels(window), p => Assert.Equal(Visibility.Collapsed, p.Visibility));
                Assert.Equal(Visibility.Collapsed, QueueButtons(window).Visibility);

                EditPanel edit = LayoutPlacementTests.Panel<EditPanel>(window);
                Assert.Equal(Visibility.Visible, edit.Visibility);
                Assert.Equal(0, Grid.GetColumn(edit));
                Assert.Equal(1, Grid.GetRow(edit));
                Assert.Equal(window.Board.ColumnDefinitions.Count, Grid.GetColumnSpan(edit));
                Assert.Equal(window.Board.RowDefinitions.Count - 1, Grid.GetRowSpan(edit));
            }
        });
    }

    [Fact]
    public void Back_to_enhance_places_the_panels_as_before()
    {
        StaHost.Run(() =>
        {
            foreach ((double width, double height, LayoutMode mode) in Layouts)
            {
                MainWindow window = LayoutPlacementTests.Open(width, height, mode);
                string before = Placement(window);

                window.SelectedTab = AppTab.Edit;
                window.SelectedTab = AppTab.Enhance;

                Assert.Equal(before, Placement(window));
            }
        });
    }

    [Fact]
    public void Queue_keeps_running_in_edit()
    {
        StaHost.Run(() =>
        {
            FakeEnhancerService fake = Samples.NewFake();
            QueueViewModel queue = NewReadyQueue(fake);
            MainWindow window = LayoutPlacementTests.Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);
            AddFiles(queue, Samples.Photo);

            queue.ProcessCommand.Execute(null);
            LayoutPlacementTests.PumpUntil(() => fake.ProcessCalls.Count == 1, "el trabajo en curso");

            window.SelectedTab = AppTab.Edit;
            fake.ProcessCalls[0].Complete(Done);

            LayoutPlacementTests.PumpUntil(() => queue.Items[0].State == QueueItemState.Done, "el fin del trabajo");
        });
    }

    // In Edit one video is opened by the editor; the queue gets nothing.
    [Fact]
    public void Drop_video_in_edit_opens_it()
    {
        StaHost.Run(() =>
        {
            FakeEnhancerService fake = Samples.NewFake();
            QueueViewModel queue = NewReadyQueue(fake);
            EditorViewModel editor = LayoutPlacementTests.NewEditor(queue, fake);
            MainWindow window = LayoutPlacementTests.Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape, editor);

            window.SelectedTab = AppTab.Edit;
            Assert.True(window.AcceptsFiles);
            window.DropFiles(new[] { Samples.Clip });

            LayoutPlacementTests.PumpUntil(() => editor.Media is not null, "el video soltado");
            Assert.Equal(Samples.Clip, editor.Media!.Path);
            Assert.Empty(queue.Items);
        });
    }

    // Edit opens one video: a picture is refused with the editor's notice, and nothing is added to the queue.
    [Fact]
    public void Drop_image_in_edit_refused()
    {
        StaHost.Run(() =>
        {
            FakeEnhancerService fake = Samples.NewFake();
            QueueViewModel queue = NewReadyQueue(fake);
            EditorViewModel editor = LayoutPlacementTests.NewEditor(queue, fake);
            MainWindow window = LayoutPlacementTests.Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape, editor);

            window.SelectedTab = AppTab.Edit;
            window.DropFiles(new[] { Samples.Jpeg });

            LayoutPlacementTests.PumpUntil(() => editor.NoticeText is not null, "el aviso");
            Assert.Null(editor.Media);
            Assert.Empty(queue.Items);
        });
    }

    // Two files at once are refused with the editor's notice, and nothing is opened or added.
    [Fact]
    public void Drop_two_in_edit_refused()
    {
        StaHost.Run(() =>
        {
            FakeEnhancerService fake = Samples.NewFake();
            QueueViewModel queue = NewReadyQueue(fake);
            EditorViewModel editor = LayoutPlacementTests.NewEditor(queue, fake);
            MainWindow window = LayoutPlacementTests.Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape, editor);

            window.SelectedTab = AppTab.Edit;
            window.DropFiles(new[] { Samples.Clip, Samples.Full });

            LayoutPlacementTests.PumpUntil(() => editor.NoticeText is not null, "el aviso");
            Assert.Null(editor.Media);
            Assert.Empty(queue.Items);
        });
    }

    // Enhance takes the dropped files into the queue, as before; the editor stays closed.
    [Fact]
    public void Enhance_drop_unchanged()
    {
        StaHost.Run(() =>
        {
            FakeEnhancerService fake = Samples.NewFake();
            QueueViewModel queue = NewReadyQueue(fake);
            EditorViewModel editor = LayoutPlacementTests.NewEditor(queue, fake);
            MainWindow window = LayoutPlacementTests.Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape, editor);

            Assert.Equal(AppTab.Enhance, window.SelectedTab);
            Assert.True(window.AcceptsFiles);
            window.DropFiles(new[] { Samples.Jpeg });
            LayoutPlacementTests.PumpUntil(() => queue.Items.Count == 1, "el archivo soltado");
            Assert.Null(editor.Media);
        });
    }

    // The selection of a row and its chosen options are the queue's, so the tab switch does not touch them.
    [Fact]
    public void Selection_and_options_survive_the_switch()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewReadyQueue(Samples.NewFake());
            MainWindow window = LayoutPlacementTests.Open(queue, LandscapeWidth, LandscapeHeight, LayoutMode.Landscape);
            AddFiles(queue, Samples.Photo, Samples.Portrait);
            QueueItemViewModel chosen = queue.Items[1];
            queue.Selected = chosen;
            chosen.SelectedScale = Pick.ScaleFactor(chosen, 2);

            window.SelectedTab = AppTab.Edit;
            window.SelectedTab = AppTab.Enhance;

            Assert.Same(chosen, queue.Selected);
            Assert.Equal(2, chosen.SelectedScale.Value.Factor);
        });
    }

    // ---------- helpers ----------

    // The four blocks of the window (the header and the edit panel are not among them).
    private static UserControl[] FourPanels(MainWindow window) =>
        window.Board.Children.OfType<UserControl>().Where(c => c is not EditPanel).ToArray();

    // The queue buttons: the stack panel of the header in column 1 (column 0 holds the two tabs).
    private static StackPanel QueueButtons(MainWindow window) =>
        LayoutPlacementTests.Panel<Grid>(window).Children.OfType<StackPanel>().Single(p => Grid.GetColumn(p) == 1);

    // Every grid placement and size of the window, as text: equal texts mean equal placements.
    private static string Placement(MainWindow window)
    {
        var lines = new List<string>();
        lines.AddRange(window.Board.RowDefinitions.Select(r => $"row {r.Height} min {r.MinHeight}"));
        lines.AddRange(window.Board.ColumnDefinitions.Select(c => $"column {c.Width}"));
        lines.AddRange(window.Board.Children.Cast<UIElement>().Select(child =>
            $"{child.GetType().Name} r{Grid.GetRow(child)} c{Grid.GetColumn(child)} " +
            $"rs{Grid.GetRowSpan(child)} cs{Grid.GetColumnSpan(child)} {child.Visibility}"));
        lines.Add($"queue buttons {QueueButtons(window).Visibility}");
        return string.Join(Environment.NewLine, lines);
    }

    private static QueueViewModel NewReadyQueue(FakeEnhancerService fake)
    {
        var queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(),
            new FakeShell(), TimeSpan.FromMilliseconds(10));
        _ = queue.InitializeAsync();
        LayoutPlacementTests.PumpUntil(() => queue.IsReady, "la GPU");
        return queue;
    }

    // Adds the files and runs the message loop until every row is probed.
    private static void AddFiles(QueueViewModel queue, params string[] paths)
    {
        int expected = queue.Items.Count + paths.Length;
        _ = queue.AddAsync(paths);
        LayoutPlacementTests.PumpUntil(() => queue.Items.Count == expected
                                             && queue.Items.All(i => i.State != QueueItemState.Probing), "las filas");
    }
}
