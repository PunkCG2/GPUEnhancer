using System.Windows.Controls;

namespace GpuEnhancer.App.Controls;

// The video export settings shared by the Enhance panel and the Edit tab. The DataContext is the queue row.
public partial class VideoExportControls : UserControl
{
    public VideoExportControls()
    {
        InitializeComponent();
    }
}
