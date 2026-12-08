using System.Runtime.InteropServices;
using System.Text;

namespace GpuEnhancer.Engine;

/// ICore backed by gpuenh.dll. Not exercised by tests in this milestone; tested against the real DLL later.
public sealed class NativeCore : ICore
{
    private const uint ExpectedAbiVersion = 1;
    private const int CapabilitiesSize = 172;   // sizeof(gpuenh_capabilities), x64
    private const int FrameSize = 40;           // sizeof(gpuenh_frame), x64
    private const int GpuNameBytes = 128;

    private nint _session;
    private readonly HashSet<NativeVsr> _vsrs = new();
    private readonly HashSet<NativeFruc> _frucs = new();
    private readonly HashSet<NativeHdr> _hdrs = new();

    public CoreCapabilities Capabilities { get; }

    /// nvidiaDllDir: folder that contains nvngx_vsr.dll. null means the folder of gpuenh.dll.
    public NativeCore(string? nvidiaDllDir = null) : this(nvidiaDllDir, enableVsr: true)
    {
    }

    /// enableVsr false creates a session without NGX / VSR (GPUENH_SESSION_NO_VSR): FRUC works, VSR is unavailable
    /// and nvngx_vsr.dll is not needed.
    public NativeCore(string? nvidiaDllDir, bool enableVsr)
    {
        CheckNativeLayout();

        uint abi;
        try
        {
            abi = NativeMethods.gpuenh_abi_version();
        }
        catch (DllNotFoundException)
        {
            throw new EngineException(EngineText.Get("Err_NativeDllNotFound"));
        }
        catch (EntryPointNotFoundException)
        {
            throw new EngineException(EngineText.Get("Err_NativeDllNoEntryPoint"));
        }

        if (abi != ExpectedAbiVersion)
            throw new EngineException(EngineText.Format("Err_NativeAbiMismatch", abi, ExpectedAbiVersion));

        NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_session_create_ex(nvidiaDllDir,
            enableVsr ? 0u : GpuenhSessionFlags.NoVsr, out _session));

        try
        {
            Capabilities = QueryCapabilities(_session);
        }
        catch
        {
            NativeMethods.gpuenh_session_destroy(_session);
            _session = 0;
            throw;
        }
    }

    public IVsr CreateVsr(int inWidth, int inHeight, int outWidth, int outHeight, int quality,
        PixelFormat format, ColorSpace colorSpace)
    {
        ObjectDisposedException.ThrowIf(_session == 0, this);

        NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_vsr_create(_session,
            (uint)inWidth, (uint)inHeight, (uint)outWidth, (uint)outHeight, (uint)quality, out nint vsr));

        // The native default is BT.709 limited range; the colour space is set on every new instance.
        int status = NativeMethods.gpuenh_vsr_set_colorspace(vsr,
            colorSpace.Matrix == ColorMatrix.Bt601 ? (int)GpuenhMatrix.Bt601 : (int)GpuenhMatrix.Bt709,
            colorSpace.FullRange ? 1 : 0);
        if (status != (int)GpuenhStatus.Ok)
        {
            NativeMethods.gpuenh_vsr_destroy(vsr);
            NativeErrors.ThrowIfFailed(status);
        }

        var wrapper = new NativeVsr(vsr, inWidth, inHeight, outWidth, outHeight, format, Forget);
        _vsrs.Add(wrapper);
        return wrapper;
    }

    public IFruc CreateFruc(int width, int height, PixelFormat format, ColorSpace colorSpace)
    {
        ObjectDisposedException.ThrowIf(_session == 0, this);

        NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_fruc_create(_session, (uint)width, (uint)height, out nint fruc));

        int status = NativeMethods.gpuenh_fruc_set_colorspace(fruc,
            colorSpace.Matrix == ColorMatrix.Bt601 ? (int)GpuenhMatrix.Bt601 : (int)GpuenhMatrix.Bt709,
            colorSpace.FullRange ? 1 : 0);
        if (status != (int)GpuenhStatus.Ok)
        {
            NativeMethods.gpuenh_fruc_destroy(fruc);
            NativeErrors.ThrowIfFailed(status);
        }

        var wrapper = new NativeFruc(fruc, width, height, format, Forget);
        _frucs.Add(wrapper);
        return wrapper;
    }

    public IHdr CreateHdr(int width, int height, ColorSpace colorSpace, HdrSettings settings)
    {
        ObjectDisposedException.ThrowIf(_session == 0, this);

        NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_hdr_create(_session, (uint)width, (uint)height, out nint hdr));

        // The native defaults are BT.709 limited range and the default settings; both are set on every new instance.
        int status = NativeMethods.gpuenh_hdr_set_colorspace(hdr,
            colorSpace.Matrix == ColorMatrix.Bt601 ? (int)GpuenhMatrix.Bt601 : (int)GpuenhMatrix.Bt709,
            colorSpace.FullRange ? 1 : 0);
        if (status == (int)GpuenhStatus.Ok)
        {
            status = NativeMethods.gpuenh_hdr_set_settings(hdr, (uint)settings.Contrast, (uint)settings.Saturation,
                (uint)settings.MiddleGray, (uint)settings.MaxNits);
        }
        if (status != (int)GpuenhStatus.Ok)
        {
            NativeMethods.gpuenh_hdr_destroy(hdr);
            NativeErrors.ThrowIfFailed(status);
        }

        var wrapper = new NativeHdr(hdr, width, height, Forget);
        _hdrs.Add(wrapper);
        return wrapper;
    }

    public void Dispose()
    {
        if (_session == 0) return;

        // VSR, FRUC and HDR instances go before the session, as the native order requires.
        foreach (NativeVsr vsr in _vsrs.ToArray())
            vsr.Dispose();
        _vsrs.Clear();
        foreach (NativeFruc fruc in _frucs.ToArray())
            fruc.Dispose();
        _frucs.Clear();
        foreach (NativeHdr hdr in _hdrs.ToArray())
            hdr.Dispose();
        _hdrs.Clear();

        NativeMethods.gpuenh_session_destroy(_session);
        _session = 0;
    }

    private void Forget(NativeVsr vsr) => _vsrs.Remove(vsr);

    private void Forget(NativeFruc fruc) => _frucs.Remove(fruc);

    private void Forget(NativeHdr hdr) => _hdrs.Remove(hdr);

    // Guards against a struct layout that drifted from gpuenh.h (x64 sizes).
    private static unsafe void CheckNativeLayout()
    {
        if (sizeof(GpuenhCapabilities) != CapabilitiesSize || sizeof(GpuenhFrame) != FrameSize)
            throw new EngineException(EngineText.Get("Err_NativeLayoutMismatch"));
    }

    private static unsafe CoreCapabilities QueryCapabilities(nint session)
    {
        GpuenhCapabilities caps = new() { StructSize = CapabilitiesSize };
        NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_query_capabilities(session, &caps));

        // HDR has its own query: the capabilities struct of ABI 1 does not carry it.
        int hdrAvailable = 0;
        uint hdrMinMajor = 0, hdrMinMinor = 0;
        NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_hdr_query(session, &hdrAvailable, &hdrMinMajor, &hdrMinMinor));

        return new CoreCapabilities(
            GpuName: ReadGpuName(caps.GpuName),
            DriverMajor: (int)caps.DriverMajor,
            DriverMinor: (int)caps.DriverMinor,
            VsrAvailable: caps.VsrAvailable != 0,
            FrucAvailable: caps.FrucAvailable != 0,
            VsrMinDriverMajor: (int)caps.VsrMinDriverMajor,
            VsrMinDriverMinor: (int)caps.VsrMinDriverMinor,
            VsrQualityMin: (int)caps.VsrQualityMin,
            VsrQualityMax: (int)caps.VsrQualityMax,
            VsrMaxScale: caps.VsrMaxScale,
            MaxDimension: (int)caps.MaxDimension,
            HdrAvailable: hdrAvailable != 0,
            HdrMinDriverMajor: (int)hdrMinMajor,
            HdrMinDriverMinor: (int)hdrMinMinor);
    }

    private static unsafe string ReadGpuName(byte* buffer)
    {
        int length = 0;
        while (length < GpuNameBytes && buffer[length] != 0) length++;
        return Encoding.UTF8.GetString(buffer, length);
    }
}

/// Last-error handling shared by the native wrappers.
internal static class NativeErrors
{
    public static void ThrowIfFailed(int status)
    {
        if (status == (int)GpuenhStatus.Ok) return;

        throw Create(status, LastErrorMessage());
    }

    /// The exception for a failed native status. In Spanish the message is the core's own text, as it always was.
    /// In English and Brazilian Portuguese the message is a phrase for the status, and the core's text is the
    /// technical detail.
    internal static EngineException Create(int status, string coreText)
    {
        if (EngineText.Language == EngineLanguage.Es)
        {
            return new EngineException(coreText.Length == 0
                ? EngineText.Format("Err_NativeNoErrorCode", status)
                : coreText);
        }
        return new EngineException(EngineText.Get(PhraseKey(status)), coreText.Length == 0 ? null : coreText);
    }

    private static string PhraseKey(int status) => (GpuenhStatus)status switch
    {
        GpuenhStatus.ErrInvalidArg => "Err_NativeInvalidArg",
        GpuenhStatus.ErrNoNvidiaGpu => "Err_NativeNoNvidiaGpu",
        GpuenhStatus.ErrDevice => "Err_NativeDevice",
        GpuenhStatus.ErrMissingDll => "Err_NativeMissingDll",
        GpuenhStatus.ErrDriverTooOld => "Err_NativeDriverTooOld",
        GpuenhStatus.ErrVsrUnavailable => "Err_VsrUnavailable",
        GpuenhStatus.ErrOutOfMemory => "Err_NativeOutOfMemory",
        GpuenhStatus.ErrNotImplemented => "Err_NativeNotImplemented",
        GpuenhStatus.ErrFrucUnavailable => "Err_NativeFrucUnavailable",
        GpuenhStatus.ErrHdrUnavailable => "Err_HdrUnavailable",
        _ => "Err_NativeInternal",
    };

    private static string LastErrorMessage()
    {
        nint ptr = NativeMethods.gpuenh_last_error_message();
        return ptr == 0 ? "" : Marshal.PtrToStringUTF8(ptr) ?? "";
    }
}

internal sealed class NativeVsr : IVsr
{
    private nint _handle;
    private readonly int _inWidth;
    private readonly int _inHeight;
    private readonly int _outWidth;
    private readonly int _outHeight;
    private readonly PixelFormat _format;
    private readonly Action<NativeVsr> _onDispose;

    public NativeVsr(nint handle, int inWidth, int inHeight, int outWidth, int outHeight, PixelFormat format,
        Action<NativeVsr> onDispose)
    {
        _handle = handle;
        _inWidth = inWidth;
        _inHeight = inHeight;
        _outWidth = outWidth;
        _outHeight = outHeight;
        _format = format;
        _onDispose = onDispose;
    }

    public unsafe void Process(ReadOnlySpan<byte> rgbaIn, Span<byte> rgbaOut)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);

        if (rgbaIn.Length != FrameLayout.ByteCount(_format, _inWidth, _inHeight))
            throw new EngineException(EngineText.Get("Err_VsrInputSize"));
        if (rgbaOut.Length != FrameLayout.ByteCount(_format, _outWidth, _outHeight))
            throw new EngineException(EngineText.Get("Err_VsrOutputSize"));

        GpuenhFormat format = _format == PixelFormat.Nv12 ? GpuenhFormat.Nv12 : GpuenhFormat.Rgba8;
        int bytesPerPixel = _format == PixelFormat.Nv12 ? 1 : 4;   // NV12 stride is width (planar Y, then UV)

        fixed (byte* pIn = rgbaIn)
        fixed (byte* pOut = rgbaOut)
        {
            GpuenhFrame inFrame = new()
            {
                StructSize = FrameSizeOf(),
                Mem = (int)GpuenhMem.Cpu,
                Format = (int)format,
                Width = (uint)_inWidth,
                Height = (uint)_inHeight,
                Stride = (uint)(_inWidth * bytesPerPixel),
                Data = pIn,
                TimestampMs = 0,
            };
            GpuenhFrame outFrame = new()
            {
                StructSize = FrameSizeOf(),
                Mem = (int)GpuenhMem.Cpu,
                Format = (int)format,
                Width = (uint)_outWidth,
                Height = (uint)_outHeight,
                Stride = (uint)(_outWidth * bytesPerPixel),
                Data = pOut,
                TimestampMs = 0,
            };

            NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_vsr_process(_handle, &inFrame, &outFrame));
        }
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        NativeMethods.gpuenh_vsr_destroy(_handle);
        _handle = 0;
        _onDispose(this);
    }

    private static unsafe uint FrameSizeOf() => (uint)sizeof(GpuenhFrame);
}

internal sealed class NativeFruc : IFruc
{
    private nint _handle;
    private readonly int _width;
    private readonly int _height;
    private readonly PixelFormat _format;
    private readonly Action<NativeFruc> _onDispose;

    public NativeFruc(nint handle, int width, int height, PixelFormat format, Action<NativeFruc> onDispose)
    {
        _handle = handle;
        _width = width;
        _height = height;
        _format = format;
        _onDispose = onDispose;
    }

    public unsafe bool Process(ReadOnlySpan<byte> frame, double timestampMs, double outTimestampMs,
        Span<byte> output, bool skip)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);

        int expected = FrameLayout.ByteCount(_format, _width, _height);
        if (frame.Length != expected)
            throw new EngineException(EngineText.Get("Err_FrucInputSize"));
        if (!skip && output.Length != expected)
            throw new EngineException(EngineText.Get("Err_FrucOutputSize"));

        GpuenhFormat format = _format == PixelFormat.Nv12 ? GpuenhFormat.Nv12 : GpuenhFormat.Rgba8;
        int bytesPerPixel = _format == PixelFormat.Nv12 ? 1 : 4;   // NV12 stride is width (planar Y, then UV)
        int repeated = 0;

        fixed (byte* pIn = frame)
        fixed (byte* pOut = output)
        {
            GpuenhFrame inFrame = new()
            {
                StructSize = (uint)sizeof(GpuenhFrame),
                Mem = (int)GpuenhMem.Cpu,
                Format = (int)format,
                Width = (uint)_width,
                Height = (uint)_height,
                Stride = (uint)(_width * bytesPerPixel),
                Data = pIn,
                TimestampMs = timestampMs,
            };
            GpuenhFrame outFrame = new()
            {
                StructSize = (uint)sizeof(GpuenhFrame),
                Mem = (int)GpuenhMem.Cpu,
                Format = (int)format,
                Width = (uint)_width,
                Height = (uint)_height,
                Stride = (uint)(_width * bytesPerPixel),
                Data = pOut,
                TimestampMs = 0,
            };

            // skip: the native call only advances the state; it takes no output frame and no repeat flag.
            int status = skip
                ? NativeMethods.gpuenh_fruc_process(_handle, &inFrame, outTimestampMs, null, null)
                : NativeMethods.gpuenh_fruc_process(_handle, &inFrame, outTimestampMs, &outFrame, &repeated);
            NativeErrors.ThrowIfFailed(status);
        }

        return repeated != 0;
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        NativeMethods.gpuenh_fruc_destroy(_handle);
        _handle = 0;
        _onDispose(this);
    }
}

internal sealed class NativeHdr : IHdr
{
    private nint _handle;
    private readonly int _width;
    private readonly int _height;
    private readonly Action<NativeHdr> _onDispose;

    public NativeHdr(nint handle, int width, int height, Action<NativeHdr> onDispose)
    {
        _handle = handle;
        _width = width;
        _height = height;
        _onDispose = onDispose;
    }

    public unsafe void Process(ReadOnlySpan<byte> nv12, Span<byte> p010)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);

        if (nv12.Length != FrameLayout.ByteCount(PixelFormat.Nv12, _width, _height))
            throw new EngineException(EngineText.Get("Err_HdrInputSize"));
        if (p010.Length != FrameLayout.ByteCount(PixelFormat.P010, _width, _height))
            throw new EngineException(EngineText.Get("Err_HdrOutputSize"));

        // NV12 stride is the width (one byte per luma sample); P010 stride is the width in 16-bit samples, in bytes.
        fixed (byte* pIn = nv12)
        fixed (byte* pOut = p010)
        {
            GpuenhFrame inFrame = new()
            {
                StructSize = (uint)sizeof(GpuenhFrame),
                Mem = (int)GpuenhMem.Cpu,
                Format = (int)GpuenhFormat.Nv12,
                Width = (uint)_width,
                Height = (uint)_height,
                Stride = (uint)_width,
                Data = pIn,
                TimestampMs = 0,
            };
            GpuenhFrame outFrame = new()
            {
                StructSize = (uint)sizeof(GpuenhFrame),
                Mem = (int)GpuenhMem.Cpu,
                Format = (int)GpuenhFormat.P010,
                Width = (uint)_width,
                Height = (uint)_height,
                Stride = (uint)(_width * 2),
                Data = pOut,
                TimestampMs = 0,
            };

            NativeErrors.ThrowIfFailed(NativeMethods.gpuenh_hdr_process(_handle, &inFrame, &outFrame));
        }
    }

    public void Dispose()
    {
        if (_handle == 0) return;
        NativeMethods.gpuenh_hdr_destroy(_handle);
        _handle = 0;
        _onDispose(this);
    }
}
