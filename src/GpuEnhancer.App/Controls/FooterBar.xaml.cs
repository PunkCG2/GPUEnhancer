using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using GpuEnhancer.App.Localization;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.ViewModels;

namespace GpuEnhancer.App.Controls;

// The run controls, the batch folder and the batch progress. The DataContext is the QueueViewModel.
public partial class FooterBar : UserControl
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(LayoutMode), typeof(FooterBar), new PropertyMetadata(LayoutMode.Landscape));

    public FooterBar()
    {
        InitializeComponent();
    }

    // The layout of the window: it decides on which side the run button and "Aplicar a todos" go.
    public LayoutMode Mode
    {
        get => (LayoutMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    private void RecentFolder_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is QueueViewModel queue && e.AddedItems.Count == 1 && e.AddedItems[0] is string folder)
        {
            queue.BatchFolder = folder;
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not QueueViewModel queue)
        {
            return;
        }
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Localizer["Footer_BatchFolderDialogTitle"],
            InitialDirectory = queue.BatchFolder,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            queue.BatchFolder = dialog.FolderName;
        }
    }
}
