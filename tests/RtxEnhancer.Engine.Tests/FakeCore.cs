using RtxEnhancer.Engine;

namespace RtxEnhancer.Engine.Tests;

/// Core double: fixed capabilities, nearest-neighbour scaling, output alpha forced to 0
/// so the engine must not trust the alpha written by the core.
public sealed class FakeCore : ICore
{
    public record struct VsrCall(int InWidth, int InHeight, int OutWidth, int OutHeight, int Quality);

    public List<VsrCall> CreateCalls { get; } = new();

    public CoreCapabilities Capabilities { get; } = new(
        GpuName: "Fake GPU",
        DriverMajor: 621,
        DriverMinor: 14,
        VsrAvailable: true,
        FrucAvailable: false,
        VsrMinDriverMajor: 0,
        VsrMinDriverMinor: 0,
        VsrQualityMin: 1,
        VsrQualityMax: 4,
        VsrMaxScale: 4.0f,
        MaxDimension: 16384);

    public IVsr CreateVsr(int inWidth, int inHeight, int outWidth, int outHeight, int quality)
    {
        CreateCalls.Add(new VsrCall(inWidth, inHeight, outWidth, outHeight, quality));
        return new FakeVsr(inWidth, inHeight, outWidth, outHeight);
    }

    public void Dispose()
    {
    }

    private sealed class FakeVsr(int inWidth, int inHeight, int outWidth, int outHeight) : IVsr
    {
        public void Process(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut)
        {
            if (rgbaIn.Length != inWidth * inHeight * 4) throw new ArgumentException("entrada de tamano incorrecto");
            if (rgbaOut.Length != outWidth * outHeight * 4) throw new ArgumentException("salida de tamano incorrecto");

            for (int y = 0; y < outHeight; y++)
            {
                int sy = (int)((long)y * inHeight / outHeight);
                for (int x = 0; x < outWidth; x++)
                {
                    int sx = (int)((long)x * inWidth / outWidth);
                    int src = (sy * inWidth + sx) * 4;
                    int dst = (y * outWidth + x) * 4;
                    rgbaOut[dst] = rgbaIn[src];
                    rgbaOut[dst + 1] = rgbaIn[src + 1];
                    rgbaOut[dst + 2] = rgbaIn[src + 2];
                    rgbaOut[dst + 3] = 0;
                }
            }
        }

        public void Dispose()
        {
        }
    }
}
