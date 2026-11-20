namespace RtxEnhancer.Engine;

/// Chooses the short segment of a video that the preview processes.
public static class PreviewPlanner
{
    /// Upper bound of the preview length as a fraction of the video. Fixed by the user: it always wins.
    public const double MaxFraction = 0.15;

    /// Preferred preview length in seconds.
    public const double DefaultSeconds = 5.0;

    private static readonly long DefaultTicks = TimeSpan.FromSeconds(DefaultSeconds).Ticks;

    /// Start is clamped so the segment ends inside the video. Length = min(DefaultSeconds, MaxFraction * total),
    /// and at least one frame (1 / fps) when the 15 % cap allows it. Arithmetic is done in ticks, so the
    /// cap and the end of the video are exact.
    public static (TimeSpan Start, TimeSpan Length) Plan(TimeSpan total, TimeSpan cursor, double fps)
    {
        if (total <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(total), "La duración debe ser mayor que cero.");
        if (!(fps > 0) || !double.IsFinite(fps))
            throw new ArgumentOutOfRangeException(nameof(fps), "Los fotogramas por segundo deben ser positivos.");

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
