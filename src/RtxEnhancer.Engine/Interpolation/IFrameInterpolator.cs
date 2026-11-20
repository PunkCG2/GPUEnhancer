namespace RtxEnhancer.Engine;

/// One interpolated frame. Pixels are owned by the interpolator and valid until its next Push.
public readonly record struct InterpolatedFrame(double Phase, byte[] Pixels, bool Repeated);

/// Produces the frames between two consecutive source frames. Replaceable: the pipeline only depends on this.
public interface IFrameInterpolator : IDisposable
{
    /// Feeds source frame k. phases are the instants wanted between frame k-1 and frame k, each in (0, 1),
    /// and empty for k == 0. Returns one frame per phase, in the same order.
    IReadOnlyList<InterpolatedFrame> Push(ReadOnlySpan<byte> frame, IReadOnlyList<double> phases);
}
