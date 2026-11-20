using RtxEnhancer.Engine;

namespace RtxEnhancer.FakeWorker;

/// FRUC double: linear blend of the two real frames around the requested instant. It never reports a repeat,
/// unless repeatEvery > 0, in which case every repeatEvery-th interpolation returns the previous frame and
/// reports it as repeated.
public sealed class FakeFruc(int width, int height, PixelFormat format, ColorSpace colorSpace, int repeatEvery = 0)
    : IFruc
{
    private readonly int _frameBytes = FrameLayout.ByteCount(format, width, height);
    private byte[]? _previous;
    private double _previousTimestampMs;
    private int _interpolations;

    public bool Process(ReadOnlySpan<byte> frame, double timestampMs, double outTimestampMs, Span<byte> output,
        bool skip)
    {
        if (frame.Length != _frameBytes)
            throw new ArgumentException("fotograma de tamaño incorrecto");

        bool repeated = false;
        if (!skip)
        {
            if (_previous is null)
                throw new InvalidOperationException("falta el fotograma anterior");

            _interpolations++;
            if (repeatEvery > 0 && _interpolations % repeatEvery == 0)
            {
                _previous.AsSpan().CopyTo(output);
                repeated = true;
            }
            else
            {
                double fraction = (outTimestampMs - _previousTimestampMs) / (timestampMs - _previousTimestampMs);
                for (int i = 0; i < _frameBytes; i++)
                {
                    double a = _previous[i];
                    double value = Math.Round(a + (frame[i] - a) * fraction, MidpointRounding.AwayFromZero);
                    output[i] = (byte)Math.Clamp(value, 0, 255);
                }
            }
        }

        _previous ??= new byte[_frameBytes];
        frame.CopyTo(_previous);
        _previousTimestampMs = timestampMs;
        return repeated;
    }

    public void Dispose()
    {
    }
}

/// Decorator that fails or hangs on a given request (zero-based, counting skip requests too).
/// failAt or hangAt equal to -1 disables it.
public sealed class FaultyFruc(IFruc inner, int failAt, int hangAt) : IFruc
{
    private int _calls;

    public bool Process(ReadOnlySpan<byte> frame, double timestampMs, double outTimestampMs, Span<byte> output,
        bool skip)
    {
        int index = _calls++;
        if (index == failAt)
            throw new InvalidOperationException($"fallo programado del auxiliar en el fotograma {index}");
        if (index == hangAt)
            Thread.Sleep(Timeout.Infinite);
        return inner.Process(frame, timestampMs, outTimestampMs, output, skip);
    }

    public void Dispose() => inner.Dispose();
}
