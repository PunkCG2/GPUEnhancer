using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.Controls;

// Before and after: the original on the left of a draggable divider, the result on the right, both at the same size.
// Images: zoom (fit, 100 %, 200 %) and pan. Videos: the two preview clips play together in a loop; without a preview,
// one frame at the cursor is shown.
public partial class CompareView : UserControl
{
    public static readonly DependencyProperty MediaProperty = DependencyProperty.Register(
        nameof(Media), typeof(MediaInfo), typeof(CompareView), new PropertyMetadata(null, OnInputChanged));

    public static readonly DependencyProperty PreviewProperty = DependencyProperty.Register(
        nameof(Preview), typeof(PreviewResult), typeof(CompareView), new PropertyMetadata(null, OnInputChanged));

    public static readonly DependencyProperty DividerPositionProperty = DependencyProperty.Register(
        nameof(DividerPosition), typeof(double), typeof(CompareView),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnLayoutInput));

    public static readonly DependencyProperty CursorSecondsProperty = DependencyProperty.Register(
        nameof(CursorSeconds), typeof(double), typeof(CompareView), new PropertyMetadata(0.0, OnCursorChanged));

    private enum Zoom { Fit, Hundred, Double }

    private Zoom _zoom = Zoom.Fit;
    private Point _pan;
    private Point _lastMouse;
    private bool _panning;
    private bool _draggingDivider;
    private int _frameVersion;
    private bool _processedOpened;
    private bool _originalOpened;

    // More than two frames at 30 fps is visible in a side-by-side comparison.
    private static readonly TimeSpan SyncTolerance = TimeSpan.FromMilliseconds(70);
    private readonly System.Windows.Threading.DispatcherTimer _syncTimer;

    public CompareView()
    {
        InitializeComponent();
        _syncTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _syncTimer.Tick += Sync_Tick;
        Unloaded += (_, _) => _syncTimer.Stop();
    }

    public MediaInfo? Media
    {
        get => (MediaInfo?)GetValue(MediaProperty);
        set => SetValue(MediaProperty, value);
    }

    public PreviewResult? Preview
    {
        get => (PreviewResult?)GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    // 0 = all of the original, 1 = all of the result.
    public double DividerPosition
    {
        get => (double)GetValue(DividerPositionProperty);
        set => SetValue(DividerPositionProperty, value);
    }

    public double CursorSeconds
    {
        get => (double)GetValue(CursorSecondsProperty);
        set => SetValue(CursorSecondsProperty, value);
    }

    // Gives a PNG of the video frame at a time, used before a preview exists. Set by the window.
    public Func<string, TimeSpan, Task<string>>? FrameProvider { get; set; }

    private static void OnInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CompareView)d).RefreshContent();

    private static void OnLayoutInput(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CompareView)d).Layout();

    private static void OnCursorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (CompareView)d;
        if (view.Media is { Kind: MediaKind.Video } && view.Preview is null)
        {
            view.RequestFrame();
        }
    }

    // ---------- Content ----------

    private void RefreshContent()
    {
        MediaInfo? media = Media;
        PreviewResult? preview = Preview;
        ZoomBar.Visibility = media?.Kind == MediaKind.Image ? Visibility.Visible : Visibility.Collapsed;
        if (media is null)
        {
            ProcessedImage.Source = null;
            OriginalImage.Source = null;
            StopVideos();
            return;
        }

        // Media and Preview change one after the other when another row is selected: for a moment the preview may
        // still be the one of the previous row, of the other kind. A preview of the other kind is ignored.
        if (preview is not null && preview.IsVideo != (media.Kind == MediaKind.Video))
        {
            preview = null;
        }

        if (media.Kind == MediaKind.Image)
        {
            ShowVideos(false);
            StopVideos();
            ProcessedImage.Source = Load(preview?.ProcessedPath ?? media.Path);
            OriginalImage.Source = Load(preview?.OriginalPath ?? media.Path);
        }
        else if (preview is not null)
        {
            ShowVideos(true);
            LoadVideo(preview);
        }
        else
        {
            // No preview yet: one frame at the cursor, on both sides.
            ShowVideos(false);
            StopVideos();
            RequestFrame();
        }
        Layout();
    }

    private void ShowVideos(bool videos)
    {
        ProcessedImage.Visibility = videos ? Visibility.Collapsed : Visibility.Visible;
        OriginalClip.Visibility = videos ? Visibility.Collapsed : Visibility.Visible;
        ProcessedVideo.Visibility = videos ? Visibility.Visible : Visibility.Collapsed;
        VideoOriginalClip.Visibility = videos ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadVideo(PreviewResult preview)
    {
        _processedOpened = false;
        _originalOpened = false;
        ProcessedVideo.Source = new Uri(preview.ProcessedPath);
        OriginalVideo.Source = new Uri(preview.OriginalPath);
        // Paused, not playing: each clip opens at its own pace, and neither may run before the other is ready.
        ProcessedVideo.Pause();
        OriginalVideo.Pause();
    }

    private void StopVideos()
    {
        _syncTimer.Stop();
        ProcessedVideo.Stop();
        OriginalVideo.Stop();
        ProcessedVideo.Source = null;
        OriginalVideo.Source = null;
    }

    // Both clips start together and loop together: when either one ends, both go back to the start.
    private void Video_MediaOpened(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, ProcessedVideo)) _processedOpened = true;
        if (ReferenceEquals(sender, OriginalVideo)) _originalOpened = true;
        if (_processedOpened && _originalOpened)
        {
            StartTogether();
        }
    }

    private void Video_MediaEnded(object sender, RoutedEventArgs e) => StartTogether();

    // Both clips go to the start and are told to play one right after the other.
    private void StartTogether()
    {
        ProcessedVideo.Pause();
        OriginalVideo.Pause();
        ProcessedVideo.Position = TimeSpan.Zero;
        OriginalVideo.Position = TimeSpan.Zero;
        ProcessedVideo.Play();
        OriginalVideo.Play();
        _syncTimer.Start();
    }

    // While the clips play, the original follows the processed one: when they drift apart by more than the
    // tolerance, the original jumps to the position of the processed clip.
    private void Sync_Tick(object? sender, EventArgs e)
    {
        if (!_processedOpened || !_originalOpened)
        {
            return;
        }
        TimeSpan target = ProcessedVideo.Position;
        if ((OriginalVideo.Position - target).Duration() > SyncTolerance)
        {
            OriginalVideo.Position = target;
        }
    }

    private async void RequestFrame()
    {
        int version = unchecked(++_frameVersion);
        try
        {
            // Waits a moment so that a drag on the timeline does not start one extraction per pixel.
            await Task.Delay(250).ConfigureAwait(true);
            MediaInfo? media = Media;
            Func<string, TimeSpan, Task<string>>? provider = FrameProvider;
            if (version != _frameVersion || media is not { Kind: MediaKind.Video } || Preview is not null || provider is null)
            {
                return;
            }

            string png = await provider(media.Path, TimeSpan.FromSeconds(CursorSeconds)).ConfigureAwait(true);
            if (version != _frameVersion || Media != media || Preview is not null)
            {
                return;
            }
            BitmapImage? frame = Load(png);
            ProcessedImage.Source = frame;
            OriginalImage.Source = frame;
            Layout();
        }
        catch (Exception)
        {
            // The frame is a convenience: the previous one stays when it cannot be read.
        }
    }

    // The picture of a file, or null when Windows cannot read it (a missing file, or a format without a decoder
    // installed). A picture that cannot be shown must not close the program.
    private static BitmapImage? Load(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.IOException or UnauthorizedAccessException
                                       or ArgumentException or UriFormatException
                                       or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return null;
        }
    }

    // ---------- Layout ----------

    private void Layout()
    {
        MediaInfo? media = Media;
        if (media is null)
        {
            return;
        }
        double viewW = Viewport.ActualWidth;
        double viewH = Viewport.ActualHeight;
        if (viewW <= 0 || viewH <= 0)
        {
            return;
        }

        (double naturalW, double naturalH) = Natural(media);
        double scale = media.Kind == MediaKind.Image
            ? _zoom switch
            {
                Zoom.Hundred => 1,
                Zoom.Double => 2,
                _ => Math.Min(viewW / naturalW, viewH / naturalH),
            }
            : Math.Min(viewW / naturalW, viewH / naturalH);

        if (media.Kind != MediaKind.Image || _zoom == Zoom.Fit)
        {
            _pan = new Point(0, 0);
        }

        double contentW = naturalW * scale;
        double contentH = naturalH * scale;
        double left = (viewW - contentW) / 2 + _pan.X;
        double top = (viewH - contentH) / 2 + _pan.Y;

        ContentHost.Width = contentW;
        ContentHost.Height = contentH;
        ContentHost.Margin = new Thickness(left, top, 0, 0);

        double divider = Math.Clamp(DividerPosition, 0, 1);
        double split = divider * contentW;
        OriginalClip.Width = split;
        VideoOriginalClip.Width = split;
        OriginalImage.Width = contentW;
        OriginalImage.Height = contentH;
        OriginalVideo.Width = contentW;
        OriginalVideo.Height = contentH;

        DividerHandle.Margin = new Thickness(left + split - DividerHandle.Width / 2, 0, 0, 0);
    }

    // Size the two sides are shown at: the result's pixels for images, the source's displayed size for videos.
    private (double Width, double Height) Natural(MediaInfo media)
    {
        if (media.Kind == MediaKind.Image && ProcessedImage.Source is BitmapSource bitmap)
        {
            return (bitmap.PixelWidth, bitmap.PixelHeight);
        }
        return (Math.Max(1, media.Width), Math.Max(1, media.Height));
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => Layout();

    // ---------- Divider and pan ----------

    private void Divider_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _draggingDivider = true;
        Viewport.CaptureMouse();
        e.Handled = true;
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Media?.Kind != MediaKind.Image || _zoom == Zoom.Fit)
        {
            return;
        }
        _panning = true;
        _lastMouse = e.GetPosition(Viewport);
        Viewport.CaptureMouse();
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingDivider)
        {
            double contentW = ContentHost.Width;
            if (contentW <= 0)
            {
                return;
            }
            double x = e.GetPosition(Viewport).X;
            DividerPosition = Math.Clamp((x - ContentHost.Margin.Left) / contentW, 0, 1);
            return;
        }
        if (_panning)
        {
            Point now = e.GetPosition(Viewport);
            _pan = new Point(_pan.X + now.X - _lastMouse.X, _pan.Y + now.Y - _lastMouse.Y);
            _lastMouse = now;
            Layout();
        }
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggingDivider = false;
        _panning = false;
        Viewport.ReleaseMouseCapture();
    }

    // ---------- Zoom ----------

    private void Zoom_Fit_Click(object sender, RoutedEventArgs e) => SetZoom(Zoom.Fit);

    private void Zoom_100_Click(object sender, RoutedEventArgs e) => SetZoom(Zoom.Hundred);

    private void Zoom_200_Click(object sender, RoutedEventArgs e) => SetZoom(Zoom.Double);

    private void SetZoom(Zoom zoom)
    {
        _zoom = zoom;
        _pan = new Point(0, 0);
        Layout();
    }
}
