using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RtxEnhancer.App.Controls;

// Small helpers for the shapes drawn on a Canvas by the overlay controls.
internal static class CanvasShapes
{
    // A frozen solid brush, shared by the shapes of a control.
    internal static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // Moves an element so that its top-left corner is at (x, y) on the canvas.
    internal static void Place(UIElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
    }
}
