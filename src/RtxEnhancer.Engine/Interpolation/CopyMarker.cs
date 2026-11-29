namespace RtxEnhancer.Engine;

/// Decides, frame by frame, whether a decoded frame is a copy of the last kept frame. Frames are given in order,
/// starting at frame 0, which is always kept. A frame is a copy when the gaps allow it at that index, fewer than
/// MaxConsecutiveCopies copies were marked in a row, and CopyDetector.IsCopy finds it equal to the reference.
internal sealed class CopyMarker
{
    private readonly CopyGaps _gaps;
    private readonly int _width;
    private readonly int _height;
    // Private copy of the last kept frame, NV12.
    private readonly byte[] _reference;
    private long _k;
    private int _run;

    public CopyMarker(CopyGaps gaps, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(gaps);
        if (width <= 0 || width % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0 || height % 2 != 0)
            throw new ArgumentOutOfRangeException(nameof(height));

        _gaps = gaps;
        _width = width;
        _height = height;
        _reference = new byte[width * height * 3 / 2];
    }

    /// Takes the next decoded frame (NV12, width x height). Returns true when it is a copy and may be skipped.
    public bool Next(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != _reference.Length)
            throw new ArgumentException($"Frame must be {_reference.Length} bytes (NV12 {_width}x{_height}).", nameof(frame));

        long k = _k++;
        bool copy = k > 0
            && _gaps.CanBeCopy(k)
            && _run < _gaps.MaxConsecutiveCopies
            && CopyDetector.IsCopy(frame, _reference, _width, _height);

        if (copy)
        {
            _run++;
            return true;
        }

        frame.CopyTo(_reference);
        _run = 0;
        return false;
    }
}
