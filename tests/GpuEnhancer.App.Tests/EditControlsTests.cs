using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using GpuEnhancer.App.Controls;
using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The timeline bar and the crop overlay, on the STA thread. Drags go through the same internal methods the mouse
// handlers call, so the tests need no mouse events.
public sealed class EditControlsTests
{
    // Gives a control a real size without a window: measure and arrange it at this size.
    private static void Size(FrameworkElement element, double width, double height)
    {
        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
    }

    // The source a mark is bound to, to check that a drag writes back through the binding.
    private sealed class MarkSource
    {
        public double? Value { get; set; }
    }

    [Fact]
    public void Cursor_maps_to_pixels()
    {
        StaHost.Run(() =>
        {
            var bar = new EditTimelineBar { RangeStart = 0, RangeEnd = 10, CursorSeconds = 5 };
            Size(bar, 200, 40);

            Assert.Equal(200.0, bar.ActualWidth, 6);
            Assert.Equal(100.0, bar.SecondsToX(5), 6);
            Assert.Equal(5.0, bar.XToSeconds(100), 6);
            Assert.Equal(0.0, bar.SecondsToX(0), 6);
            Assert.Equal(200.0, bar.SecondsToX(10), 6);
        });
    }

    [Fact]
    public void Mark_drag_updates_binding()
    {
        StaHost.Run(() =>
        {
            var source = new MarkSource { Value = 2 };
            var bar = new EditTimelineBar { RangeStart = 0, RangeEnd = 10 };
            BindingOperations.SetBinding(bar, EditTimelineBar.MarkInProperty,
                new Binding(nameof(MarkSource.Value)) { Source = source, Mode = BindingMode.TwoWay });
            Size(bar, 200, 40);

            bar.DragMark(outMark: false, seconds: 3.5);

            Assert.Equal<double?>(3.5, bar.MarkIn);
            Assert.Equal<double?>(3.5, source.Value);
        });
    }

    [Fact]
    public void Mark_drag_stays_on_its_side_of_the_other_mark()
    {
        StaHost.Run(() =>
        {
            var bar = new EditTimelineBar { RangeStart = 0, RangeEnd = 10, MarkIn = 2, MarkOut = 8 };
            Size(bar, 200, 40);

            bar.DragMark(outMark: false, seconds: 9);
            Assert.Equal<double?>(8, bar.MarkIn);

            bar.DragMark(outMark: true, seconds: -4);
            Assert.Equal<double?>(8, bar.MarkOut);
            Assert.Equal<double?>(8, bar.MarkIn);
        });
    }

    [Fact]
    public void Overlay_drag_clamped()
    {
        StaHost.Run(() =>
        {
            var overlay = new CropOverlay
            {
                PictureWidth = 1920,
                PictureHeight = 1080,
                Preset = CropPreset.Free,
                Rect = new Int32Rect(100, 100, 400, 300),
            };
            Size(overlay, 960, 540);

            // Moving the frame far to the left stops at the picture's left edge; the size is kept.
            overlay.BeginDrag(CropOverlay.DragMode.Move, -1, new Point(300, 250));
            overlay.DragRect(new Point(-1000, 250));
            overlay.EndDrag();
            Assert.Equal(new Int32Rect(0, 100, 400, 300), overlay.Rect);

            // Dragging the bottom right corner far outside stops at the picture's right and bottom edges.
            // The top left corner stays where it is: (0, 100) to (1920, 1080).
            overlay.BeginDrag(CropOverlay.DragMode.Resize, 2, new Point(400, 400));
            overlay.DragRect(new Point(5000, 5000));
            overlay.EndDrag();
            Assert.True(overlay.Rect.X >= 0 && overlay.Rect.Y >= 0);
            Assert.True(overlay.Rect.X + overlay.Rect.Width <= 1920);
            Assert.True(overlay.Rect.Y + overlay.Rect.Height <= 1080);
            Assert.Equal(new Int32Rect(0, 100, 1920, 980), overlay.Rect);
        });
    }

    [Fact]
    public void Overlay_resize_keeps_the_preset_ratio()
    {
        StaHost.Run(() =>
        {
            var overlay = new CropOverlay
            {
                PictureWidth = 1920,
                PictureHeight = 1080,
                Preset = CropPreset.R16x9,
            };
            Size(overlay, 960, 540);

            overlay.BeginDrag(CropOverlay.DragMode.Resize, 2, new Point(1000, 600));
            overlay.DragRect(new Point(1300, 700));
            overlay.EndDrag();

            // Even sides make the ratio approximate, so it is checked within a small tolerance.
            Int32Rect rect = overlay.Rect;
            double ratio = rect.Width / (double)rect.Height;
            Assert.InRange(ratio, 16.0 / 9 - 0.02, 16.0 / 9 + 0.02);
        });
    }

    [Fact]
    public void Overlay_corner_drag_keeps_the_opposite_corner()
    {
        StaHost.Run(() =>
        {
            var overlay = new CropOverlay { PictureWidth = 1920, PictureHeight = 1080 };
            overlay.Preset = CropPreset.R16x9;
            Size(overlay, 960, 540);

            // Bottom right corner (2) dragged to (1900, 300): the top left corner stays at (0, 0).
            overlay.BeginDrag(CropOverlay.DragMode.Resize, 2, new Point(1920, 1080));
            overlay.DragRect(new Point(1900, 300));
            overlay.EndDrag();

            Assert.Equal(new Int32Rect(0, 0, 532, 300), overlay.Rect);
        });
    }

    // The view model sets the frame before the preset: the frame is already the largest of the new preset, so the
    // preset change does not change Rect. The overlay must still show it.
    [Fact]
    public void Overlay_shows_the_frame_when_the_rect_arrives_before_the_preset()
    {
        StaHost.Run(() =>
        {
            var overlay = new CropOverlay { PictureWidth = 1920, PictureHeight = 1080 };
            Size(overlay, 960, 540);
            overlay.Rect = new Int32Rect(420, 0, 1080, 1080);
            Assert.Equal(Visibility.Collapsed, overlay.Surface.Visibility);

            overlay.Preset = CropPreset.R1x1;

            Assert.Equal(new Int32Rect(420, 0, 1080, 1080), overlay.Rect);
            Assert.Equal(Visibility.Visible, overlay.Surface.Visibility);
        });
    }

    [Fact]
    public void Overlay_lost_mouse_capture_ends_the_drag()
    {
        StaHost.Run(() =>
        {
            var overlay = new CropOverlay
            {
                PictureWidth = 1920,
                PictureHeight = 1080,
                Preset = CropPreset.Free,
                Rect = new Int32Rect(100, 100, 400, 300),
            };
            Size(overlay, 960, 540);

            overlay.BeginDrag(CropOverlay.DragMode.Move, -1, new Point(300, 250));
            Assert.True(overlay.IsDragging);

            // The window lost the mouse before the button came up: the drag stops, so a later move changes nothing.
            overlay.Surface.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.LostMouseCaptureEvent });
            Assert.False(overlay.IsDragging);

            overlay.DragRect(new Point(900, 250));
            Assert.Equal(new Int32Rect(100, 100, 400, 300), overlay.Rect);
        });
    }

    [Fact]
    public void Timeline_lost_mouse_capture_ends_the_drag()
    {
        StaHost.Run(() =>
        {
            var bar = new EditTimelineBar { RangeStart = 0, RangeEnd = 10, CursorSeconds = 5 };
            Size(bar, 200, 40);

            bar.BeginDrag(100);
            Assert.True(bar.IsDragging);

            bar.Surface.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.LostMouseCaptureEvent });
            Assert.False(bar.IsDragging);
        });
    }

    // Every redraw used to clear the canvas and make new shapes. The shapes are now made once and moved.
    [Fact]
    public void Overlay_moves_the_same_shapes_on_each_rect_change()
    {
        StaHost.Run(() =>
        {
            var overlay = new CropOverlay
            {
                PictureWidth = 1920,
                PictureHeight = 1080,
                Preset = CropPreset.Free,
                Rect = new Int32Rect(100, 100, 400, 300),
            };
            Size(overlay, 960, 540);
            var before = overlay.Surface.Children.Cast<UIElement>().ToList();
            Assert.Equal(6, before.Count);

            overlay.Rect = new Int32Rect(120, 110, 400, 300);
            overlay.Rect = new Int32Rect(140, 120, 300, 200);

            var after = overlay.Surface.Children.Cast<UIElement>().ToList();
            Assert.Equal(before.Count, after.Count);
            for (int i = 0; i < before.Count; i++)
            {
                Assert.Same(before[i], after[i]);
            }
        });
    }

    [Fact]
    public void Timeline_moves_the_same_shapes_on_each_cursor_change()
    {
        StaHost.Run(() =>
        {
            var section = new SlowMark(new TimeRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)), 4);
            var bar = new EditTimelineBar
            {
                RangeStart = 0,
                RangeEnd = 10,
                CursorSeconds = 5,
                MarkIn = 2,
                MarkOut = 8,
            };
            Size(bar, 200, 40);
            bar.Sections = new[] { section };
            var before = bar.Surface.Children.Cast<UIElement>().ToList();
            // Track, the band and its label, two marks, the cursor.
            Assert.Equal(6, before.Count);

            bar.CursorSeconds = 6;
            bar.CursorSeconds = 7;

            var after = bar.Surface.Children.Cast<UIElement>().ToList();
            Assert.Equal(before.Count, after.Count);
            for (int i = 0; i < before.Count; i++)
            {
                Assert.Same(before[i], after[i]);
            }
        });
    }

    // A new number of sections adds or removes only the band shapes; the cursor keeps its shape.
    [Fact]
    public void Timeline_section_count_change_keeps_the_cursor_shape()
    {
        StaHost.Run(() =>
        {
            var first = new SlowMark(new TimeRange(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)), 4);
            var second = new SlowMark(new TimeRange(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4)), 2);
            var bar = new EditTimelineBar { RangeStart = 0, RangeEnd = 10, CursorSeconds = 5, Sections = new[] { first } };
            Size(bar, 200, 40);
            UIElement cursor = bar.Surface.Children[^1];

            bar.Sections = new[] { first, second };
            Assert.Equal(8, bar.Surface.Children.Count);
            Assert.Same(cursor, bar.Surface.Children[^1]);

            bar.Sections = new[] { second };
            Assert.Equal(6, bar.Surface.Children.Count);
            Assert.Same(cursor, bar.Surface.Children[^1]);
        });
    }
}
