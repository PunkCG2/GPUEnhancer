namespace RtxEnhancer.Engine;

/// FRUC interpolation inside the calling process, with one FRUC instance. Used when a job needs a single lane:
/// no worker process is started, and the frames do not travel through a pipe. The timestamps follow the same
/// convention as the lanes: one source interval per frame.
public sealed class InProcessFrameInterpolator : IFrameInterpolator
{
    private const double IntervalMs = 1000.0;

    private readonly IFruc _fruc;
    private readonly int _frameBytes;
    private readonly byte[] _output;
    private long _index;
    private bool _disposed;

    /// Creates the FRUC instance of the core. The core is not owned: Dispose releases only the FRUC instance.
    public InProcessFrameInterpolator(ICore core, int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        ArgumentNullException.ThrowIfNull(core);

        _frameBytes = FrameLayout.ByteCount(format, width, height);
        _output = new byte[_frameBytes];
        try
        {
            _fruc = core.CreateFruc(width, height, format, colorSpace);
        }
        catch (Exception ex) when (ex is not EngineException)
        {
            throw new EngineException($"No se pudo crear la interpolación FRUC: {ex.Message}");
        }
    }

    /// At most one phase per frame. The returned pixels belong to this interpolator and are valid until the next Push.
    public IReadOnlyList<InterpolatedFrame> Push(ReadOnlySpan<byte> frame, IReadOnlyList<double> phases)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frame.Length != _frameBytes)
            throw new ArgumentException("El fotograma no tiene el tamaño del interpolador.", nameof(frame));
        if (phases.Count > 1)
            throw new ArgumentException(
                $"Se piden {phases.Count} fotogramas y el interpolador en proceso produce como mucho uno.", nameof(phases));
        if (_index == 0 && phases.Count > 0)
            throw new ArgumentException("El primer fotograma no admite fases.", nameof(phases));
        foreach (double phase in phases)
        {
            if (!(phase > 0 && phase < 1))
                throw new ArgumentOutOfRangeException(nameof(phases), phase, "Las fases deben estar en (0, 1).");
        }

        bool skip = phases.Count == 0;
        double timestampMs = _index * IntervalMs;
        double outTimestampMs = skip ? double.NaN : (_index - 1 + phases[0]) * IntervalMs;

        bool repeated;
        try
        {
            Span<byte> output = skip ? Span<byte>.Empty : _output.AsSpan();
            repeated = _fruc.Process(frame, timestampMs, outTimestampMs, output, skip);
        }
        catch (Exception ex)
        {
            throw new EngineException($"Error del núcleo al interpolar el fotograma {_index}: {ex.Message}");
        }

        _index++;
        if (skip) return Array.Empty<InterpolatedFrame>();
        return [new InterpolatedFrame(phases[0], _output, repeated)];
    }

    /// Releases the FRUC instance. The core stays usable.
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _fruc.Dispose();
    }
}
