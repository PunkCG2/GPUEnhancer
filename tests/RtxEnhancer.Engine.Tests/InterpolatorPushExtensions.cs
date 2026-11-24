using RtxEnhancer.Engine;

namespace RtxEnhancer.Engine.Tests;

/// Test helper: Push with fresh destination buffers of the frame size, one per phase.
internal static class InterpolatorPushExtensions
{
    public static IReadOnlyList<InterpolatedFrame> Push(this IFrameInterpolator interpolator,
        ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases)
    {
        var destinations = new byte[phases.Count][];
        for (int i = 0; i < destinations.Length; i++)
            destinations[i] = new byte[frame.Length];
        return interpolator.Push(frame, phases, destinations);
    }
}
