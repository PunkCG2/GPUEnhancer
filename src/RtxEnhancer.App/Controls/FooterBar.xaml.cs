using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RtxEnhancer.App.Localization;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App.Controls;

// The run controls, the batch folder and the batch progress. The DataContext is the QueueViewModel.
public partial class FooterBar : UserControl
{
    public FooterBar()
    {
        InitializeComponent();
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
