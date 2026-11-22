using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RtxEnhancer.App.Logic;

namespace RtxEnhancer.App.Controls;

// The crop frame over the picture: the outside is dimmed, the frame can be moved and its corners dragged.
// The picture is shown with Stretch=Uniform, so its pixels map to this control with the same fit (centred, letterboxed).
// Rect is in picture pixels. Every drag goes through CropFrame.Clamp. Hidden for the Original preset.
public partial class CropOverlay : UserControl
{
    public static readonly DependencyProperty PictureWidthProperty = DependencyProperty.Register(
        nameof(PictureWidth), typeof(int), typeof(CropOverlay), new PropertyMetadata(0, OnPictureChanged));

    public static readonly DependencyProperty PictureHeightProperty = DependencyProperty.Register(
        nameof(PictureHeight), typeof(int), typeof(CropOverlay), new PropertyMetadata(0, OnPictureChanged));

    public static readonly DependencyProperty PresetProperty = DependencyProperty.Register(
        nameof(Preset), typeof(CropPreset), typeof(CropOverlay), new PropertyMetadata(CropPreset.Original, OnPresetChanged));

    public static readonly DependencyProperty RectProperty = DependencyProperty.Register(
        nameof(Rect), typeof(Int32Rect), typeof(CropOverlay),
        new FrameworkPropertyMetadata(Int32Rect.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnDisplayChanged));

    // Corner handles are numbered clockwise from the top left.
    private const int TopLeft = 0;
    private const int TopRight = 1;
    private const int BottomRight = 2;
    private const int BottomLeft = 3;

    // How close, in pixels, a press must be to a corner to drag that corner.
    private const double HandleGrab = 10;
    private const double HandleSize = 10;

    private static readonly SolidColorBrush ShadeBrush = Solid(Color.FromArgb(0x88, 0, 0, 0));
    private static readonly SolidColorBrush FrameBrush = Solid(Colors.White);
    private static readonly SolidColorBrush HandleFillBrush = Solid(Colors.White);
    private static readonly SolidColorBrush HandleStrokeBrush = Solid(Colors.Black);

    internal enum DragMode { None, Move, Resize }

    private DragMode _mode = DragMode.None;
    private int _corner = -1;
    private Int32Rect _startRect;
    private Point _grabPicture;

    public CropOverlay()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
    }

    public int PictureWidth
    {
        get => (int)GetValue(PictureWidthProperty);
        set => SetValue(PictureWidthProperty, value);
    }

    public int PictureHeight
    {
        get => (int)GetValue(PictureHeightProperty);
        set => SetValue(PictureHeightProperty, value);
    }

    // Choosing a preset puts the frame at the largest centred frame of that ratio.
    public CropPreset Preset
    {
        get => (CropPreset)GetValue(PresetProperty);
        set => SetValue(PresetProperty, value);
    }

    // The crop frame in picture pixels. Two-way: a drag writes it back to the source.
    public Int32Rect Rect
    {
        get => (Int32Rect)GetValue(RectProperty);
        set => SetValue(RectProperty, value);
    }

    private bool HasPicture => PictureWidth >= 2 && PictureHeight >= 2;

    private static void OnDisplayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CropOverlay)d).Redraw();

    private static void OnPictureChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CropOverlay)d).ReframeForPicture();

    private static void OnPresetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((CropOverlay)d).ResetRect();

    // A picture of a new size keeps the frame when it can, clamped to the new size; without a frame it gets the largest one.
    private void ReframeForPicture()
    {
        if (!HasPicture)
        {
            return;
        }
        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            ResetRect();
            return;
        }
        SetRect(CropFrame.Clamp((Rect.X, Rect.Y, Rect.Width, Rect.Height), Preset, PictureWidth, PictureHeight));
    }

    private void ResetRect()
    {
        if (!HasPicture)
        {
            return;
        }
        SetRect(CropFrame.Largest(Preset, PictureWidth, PictureHeight));
    }

    private void SetRect((int X, int Y, int W, int H) frame) =>
        Rect = new Int32Rect(frame.X, frame.Y, frame.W, frame.H);

    // ---------- Drag (shared by the mouse handlers and the tests) ----------

    // Starts a drag: a move of the whole frame, or a resize from a corner. The point is in picture pixels.
    internal void BeginDrag(DragMode mode, int corner, Point picturePoint)
    {
        if (mode == DragMode.None || !HasPicture || Preset == CropPreset.Original)
        {
            return;
        }
        _mode = mode;
        _corner = corner;
        _startRect = Rect;
        _grabPicture = picturePoint;
    }

    // Continues a drag to a point in picture pixels. The result always goes through CropFrame.Clamp.
    internal void DragRect(Point picturePoint)
    {
        if (_mode == DragMode.None)
        {
            return;
        }

        (int X, int Y, int W, int H) rect;
        if (_mode == DragMode.Move)
        {
            int dx = (int)Math.Round(picturePoint.X - _grabPicture.X);
            int dy = (int)Math.Round(picturePoint.Y - _grabPicture.Y);
            rect = (_startRect.X + dx, _startRect.Y + dy, _startRect.Width, _startRect.Height);
        }
        else
        {
            // The corner opposite the grabbed one stays put; the frame runs from it to the pointer.
            int left = _startRect.X;
            int right = _startRect.X + _startRect.Width;
            int top = _startRect.Y;
            int bottom = _startRect.Y + _startRect.Height;
            bool grabbedOnLeft = _corner is TopLeft or BottomLeft;
            bool grabbedOnTop = _corner is TopLeft or TopRight;
            int anchorX = grabbedOnLeft ? right : left;
            int anchorY = grabbedOnTop ? bottom : top;
            int pointerX = (int)Math.Round(picturePoint.X);
            int pointerY = (int)Math.Round(picturePoint.Y);
            rect = (Math.Min(anchorX, pointerX), Math.Min(anchorY, pointerY),
                Math.Abs(pointerX - anchorX), Math.Abs(pointerY - anchorY));
        }

        SetRect(CropFrame.Clamp(rect, Preset, PictureWidth, PictureHeight));
    }

    internal void EndDrag()
    {
        _mode = DragMode.None;
        _corner = -1;
    }

    // ---------- Mouse ----------

    private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point p = e.GetPosition(Surface);
        if (!TryHit(p, out DragMode mode, out int corner))
        {
            return;
        }
        BeginDrag(mode, corner, ToPicture(p));
        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        Point p = e.GetPosition(Surface);
        if (_mode != DragMode.None)
        {
            DragRect(ToPicture(p));
            return;
        }
        Surface.Cursor = TryHit(p, out DragMode mode, out int corner) ? CursorFor(mode, corner) : Cursors.Arrow;
    }

    private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        EndDrag();
        Surface.ReleaseMouseCapture();
    }

    // What a press at this point grabs: a corner handle first, then the inside of the frame.
    private bool TryHit(Point p, out DragMode mode, out int corner)
    {
        mode = DragMode.None;
        corner = -1;
        if (!TryFrameOnScreen(out double x, out double y, out double w, out double h))
        {
            return false;
        }

        for (int i = 0; i < 4; i++)
        {
            Point handle = CornerOnScreen(i, x, y, w, h);
            if (Math.Abs(p.X - handle.X) <= HandleGrab && Math.Abs(p.Y - handle.Y) <= HandleGrab)
            {
                mode = DragMode.Resize;
                corner = i;
                return true;
            }
        }

        if (p.X >= x && p.X <= x + w && p.Y >= y && p.Y <= y + h)
        {
            mode = DragMode.Move;
            return true;
        }
        return false;
    }

    private static Cursor CursorFor(DragMode mode, int corner) => mode switch
    {
        DragMode.Move => Cursors.SizeAll,
        DragMode.Resize => corner is TopLeft or BottomRight ? Cursors.SizeNWSE : Cursors.SizeNESW,
        _ => Cursors.Arrow,
    };

    // ---------- Mapping ----------

    // The picture's place in this control, as Stretch=Uniform draws it: scale and the offset of its top left corner.
    private bool TryPictureFit(out double left, out double top, out double scale)
    {
        left = 0;
        top = 0;
        scale = 0;
        double width = ActualWidth;
        double height = ActualHeight;
        if (!HasPicture || width <= 0 || height <= 0)
        {
            return false;
        }
        scale = Math.Min(width / PictureWidth, height / PictureHeight);
        left = (width - PictureWidth * scale) / 2;
        top = (height - PictureHeight * scale) / 2;
        return true;
    }

    // The frame in control pixels. False when it is hidden (Original) or there is no picture to fit.
    private bool TryFrameOnScreen(out double x, out double y, out double w, out double h)
    {
        x = 0;
        y = 0;
        w = 0;
        h = 0;
        if (Preset == CropPreset.Original || !TryPictureFit(out double left, out double top, out double scale))
        {
            return false;
        }
        x = left + Rect.X * scale;
        y = top + Rect.Y * scale;
        w = Rect.Width * scale;
        h = Rect.Height * scale;
        return true;
    }

    private static Point CornerOnScreen(int corner, double x, double y, double w, double h) => corner switch
    {
        TopLeft => new Point(x, y),
        TopRight => new Point(x + w, y),
        BottomRight => new Point(x + w, y + h),
        _ => new Point(x, y + h),
    };

    private Point ToPicture(Point p)
    {
        if (!TryPictureFit(out double left, out double top, out double scale) || scale <= 0)
        {
            return p;
        }
        return new Point((p.X - left) / scale, (p.Y - top) / scale);
    }

    // ---------- Drawing ----------

    // Rebuilds the shapes: the dimmed picture outside the frame, the frame, and the four corner handles.
    private void Redraw()
    {
        Surface.Children.Clear();
        if (!TryFrameOnScreen(out double x, out double y, out double w, out double h)
            || !TryPictureFit(out double left, out double top, out double scale))
        {
            Surface.Visibility = Visibility.Collapsed;
            return;
        }
        Surface.Visibility = Visibility.Visible;

        // Dim the picture except the frame: a picture-sized rectangle minus the frame, filled once.
        var picture = new System.Windows.Rect(left, top, PictureWidth * scale, PictureHeight * scale);
        var frame = new System.Windows.Rect(x, y, w, h);
        var dim = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(picture), new RectangleGeometry(frame));
        Place(new System.Windows.Shapes.Path { Data = dim, Fill = ShadeBrush }, 0, 0);

        Place(new System.Windows.Shapes.Rectangle
        {
            Width = w,
            Height = h,
            Stroke = FrameBrush,
            StrokeThickness = 1.5,
        }, x, y);

        for (int i = 0; i < 4; i++)
        {
            Point corner = CornerOnScreen(i, x, y, w, h);
            Place(new System.Windows.Shapes.Rectangle
            {
                Width = HandleSize,
                Height = HandleSize,
                Fill = HandleFillBrush,
                Stroke = HandleStrokeBrush,
                StrokeThickness = 1,
            }, corner.X - HandleSize / 2, corner.Y - HandleSize / 2);
        }
    }

    private void Place(UIElement element, double left, double top)
    {
        Canvas.SetLeft(element, left);
        Canvas.SetTop(element, top);
        Surface.Children.Add(element);
    }

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
