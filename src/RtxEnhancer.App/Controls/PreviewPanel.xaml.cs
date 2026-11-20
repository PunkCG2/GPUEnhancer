using System.Windows.Controls;

namespace RtxEnhancer.App.Controls;

// The preview of the selected row: before and after, the video timeline and the preview button.
// The DataContext is the QueueViewModel.
public partial class PreviewPanel : UserControl
{
    public PreviewPanel()
    {
        InitializeComponent();
    }

    // Reads one frame of a video for the comparison before any preview exists.
    public Func<string, TimeSpan, Task<string>>? FrameProvider
    {
        get => Compare.FrameProvider;
        set => Compare.FrameProvider = value;
    }
}
