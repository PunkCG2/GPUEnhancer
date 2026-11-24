using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RtxEnhancer.App.Services;

namespace RtxEnhancer.App.Controls;

// Before and after: the original on the left of a draggable divider, the result on the right, both at the same size.
// Images: zoom (fit, 100 %, 200 %) and pan. Videos: one preview clip holds both halves side by side and one player
// loops it, so the two halves cannot drift apart; without a preview, one frame at the cursor is shown.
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

    // Read-only: only the view sets them, from the player state.
    private static readonly DependencyPropertyKey IsPlayingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsPlaying), typeof(bool), typeof(CompareView), new PropertyMetadata(false));

    public static readonly DependencyProperty IsPlayingProperty = IsPlayingPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey CanPausePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(CanPause), typeof(bool), typeof(CompareView), new PropertyMetadata(false));

    public static readonly DependencyProperty CanPauseProperty = CanPausePropertyKey.DependencyProperty;

    private enum Zoom { Fit, Hundred, Double }

    private Zoom _zoom = Zoom.Fit;
    private Point _pan;
    private Point _lastMouse;
    private bool _panning;
    private bool _draggingDivider;
    private int _frameVersion;

    // The two image paths on screen, so that a refresh with the same paths does not decode them again. The version
    // drops a load that a newer one or a video has overtaken.
    private string? _loadedOriginal;
    private string? _loadedProcessed;
    private int _imageVersion;

    // Test hooks: the decodes started so far, and the last image load.
    private int _decodeCount;
    private Task _imageLoad = Task.CompletedTask;

    // Where the left button went down on the picture, to tell a click from a drag.
    private bool _pressed;
    private Point _pressedAt;

    // True when the clip must play again once the view is shown: it was playing when the view was hidden, or it was
    // loaded while hidden.
    private bool _resumeOnShow;

    // One player for the side-by-side clip: both halves are shown from the same frames, so they stay in step.
    private readonly MediaPlayer _player;

    public CompareView()
    {
        InitializeComponent();
        IsVisibleChanged += OnViewVisibleChanged;
        // The capture can be lost before the button is released: the drag ends with it.
        Viewport.LostMouseCapture += Viewport_LostMouseCapture;
        _player = new MediaPlayer { IsMuted = true };
        // The clip loops: when it ends, it goes back to the start and plays again.
        // A paused clip does not play on: it waits at the start until it is played again.
        _player.MediaEnded += (_, _) =>
        {
            _player.Position = TimeSpan.Zero;
            if (IsPlaying)
            {
                _player.Play();
            }
        };

        // A player that is left open keeps its file and its decoder: it is closed when the view goes.
        Unloaded += (_, _) => StopVideos();

        // The left half of the clip is the original, the right half is the result.
        var drawing = new VideoDrawing { Player = _player, Rect = new Rect(0, 0, 2, 1) };
        OriginalVideo.Fill = new DrawingBrush(drawing)
        {
            Viewbox = new Rect(0, 0, 0.5, 1), ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill,
        };
        ProcessedVideo.Fill = new DrawingBrush(drawing)
        {
            Viewbox = new Rect(0.5, 0, 0.5, 1), ViewboxUnits = BrushMappingMode.RelativeToBoundingBox, Stretch = Stretch.Fill,
        };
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

    // True while the video preview clip plays.
    public bool IsPlaying => (bool)GetValue(IsPlayingProperty);

    // True while a video preview clip is loaded: only then can it be paused.
    public bool CanPause => (bool)GetValue(CanPauseProperty);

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
            ForgetImages();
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

        // A video preview without its side-by-side clip cannot be played: it counts as no preview.
        if (preview is { IsVideo: true, SideBySidePath: null })
        {
            preview = null;
        }

        if (media.Kind == MediaKind.Image)
        {
            ShowVideos(false);
            StopVideos();
            LoadImages(preview?.OriginalPath ?? media.Path, preview?.ProcessedPath ?? media.Path);
        }
        else if (preview is not null)
        {
            ForgetImages();
            ShowVideos(true);
            LoadVideo(preview);
        }
        else
        {
            // No preview yet: one frame at the cursor, on both sides.
            ForgetImages();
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
        if (preview.SideBySidePath is not { } path)
        {
            StopVideos();
            return;
        }
        _player.Open(new Uri(path));
        // A clip loaded while the view is hidden waits until the view is shown.
        _resumeOnShow = IsLoaded && !IsVisible;
        if (!_resumeOnShow)
        {
            _player.Play();
        }
        SetValue(IsPlayingPropertyKey, !_resumeOnShow);
        SetValue(CanPausePropertyKey, true);
    }

    private void StopVideos()
    {
        _resumeOnShow = false;
        _player.Stop();
        _player.Close();
        SetValue(IsPlayingPropertyKey, false);
        SetValue(CanPausePropertyKey, false);
    }

    // The view is hidden with its tab: the clip pauses, and it plays again when the view is shown, if it was playing.
    private void OnViewVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            if (_resumeOnShow && CanPause)
            {
                _resumeOnShow = false;
                _player.Play();
                SetValue(IsPlayingPropertyKey, true);
            }
            return;
        }

        _resumeOnShow = IsPlaying;
        if (IsPlaying)
        {
            _player.Pause();
            SetValue(IsPlayingPropertyKey, false);
        }
    }

    // Pauses the clip when it plays, plays it when it is paused. Nothing happens without a clip.
    public void TogglePlay()
    {
        if (!CanPause)
        {
            return;
        }

        if (IsPlaying)
        {
            _player.Pause();
            SetValue(IsPlayingPropertyKey, false);
        }
        else
        {
            _player.Play();
            SetValue(IsPlayingPropertyKey, true);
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
            ForgetImages();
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

    // Shows the two image paths. The sides are cleared at once, so the previous row's picture never stays on screen,
    // and the pictures are decoded off the UI thread. A path shared by both sides is decoded once.
    private void LoadImages(string originalPath, string processedPath)
    {
        if (originalPath == _loadedOriginal && processedPath == _loadedProcessed)
        {
            return;
        }
        _loadedOriginal = originalPath;
        _loadedProcessed = processedPath;
        int version = unchecked(++_imageVersion);
        OriginalImage.Source = null;
        ProcessedImage.Source = null;
        _imageLoad = ShowImagesAsync(version, originalPath, processedPath);
    }

    private async Task ShowImagesAsync(int version, string originalPath, string processedPath)
    {
        BitmapImage? original;
        BitmapImage? processed;
        if (originalPath == processedPath)
        {
            original = await Task.Run(() => Load(originalPath)).ConfigureAwait(true);
            processed = original;
        }
        else
        {
            Task<BitmapImage?> originalTask = Task.Run(() => Load(originalPath));
            Task<BitmapImage?> processedTask = Task.Run(() => Load(processedPath));
            original = await originalTask.ConfigureAwait(true);
            processed = await processedTask.ConfigureAwait(true);
        }

        // A newer load, or a video, has taken over the sides meanwhile: this picture is no longer wanted.
        if (version != _imageVersion)
        {
            return;
        }
        OriginalImage.Source = original;
        ProcessedImage.Source = processed;
        Layout();
    }

    // The images on screen are no longer the ones of an image row: the next image row loads its pictures again.
    private void ForgetImages()
    {
        _loadedOriginal = null;
        _loadedProcessed = null;
        _imageVersion = unchecked(_imageVersion + 1);
    }

    // The picture of a file, or null when Windows cannot read it (a missing file, or a format without a decoder
    // installed). A picture that cannot be shown must not close the program. Each call is one decode.
    private BitmapImage? Load(string path)
    {
        Interlocked.Increment(ref _decodeCount);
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
        _pressed = true;
        _pressedAt = e.GetPosition(Viewport);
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
        bool wasDividerDrag = _draggingDivider;
        bool wasClick = _pressed && (e.GetPosition(Viewport) - _pressedAt).Length < 4;
        _pressed = false;
        // Releasing the capture ends the drag: Viewport_LostMouseCapture clears the drag state.
        Viewport.ReleaseMouseCapture();

        // A click on a video toggles play and pause. A divider drag or a pan that moved the pointer is not a click.
        if (wasClick && !wasDividerDrag && Media?.Kind == MediaKind.Video)
        {
            TogglePlay();
        }
    }

    // The capture went elsewhere before the button was released (Alt+Tab, a system dialog): the drag ends here.
    private void Viewport_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _draggingDivider = false;
        _panning = false;
    }

    // Test hooks: whether a divider drag is under way.
    internal bool DraggingDivider => _draggingDivider;

    // Test hooks: the number of picture decodes so far, and the task of the last image load.
    internal int DecodeCount => Volatile.Read(ref _decodeCount);

    internal Task ImageLoad => _imageLoad;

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
