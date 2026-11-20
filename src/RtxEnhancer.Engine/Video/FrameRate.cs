namespace RtxEnhancer.Engine;

public static class FrameRate
{
    // Common rates; a variable average within 2 % of one of them snaps to it.
    private static readonly (int Num, int Den)[] CommonRates =
    [
        (24000, 1001), (24, 1), (25, 1), (30000, 1001), (30, 1), (48, 1), (50, 1),
        (60000, 1001), (60, 1), (120, 1), (144, 1), (240, 1),
    ];

    private const double VariableTolerance = 0.01;   // |r - avg| / avg above this means variable
    private const double SnapTolerance = 0.02;       // distance to a common rate below this snaps

    /// Returns the constant rate to use and whether the source is variable.
    /// r is r_frame_rate and avg is avg_frame_rate from ffprobe. An invalid average means r is used as is.
    public static (int Num, int Den, bool IsVariable) Resolve(int rNum, int rDen, int avgNum, int avgDen)
    {
        if (avgNum <= 0 || avgDen <= 0)
            return (rNum, rDen, false);

        double r = (double)rNum / rDen;
        double avg = (double)avgNum / avgDen;
        if (Math.Abs(r - avg) / avg <= VariableTolerance)
            return (rNum, rDen, false);

        // Variable: snap to the closest common rate when it is near enough.
        (int Num, int Den) best = CommonRates[0];
        double bestDistance = double.MaxValue;
        foreach (var rate in CommonRates)
        {
            double distance = Math.Abs((double)rate.Num / rate.Den - avg) / avg;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = rate;
            }
        }
        if (bestDistance < SnapTolerance)
            return (best.Num, best.Den, true);

        // Otherwise: the average itself with millihertz precision, reduced.
        long millis = (long)Math.Round(avg * 1000, MidpointRounding.AwayFromZero);
        long divisor = Gcd(millis, 1000);
        return ((int)(millis / divisor), (int)(1000 / divisor), true);
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return Math.Max(a, 1);
    }
}
