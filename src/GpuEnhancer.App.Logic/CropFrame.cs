namespace GpuEnhancer.App.Logic;

/// <summary>Crop presets offered by the editor. Original and Free have no fixed ratio.</summary>
public enum CropPreset
{
    Original,
    Free,
    R16x9,
    R9x16,
    R1x1,
    R4x3,
    R4x5,
    R21x9,
}

/// <summary>
/// Crop frame geometry: largest centred frame for a preset, and clamping of a user rectangle.
/// All results have even X, Y, W and H, lie inside the picture, and (except Original) keep the preset ratio.
/// </summary>
public static class CropFrame
{
    /// <summary>Shorter side of a crop frame, in pixels, unless the picture is smaller.</summary>
    public const int MinSide = 64;

    /// <summary>The largest frame of the preset's ratio, centred in the picture. Original and Free give the full picture.</summary>
    public static (int X, int Y, int W, int H) Largest(CropPreset preset, int width, int height)
    {
        ValidatePicture(width, height);

        if (!TryGetRatio(preset, out int rw, out int rh))
        {
            return (0, 0, Even(width), Even(height));
        }

        var (w, h) = FitRatio(width, height, rw, rh);
        return Centre(w, h, width, height, width / 2, height / 2);
    }

    /// <summary>
    /// Fits the rectangle to the preset: ratio presets keep their ratio inside the picture and at least
    /// <see cref="MinSide"/> on the shorter side; Free clamps the size; Original returns the full picture.
    /// </summary>
    public static (int X, int Y, int W, int H) Clamp((int X, int Y, int W, int H) rect, CropPreset preset, int width, int height)
    {
        ValidatePicture(width, height);
        int pw = Even(width);
        int ph = Even(height);

        if (preset == CropPreset.Original)
        {
            return (0, 0, pw, ph);
        }

        if (preset == CropPreset.Free)
        {
            int w = Math.Clamp(Even(rect.W), Math.Min(MinSide, pw), pw);
            int h = Math.Clamp(Even(rect.H), Math.Min(MinSide, ph), ph);
            int x = Math.Clamp(Even(rect.X), 0, pw - w);
            int y = Math.Clamp(Even(rect.Y), 0, ph - h);
            return (x, y, w, h);
        }

        TryGetRatio(preset, out int rw, out int rh);
        int target = MinimumSide(preset, width, height);

        // A rectangle that already has the ratio keeps its size, so a move does not shrink it; only the position is clamped.
        if (HasRatio(rect.W, rect.H, rw, rh) && rect.W <= pw && rect.H <= ph && ShorterSide(rect.W, rect.H, rw, rh) >= target)
        {
            int x = Math.Clamp(Even(rect.X), 0, pw - rect.W);
            int y = Math.Clamp(Even(rect.Y), 0, ph - rect.H);
            return (x, y, rect.W, rect.H);
        }

        // Largest frame of the ratio that fits inside the rectangle (cut to the picture), then the minimum side.
        var (fw, fh) = FitRatio(Math.Clamp(rect.W, 0, width), Math.Clamp(rect.H, 0, height), rw, rh);
        if (ShorterSide(fw, fh, rw, rh) < target)
        {
            (fw, fh) = MinimumFrame(rw, rh, target);
        }

        // Keep the frame centred on the rectangle, then inside the picture.
        int cx = rect.X + rect.W / 2;
        int cy = rect.Y + rect.H / 2;
        return Centre(fw, fh, width, height, cx, cy);
    }

    /// <summary>
    /// Resizes a frame from one corner. The anchor is the corner that stays put and the pointer is where the
    /// dragged corner is. Ratio presets fit their ratio in the box between them; Free uses the box as it is.
    /// The minimum side applies. At the picture edge the size shrinks instead of moving the anchor, and when
    /// the side that the pointer is on has no room, the frame runs to the other side of the anchor.
    /// All results are even and inside the picture. Original gives the full picture.
    /// </summary>
    public static (int X, int Y, int W, int H) Resize((int X, int Y) anchor, (int X, int Y) pointer, CropPreset preset, int width, int height)
    {
        ValidatePicture(width, height);
        int pw = Even(width);
        int ph = Even(height);

        if (preset == CropPreset.Original)
        {
            return (0, 0, pw, ph);
        }

        int ax = Even(Math.Clamp(anchor.X, 0, pw));
        int ay = Even(Math.Clamp(anchor.Y, 0, ph));
        bool ratio = TryGetRatio(preset, out int rw, out int rh);

        int minW = Math.Min(MinSide, pw);
        int minH = Math.Min(MinSide, ph);
        int target = ratio ? MinimumSide(preset, width, height) : 0;
        if (ratio)
        {
            (minW, minH) = MinimumFrame(rw, rh, target);
        }

        int dirX = Direction(ax, pointer.X, pw, minW);
        int dirY = Direction(ay, pointer.Y, ph, minH);
        int roomX = dirX > 0 ? pw - ax : ax;
        int roomY = dirY > 0 ? ph - ay : ay;

        // The box runs from the anchor to the pointer, at least the minimum and at most the room on that side.
        int boxW = Math.Min(Math.Max(Math.Abs(pointer.X - ax), minW), roomX);
        int boxH = Math.Min(Math.Max(Math.Abs(pointer.Y - ay), minH), roomY);

        int w;
        int h;
        if (ratio)
        {
            (w, h) = FitRatio(boxW, boxH, rw, rh);
            if (ShorterSide(w, h, rw, rh) < target)
            {
                (w, h) = (minW, minH);
            }
        }
        else
        {
            w = Even(boxW);
            h = Even(boxH);
        }

        return (dirX > 0 ? ax : ax - w, dirY > 0 ? ay : ay - h, w, h);
    }

    // Largest ratio rectangle (rw:rh) fitting in boxW x boxH; both results even.
    private static (int W, int H) FitRatio(int boxW, int boxH, int rw, int rh)
    {
        long w;
        long h;
        if ((long)boxW * rh > (long)boxH * rw)
        {
            h = boxH;
            w = (long)boxH * rw / rh;
        }
        else
        {
            w = boxW;
            h = (long)boxW * rh / rw;
        }

        return (Even((int)w), Even((int)h));
    }

    // The shorter side a ratio frame may have: MinSide, or less when the largest frame of the ratio is smaller.
    private static int MinimumSide(CropPreset preset, int width, int height)
    {
        var largest = Largest(preset, width, height);
        return Math.Min(MinSide, Math.Min(largest.W, largest.H));
    }

    // The smallest frame of the ratio: its shorter side is the target, the other side follows the ratio.
    private static (int W, int H) MinimumFrame(int rw, int rh, int target) =>
        rw <= rh
            ? (target, Even((int)((long)target * rh / rw)))
            : (Even((int)((long)target * rw / rh)), target);

    // The side that is shorter for the ratio: the width for a tall ratio, the height for a wide one.
    private static int ShorterSide(int w, int h, int rw, int rh) => rw <= rh ? w : h;

    // True when w x h has the ratio up to a few even steps, so a fitted frame counts as having it.
    private static bool HasRatio(int w, int h, int rw, int rh)
    {
        if (w <= 0 || h <= 0 || w % 2 != 0 || h % 2 != 0)
        {
            return false;
        }

        long tolerance = 3L * (rw + rh);
        return Math.Abs((long)w * rh - (long)h * rw) <= tolerance;
    }

    // The direction a corner drag runs from its anchor: towards the pointer, or back when that side has no room for the minimum.
    private static int Direction(int anchor, int pointer, int limit, int min)
    {
        int preferred = pointer > anchor ? 1 : pointer < anchor ? -1 : (anchor * 2 < limit ? 1 : -1);
        int roomPreferred = preferred > 0 ? limit - anchor : anchor;
        int roomOther = preferred > 0 ? anchor : limit - anchor;
        return roomPreferred >= min || roomOther <= roomPreferred ? preferred : -preferred;
    }

    // Places a w x h frame centred on (cx, cy), moved inside the picture; the position is even.
    private static (int X, int Y, int W, int H) Centre(int w, int h, int width, int height, int cx, int cy)
    {
        int x = Math.Clamp(cx - w / 2, 0, width - w);
        int y = Math.Clamp(cy - h / 2, 0, height - h);
        return (Even(x), Even(y), w, h);
    }

    private static bool TryGetRatio(CropPreset preset, out int rw, out int rh)
    {
        (rw, rh) = preset switch
        {
            CropPreset.R16x9 => (16, 9),
            CropPreset.R9x16 => (9, 16),
            CropPreset.R1x1 => (1, 1),
            CropPreset.R4x3 => (4, 3),
            CropPreset.R4x5 => (4, 5),
            CropPreset.R21x9 => (21, 9),
            _ => (0, 0),
        };
        return rw > 0;
    }

    private static int Even(int value) => value & ~1;

    private static void ValidatePicture(int width, int height)
    {
        if (width < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(width), width, "Picture width must be at least 2.");
        }

        if (height < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(height), height, "Picture height must be at least 2.");
        }
    }
}
