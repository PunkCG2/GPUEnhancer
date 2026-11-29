namespace RtxEnhancer.Engine;

/// FRUC interpolation inside the calling process, with one FRUC instance. Used when a job needs a single lane:
/// no worker process is started, and the frames do not travel through a pipe. The timestamps follow the same
/// convention as the lanes: one source interval per frame.
public sealed class InProcessFrameInterpolator : IFrameInterpolator
{
    private const double IntervalMs = 1000.0;

    private readonly IFruc _fruc;
    private readonly int _frameBytes;
    private long _index;
    private long _lastPushedIndex = -1;    // index of the last Push; Skip does not change it
    private bool _disposed;

    /// Creates the FRUC instance of the core. The core is not owned: Dispose releases only the FRUC instance.
    public InProcessFrameInterpolator(ICore core, int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        ArgumentNullException.ThrowIfNull(core);

        _frameBytes = FrameLayout.ByteCount(format, width, height);
        try
        {
            _fruc = core.CreateFruc(width, height, format, colorSpace);
        }
        catch (Exception ex) when (ex is not EngineException)
        {
            throw EngineException.WithDetail("Err_FrucCreateFailed", ex.Message, " ");
        }
    }

    /// At most one phase per frame. The frame for the phase is written into destinations[0].
    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlyMemory<byte> frame, IReadOnlyList<double> phases,
        IReadOnlyList<byte[]> destinations)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ArgumentNullException.ThrowIfNull(destinations);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frame.Length != _frameBytes)
            throw new ArgumentException(EngineText.Get("Err_FrameSizeInterpolator"), nameof(frame));
        if (phases.Count > 1)
            throw new ArgumentException(
                EngineText.Format("Err_TooManyPhasesInProcess", phases.Count), nameof(phases));
        if (destinations.Count != phases.Count)
            throw new ArgumentException("One destination buffer is needed for each phase.", nameof(destinations));
        if (_lastPushedIndex < 0 && phases.Count > 0)
            throw new ArgumentException(EngineText.Get("Err_FirstFrameNoPhases"), nameof(phases));
        foreach (double phase in phases)
        {
            if (!(phase > 0 && phase < 1))
                throw new ArgumentOutOfRangeException(nameof(phases), phase, EngineText.Get("Err_PhaseRange"));
        }
        foreach (byte[] destination in destinations)
        {
            if (destination.Length != _frameBytes)
                throw new ArgumentException("A destination buffer does not have the frame size.",
                    nameof(destinations));
        }

        bool skip = phases.Count == 0;
        double timestampMs = _index * IntervalMs;
        // The phase counts from the last pushed frame, which is further back when frames were skipped.
        double outTimestampMs = skip
            ? double.NaN
            : (_lastPushedIndex + phases[0] * (_index - _lastPushedIndex)) * IntervalMs;

        bool repeated;
        try
        {
            Span<byte> output = skip ? Span<byte>.Empty : destinations[0].AsSpan();
            repeated = _fruc.Process(frame.Span, timestampMs, outTimestampMs, output, skip);
        }
        catch (Exception ex)
        {
            throw EngineException.WithDetail("Err_FrucCoreInterpolate", ex.Message, " ", _index);
        }

        _lastPushedIndex = _index;
        _index++;
        if (skip) return Array.Empty<InterpolatedFrame>();
        return [new InterpolatedFrame(phases[0], destinations[0], repeated)];
    }

    /// Advances the timestamp index by one frame; FRUC is not called.
    public void Skip()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _index++;
    }

    /// Releases the FRUC instance. The core stays usable.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _fruc.Dispose();
    }
}
