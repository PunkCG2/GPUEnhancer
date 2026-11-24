using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RtxEnhancer.App.Controls;
using RtxEnhancer.App.Localization;
using RtxEnhancer.App.Logic;
using RtxEnhancer.App.Services;
using Xunit;

namespace RtxEnhancer.App.Tests;

// The before-and-after view, on the STA thread. No GPU and no real media: the files named here do not exist, which
// is also what the view meets when a preview file has been removed.
public sealed class CompareViewTests
{
    private static readonly MediaInfo Video = new(MediaKind.Video, @"C:\no-existe\clip.mp4", 640, 360, 1000, "H.264",
        false, 30, false, TimeSpan.FromSeconds(10), 300, "aac");

    private static readonly MediaInfo Image = new(MediaKind.Image, @"C:\no-existe\foto.png", 800, 600, 1000, "PNG",
        false, 0, false, TimeSpan.Zero, 0, null);

    private static readonly PreviewResult VideoPreview = new(@"C:\no-existe\original.mp4", @"C:\no-existe\procesado.mp4",
        true, TimeSpan.Zero, TimeSpan.FromSeconds(5));

    private static readonly PreviewResult ImagePreview = new(@"C:\no-existe\foto.png", @"C:\no-existe\foto-2x.png",
        false, TimeSpan.Zero, TimeSpan.Zero);

    // The view reads its texts from the window localizer.
    private static CompareView NewView()
    {
        Loc.Use(new Localizer(AppLanguage.Es));
        return new CompareView();
    }

    // Selecting another row changes Media first and Preview after it. With a video preview still set, the view tried
    // to open the .mp4 as a picture and the exception closed the program.
    [Fact]
    public void Image_selected_while_a_video_preview_is_still_set_does_not_throw()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Video;
            view.Preview = VideoPreview;

            view.Media = Image;
            view.Preview = null;
        });
    }

    [Fact]
    public void Video_selected_while_an_image_preview_is_still_set_does_not_throw()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Image;
            view.Preview = ImagePreview;

            view.Media = Video;
            view.Preview = null;
        });
    }

    [Fact]
    public void Video_preview_whose_side_by_side_clip_is_missing_does_not_throw()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Video;
            view.Preview = new PreviewResult(@"C:\no-existe\original.mp4", @"C:\no-existe\procesado.mp4", true,
                TimeSpan.Zero, TimeSpan.FromSeconds(5), @"C:\no-existe\lado-a-lado.mp4");
        });
    }

    [Fact]
    public void Picture_that_cannot_be_read_does_not_throw()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Image;
            view.Preview = ImagePreview;
            view.Media = null;
        });
    }

    private static PreviewResult SideBySideVideoPreview() => new(@"C:\no-existe\original.mp4", @"C:\no-existe\procesado.mp4",
        true, TimeSpan.Zero, TimeSpan.FromSeconds(5), @"C:\no-existe\lado-a-lado.mp4");

    [Fact]
    public void Without_media_nothing_can_be_paused_and_toggle_does_nothing()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();

            Assert.False(view.CanPause);
            view.TogglePlay();
            Assert.False(view.IsPlaying);
        });
    }

    [Fact]
    public void Video_preview_starts_playing_and_toggles_between_paused_and_playing()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Video;
            view.Preview = SideBySideVideoPreview();

            Assert.True(view.CanPause);
            Assert.True(view.IsPlaying);

            view.TogglePlay();
            Assert.False(view.IsPlaying);

            view.TogglePlay();
            Assert.True(view.IsPlaying);
        });
    }

    [Fact]
    public void Removing_the_preview_stops_and_disables_pause()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Video;
            view.Preview = SideBySideVideoPreview();

            view.Preview = null;

            Assert.False(view.CanPause);
            Assert.False(view.IsPlaying);
        });
    }

    // Leaving the Edit tab collapses the Enhance panels: the clip pauses, and it plays again when the tab is shown.
    // The view is shown in a window: a visibility change is only seen by an element that is in a visual tree.
    [Fact]
    public void Hidden_view_pauses_its_clip_and_plays_again_when_shown()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Video;
            view.Preview = SideBySideVideoPreview();
            Assert.True(view.IsPlaying);
            new Window { Content = view, Width = 800, Height = 600, Left = -20000, Top = -20000, ShowInTaskbar = false }.Show();

            view.Visibility = Visibility.Collapsed;
            Assert.False(view.IsPlaying);

            view.Visibility = Visibility.Visible;
            Assert.True(view.IsPlaying);
        });
    }

    // A clip the user paused stays paused when the view is hidden and shown again.
    [Fact]
    public void Clip_paused_by_the_user_stays_paused_after_a_hide()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Video;
            view.Preview = SideBySideVideoPreview();
            view.TogglePlay();
            new Window { Content = view, Width = 800, Height = 600, Left = -20000, Top = -20000, ShowInTaskbar = false }.Show();

            view.Visibility = Visibility.Collapsed;
            view.Visibility = Visibility.Visible;

            Assert.False(view.IsPlaying);
        });
    }

    // A divider drag ends when the capture is lost (Alt+Tab, a system dialog): the next move must not drag it.
    [Fact]
    public void Losing_the_mouse_capture_ends_a_divider_drag()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            view.Media = Image;
            view.Preview = ImagePreview;

            view.DividerHandle.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonDownEvent,
            });
            Assert.True(view.DraggingDivider);

            view.Viewport.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0)
            {
                RoutedEvent = UIElement.LostMouseCaptureEvent,
            });

            Assert.False(view.DraggingDivider);
        });
    }

    // A real 4 by 4 PNG, so that both sides decode to a bitmap.
    private static string WritePng()
    {
        string path = Path.Combine(Path.GetTempPath(), $"compare-{Guid.NewGuid():N}.png");
        var bitmap = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 16);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (FileStream stream = File.Create(path))
        {
            encoder.Save(stream);
        }
        return path;
    }

    // An image row without a preview: both sides show the same file, so it is decoded once and both get that bitmap.
    [Fact]
    public void Image_row_without_preview_decodes_the_file_once_for_both_sides()
    {
        StaHost.Run(() =>
        {
            string path = WritePng();
            try
            {
                CompareView view = NewView();
                view.Media = new MediaInfo(MediaKind.Image, path, 4, 4, 1000, "PNG", false, 0, false, TimeSpan.Zero, 0, null);

                LayoutPlacementTests.PumpUntil(() => view.ImageLoad.IsCompleted, "la imagen");

                Assert.Equal(1, view.DecodeCount);
                Assert.NotNull(view.OriginalImage.Source);
                Assert.Same(view.OriginalImage.Source, view.ProcessedImage.Source);
            }
            finally
            {
                File.Delete(path);
            }
        });
    }

    // Refreshing with the same paths (another MediaInfo object, another preview object) does not decode again.
    [Fact]
    public void Refresh_with_the_same_image_paths_does_not_decode_again()
    {
        StaHost.Run(() =>
        {
            CompareView view = NewView();
            // The preview first: with Media still empty nothing loads, then the row loads its two different files.
            view.Preview = ImagePreview;
            view.Media = Image;
            LayoutPlacementTests.PumpUntil(() => view.ImageLoad.IsCompleted, "la imagen");
            Assert.Equal(2, view.DecodeCount);
            Task loaded = view.ImageLoad;

            view.Media = new MediaInfo(MediaKind.Image, Image.Path, 800, 600, 2000, "PNG", false, 0, false, TimeSpan.Zero, 0, null);
            view.Preview = new PreviewResult(ImagePreview.OriginalPath, ImagePreview.ProcessedPath, false, TimeSpan.Zero, TimeSpan.Zero);

            Assert.Same(loaded, view.ImageLoad);
            Assert.Equal(2, view.DecodeCount);
        });
    }

    // The processed preview of the same picture arrives: the original side keeps its picture meanwhile (no blank
    // frame), and the processed side shows the new result once it is decoded.
    [Fact]
    public void Processed_preview_of_the_same_picture_does_not_blank_the_original_side()
    {
        StaHost.Run(() =>
        {
            string path = WritePng();
            string processedPath = WritePng();
            try
            {
                CompareView view = NewView();
                view.Media = new MediaInfo(MediaKind.Image, path, 4, 4, 1000, "PNG", false, 0, false, TimeSpan.Zero, 0, null);
                LayoutPlacementTests.PumpUntil(() => view.ImageLoad.IsCompleted, "la imagen");
                ImageSource before = view.ProcessedImage.Source;
                Assert.NotNull(before);

                view.Preview = new PreviewResult(path, processedPath, false, TimeSpan.Zero, TimeSpan.Zero);

                Assert.NotNull(view.OriginalImage.Source);
                LayoutPlacementTests.PumpUntil(() => view.ImageLoad.IsCompleted, "la vista previa");
                Assert.NotNull(view.OriginalImage.Source);
                Assert.NotSame(before, view.ProcessedImage.Source);
                Assert.NotNull(view.ProcessedImage.Source);
            }
            finally
            {
                File.Delete(path);
                File.Delete(processedPath);
            }
        });
    }
}
