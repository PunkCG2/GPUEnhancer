using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;

namespace RtxEnhancer.App;

// Code-behind only for what the view model cannot do: drag and drop, the file dialogs and closing.
// Everything else is bound to MainViewModel.
public partial class MainWindow : Window
{
    private const string OpenFilter =
        "Imágenes y videos|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv|Todos los archivos|*.*";

    private readonly MainViewModel _viewModel;
    private bool _disposing;
    private bool _closed;

    public MainWindow(MainViewModel viewModel, EnhancerService service)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        ((UiCommands)Resources["Commands"]).Attach(viewModel);
        Compare.FrameProvider = (path, time) => service.ExtractFrameAsync(path, time, CancellationToken.None);
    }

    // ---------- Drag and drop: any file, anywhere in the window ----------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasFiles(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!HasFiles(e))
        {
            return;
        }
        string[] files = (string[])e.Data.GetData(DataFormats.FileDrop)!;
        _ = _viewModel.OpenAsync(files[0]);
        e.Handled = true;
    }

    private static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop);

    // ---------- File dialogs ----------

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Abrir imagen o video",
            Filter = OpenFilter,
        };
        if (dialog.ShowDialog(this) == true)
        {
            await _viewModel.OpenAsync(dialog.FileName);
        }
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        string current = _viewModel.OutputPath;
        var dialog = new SaveFileDialog
        {
            Title = "Guardar como",
            Filter = _viewModel.IsVideo
                ? "Video MP4|*.mp4"
                : "Imagen PNG|*.png|Imagen JPG|*.jpg|Imagen WebP|*.webp",
            AddExtension = true,
            OverwritePrompt = false,   // the view model asks for the confirmation itself
            FileName = Path.GetFileName(current),
        };
        if (Path.GetDirectoryName(current) is { Length: > 0 } folder && Directory.Exists(folder))
        {
            dialog.InitialDirectory = folder;
        }
        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.OutputPath = dialog.FileName;
        }
    }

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
        await _viewModel.DisposeAsync();
        _closed = true;
        // Posted: closing from inside the Closing event is refused when the disposal has already finished.
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }
}
