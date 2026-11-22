namespace RtxEnhancer.App.Logic;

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

        // Largest frame of the ratio that fits inside the rectangle (cut to the picture), then the minimum side.
        var (fw, fh) = FitRatio(Math.Clamp(rect.W, 0, width), Math.Clamp(rect.H, 0, height), rw, rh);

        var largest = Largest(preset, width, height);
        int target = Math.Min(MinSide, Math.Min(largest.W, largest.H));
        if (Math.Min(fw, fh) < target)
        {
            if (fw <= fh)
            {
                fw = target;
                fh = Even((int)((long)fw * rh / rw));
            }
            else
            {
                fh = target;
                fw = Even((int)((long)fh * rw / rh));
            }
        }

        // Keep the frame centred on the rectangle, then inside the picture.
        int cx = rect.X + rect.W / 2;
        int cy = rect.Y + rect.H / 2;
        return Centre(fw, fh, width, height, cx, cy);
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
