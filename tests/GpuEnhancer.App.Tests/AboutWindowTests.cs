using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GpuEnhancer.App.Localization;
using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The About window: version, NVIDIA attribution, and licence buttons that follow the files next to the program.
public sealed class AboutWindowTests
{
    [Theory]
    [InlineData(AppLanguage.Es)]
    [InlineData(AppLanguage.En)]
    [InlineData(AppLanguage.PtBr)]
    public void Shows_version_and_nvidia_attribution(AppLanguage language)
    {
        StaHost.Run(() =>
        {
            // Closing the only open window must not end the shared test application.
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Loc.Use(new Localizer(language));
            var window = new AboutWindow();
            try
            {
                window.Show();
                window.UpdateLayout();

                var texts = Descendants<TextBlock>(window).Select(t => t.Text).ToList();
                Assert.Contains(texts, t => t == Localizer.GetFor(language, "About_Nvidia"));
                Assert.Contains(texts, t => t.Contains(typeof(AboutWindow).Assembly.GetName().Version!.ToString(3), StringComparison.Ordinal));
                Assert.Equal(Localizer.GetFor(language, "About_Title"), window.Title);

                // In the test output folder there are no licence files: the buttons are off and the note says why.
                var buttons = Descendants<Button>(window).ToList();
                Assert.False(buttons.Single(b => b.Name == "OpenLicensesButton").IsEnabled);
                Assert.False(buttons.Single(b => b.Name == "OpenNvidiaButton").IsEnabled);
                Assert.Equal(Visibility.Visible, Descendants<TextBlock>(window).Single(t => t.Name == "FilesMissingText").Visibility);

                string? dir = Environment.GetEnvironmentVariable("GPUENH_ABOUT_PNG");
                if (!string.IsNullOrEmpty(dir))
                {
                    var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    // The content over a dark fill: the theme draws the window background outside the content.
                    var content = (FrameworkElement)window.Content;
                    var drawing = new DrawingVisual();
                    using (DrawingContext dc = drawing.RenderOpen())
                    {
                        var area = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
                        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), null, area);
                        dc.DrawRectangle(new VisualBrush(content), null, area);
                    }
                    bitmap.Render(drawing);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(dir, $"about-{language}.png"));
                    encoder.Save(file);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
            }
            foreach (T inner in Descendants<T>(child))
            {
                yield return inner;
            }
        }
    }
}
