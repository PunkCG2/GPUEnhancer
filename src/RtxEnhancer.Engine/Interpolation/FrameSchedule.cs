using System.Numerics;

namespace RtxEnhancer.Engine;

/// One output frame. SourceIndex is the real frame before it; Phase is its position between that frame
/// and the next one, in [0, 1). Phase 0 means the output frame is the source frame itself.
public readonly record struct OutputFrame(long Index, long SourceIndex, double Phase);

/// Maps output frames to source frames for a constant frame-rate conversion (25, 24, 30 -> 60 or 120).
/// Output frame j is at position j * src / out, in units of source frames. All of it is exact integer arithmetic
/// (BigInteger); the phase becomes a double only when it is returned.
public sealed class FrameSchedule
{
    // Position in source frames of output frame j is j * A / B, with A = srcNum * outDen and B = srcDen * outNum.
    private readonly BigInteger _a;
    private readonly BigInteger _b;
    private readonly long _period;

    private static readonly int[] AllowedTargets = [60, 120];

    // An integer multiple within 0.2 % of the target is used as the output rate: 2 per 1000 of the target.
    private const long MultipleTolerancePerMille = 2;

    private FrameSchedule(int srcNum, int srcDen, int outNum, int outDen, int lanes)
    {
        SrcNum = srcNum;
        SrcDen = srcDen;
        OutNum = outNum;
        OutDen = outDen;
        Lanes = lanes;
        _a = (BigInteger)srcNum * outDen;
        _b = (BigInteger)srcDen * outNum;
        _period = (long)(_a / BigInteger.GreatestCommonDivisor(_a, _b));
    }

    public int SrcNum { get; }
    public int SrcDen { get; }

    /// Output frame rate as a reduced or exact rational (60/1, 120/1, or srcNum * n / srcDen for an integer n).
    public int OutNum { get; }
    public int OutDen { get; }

    /// Interpolated frames that can fall inside one source interval: the number of worker lanes needed.
    public int Lanes { get; }

    /// Output frames whose instant lies inside the first sourceFrames source frames: those with position < n.
    public long OutputCount(long sourceFrames)
    {
        if (sourceFrames <= 0) return 0;
        // ceil(n * B / A): the count of j >= 0 with j * A < n * B.
        BigInteger n = sourceFrames;
        return (long)((n * _b + _a - 1) / _a);
    }

    /// Output frames whose SourceIndex is k, in index order.
    public IReadOnlyList<OutputFrame> ForSource(long k)
    {
        if (k < 0) throw new ArgumentOutOfRangeException(nameof(k));

        var list = new List<OutputFrame>();
        BigInteger kb = (BigInteger)k * _b;
        BigInteger j = (kb + _a - 1) / _a;   // first j with j * A >= k * B
        BigInteger limit = (BigInteger)(k + 1) * _b;
        for (; j * _a < limit; j++)
        {
            BigInteger position = j * _a;
            BigInteger remainder = position % _b;
            double phase = remainder.IsZero ? 0.0 : (double)remainder / (double)_b;
            list.Add(new OutputFrame((long)j, k, phase));
        }
        return list;
    }

    /// Creates the schedule for a source rate srcNum/srcDen and a target of 60 or 120 frames per second.
    /// An integer multiple of the source is used when it is within 0.2 % of the target (30000/1001 -> 60000/1001);
    /// otherwise the target itself is the output rate.
    public static FrameSchedule Create(int srcNum, int srcDen, int targetFps)
    {
        if (srcNum <= 0 || srcDen <= 0)
            throw new EngineException("La velocidad de fotogramas del video no es válida.");
        if (!AllowedTargets.Contains(targetFps))
            throw new EngineException($"Los fotogramas por segundo de destino deben ser 60 o 120; se pidió {targetFps}.");

        // Source at or above the target (within 0.2 %): nothing to interpolate.
        // srcNum / srcDen >= targetFps * 0.998, in integers.
        if ((long)srcNum * 1000 >= (long)targetFps * 998 * srcDen)
            throw new EngineException(
                $"El video ya tiene {srcNum}/{srcDen} fps, igual o superior a {targetFps} fps; no hay fotogramas que interpolar.");

        // Integer multiple n >= 2 of the source closest to the target: n = round(target / src).
        long n = ((long)targetFps * 2 * srcDen + srcNum) / (2L * srcNum);
        int outNum = targetFps;
        int outDen = 1;
        if (n >= 2)
        {
            // |src * n - target| / target < 0.2 %, in integers: |srcNum * n - target * srcDen| * 1000 < 2 * target * srcDen.
            long diff = Math.Abs(srcNum * n - (long)targetFps * srcDen);
            if (diff * 1000 < (long)targetFps * srcDen * MultipleTolerancePerMille)
            {
                long num = srcNum * n;
                long gcd = Gcd(num, srcDen);
                outNum = checked((int)(num / gcd));
                outDen = checked((int)(srcDen / gcd));
            }
        }

        var provisional = new FrameSchedule(srcNum, srcDen, outNum, outDen, lanes: 0);
        return new FrameSchedule(srcNum, srcDen, outNum, outDen, provisional.ComputeLanes());
    }

    // Maximum number of non-zero phases among the source frames of one period.
    private int ComputeLanes()
    {
        int lanes = 0;
        for (long k = 0; k < _period; k++)
        {
            int count = 0;
            foreach (OutputFrame f in ForSource(k))
                if (f.Phase != 0) count++;
            lanes = Math.Max(lanes, count);
        }
        return lanes;
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return Math.Max(a, 1);
    }
}
