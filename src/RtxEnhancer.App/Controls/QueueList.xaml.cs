using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RtxEnhancer.App.Localization;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App.Controls;

// The queue: the rows (one template per layout mode), the selection and the add/remove buttons.
// The DataContext is the QueueViewModel.
public partial class QueueList : System.Windows.Controls.UserControl
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(LayoutMode), typeof(QueueList), new PropertyMetadata(LayoutMode.Landscape));

    public QueueList()
    {
        InitializeComponent();
    }

    // Set by the window; the row templates follow it in XAML.
    public LayoutMode Mode
    {
        get => (LayoutMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    // Opens the file dialog and adds what the user picks. Called by the "Añadir…" button of the window header.
    public void ShowAddDialog()
    {
        if (DataContext is not QueueViewModel queue)
        {
            return;
        }
        var dialog = new OpenFileDialog
        {
            Title = Loc.Localizer["Queue_AddDialogTitle"],
            Filter = Loc.Localizer["Queue_MediaFileFilter"],
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            _ = queue.AddAsync(dialog.FileNames);
        }
    }
}
