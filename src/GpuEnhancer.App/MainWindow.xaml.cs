using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using GpuEnhancer.App.Controls;
using GpuEnhancer.App.Localization;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.ViewModels;

// The drop rule (AcceptsFiles, DropFiles) is internal so that the tests can drive it without a real drag.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("GpuEnhancer.App.Tests")]

namespace GpuEnhancer.App;

// Code-behind only for what the view model cannot do: drag and drop, closing, and the layout. The layout chooses one
// of three placements from the aspect ratio (LayoutSelector) and moves the same four panels into it.
public partial class MainWindow : Window
{
    // Fixed sizes of the layouts (see the M5 design, section 6).
    private const double LandscapeQueueWidth = 280;
    private const double LandscapeSettingsWidth = 340;
    private const double UltrawideQueueWidth = 340;
    private const double UltrawideSettingsWidth = 620;
    private const double PortraitQueueRowHeight = 84;       // the strip of file cards (its buttons are in the header)
    private const double PortraitPreviewMinHeight = 220;    // the picture itself
    private const double PortraitPreviewControlsHeight = 140; // timeline, preview button and file line under it
    private const double PortraitPreviewRowMinHeight = PortraitPreviewMinHeight + PortraitPreviewControlsHeight;

    private readonly QueueViewModel _queue;
    private readonly EditorViewModel _editor;
    private readonly LayoutSelector _layout = new();
    private LayoutMode _placed;
    private bool _disposing;
    private bool _closed;
    private AppTab _tab = AppTab.Enhance;

    public MainWindow(QueueViewModel queue, Func<string, TimeSpan, Task<string>> frameProvider, EditorViewModel editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        // The bindings of {loc:T} read the localizer of the queue: it is set before the XAML is loaded.
        Loc.Use(queue.Localizer);
        InitializeComponent();
        // Enhance is the first tab. Checking it is a no-op for the handler: the tab is already Enhance.
        Tab_Enhance.IsChecked = true;
        // The window title is bound in code: a markup extension cannot give a Binding to Window.Title.
        SetBinding(TitleProperty, new System.Windows.Data.Binding("[Header_AppName]")
        {
            Source = Loc.Source,
            Mode = System.Windows.Data.BindingMode.OneWay,
        });
        _queue = queue;
        _editor = editor;
        DataContext = queue;
        Activated += MainWindow_Activated;
        EditPanel.DataContext = editor;
        PreviewPanel.FrameProvider = frameProvider;
        _placed = _layout.Current;
        Place(_placed);
    }

    // The layout in effect (the one the panels are placed for).
    public LayoutMode Layout => _placed;

    // The tab in effect. Setting it places the panels again: Edit collapses the four blocks and the queue buttons and
    // puts the empty editor under the header; Enhance brings them back as they were.
    public AppTab SelectedTab
    {
        get => _tab;
        set
        {
            _tab = value;
            Tab_Enhance.IsChecked = value == AppTab.Enhance;
            Tab_Edit.IsChecked = value == AppTab.Edit;
            Place(_placed);
        }
    }

    // The grid the panels live in. Read-only: the placement is done by this window only.
    public Grid Board => RootGrid;

    // The download panel that covers the window while ffmpeg is downloaded. Read-only.
    public DownloadPanel Overlay => DownloadOverlay;

    // The batch folder is checked again each time the window comes to the front: a drive may have been connected.
    private void MainWindow_Activated(object? sender, EventArgs e) => _queue.RevalidateBatchFolder();

    // ---------- Layout ----------

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RootGrid.ActualWidth <= 0 || RootGrid.ActualHeight <= 0)
        {
            return;
        }

        LayoutMode mode = _layout.Update(RootGrid.ActualWidth, RootGrid.ActualHeight);
        if (mode != _placed)
        {
            _placed = mode;
            Place(mode);
        }
        UpdateSettingsHeight();
    }

    // Moves the four panels (and the header) into the placement of the mode. Only the grid definitions and the
    // attached properties change; the controls are the same instances in every mode.
    private void Place(LayoutMode mode)
    {
        RootGrid.RowDefinitions.Clear();
        RootGrid.ColumnDefinitions.Clear();

        if (mode == LayoutMode.Portrait)
        {
            AddRows(GridLength.Auto, new GridLength(PortraitQueueRowHeight), new GridLength(1, GridUnitType.Star),
                GridLength.Auto, GridLength.Auto);
            // A star row does not grow for its child's MinHeight: the minimum goes on the row itself.
            RootGrid.RowDefinitions[2].MinHeight = PortraitPreviewRowMinHeight;
            AddColumns(new GridLength(1, GridUnitType.Star));
            PlaceElement(HeaderBar, 0, 0);
            PlaceElement(QueuePanel, 1, 0);
            PlaceElement(PreviewPanel, 2, 0);
            PlaceElement(SettingsPanel, 3, 0);
            PlaceElement(FooterPanel, 4, 0);
            PreviewPanel.MinHeight = PortraitPreviewRowMinHeight;
        }
        else
        {
            bool ultrawide = mode == LayoutMode.Ultrawide;
            AddRows(GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto);
            AddColumns(
                new GridLength(ultrawide ? UltrawideQueueWidth : LandscapeQueueWidth),
                new GridLength(1, GridUnitType.Star),
                new GridLength(ultrawide ? UltrawideSettingsWidth : LandscapeSettingsWidth));
            PlaceElement(HeaderBar, 0, 0, columnSpan: 3);
            PlaceElement(QueuePanel, 1, 0);
            PlaceElement(PreviewPanel, 1, 1);
            PlaceElement(SettingsPanel, 1, 2);
            PlaceElement(FooterPanel, 2, 0, columnSpan: 3);
            PreviewPanel.MinHeight = 0;
        }

        QueuePanel.Mode = mode;
        SettingsPanel.Mode = mode;
        FooterPanel.Mode = mode;
        EditPanel.Mode = mode;

        // Collapsed, never removed: the same controls come back in Enhance with their state. The editor takes the
        // rows and columns under the header, whatever the layout, so it is placed the same way in both tabs.
        bool edit = _tab == AppTab.Edit;
        Visibility enhanceVisibility = edit ? Visibility.Collapsed : Visibility.Visible;
        QueueButtons.Visibility = enhanceVisibility;
        QueuePanel.Visibility = enhanceVisibility;
        PreviewPanel.Visibility = enhanceVisibility;
        SettingsPanel.Visibility = enhanceVisibility;
        FooterPanel.Visibility = enhanceVisibility;
        PlaceElement(EditPanel, 1, 0, columnSpan: RootGrid.ColumnDefinitions.Count);
        Grid.SetRowSpan(EditPanel, RootGrid.RowDefinitions.Count - 1);
        EditPanel.Visibility = edit ? Visibility.Visible : Visibility.Collapsed;

        UpdateSettingsHeight();
    }

    // A tab is chosen by its radio button; the tab itself is set through SelectedTab.
    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        AppTab tab = ReferenceEquals(sender, Tab_Edit) ? AppTab.Edit : AppTab.Enhance;
        if (tab != _tab)
        {
            SelectedTab = tab;
        }
    }

    // Portrait only: the settings take the height left by the header, the queue, the minimum preview and the footer,
    // and scroll inside when that is less than their content.
    private void UpdateSettingsHeight()
    {
        if (_placed != LayoutMode.Portrait)
        {
            SettingsPanel.MaxHeight = double.PositiveInfinity;
            return;
        }
        double available = RootGrid.ActualHeight - HeaderBar.ActualHeight - PortraitQueueRowHeight
            - PortraitPreviewRowMinHeight - FooterPanel.ActualHeight - 16;
        SettingsPanel.MaxHeight = Math.Max(120, available);
    }

    private void AddRows(params GridLength[] heights)
    {
        foreach (GridLength height in heights)
        {
            RootGrid.RowDefinitions.Add(new RowDefinition { Height = height });
        }
    }

    private void AddColumns(params GridLength[] widths)
    {
        foreach (GridLength width in widths)
        {
            RootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
    }

    private static void PlaceElement(FrameworkElement element, int row, int column, int columnSpan = 1)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetRowSpan(element, 1);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => QueuePanel.ShowAddDialog();

    private void About_Click(object sender, RoutedEventArgs e) => new AboutWindow { Owner = this }.ShowDialog();

    // ---------- Drag and drop: files and folders, anywhere in the window ----------

    // Enhance takes files for the queue; Edit takes one video. Neither takes files while the download panel covers the window.
    internal bool AcceptsFiles => _queue.ContentEnabled;

    // The video extensions the Edit tab takes by drag and drop (the same list as its open dialog).
    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".wmv", ".flv"];

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = CanDrop(e.Data) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        // In Edit an image or several files still reach the editor, which says why it does not open them; the cursor
        // has already shown that they are not taken.
        if (!HasFiles(e.Data) || !AcceptsFiles)
        {
            return;
        }
        DropFiles((string[])e.Data.GetData(DataFormats.FileDrop)!);
        e.Handled = true;
    }

    // Enhance: any files the queue takes. Edit: exactly one file with a video extension; images and several files
    // are refused here, so the cursor shows it.
    private bool CanDrop(IDataObject data)
    {
        if (!HasFiles(data) || !AcceptsFiles)
        {
            return false;
        }
        if (_tab == AppTab.Enhance)
        {
            return true;
        }
        return data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths
            && VideoExtensions.Contains(Path.GetExtension(paths[0]), StringComparer.OrdinalIgnoreCase);
    }

    // Enhance: the dropped paths go to the queue. Edit: they go to the editor, which opens one video and refuses the
    // rest with a notice. The same rule as the drag handlers applies here, so nothing gets in through a path that skips them.
    internal void DropFiles(string[] paths)
    {
        if (!AcceptsFiles)
        {
            return;
        }
        if (_tab == AppTab.Edit)
        {
            _ = _editor.OpenAsync(paths);
            return;
        }
        _ = _queue.AddAsync(paths);
    }

    private static bool HasFiles(IDataObject data) => data.GetDataPresent(DataFormats.FileDrop);

    // ---------- Closing: the work stops and the core is freed before the window goes ----------

    private async void Window_Closing(object sender, CancelEventArgs e)
    {
        if (_closed)
        {
            return;
        }
        e.Cancel = true;
        if (_disposing)
        {
            return;
        }
        _disposing = true;
        IsEnabled = false;
        try
        {
            await _queue.DisposeAsync();
        }
        finally
        {
            // A failed disposal must not leave the window that cannot be closed: the next close goes through.
            _closed = true;
            // Posted: closing from inside the Closing event is refused when the disposal has already finished.
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
}
