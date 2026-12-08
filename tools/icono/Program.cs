// Draws the GPU Enhancer icon and writes assets\GpuEnhancer.ico (16 to 256 px, PNG frames) and assets\GpuEnhancer.png (256 px).
// Usage: dotnet run --project tools\icono -- assets [folder for one PNG per size]
//
// The design, on a 64-unit square: a dark rounded tile, a green GPU die with pins on its four sides, and a dark play
// triangle on the die with a small sparkle beside it. It refers to GPU video processing in general: it does not use the
// NVIDIA logo or its brand green (#76B900). Sizes up to 24 px drop the sparkle and keep two pins a side, so they stay
// readable. At 16 px the die and pins sit on whole pixels. Only 40 px and up carry the sparkle.
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    private static readonly Color Tile = Color.FromRgb(0x16, 0x19, 0x1F);
    private static readonly Color DieTop = Color.FromRgb(0x6E, 0xE0, 0x7D);
    private static readonly Color DieBottom = Color.FromRgb(0x47, 0xB8, 0x5A);
    private static readonly Color Pin = Color.FromRgb(0x5B, 0xD1, 0x6B);
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("Uso: icono <carpeta de salida> [carpeta para las vistas de cada tamaño]");
            return 2;
        }
        string folder = Path.GetFullPath(args[0]);
        string preview = Path.GetFullPath(args.Length == 2 ? args[1] : Path.Combine(Path.GetTempPath(), "gpuenh_icono"));
        Directory.CreateDirectory(folder);

        var frames = Sizes.Select(size => (size, png: Png(Render(size)))).ToList();
        File.WriteAllBytes(Path.Combine(folder, "GpuEnhancer.png"), frames.Single(f => f.size == 256).png);
        WriteIco(Path.Combine(folder, "GpuEnhancer.ico"), frames);
        foreach (var (size, png) in frames)
        {
            File.WriteAllBytes(Path.Combine(preview, $"icon_{size}.png").EnsureFolder(), png);
        }
        Console.WriteLine($"Escrito: {Path.Combine(folder, "GpuEnhancer.ico")} ({frames.Count} tamaños)");
        return 0;
    }

    private static string EnsureFolder(this string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    private static BitmapSource Render(int size)
    {
        bool small = size <= 24;
        bool sparkle = size >= 40;
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 64.0, size / 64.0));

            // Tile: full bleed on small sizes, where every pixel counts.
            Rect tile = small ? new Rect(0, 0, 64, 64) : new Rect(2, 2, 60, 60);
            // A faint edge keeps the dark tile visible on a dark taskbar.
            Pen? edge = small ? null : new Pen(new SolidColorBrush(Color.FromRgb(0x34, 0x3A, 0x45)), 1.5 * 64.0 / Math.Max(size, 64));
            dc.DrawRoundedRectangle(new SolidColorBrush(Tile), edge, tile, 14, 14);

            // Pins on the four sides of the die.
            var pinPen = new Pen(new SolidColorBrush(Pin), small ? 4 : 3)
            {
                StartLineCap = small ? PenLineCap.Flat : PenLineCap.Round,
                EndLineCap = small ? PenLineCap.Flat : PenLineCap.Round,
            };
            double[] at = small ? [22, 42] : [24, 32, 40];
            double outer = small ? 4 : 8;
            double dieEdge = small ? 12 : 14;
            foreach (double p in at)
            {
                dc.DrawLine(pinPen, new Point(p, outer), new Point(p, dieEdge));
                dc.DrawLine(pinPen, new Point(p, 64 - dieEdge), new Point(p, 64 - outer));
                dc.DrawLine(pinPen, new Point(outer, p), new Point(dieEdge, p));
                dc.DrawLine(pinPen, new Point(64 - dieEdge, p), new Point(64 - outer, p));
            }

            // Die.
            var die = new LinearGradientBrush(DieTop, DieBottom, 90);
            double dieSide = 64 - 2 * dieEdge;
            dc.DrawRoundedRectangle(die, null, new Rect(dieEdge, dieEdge, dieSide, dieSide), small ? 5 : 6, small ? 5 : 6);

            // Play triangle, with round corners.
            var dark = new SolidColorBrush(Tile);
            var play = Geometry.Parse(small ? "M 26,22 L 42,32 L 26,42 Z" : "M 27,24 L 40,32 L 27,40 Z");
            dc.DrawGeometry(dark, new Pen(dark, 3) { LineJoin = PenLineJoin.Round }, play);

            // Sparkle: a four-point star at the die's top right.
            if (sparkle)
            {
                dc.DrawGeometry(dark, null, Sparkle(new Point(43.5, 20.5), 5.5, 1.6));
            }
            dc.Pop();
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    // A four-point star: long points at radius r, waist at radius w.
    private static Geometry Sparkle(Point c, double r, double w)
    {
        var figure = new PathFigure { StartPoint = new Point(c.X, c.Y - r), IsClosed = true, IsFilled = true };
        Point[] points =
        [
            new(c.X + w, c.Y - w), new(c.X + r, c.Y), new(c.X + w, c.Y + w), new(c.X, c.Y + r),
            new(c.X - w, c.Y + w), new(c.X - r, c.Y), new(c.X - w, c.Y - w),
        ];
        foreach (Point p in points)
        {
            figure.Segments.Add(new LineSegment(p, true));
        }
        return new PathGeometry([figure]);
    }

    private static byte[] Png(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // ICO with PNG frames (Windows Vista and later read them at every size).
    private static void WriteIco(string path, IReadOnlyList<(int size, byte[] png)> frames)
    {
        using var stream = File.Create(path);
        using var w = new BinaryWriter(stream);
        w.Write((ushort)0);
        w.Write((ushort)1);
        w.Write((ushort)frames.Count);
        int offset = 6 + 16 * frames.Count;
        foreach (var (size, png) in frames)
        {
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)(size >= 256 ? 0 : size));
            w.Write((byte)0);
            w.Write((byte)0);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(png.Length);
            w.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in frames)
        {
            w.Write(png);
        }
    }
}
