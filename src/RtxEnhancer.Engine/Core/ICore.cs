namespace RtxEnhancer.Engine;

/// Capabilities reported by the native core (rtxenh.dll).
public sealed record CoreCapabilities(string GpuName, int DriverMajor, int DriverMinor,
    bool VsrAvailable, bool FrucAvailable, int VsrMinDriverMajor, int VsrMinDriverMinor,
    int VsrQualityMin, int VsrQualityMax, float VsrMaxScale, int MaxDimension);

/// Pixel layout of a frame. Rgba8: 4 bytes per pixel. Nv12: Y plane then interleaved UV plane (see FrameLayout).
public enum PixelFormat { Rgba8 = 0, Nv12 = 1 }

/// YCbCr matrix of NV12 frames.
public enum ColorMatrix { Bt709 = 0, Bt601 = 1 }

/// Colour interpretation of NV12 frames: matrix and range (FullRange true = 0..255, false = limited 16..235).
public readonly record struct ColorSpace(ColorMatrix Matrix, bool FullRange);

public static class FrameLayout
{
    /// Tightly packed byte count of one frame. NV12 needs even width and height: width * height * 3 / 2.
    public static int ByteCount(PixelFormat format, int width, int height)
    {
        long bytes = format switch
        {
            PixelFormat.Rgba8 => (long)width * height * 4,
            PixelFormat.Nv12 => (long)width * height * 3 / 2,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        return checked((int)bytes);
    }
}

/// A native session: device, NGX state and capabilities.
public interface ICore : IDisposable
{
    CoreCapabilities Capabilities { get; }

    /// RGBA8 in and out, BT.709 limited range (the default of the native core).
    IVsr CreateVsr(int inWidth, int inHeight, int outWidth, int outHeight, int quality);

    /// Frames in the given format on both sides; colorSpace applies to NV12 frames.
    IVsr CreateVsr(int inWidth, int inHeight, int outWidth, int outHeight, int quality,
        PixelFormat format, ColorSpace colorSpace);

    /// One FRUC instance per process. Frames are in the given format; colorSpace applies to NV12 frames.
    IFruc CreateFruc(int width, int height, PixelFormat format, ColorSpace colorSpace);
}

/// A VSR instance bound to fixed input and output sizes.
public interface IVsr : IDisposable
{
    // Both buffers are tightly packed in the format given at creation: length == FrameLayout.ByteCount(...).
    // For RGBA8 the output alpha is undefined.
    void Process(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut);
}

/// A FRUC instance bound to a fixed frame size. Frames are tightly packed in the format given at creation.
public interface IFruc : IDisposable
{
    /// Feeds the next source frame; timestampMs must increase strictly. output is filled with the frame
    /// interpolated at outTimestampMs, which must lie strictly between the previous and this timestamp.
    /// skip == true only advances the state (output is not used). The first frame must be a skip.
    /// Returns true when the library repeated the previous frame instead of interpolating.
    bool Process(ReadOnlySpan<byte> frame, double timestampMs, double outTimestampMs, Span<byte> output, bool skip);
}
