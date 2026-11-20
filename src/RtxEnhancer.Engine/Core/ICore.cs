namespace RtxEnhancer.Engine;

/// Capabilities reported by the native core (rtxenh.dll).
public sealed record CoreCapabilities(string GpuName, int DriverMajor, int DriverMinor,
    bool VsrAvailable, bool FrucAvailable, int VsrMinDriverMajor, int VsrMinDriverMinor,
    int VsrQualityMin, int VsrQualityMax, float VsrMaxScale, int MaxDimension);

/// A native session: device, NGX state and capabilities.
public interface ICore : IDisposable
{
    CoreCapabilities Capabilities { get; }
    IVsr CreateVsr(int inWidth, int inHeight, int outWidth, int outHeight, int quality);
}

/// A VSR instance bound to fixed input and output sizes.
public interface IVsr : IDisposable
{
    // Both buffers are tightly packed RGBA8: length == width * height * 4. Output alpha is undefined.
    void Process(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut);
}
