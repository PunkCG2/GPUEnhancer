namespace RtxEnhancer.Engine;

/// Maps source frames to output frames. FrameSchedule is the constant-rate implementation; SpeedSchedule adds
/// slow-motion sections.
public interface IFrameSchedule
{
    /// Output frame rate as a rational: OutNum / OutDen frames per second.
    int OutNum { get; }
    int OutDen { get; }

    /// Interpolated frames that can fall inside one source interval: the number of worker lanes needed.
    int Lanes { get; }

    /// Output frames produced by the first sourceFrames source frames.
    long OutputCount(long sourceFrames);

    /// Output frames whose SourceIndex is k, in index order.
    IReadOnlyList<OutputFrame> ForSource(long k);
}
