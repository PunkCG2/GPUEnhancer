namespace RtxEnhancer.Engine;

/// Plans the gaps left by repeated frames (copies) that are skipped before interpolation. A copy may only sit where
/// the schedule has room for it: at frame 1 or later for a constant rate, and strictly inside a slow-motion section
/// for a SpeedSchedule. Outputs remaps the frames of a hole so that their phases are measured across the hole.
public sealed class CopyGaps
{
    /// Most copies in a row that may be skipped.
    public const int MaxCopies = 2;

    private readonly IFrameSchedule _schedule;

    public CopyGaps(IFrameSchedule schedule, int maxCopies = MaxCopies)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        if (maxCopies < 0)
            throw new ArgumentOutOfRangeException(nameof(maxCopies));

        _schedule = schedule;
        MaxConsecutiveCopies = maxCopies;
        // A hole of up to maxCopies + 1 intervals, each with schedule.Lanes + 1 slots. The first slot is the anchor.
        Lanes = (maxCopies + 1) * (schedule.Lanes + 1) - 1;
    }

    /// The most copies in a row that may be skipped.
    public int MaxConsecutiveCopies { get; }

    /// Interpolation lanes needed when copies are skipped.
    public int Lanes { get; }

    /// True when source frame k may be a copy. Frame 0 never is: it has no earlier frame to match.
    public bool CanBeCopy(long k)
    {
        if (k < 0) return false;

        switch (_schedule)
        {
            case FrameSchedule:
                return k >= 1;
            case SpeedSchedule speed:
                foreach (SlowRange r in speed.Ranges)
                {
                    if (r.StartFrame < k && k < r.EndFrame)
                        return true;
                }
                return false;
            default:
                throw new NotSupportedException("Unknown frame schedule type.");
        }
    }

    /// Output frames whose SourceIndex is in [a, b), in order, with SourceIndex a. Phase is measured from a across
    /// the whole hole: ((k - a) + phase) / (b - a). Indices are kept. For b == a + 1 this is ForSource(a).
    public IReadOnlyList<OutputFrame> Outputs(long a, long b)
    {
        if (a < 0 || b <= a)
            throw new ArgumentOutOfRangeException(nameof(b));

        var list = new List<OutputFrame>();
        double span = b - a;
        for (long k = a; k < b; k++)
        {
            foreach (OutputFrame f in _schedule.ForSource(k))
            {
                double phase = ((k - a) + f.Phase) / span;
                list.Add(new OutputFrame(f.Index, a, phase));
            }
        }
        return list;
    }
}
