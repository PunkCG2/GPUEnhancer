using System.Numerics;

namespace GpuEnhancer.Engine;

/// Source frames [StartFrame, EndFrame) relative to the segment start, played Factor times slower. Frames tells who
/// makes the extra frames: the FRUC interpolator or the decoder (ffmpeg minterpolate).
public readonly record struct SlowRange(long StartFrame, long EndFrame, int Factor, SlowFrames Frames = SlowFrames.Fruc);

/// Frame schedule with up to three slow-motion sections. The output rate is the source rate; each source frame
/// inside a section of factor f becomes f output frames, with phases 0, 1/f, ..., (f-1)/f.
/// All of it is exact integer arithmetic. The schedule keeps one entry per section, never one per frame.
public sealed class SpeedSchedule : IFrameSchedule
{
    /// Maximum number of slow-motion sections.
    public const int MaxSections = 3;

    // Extra output frames added by the ranges before index i: _extraBefore[i] for i in [0, Ranges.Count].
    private readonly long[] _extraBefore;

    private SpeedSchedule(int srcNum, int srcDen, SlowRange[] ranges)
    {
        OutNum = srcNum;
        OutDen = srcDen;
        Ranges = ranges;

        _extraBefore = new long[ranges.Length + 1];
        int lanes = 1;
        for (int i = 0; i < ranges.Length; i++)
        {
            SlowRange r = ranges[i];
            _extraBefore[i + 1] = _extraBefore[i] + (r.Factor - 1) * (r.EndFrame - r.StartFrame);
            // Only FRUC sections interpolate in this process or in the workers; CPU sections are done by the decoder.
            if (r.Frames == SlowFrames.Fruc)
                lanes = Math.Max(lanes, r.Factor - 1);
        }
        Lanes = lanes;
    }

    /// The schedule the pipeline drives, in decoded-frame space. The decoder expands each Ffmpeg range into its
    /// Factor x length plain frames, so those ranges are dropped here and the later ranges move by (Factor-1)*length.
    /// Only the FRUC ranges remain; Lanes comes from them alone. Source-space Ranges are not changed.
    public IFrameSchedule ForDecodedFrames()
    {
        var fruc = new List<SlowRange>(Ranges.Count);
        long shift = 0;
        foreach (SlowRange r in Ranges)
        {
            if (r.Frames == SlowFrames.Ffmpeg)
            {
                shift += (r.Factor - 1) * (r.EndFrame - r.StartFrame);
                continue;
            }
            fruc.Add(r with { StartFrame = r.StartFrame + shift, EndFrame = r.EndFrame + shift });
        }
        return new SpeedSchedule(OutNum, OutDen, fruc.ToArray());
    }

    /// Output frame rate: the source rate srcNum / srcDen.
    public int OutNum { get; }
    public int OutDen { get; }

    /// Interpolated frames inside one source interval: 1 for factor 2, 3 for factor 4, 1 without sections.
    public int Lanes { get; }

    /// Slow-motion sections after snapping, sorted by StartFrame and non-overlapping.
    public IReadOnlyList<SlowRange> Ranges { get; }

    /// segmentStart = job.Start ?? 0. Snaps each section to round(t * srcNum / srcDen) frames, relative to segmentStart.
    /// Throws EngineException on more than 3 sections, a factor other than 2 or 4, an empty section after snapping,
    /// or overlapping sections.
    public static SpeedSchedule Create(int srcNum, int srcDen, TimeSpan segmentStart, IReadOnlyList<SlowSection> sections)
    {
        if (srcNum <= 0 || srcDen <= 0)
            throw new EngineException(EngineText.Get("Err_InvalidFps"));
        if (sections.Count > MaxSections)
            throw new EngineException(EngineText.Get("Err_SlowTooMany"));

        var ranges = new List<SlowRange>(sections.Count);
        foreach (SlowSection section in sections)
        {
            if (section.Factor != 2 && section.Factor != 4)
                throw new EngineException(EngineText.Format("Err_SlowFactor", section.Factor));

            long start = SnapToFrame(section.Start, segmentStart, srcNum, srcDen);
            long end = SnapToFrame(section.End, segmentStart, srcNum, srcDen);
            if (end <= start)
                throw new EngineException(EngineText.Get("Err_SlowEmpty"));

            ranges.Add(new SlowRange(start, end, section.Factor, section.Frames));
        }

        ranges.Sort((a, b) => a.StartFrame.CompareTo(b.StartFrame));
        for (int i = 1; i < ranges.Count; i++)
        {
            // Touching (end == next start) is allowed; sharing any frame is not.
            if (ranges[i].StartFrame < ranges[i - 1].EndFrame)
                throw new EngineException(EngineText.Get("Err_SlowOverlap"));
        }

        return new SpeedSchedule(srcNum, srcDen, ranges.ToArray());
    }

    /// Output frames produced by the first sourceFrames source frames.
    public long OutputCount(long sourceFrames)
    {
        if (sourceFrames <= 0) return 0;

        long count = sourceFrames;
        foreach (SlowRange r in Ranges)
        {
            if (sourceFrames <= r.StartFrame) break;
            long covered = Math.Min(r.EndFrame, sourceFrames) - r.StartFrame;
            count += (r.Factor - 1) * covered;
        }
        return count;
    }

    /// Output frames whose SourceIndex is k, in index order. Inside a section of factor f these are f frames; elsewhere
    /// one frame with phase 0. The Index is cumulative: k plus the extra frames of the sections before it.
    public IReadOnlyList<OutputFrame> ForSource(long k)
    {
        if (k < 0) throw new ArgumentOutOfRangeException(nameof(k));

        for (int i = 0; i < Ranges.Count; i++)
        {
            SlowRange r = Ranges[i];
            if (k < r.StartFrame)
                break;   // k lies between the previous section and this one: a plain frame.
            if (k < r.EndFrame)
            {
                long first = k + _extraBefore[i] + (r.Factor - 1) * (k - r.StartFrame);
                var frames = new List<OutputFrame>(r.Factor);
                for (int p = 0; p < r.Factor; p++)
                    frames.Add(new OutputFrame(first + p, k, (double)p / r.Factor));
                return frames;
            }
        }

        // A plain frame: all sections before k add their extra frames.
        int before = 0;
        while (before < Ranges.Count && Ranges[before].EndFrame <= k)
            before++;
        return [new OutputFrame(k + _extraBefore[before], k, 0.0)];
    }

    // round(t * srcNum / srcDen) frames, relative to segmentStart, halves rounded up. Times before the segment give 0.
    private static long SnapToFrame(TimeSpan t, TimeSpan segmentStart, int srcNum, int srcDen)
    {
        long ticks = t.Ticks - segmentStart.Ticks;
        if (ticks <= 0) return 0;

        BigInteger numerator = (BigInteger)ticks * srcNum;
        BigInteger denominator = (BigInteger)TimeSpan.TicksPerSecond * srcDen;
        BigInteger quotient = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
        if (2 * remainder >= denominator)
            quotient += 1;
        return (long)quotient;
    }
}
