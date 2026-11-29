namespace RtxEnhancer.Engine;

/// Lane 0 runs in process; the other phases go to worker lanes. Pipes cost time per frame: measured +30 % at 60 fps
/// on a clean clip when the single lane went through a worker. So the first phase stays in this process, and only
/// the extra phases travel to the workers. Both interpolators get every pushed frame, so they keep the same history.
internal sealed class HybridFrameInterpolator(InProcessFrameInterpolator first, FrucLaneInterpolator rest)
    : IFrameInterpolator
{
    /// Phase 0 goes to the in-process FRUC; phases 1 and up go to the lanes. The lanes run on another thread while
    /// the in-process FRUC runs here, so the two GPU jobs overlap.
    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases,
        IReadOnlyList<byte[]> destinations)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ArgumentNullException.ThrowIfNull(destinations);
        if (destinations.Count != phases.Count)
            throw new ArgumentException("One destination buffer is needed for each phase.", nameof(destinations));

        int count = phases.Count;
        double[] firstPhases = count > 0 ? [phases[0]] : [];
        byte[][] firstDestinations = count > 0 ? [destinations[0]] : [];
        double[] restPhases = count > 1 ? phases.Skip(1).ToArray() : [];
        byte[][] restDestinations = count > 1 ? destinations.Skip(1).ToArray() : [];

        // The lanes start first, so that they overlap with the in-process FRUC. A Push with no lane phase is only
        // bookkeeping for the lanes, so it runs here.
        IReadOnlyList<InterpolatedFrame> restFrames = [];
        Task<IReadOnlyList<InterpolatedFrame>>? restTask = null;
        if (restPhases.Length > 0)
            restTask = Task.Run(() => rest.Push(frame, restPhases, restDestinations));
        else
            restFrames = rest.Push(frame, restPhases, restDestinations);

        IReadOnlyList<InterpolatedFrame> firstFrames;
        try
        {
            firstFrames = first.Push(frame, firstPhases, firstDestinations);
        }
        catch
        {
            // The lanes read the caller's frame until their task ends, so wait for them before the caller reuses it.
            if (restTask is not null)
            {
                try
                {
                    restTask.Wait();
                }
                catch (AggregateException)
                {
                    // The in-process failure is the one reported.
                }
            }
            throw;
        }

        if (restTask is not null)
            restFrames = restTask.GetAwaiter().GetResult();

        var result = new List<InterpolatedFrame>(count);
        result.AddRange(firstFrames);
        result.AddRange(restFrames);
        return result;
    }

    /// Both interpolators skip the frame, so their timestamps stay in step.
    public void Skip()
    {
        first.Skip();
        rest.Skip();
    }

    /// Only the lanes have processes to kill; the in-process FRUC has nothing to abort.
    public void Abort() => rest.Abort();

    /// Disposes the lanes first, then the in-process FRUC. The second one is disposed even if the first throws.
    public void Dispose()
    {
        try
        {
            rest.Dispose();
        }
        finally
        {
            first.Dispose();
        }
    }
}
