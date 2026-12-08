using System.Windows.Controls;

namespace GpuEnhancer.App.Controls;

// The panel shown over the whole window while ffmpeg is downloaded. The DataContext is the DownloadViewModel of the queue.
public partial class DownloadPanel : UserControl
{
    public DownloadPanel()
    {
        InitializeComponent();
    }
}
