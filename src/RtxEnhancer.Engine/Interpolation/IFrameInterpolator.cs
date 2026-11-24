namespace RtxEnhancer.Engine;

/// One interpolated frame. Pixels is the destination buffer that Push was given for this phase.
public readonly record struct InterpolatedFrame(double Phase, byte[] Pixels, bool Repeated);

/// Produces the frames between two consecutive source frames. Replaceable: the pipeline only depends on this.
public interface IFrameInterpolator : IDisposable
{
    /// Feeds source frame k. phases are the instants wanted between frame k-1 and frame k, each in (0, 1),
    /// and empty for k == 0. destinations holds one buffer of the frame size per phase; the frame for phase i is
    /// written into destinations[i] and returned in the same order. frame is only read during the call: the caller
    /// may reuse it once Push returns.
    IReadOnlyList<InterpolatedFrame> Push(ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases,
        IReadOnlyList<byte[]> destinations);

    /// Passes over one source frame that is not pushed: nothing is computed, but the timestamps of the next Push
    /// stay the ones they would have had if the frame had been pushed.
    void Skip();
}
