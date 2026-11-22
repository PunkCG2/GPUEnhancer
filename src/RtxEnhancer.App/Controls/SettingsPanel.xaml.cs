using System.Windows;
using System.Windows.Controls;
using RtxEnhancer.App.Logic;

namespace RtxEnhancer.App.Controls;

// The settings of the selected row. The DataContext is the QueueViewModel; the row is its Selected item.
public partial class SettingsPanel : UserControl
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(LayoutMode), typeof(SettingsPanel), new PropertyMetadata(LayoutMode.Landscape));

    public SettingsPanel()
    {
        InitializeComponent();

        // The names of the shared export controls live in that control's own name scope. They are also registered
        // here, so the panel's FindName keeps finding them as before.
        RegisterName("VideoQualitySlider", VideoExport.VideoQualitySlider);
        RegisterName("AudioCombo", VideoExport.AudioCombo);
        RegisterName("AudioBitrateCombo", VideoExport.AudioBitrateCombo);
    }

    // Set by the window; the columns follow it in XAML.
    public LayoutMode Mode
    {
        get => (LayoutMode)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }
}
