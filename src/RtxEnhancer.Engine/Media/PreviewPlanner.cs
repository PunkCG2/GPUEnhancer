namespace RtxEnhancer.Engine;

/// Chooses the short segment of a video that the preview processes.
public static class PreviewPlanner
{
    /// Upper bound of the preview length as a fraction of the video. Fixed by the user: it always wins.
    public const double MaxFraction = 0.15;

    /// Preferred preview length in seconds.
    public const double DefaultSeconds = 5.0;

    /// Shortest clip the preview player is given. The Windows player does not report the duration of a clip
    /// shorter than one second and then cannot go back to its start: the clip plays once and stops. Measured:
    /// 0.23 s, 0.51 s and 0.75 s stall, 1.0 s and 1.5 s loop. The margin covers a frame of rounding.
    public const double MinPlayableSeconds = 1.5;

    /// How many extra times a preview of this length is repeated inside its clip so that the clip lasts at least
    /// MinPlayableSeconds. 0 when it is long enough already.
    public static int ExtraRepeats(TimeSpan length)
    {
        if (length <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(length), EngineText.Get("Err_DurationPositive"));
        return Math.Max(0, (int)Math.Ceiling(MinPlayableSeconds / length.TotalSeconds) - 1);
    }

    private static readonly long DefaultTicks = TimeSpan.FromSeconds(DefaultSeconds).Ticks;

    /// Start is clamped so the segment ends inside the video. Length = min(DefaultSeconds, MaxFraction * total),
    /// and at least one frame (1 / fps) when the 15 % cap allows it. Arithmetic is done in ticks, so the
    /// cap and the end of the video are exact.
    public static (TimeSpan Start, TimeSpan Length) Plan(TimeSpan total, TimeSpan cursor, double fps)
    {
        if (total <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(total), EngineText.Get("Err_DurationPositive"));
        if (!(fps > 0) || !double.IsFinite(fps))
            throw new ArgumentOutOfRangeException(nameof(fps), EngineText.Get("Err_FpsPositive"));

        long totalTicks = total.Ticks;
        long capTicks = (long)decimal.Floor(totalTicks * (decimal)MaxFraction);
        long frameTicks = (long)Math.Ceiling(TimeSpan.TicksPerSecond / fps);

        long length = Math.Min(DefaultTicks, capTicks);
        if (length < frameTicks && frameTicks <= capTicks)
            length = frameTicks;

        long start = Math.Clamp(cursor.Ticks, 0, totalTicks - length);
        return (new TimeSpan(start), new TimeSpan(length));
    }
}
