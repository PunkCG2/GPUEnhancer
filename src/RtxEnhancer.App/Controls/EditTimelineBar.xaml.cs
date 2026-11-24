using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RtxEnhancer.App.Logic;

namespace RtxEnhancer.App.Controls;

// The editor timeline: the visible range, the cursor, the in and out marks and the slow-motion bands.
// Times are in seconds. The cursor and the marks are dragged with the mouse; a press on empty space moves the cursor.
// Every drag goes through DragCursor or DragMark, which the mouse handlers call too.
public partial class EditTimelineBar : UserControl
{
    public static readonly DependencyProperty RangeStartProperty = DependencyProperty.Register(
        nameof(RangeStart), typeof(double), typeof(EditTimelineBar), new PropertyMetadata(0.0, OnDisplayChanged));

    public static readonly DependencyProperty RangeEndProperty = DependencyProperty.Register(
        nameof(RangeEnd), typeof(double), typeof(EditTimelineBar), new PropertyMetadata(0.0, OnDisplayChanged));

    // Named CursorSeconds: a dependency property called Cursor would hide FrameworkElement.Cursor.
    public static readonly DependencyProperty CursorSecondsProperty = DependencyProperty.Register(
        nameof(CursorSeconds), typeof(double), typeof(EditTimelineBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDisplayChanged));

    public static readonly DependencyProperty MarkInProperty = DependencyProperty.Register(
        nameof(MarkIn), typeof(double?), typeof(EditTimelineBar),
        new FrameworkPropertyMetadata((double?)null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDisplayChanged));

    public static readonly DependencyProperty MarkOutProperty = DependencyProperty.Register(
        nameof(MarkOut), typeof(double?), typeof(EditTimelineBar),
        new FrameworkPropertyMetadata((double?)null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDisplayChanged));

    public static readonly DependencyProperty SectionsProperty = DependencyProperty.Register(
        nameof(Sections), typeof(IEnumerable<SlowMark>), typeof(EditTimelineBar), new PropertyMetadata(null, OnDisplayChanged));

    // How close, in pixels, a press must be to a cursor or mark to grab it.
    private const double GrabDistance = 6;

    private enum Handle { None, Cursor, MarkIn, MarkOut }

    private static readonly SolidColorBrush TrackBrush = Solid(Color.FromRgb(0x26, 0x26, 0x26));
    private static readonly SolidColorBrush MarkBrush = Solid(Color.FromRgb(0xFF, 0xC8, 0x57));
    private static readonly SolidColorBrush CursorBrush = Solid(Colors.White);

    private Handle _dragging = Handle.None;

    // The shapes are made once and only moved, resized and shown or hidden in Redraw. The band shapes are the
    // exception: one pair per slow section, added or removed when the number of sections changes.
    private readonly Rectangle _track = new() { Fill = TrackBrush };
    private readonly Rectangle _markIn = new() { Width = 3, Fill = MarkBrush };
    private readonly Rectangle _markOut = new() { Width = 3, Fill = MarkBrush };
    private readonly Rectangle _cursor = new() { Width = 2, Fill = CursorBrush };
    private readonly List<SlowBand> _bands = new();

    public EditTimelineBar()
    {
        InitializeComponent();
        // Children order: the track, the bands (inserted after it), then the marks and the cursor on top.
        Surface.Children.Add(_track);
        Surface.Children.Add(_markIn);
        Surface.Children.Add(_markOut);
        Surface.Children.Add(_cursor);
        SizeChanged += (_, _) => Redraw();
    }

    // The shapes of one slow section: its band and the label with its factor.
    private sealed record SlowBand(Rectangle Rect, TextBlock Label);

    public double RangeStart
    {
        get => (double)GetValue(RangeStartProperty);
        set => SetValue(RangeStartProperty, value);
    }

    public double RangeEnd
    {
        get => (double)GetValue(RangeEndProperty);
        set => SetValue(RangeEndProperty, value);
    }

    public double CursorSeconds
    {
        get => (double)GetValue(CursorSecondsProperty);
        set => SetValue(CursorSecondsProperty, value);
    }

    public double? MarkIn
    {
        get => (double?)GetValue(MarkInProperty);
        set => SetValue(MarkInProperty, value);
    }

    public double? MarkOut
    {
        get => (double?)GetValue(MarkOutProperty);
        set => SetValue(MarkOutProperty, value);
    }

    // Slow-motion sections in file time. Replace the whole list to show a change: the bar does not watch its items.
    public IEnumerable<SlowMark>? Sections
    {
        get => (IEnumerable<SlowMark>?)GetValue(SectionsProperty);
        set => SetValue(SectionsProperty, value);
    }

    private static void OnDisplayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((EditTimelineBar)d).Redraw();

    // ---------- Mapping ----------

    // Horizontal position, in control pixels, of a time in the visible range.
    internal double SecondsToX(double seconds)
    {
        double span = RangeEnd - RangeStart;
        if (span <= 0 || ActualWidth <= 0)
        {
            return 0;
        }
        return (seconds - RangeStart) / span * ActualWidth;
    }

    // The time at a horizontal position, clamped to the visible range.
    internal double XToSeconds(double x)
    {
        double span = RangeEnd - RangeStart;
        if (span <= 0 || ActualWidth <= 0)
        {
            return RangeStart;
        }
        return RangeStart + Between(x / ActualWidth, 0, 1) * span;
    }

    // ---------- Drag (shared by the mouse handlers and the tests) ----------

    // Moves the cursor, kept inside the visible range.
    internal void DragCursor(double seconds) => CursorSeconds = Between(seconds, RangeStart, RangeEnd);

    // Moves a mark, kept inside the visible range and on its own side of the other mark.
    // Does nothing when the mark is not set.
    internal void DragMark(bool outMark, double seconds)
    {
        if (outMark)
        {
            if (MarkOut is null)
            {
                return;
            }
            MarkOut = Between(seconds, MarkIn ?? RangeStart, RangeEnd);
        }
        else
        {
            if (MarkIn is null)
            {
                return;
            }
            MarkIn = Between(seconds, RangeStart, MarkOut ?? RangeEnd);
        }
    }

    // Value between low and high. Unlike Math.Clamp, a high below low does not throw.
    private static double Between(double value, double low, double high) => Math.Min(Math.Max(value, low), high);

    // ---------- Mouse ----------

    private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(Surface);
        BeginDrag(p.X);
        Surface.CaptureMouse();
        ApplyDrag(p.X);
    }

    // Picks what a press at x drags: the nearest handle, or the cursor on empty space.
    internal void BeginDrag(double x)
    {
        _dragging = NearestHandle(x);
        if (_dragging == Handle.None)
        {
            _dragging = Handle.Cursor;
        }
    }

    internal void EndDrag() => _dragging = Handle.None;

    // True while a press drags a handle or the cursor.
    internal bool IsDragging => _dragging != Handle.None;

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragging != Handle.None)
        {
            ApplyDrag(e.GetPosition(Surface).X);
        }
    }

    // The drag ends when the capture is lost, which also happens on release (see Surface_LostMouseCapture).
    private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Surface.ReleaseMouseCapture();

    // Another window or a system dialog took the mouse: the drag cannot end on a button-up, so it ends here.
    private void Surface_LostMouseCapture(object sender, MouseEventArgs e) => EndDrag();

    private void ApplyDrag(double x)
    {
        double seconds = XToSeconds(x);
        switch (_dragging)
        {
            case Handle.Cursor:
                DragCursor(seconds);
                break;
            case Handle.MarkIn:
                DragMark(outMark: false, seconds);
                break;
            case Handle.MarkOut:
                DragMark(outMark: true, seconds);
                break;
        }
    }

    // The nearest of the cursor and the shown marks within GrabDistance; the cursor wins a tie.
    private Handle NearestHandle(double x)
    {
        Handle best = Handle.None;
        double bestDistance = double.PositiveInfinity;
        Consider(Handle.Cursor, CursorSeconds);
        Consider(Handle.MarkIn, MarkIn);
        Consider(Handle.MarkOut, MarkOut);
        return best;

        void Consider(Handle handle, double? seconds)
        {
            if (seconds is not { } value)
            {
                return;
            }
            double distance = Math.Abs(SecondsToX(value) - x);
            if (distance <= GrabDistance && distance < bestDistance)
            {
                best = handle;
                bestDistance = distance;
            }
        }
    }

    // ---------- Drawing ----------

    // Moves the shapes to the state: the track, one band per slow section with its factor, the marks, then the cursor on top.
    private void Redraw()
    {
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0)
        {
            foreach (UIElement child in Surface.Children)
            {
                child.Visibility = Visibility.Collapsed;
            }
            return;
        }

        _track.Width = width;
        _track.Height = height;
        _track.Visibility = Visibility.Visible;

        int shown = 0;
        if (Sections is { } sections)
        {
            foreach (SlowMark mark in sections)
            {
                if (shown == _bands.Count)
                {
                    AddBand();
                }
                UpdateBand(_bands[shown], mark, height);
                shown++;
            }
        }
        while (_bands.Count > shown)
        {
            RemoveLastBand();
        }

        PlaceLine(_markIn, MarkIn is { } inSeconds ? SecondsToX(inSeconds) : null, height, 3);
        PlaceLine(_markOut, MarkOut is { } outSeconds ? SecondsToX(outSeconds) : null, height, 3);
        PlaceLine(_cursor, SecondsToX(CursorSeconds), height, 2);
    }

    // Makes the shapes of one more band. They go after the track and the bands already there, so the marks stay on top.
    private void AddBand()
    {
        var rect = new Rectangle();
        rect.SetResourceReference(Shape.FillProperty, "AccentFillColorDefaultBrush");
        var label = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 11,
        };
        int position = 1 + 2 * _bands.Count;
        Surface.Children.Insert(position, rect);
        Surface.Children.Insert(position + 1, label);
        _bands.Add(new SlowBand(rect, label));
    }

    private void RemoveLastBand()
    {
        SlowBand last = _bands[^1];
        _bands.RemoveAt(_bands.Count - 1);
        Surface.Children.Remove(last.Rect);
        Surface.Children.Remove(last.Label);
    }

    // A slow section: a band with its factor. A CPU-frame band is drawn stronger than a GPU one.
    private void UpdateBand(SlowBand band, SlowMark mark, double height)
    {
        double left = SecondsToX(mark.Range.Start.TotalSeconds);
        double right = SecondsToX(mark.Range.End.TotalSeconds);
        band.Rect.Width = Math.Max(1, right - left);
        band.Rect.Height = height;
        band.Rect.Opacity = mark.CpuFrames ? 0.8 : 0.45;
        Canvas.SetLeft(band.Rect, left);
        Canvas.SetTop(band.Rect, 0);
        band.Rect.Visibility = Visibility.Visible;

        band.Label.Text = $"{mark.Factor}x";
        Canvas.SetLeft(band.Label, left + 4);
        Canvas.SetTop(band.Label, 2);
        band.Label.Visibility = Visibility.Visible;
    }

    // A vertical line at x, or hidden when x is null (a mark that is not set).
    private static void PlaceLine(Rectangle line, double? x, double height, double thickness)
    {
        if (x is not { } position)
        {
            line.Visibility = Visibility.Collapsed;
            return;
        }
        line.Width = thickness;
        line.Height = height;
        Canvas.SetLeft(line, position - thickness / 2);
        Canvas.SetTop(line, 0);
        line.Visibility = Visibility.Visible;
    }

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
