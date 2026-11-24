using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RtxEnhancer.App.Controls;
using RtxEnhancer.App.Localization;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using RtxEnhancer.App.ViewModels;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The export controls of the settings panel: the quality sliders, the audio selectors and the lossless box. The window
// is shown off screen on the STA thread (see LayoutPlacementTests); the fake service runs the queue.
public sealed class ExportControlsTests
{
    private const double Width = 1280;
    private const double Height = 760;

    [Fact]
    public void Video_row_shows_quality_and_audio_and_no_image_controls()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Clip);
            queue.Selected = queue.Items[0];
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel panel = Settings(window);

            Assert.True(Find<Slider>(panel, "VideoQualitySlider").IsVisible);
            Assert.True(Find<ComboBox>(panel, "AudioCombo").IsVisible);
            Assert.False(Find<Slider>(panel, "ImageQualitySlider").IsVisible);
            Assert.False(Find<CheckBox>(panel, "LosslessCheck").IsVisible);
        });
    }

    [Fact]
    public void Webp_row_shows_lossless_and_ticking_it_hides_the_slider()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Photo);
            QueueItemViewModel photo = queue.Items[0];
            queue.Selected = photo;
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel panel = Settings(window);
            CheckBox lossless = Find<CheckBox>(panel, "LosslessCheck");
            Slider slider = Find<Slider>(panel, "ImageQualitySlider");

            // A PNG picture has neither the box nor the slider.
            Assert.False(lossless.IsVisible);
            Assert.False(slider.IsVisible);

            photo.SelectedFormat = photo.FormatOptions.Single(o => o.Value == ImageFormatChoice.WebP);
            LayoutPlacementTests.PumpUntil(() => lossless.IsVisible, "casilla sin pérdida");
            Assert.True(slider.IsVisible);

            lossless.IsChecked = true;
            LayoutPlacementTests.PumpUntil(() => !slider.IsVisible, "deslizador oculto");
            Assert.True(photo.Lossless);
            Assert.True(lossless.IsVisible);
        });
    }

    [Fact]
    public void Sliders_move_in_tens()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Clip, Samples.Jpeg);
            QueueItemViewModel clip = queue.Items[0];
            QueueItemViewModel jpeg = queue.Items[1];
            queue.Selected = clip;
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel panel = Settings(window);

            Slider video = Find<Slider>(panel, "VideoQualitySlider");
            Assert.Equal(10, video.Minimum);
            Assert.Equal(100, video.Maximum);
            Assert.Equal(10, video.TickFrequency);
            Assert.True(video.IsSnapToTickEnabled);
            video.Value = 47;
            Assert.Equal(50, clip.Export.EncodeQuality);

            queue.Selected = jpeg;
            Slider image = Find<Slider>(panel, "ImageQualitySlider");
            Assert.Equal(10, image.Minimum);
            Assert.Equal(100, image.Maximum);
            Assert.Equal(10, image.TickFrequency);
            LayoutPlacementTests.PumpUntil(() => image.IsVisible, "deslizador de imagen");
            image.Value = 47;
            Assert.Equal(50, jpeg.ImageQuality);
        });
    }

    [Fact]
    public void Slider_appears_with_mixed_and_moves_in_tens()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Photo);
            QueueItemViewModel photo = queue.Items[0];
            queue.Selected = photo;
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel panel = Settings(window);
            Slider intensity = Find<Slider>(panel, "MixIntensitySlider");
            Assert.False(intensity.IsVisible);

            photo.SelectedMethod = Pick.Method(photo, MethodChoice.Mixed);
            LayoutPlacementTests.PumpUntil(() => intensity.IsVisible, "deslizador de intensidad");
            Assert.Equal(10, intensity.Minimum);
            Assert.Equal(90, intensity.Maximum);
            Assert.Equal(10, intensity.TickFrequency);
            Assert.True(intensity.IsSnapToTickEnabled);
            Assert.Equal(50, intensity.Value);

            intensity.Value = 27;
            Assert.Equal(30, photo.MixIntensity);
            intensity.Value = 83;
            Assert.Equal(80, photo.MixIntensity);
        });
    }

    [Fact]
    public void Ticking_hdr_shows_the_four_sliders_and_the_note()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Clip);
            QueueItemViewModel clip = queue.Items[0];
            queue.Selected = clip;
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel panel = Settings(window);
            CheckBox hdr = Find<CheckBox>(panel, "HdrCheck");
            TextBlock note = Find<TextBlock>(panel, "HdrPreviewNote");
            Slider contrast = Find<Slider>(panel, "HdrContrastSlider");
            Slider saturation = Find<Slider>(panel, "HdrSaturationSlider");
            Slider middleGray = Find<Slider>(panel, "HdrMiddleGraySlider");
            Slider maxNits = Find<Slider>(panel, "HdrMaxNitsSlider");

            Assert.True(hdr.IsEnabled);
            Assert.False(contrast.IsVisible);
            Assert.False(note.IsVisible);

            hdr.IsChecked = true;
            LayoutPlacementTests.PumpUntil(() => contrast.IsVisible, "deslizadores de HDR");
            Assert.True(saturation.IsVisible);
            Assert.True(middleGray.IsVisible);
            Assert.True(maxNits.IsVisible);
            Assert.True(note.IsVisible);
            Assert.True(clip.Hdr);

            Assert.Equal(0, contrast.Minimum);
            Assert.Equal(200, contrast.Maximum);
            Assert.Equal(10, contrast.TickFrequency);
            Assert.Equal(10, middleGray.Minimum);
            Assert.Equal(100, middleGray.Maximum);
            Assert.Equal(400, maxNits.Minimum);
            Assert.Equal(2000, maxNits.Maximum);
            Assert.Equal(100, maxNits.TickFrequency);
            Assert.True(maxNits.IsSnapToTickEnabled);

            maxNits.Value = 1730;
            Assert.Equal(1700, clip.HdrMaxNits);
        });
    }

    // Every text of the new controls comes from the catalogue: their captions and automation names are bindings.
    [Fact]
    public void No_literal_text_in_the_new_controls()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Clip);
            queue.Selected = queue.Items[0];
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel panel = Settings(window);

            foreach (string name in new[] { "VideoQualitySlider", "AudioCombo", "AudioBitrateCombo", "ImageQualitySlider", "LosslessCheck", "MixIntensitySlider",
                                       "HdrCheck", "HdrContrastSlider", "HdrSaturationSlider", "HdrMiddleGraySlider", "HdrMaxNitsSlider" })
            {
                FrameworkElement control = Find<FrameworkElement>(panel, name);
                Assert.True(BindingOperations.IsDataBound(control, AutomationProperties.NameProperty), $"{name}: AutomationProperties.Name");
            }
            Assert.True(BindingOperations.IsDataBound(Find<CheckBox>(panel, "LosslessCheck"), ContentControl.ContentProperty));

            // The titles are text blocks declared in the panel (their parent is a panel, not a template's presenter):
            // none of them has a fixed text. Icon glyphs (Segoe Fluent Icons, private-use characters) are not text.
            var literal = Descendants(panel).OfType<TextBlock>()
                .Where(text => text.Parent is Panel && text.Text.Any(char.IsLetterOrDigit)
                               && !BindingOperations.IsDataBound(text, TextBlock.TextProperty))
                .Select(text => text.Text)
                .ToArray();
            Assert.True(literal.Length == 0, "Texto literal: " + string.Join(" | ", literal));
        });
    }

    // Icon-only or unlabeled controls read their accessible name aloud: each one of these has a name that is the text
    // of its tooltip or its title, not an ellipsis or an empty string.
    [Fact]
    public void Controls_without_visible_text_have_an_accessible_name()
    {
        StaHost.Run(() =>
        {
            QueueViewModel queue = NewQueue(Samples.Clip);
            queue.Selected = queue.Items[0];
            MainWindow window = LayoutPlacementTests.Open(queue, Width, Height, LayoutMode.Landscape);
            SettingsPanel settings = Settings(window);

            Assert.Equal(Loc.Localizer["Preview_TimelineName"],
                System.Windows.Automation.AutomationProperties.GetName(LayoutPlacementTests.Panel<PreviewPanel>(window).TimelineSlider));
            Assert.Equal(Loc.Localizer["Footer_BrowseTip"],
                System.Windows.Automation.AutomationProperties.GetName(LayoutPlacementTests.Panel<FooterBar>(window).BrowseButton));
            Assert.Equal(Loc.Localizer["Settings_WidthTip"],
                System.Windows.Automation.AutomationProperties.GetName(Find<TextBox>(settings, "WidthBox")));
            Assert.Equal(Loc.Localizer["Settings_HeightTip"],
                System.Windows.Automation.AutomationProperties.GetName(Find<TextBox>(settings, "HeightBox")));
            Assert.Equal(Loc.Localizer["Settings_Codec"],
                System.Windows.Automation.AutomationProperties.GetName(
                    (ComboBox)Descendants(settings).OfType<VideoExportControls>().Single().FindName("CodecCombo")));
        });
    }

    // ---------- helpers ----------

    // A queue on this thread with the given files, each probed before the window is opened.
    private static QueueViewModel NewQueue(params string[] paths)
    {
        var queue = new QueueViewModel(Samples.NewFake(), new FakeOutputPlanner(), new FakeSettingsStore(),
            new FakeShell(), TimeSpan.FromMilliseconds(10));
        _ = queue.InitializeAsync();
        _ = queue.AddAsync(paths);
        LayoutPlacementTests.PumpUntil(() => queue.IsReady && queue.Items.Count == paths.Length
                                             && queue.Items.All(i => i.State != QueueItemState.Probing), "cola lista");
        return queue;
    }

    private static SettingsPanel Settings(MainWindow window) =>
        Descendants(window).OfType<SettingsPanel>().Single();

    private static T Find<T>(SettingsPanel panel, string name) where T : class =>
        panel.FindName(name) as T ?? throw new InvalidOperationException($"Sin control {name}.");

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject grandchild in Descendants(child))
            {
                yield return grandchild;
            }
        }
    }
}
