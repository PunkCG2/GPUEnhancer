namespace RtxEnhancer.Engine;

/// Area-weighted reduction of byte planes. Each output sample is the mean of the source samples its area covers,
/// weighted by the overlap, rounded to the nearest byte. Used to bring the model's output down to the requested
/// size. Pure code: no ONNX types.
internal static class AreaResampler
{
    /// Weights of one axis, computed once. Output i is the sum of Coefficients[i][k] times source sample Start[i] + k.
    internal sealed class Weights
    {
        internal Weights(int sourceLength, int[] start, float[][] coefficients)
        {
            SourceLength = sourceLength;
            Start = start;
            Coefficients = coefficients;
        }

        public int SourceLength { get; }
        public int Count => Start.Length;
        internal int[] Start { get; }
        internal float[][] Coefficients { get; }

        /// Sum of the coefficients of output i: 1 up to rounding.
        public float SumOf(int i)
        {
            float sum = 0;
            foreach (float c in Coefficients[i]) sum += c;
            return sum;
        }
    }

    /// Weights that reduce srcLength samples to dstLength samples. Works for any ratio, integer or not.
    public static Weights Create(int srcLength, int dstLength)
    {
        if (srcLength < 1 || dstLength < 1)
            throw new ArgumentOutOfRangeException(nameof(dstLength), "Las longitudes deben ser positivas.");

        var start = new int[dstLength];
        var coefficients = new float[dstLength][];
        double ratio = (double)srcLength / dstLength;

        for (int i = 0; i < dstLength; i++)
        {
            // Output sample i covers the source interval [lo, hi).
            double lo = i * ratio;
            double hi = (i + 1) * ratio;
            int first = (int)Math.Floor(lo);
            int end = Math.Min(srcLength, (int)Math.Ceiling(hi));

            var overlap = new double[end - first];
            double total = 0;
            for (int j = first; j < end; j++)
            {
                overlap[j - first] = Math.Min(hi, j + 1) - Math.Max(lo, j);
                total += overlap[j - first];
            }

            // Normalise by the covered length so that a constant plane stays constant exactly.
            var weights = new float[overlap.Length];
            for (int k = 0; k < weights.Length; k++)
                weights[k] = (float)(overlap[k] / total);

            start[i] = first;
            coefficients[i] = weights;
        }

        return new Weights(srcLength, start, coefficients);
    }

    /// Reduces a plane of srcWidth x srcHeight samples (row by row) to dst, which has horizontal.Count x vertical.Count
    /// samples. Rows are reduced first, into temp (srcHeight x horizontal.Count samples, unrounded), then columns.
    public static unsafe void Resample(ReadOnlySpan<byte> src, int srcWidth, int srcHeight, Weights horizontal, Weights vertical,
        Span<float> temp, Span<byte> dst)
    {
        ArgumentNullException.ThrowIfNull(horizontal);
        ArgumentNullException.ThrowIfNull(vertical);
        int dstWidth = horizontal.Count, dstHeight = vertical.Count;
        if (horizontal.SourceLength != srcWidth || src.Length < srcWidth * srcHeight)
            throw new ArgumentException("La imagen de origen no coincide con los pesos.", nameof(src));
        if (temp.Length < srcHeight * dstWidth)
            throw new ArgumentException("El búfer temporal es demasiado pequeño.", nameof(temp));
        if (dst.Length < dstWidth * dstHeight)
            throw new ArgumentException("El búfer de salida es demasiado pequeño.", nameof(dst));
        if (vertical.SourceLength != srcHeight)
            throw new ArgumentException("La altura de origen no coincide con los pesos.", nameof(vertical));

        // One task per row on large planes (see FrameConvert.ForRows): the pinned addresses stand in for the spans.
        fixed (byte* srcPin = src)
        fixed (float* tempPin = temp)
        fixed (byte* dstPin = dst)
        {
            nint srcAt = (nint)srcPin, tempAt = (nint)tempPin, dstAt = (nint)dstPin;
            FrameConvert.ForRows(srcHeight, srcWidth * srcHeight, y =>
            {
                byte* row = (byte*)srcAt + y * srcWidth;
                float* target = (float*)tempAt + y * dstWidth;
                for (int x = 0; x < dstWidth; x++)
                {
                    float[] c = horizontal.Coefficients[x];
                    byte* s = row + horizontal.Start[x];
                    float sum = 0;
                    for (int k = 0; k < c.Length; k++)
                        sum += c[k] * s[k];
                    target[x] = sum;
                }
            });

            FrameConvert.ForRows(dstHeight, srcWidth * srcHeight, y =>
            {
                float[] c = vertical.Coefficients[y];
                float* first = (float*)tempAt + vertical.Start[y] * dstWidth;
                byte* target = (byte*)dstAt + y * dstWidth;
                for (int x = 0; x < dstWidth; x++)
                {
                    float sum = 0;
                    for (int k = 0; k < c.Length; k++)
                        sum += c[k] * first[k * dstWidth + x];
                    // A weighted mean of bytes stays within 0..255 up to rounding error: the clamp covers that.
                    int code = (int)(sum + 0.5f);
                    target[x] = (byte)(code > 255 ? 255 : code);
                }
            });
        }
    }
}
