using System.Windows.Controls;

namespace RtxEnhancer.App.Controls;

// The panel shown over the whole window while ffmpeg is downloaded. The DataContext is the DownloadViewModel of the queue.
public partial class DownloadPanel : UserControl
{
    public DownloadPanel()
    {
        InitializeComponent();
    }
}
