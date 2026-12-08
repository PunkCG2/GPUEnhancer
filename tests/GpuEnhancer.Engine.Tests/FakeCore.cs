using GpuEnhancer.Engine;

namespace GpuEnhancer.Engine.Tests;

/// Core double: fixed capabilities and nearest-neighbour scaling. RGBA output alpha is forced to 0
/// so the engine must not trust the alpha written by the core. NV12 is scaled plane by plane.
/// Programmable: FrameDelay (per frame), FailOnFrame (throws at that zero-based frame) and FrameHook.
public sealed class FakeCore : ICore
{
    public record struct VsrCall(int InWidth, int InHeight, int OutWidth, int OutHeight, int Quality,
        PixelFormat Format = PixelFormat.Rgba8, ColorSpace ColorSpace = default);

    public List<VsrCall> CreateCalls { get; } = new();

    /// Sleep applied to every processed frame.
    public TimeSpan FrameDelay { get; set; } = TimeSpan.Zero;

    /// Zero-based frame index at which Process throws. null = never.
    public int? FailOnFrame { get; set; }

    /// Called with the zero-based frame index before each frame is processed.
    public Action<int>? FrameHook { get; set; }

    /// Zero-based FRUC request (skips included) at which the in-process FRUC throws. null = never.
    public int? FrucFailOnRequest { get; set; }

    /// When set, CreateFruc throws an EngineException with this message.
    public string? FrucCreateError { get; set; }

    /// Every n-th FRUC interpolation is reported as repeated. 0 = never.
    public int FrucRepeatEvery { get; set; }

    /// One FRUC call: the timestamps it received and whether it was a skip.
    public record struct FrucCall(double TimestampMs, double OutTimestampMs, bool Skip);

    /// Every FRUC call made through the instances of this core, in order.
    public List<FrucCall> FrucCalls { get; } = new();

    /// Number of FRUC instances created.
    public int FrucCreateCount { get; private set; }

    /// Whether the capabilities report the HDR converter as available.
    public bool HdrAvailable { get; set; } = true;

    /// Zero-based HDR frame index at which Process throws. null = never.
    public int? HdrFailOnFrame { get; set; }

    /// Sleep applied to every HDR conversion.
    public TimeSpan HdrFrameDelay { get; set; } = TimeSpan.Zero;

    /// Conversions made by every HDR converter of this core (one per frame).
    public int HdrProcessCount { get; private set; }

    /// One HDR converter created: its size, colour space and settings.
    public record struct HdrCall(int Width, int Height, ColorSpace ColorSpace, HdrSettings Settings);

    public List<HdrCall> HdrCreateCalls { get; } = new();

    /// The byte every converted P010 frame is filled with.
    public const byte HdrFill = 0x80;

    private readonly float _maxScale;
    private readonly int _maxDimension;

    public CoreCapabilities Capabilities => new(
        GpuName: "Fake GPU",
        DriverMajor: 621,
        DriverMinor: 14,
        VsrAvailable: true,
        FrucAvailable: false,
        VsrMinDriverMajor: 0,
        VsrMinDriverMinor: 0,
        VsrQualityMin: 1,
        VsrQualityMax: 4,
        VsrMaxScale: _maxScale,
        MaxDimension: _maxDimension,
        HdrAvailable: HdrAvailable,
        HdrMinDriverMajor: 0,
        HdrMinDriverMinor: 0);

    public FakeCore(float maxScale = 4.0f, int maxDimension = 16384)
    {
        _maxScale = maxScale;
        _maxDimension = maxDimension;
    }

    public IHdr CreateHdr(int width, int height, ColorSpace colorSpace, HdrSettings settings)
    {
        if (!HdrAvailable) throw new EngineException(EngineText.Get("Err_HdrUnavailable"));
        HdrCreateCalls.Add(new HdrCall(width, height, colorSpace, settings));
        return new FakeHdr(this, width, height);
    }

    public IFruc CreateFruc(int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        if (FrucCreateError is { } error) throw new EngineException(error);
        FrucCreateCount++;
        IFruc fruc = new GpuEnhancer.FakeWorker.FakeFruc(width, height, format, colorSpace, FrucRepeatEvery);
        IFruc wrapped = FrucFailOnRequest is { } at ? new GpuEnhancer.FakeWorker.FaultyFruc(fruc, at, -1) : fruc;
        return new RecordingFruc(wrapped, FrucCalls);
    }

    // Records the timestamps of every call, then passes the call on.
    private sealed class RecordingFruc(IFruc inner, List<FrucCall> calls) : IFruc
    {
        public bool Process(ReadOnlySpan<byte> frame, double timestampMs, double outTimestampMs, Span<byte> output,
            bool skip)
        {
            calls.Add(new FrucCall(timestampMs, outTimestampMs, skip));
            return inner.Process(frame, timestampMs, outTimestampMs, output, skip);
        }

        public void Dispose() => inner.Dispose();
    }

    public IVsr CreateVsr(int inWidth, int inHeight, int outWidth, int outHeight, int quality,
        PixelFormat format, ColorSpace colorSpace)
    {
        CreateCalls.Add(new VsrCall(inWidth, inHeight, outWidth, outHeight, quality, format, colorSpace));
        return new FakeVsr(this, inWidth, inHeight, outWidth, outHeight, format);
    }

    public void Dispose()
    {
    }

    // Fills the P010 output with HdrFill and checks both buffer sizes like the native converter does.
    private sealed class FakeHdr(FakeCore owner, int width, int height) : IHdr
    {
        private int _frame;

        public void Process(ReadOnlySpan<byte> nv12, Span<byte> p010)
        {
            if (nv12.Length != FrameLayout.ByteCount(PixelFormat.Nv12, width, height))
                throw new ArgumentException("entrada de tamano incorrecto");
            if (p010.Length != FrameLayout.ByteCount(PixelFormat.P010, width, height))
                throw new ArgumentException("salida de tamano incorrecto");

            int index = _frame++;
            owner.HdrProcessCount++;
            if (owner.HdrFrameDelay > TimeSpan.Zero) Thread.Sleep(owner.HdrFrameDelay);
            if (owner.HdrFailOnFrame == index) throw new InvalidOperationException("fallo programado de HDR");

            p010.Fill(HdrFill);
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeVsr(FakeCore owner, int inWidth, int inHeight, int outWidth, int outHeight,
        PixelFormat format) : IVsr
    {
        private int _frame;

        public void Process(ReadOnlySpan<byte> input, Span<byte> output)
        {
            if (input.Length != FrameLayout.ByteCount(format, inWidth, inHeight))
                throw new ArgumentException("entrada de tamano incorrecto");
            if (output.Length != FrameLayout.ByteCount(format, outWidth, outHeight))
                throw new ArgumentException("salida de tamano incorrecto");

            int index = _frame++;
            owner.FrameHook?.Invoke(index);
            if (owner.FrameDelay > TimeSpan.Zero) Thread.Sleep(owner.FrameDelay);
            if (owner.FailOnFrame == index) throw new InvalidOperationException("fallo programado del núcleo");

            if (format == PixelFormat.Nv12)
                ScaleNv12(input, output);
            else
                ScaleRgba(input, output);
        }

        private void ScaleRgba(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut)
        {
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

        // NV12: Y plane (stride = width), then interleaved UV plane (one pair per 2x2 luma block).
        private void ScaleNv12(ReadOnlySpan<byte> src, Span<byte> dst)
        {
            for (int y = 0; y < outHeight; y++)
            {
                int sy = (int)((long)y * inHeight / outHeight);
                for (int x = 0; x < outWidth; x++)
                {
                    int sx = (int)((long)x * inWidth / outWidth);
                    dst[y * outWidth + x] = src[sy * inWidth + sx];
                }
            }

            int srcUv = inWidth * inHeight;
            int dstUv = outWidth * outHeight;
            int inCw = inWidth / 2, inCh = inHeight / 2, outCw = outWidth / 2, outCh = outHeight / 2;
            for (int cy = 0; cy < outCh; cy++)
            {
                int scy = (int)((long)cy * inCh / outCh);
                for (int cx = 0; cx < outCw; cx++)
                {
                    int scx = (int)((long)cx * inCw / outCw);
                    int s = srcUv + (scy * inCw + scx) * 2;
                    int d = dstUv + (cy * outCw + cx) * 2;
                    dst[d] = src[s];
                    dst[d + 1] = src[s + 1];
                }
            }
        }

        public void Dispose()
        {
        }
    }
}
