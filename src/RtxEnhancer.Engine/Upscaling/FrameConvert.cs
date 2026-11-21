namespace RtxEnhancer.Engine;

/// Conversions between the frame formats and the planar RGB of the model: float 0..1 going in, bytes 0..255 coming
/// out (the model files clip and round on the GPU). Pure code: no ONNX types, so the conversions can be tested
/// alone. Planar RGB holds the R plane, then G, then B, each width x height.
///
/// These run once per frame on up to 8192 x 8192 samples, so they are written for speed: single-precision
/// arithmetic, no bounds checks (pointers) and one row per task on large frames. A span cannot be captured by the
/// row tasks, which is why the buffers are pinned and passed as addresses.
internal static unsafe class FrameConvert
{
    // Below this many samples the tasks cost more than they save.
    private const int ParallelThreshold = 200_000;

    /// Runs body(row) for every row, in parallel when the frame is large.
    internal static void ForRows(int rows, int samples, Action<int> body)
    {
        if (samples < ParallelThreshold)
        {
            for (int row = 0; row < rows; row++) body(row);
        }
        else
        {
            Parallel.For(0, rows, body);
        }
    }

    /// Converts an NV12 frame to planar RGB. Chroma is repeated over each 2x2 block (nearest neighbour).
    public static void Nv12ToRgbPlanar(ReadOnlySpan<byte> nv12, int width, int height, ColorSpace colorSpace,
        Span<float> rgb)
    {
        CheckNv12(width, height);
        int plane = width * height;
        if (nv12.Length < FrameLayout.ByteCount(PixelFormat.Nv12, width, height) || rgb.Length < 3 * plane)
            throw new ArgumentException("Tamaño de búfer incorrecto para NV12.");

        (float kr, float kb) = MatrixCoefficients(colorSpace.Matrix);
        float kg = 1 - kr - kb;
        // Limited range: luma 16..235 and chroma 16..240 are scaled to the full range.
        float lumaOffset = colorSpace.FullRange ? 0f : 16f;
        float lumaScale = colorSpace.FullRange ? 1f / 255f : 1f / 219f;
        float chromaScale = colorSpace.FullRange ? 1f / 255f : 1f / 224f;
        float crToR = 2 * (1 - kr), cbToB = 2 * (1 - kb), invKg = 1 / kg;

        fixed (byte* srcPin = nv12)
        fixed (float* dstPin = rgb)
        {
            nint src = (nint)srcPin, dst = (nint)dstPin;
            ForRows(height, plane, y =>
            {
                byte* lumaRow = (byte*)src + y * width;
                // U and V of this row's 2x2 blocks, interleaved after the luma plane.
                byte* chromaRow = (byte*)src + plane + (y / 2) * width;
                float* r = (float*)dst + y * width;
                float* g = r + plane;
                float* b = g + plane;
                for (int x = 0; x < width; x++)
                {
                    int c = x & ~1;
                    float luma = (lumaRow[x] - lumaOffset) * lumaScale;
                    float cb = (chromaRow[c] - 128) * chromaScale;
                    float cr = (chromaRow[c + 1] - 128) * chromaScale;
                    float red = luma + crToR * cr;
                    float blue = luma + cbToB * cb;
                    float green = (luma - kr * red - kb * blue) * invKg;
                    r[x] = ClampUnit(red);
                    g[x] = ClampUnit(green);
                    b[x] = ClampUnit(blue);
                }
            });
        }
    }

    /// Converts planar RGB bytes to an NV12 frame. Each chroma sample is the mean of its 2x2 block.
    public static void RgbPlanarToNv12(ReadOnlySpan<byte> rgb, int width, int height, ColorSpace colorSpace,
        Span<byte> nv12)
    {
        CheckNv12(width, height);
        int plane = width * height;
        if (rgb.Length < 3 * plane || nv12.Length < FrameLayout.ByteCount(PixelFormat.Nv12, width, height))
            throw new ArgumentException("Tamaño de búfer incorrecto para NV12.");

        (float kr, float kb) = MatrixCoefficients(colorSpace.Matrix);
        float kg = 1 - kr - kb;
        bool full = colorSpace.FullRange;
        // The source is 0..255, so every scale carries the division by 255.
        float lumaScale = (full ? 255f : 219f) / 255f, lumaOffset = full ? 0.5f : 16.5f;   // + 0.5: round to nearest
        float chromaScale = (full ? 255f : 224f) / 255f;
        float cbScale = chromaScale / (2 * (1 - kb)) / 4, crScale = chromaScale / (2 * (1 - kr)) / 4;   // / 4: mean of the block
        int lumaMin = full ? 0 : 16, lumaMax = full ? 255 : 235, chromaMin = full ? 0 : 16, chromaMax = full ? 255 : 240;

        fixed (byte* srcPin = rgb)
        fixed (byte* dstPin = nv12)
        {
            nint src = (nint)srcPin, dst = (nint)dstPin;
            // One task per chroma row: it writes two luma rows and one chroma row, so tasks never share bytes.
            ForRows(height / 2, plane, cy =>
            {
                byte* r0 = (byte*)src + cy * 2 * width;
                byte* g0 = r0 + plane;
                byte* b0 = g0 + plane;
                byte* y0 = (byte*)dst + cy * 2 * width;
                byte* chroma = (byte*)dst + plane + cy * width;
                for (int cx = 0; cx < width; cx += 2)
                {
                    float sumCb = 0, sumCr = 0;
                    for (int dy = 0; dy < 2; dy++)
                    {
                        int row = dy * width;
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int i = row + cx + dx;
                            float red = r0[i], green = g0[i], blue = b0[i];
                            float luma = kr * red + kg * green + kb * blue;
                            int code = (int)(luma * lumaScale + lumaOffset);
                            y0[i] = (byte)(code < lumaMin ? lumaMin : code > lumaMax ? lumaMax : code);
                            sumCb += blue - luma;
                            sumCr += red - luma;
                        }
                    }
                    // Chroma is signed around 128: round half away from zero through an offset that keeps it positive.
                    int u = (int)(sumCb * cbScale + 128.5f);
                    int v = (int)(sumCr * crScale + 128.5f);
                    chroma[cx] = (byte)(u < chromaMin ? chromaMin : u > chromaMax ? chromaMax : u);
                    chroma[cx + 1] = (byte)(v < chromaMin ? chromaMin : v > chromaMax ? chromaMax : v);
                }
            });
        }
    }

    /// The same conversion as RgbPlanarToNv12 before the chroma mean, as numbers for the models that convert on the
    /// GPU: code of channel c (Y, Cb, Cr) = Weight[3c] R + Weight[3c + 1] G + Weight[3c + 2] B + Bias[c], with R, G
    /// and B in 0..1. The bias holds the 0.5 that makes a floor round to nearest.
    public static (float[] Weight, float[] Bias) YuvCoefficients(ColorSpace colorSpace)
    {
        (float kr, float kb) = MatrixCoefficients(colorSpace.Matrix);
        float kg = 1 - kr - kb;
        bool full = colorSpace.FullRange;
        float lumaScale = full ? 255f : 219f, chromaScale = full ? 255f : 224f;
        float cb = chromaScale / (2 * (1 - kb)), cr = chromaScale / (2 * (1 - kr));
        float[] weight =
        [
            lumaScale * kr, lumaScale * kg, lumaScale * kb,
            -cb * kr, -cb * kg, cb * (1 - kb),
            cr * (1 - kr), -cr * kg, -cr * kb,
        ];
        return (weight, [(full ? 0f : 16f) + 0.5f, 128.5f, 128.5f]);
    }

    /// Converts an RGBA8 frame to planar RGB. The alpha channel is not part of the model input.
    public static void RgbaToRgbPlanar(ReadOnlySpan<byte> rgba, int width, int height, Span<float> rgb)
    {
        int count = width * height;
        if (rgba.Length < count * 4 || rgb.Length < 3 * count)
            throw new ArgumentException("Tamaño de búfer incorrecto para RGBA.");

        fixed (byte* srcPin = rgba)
        fixed (float* dstPin = rgb)
        {
            nint src = (nint)srcPin, dst = (nint)dstPin;
            ForRows(height, count, y =>
            {
                byte* s = (byte*)src + y * width * 4;
                float* r = (float*)dst + y * width;
                float* g = r + count;
                float* b = g + count;
                for (int x = 0; x < width; x++)
                {
                    r[x] = s[x * 4] * (1f / 255f);
                    g[x] = s[x * 4 + 1] * (1f / 255f);
                    b[x] = s[x * 4 + 2] * (1f / 255f);
                }
            });
        }
    }

    /// Converts planar RGB bytes to an RGBA8 frame. The alpha channel is set to 255.
    public static void RgbPlanarToRgba(ReadOnlySpan<byte> rgb, int width, int height, Span<byte> rgba)
    {
        int count = width * height;
        if (rgb.Length < 3 * count || rgba.Length < count * 4)
            throw new ArgumentException("Tamaño de búfer incorrecto para RGBA.");

        fixed (byte* srcPin = rgb)
        fixed (byte* dstPin = rgba)
        {
            nint src = (nint)srcPin, dst = (nint)dstPin;
            ForRows(height, count, y =>
            {
                byte* r = (byte*)src + y * width;
                byte* g = r + count;
                byte* b = g + count;
                byte* d = (byte*)dst + y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    d[x * 4] = r[x];
                    d[x * 4 + 1] = g[x];
                    d[x * 4 + 2] = b[x];
                    d[x * 4 + 3] = 255;
                }
            });
        }
    }

    private static void CheckNv12(int width, int height)
    {
        // NV12 chroma covers 2x2 pixels, so both sides must be even.
        if (width < 2 || height < 2 || width % 2 != 0 || height % 2 != 0)
            throw new ArgumentException("NV12 necesita lados pares de al menos 2 píxeles.");
    }

    // Luma coefficients Kr and Kb of each matrix (Kg is 1 - Kr - Kb).
    private static (float Kr, float Kb) MatrixCoefficients(ColorMatrix matrix) => matrix switch
    {
        ColorMatrix.Bt709 => (0.2126f, 0.0722f),
        ColorMatrix.Bt601 => (0.299f, 0.114f),
        _ => throw new ArgumentOutOfRangeException(nameof(matrix)),
    };

    // NaN (which the comparisons below would let through) becomes 0.
    private static float ClampUnit(float v) => v > 0f ? (v < 1f ? v : 1f) : 0f;
}
