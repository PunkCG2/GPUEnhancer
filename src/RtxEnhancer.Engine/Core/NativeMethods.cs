using System.Runtime.InteropServices;

// Native libraries are loaded from the folder of this assembly only (or by the resolver the console installs): never
// from the current folder or PATH.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]

namespace RtxEnhancer.Engine;

// P/Invoke declarations and structures for include/rtxenh.h (ABI version 1).
// Field order, types and sizes must match the header exactly.
internal static unsafe partial class NativeMethods
{
    public const string LibraryName = "rtxenh";

    [LibraryImport(LibraryName)]
    public static partial uint rtxenh_abi_version();

    [LibraryImport(LibraryName)]
    public static partial nint rtxenh_last_error_message();

    // The only session entry point the engine calls. flags == 0 is the default session (VSR and FRUC).
    [LibraryImport(LibraryName, StringMarshalling = StringMarshalling.Utf16)]
    public static partial int rtxenh_session_create_ex(string? nvidiaDllDir, uint flags, out nint outSession);

    [LibraryImport(LibraryName)]
    public static partial void rtxenh_session_destroy(nint session);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_query_capabilities(nint session, RtxenhCapabilities* outCaps);

    // DXGI index of the NVIDIA adapter the native session uses, or -1 when there is none.
    [LibraryImport(LibraryName)]
    public static partial int rtxenh_nvidia_adapter_index();

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_vsr_create(nint session,
        uint inWidth, uint inHeight, uint outWidth, uint outHeight, uint quality, out nint outVsr);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_vsr_set_colorspace(nint vsr, int matrix, int fullRange);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_vsr_process(nint vsr, RtxenhFrame* inFrame, RtxenhFrame* outFrame);

    [LibraryImport(LibraryName)]
    public static partial void rtxenh_vsr_destroy(nint vsr);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_fruc_create(nint session, uint width, uint height, out nint outFruc);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_fruc_set_colorspace(nint fruc, int matrix, int fullRange);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_fruc_process(nint fruc, RtxenhFrame* frame, double outTimestampMs,
        RtxenhFrame* outFrame, int* outRepeated);

    [LibraryImport(LibraryName)]
    public static partial void rtxenh_fruc_destroy(nint fruc);

    // SDR to HDR10 (RTX Video TrueHDR), ABI version 1.
    [LibraryImport(LibraryName)]
    public static partial int rtxenh_hdr_query(nint session, int* outAvailable,
        uint* outMinDriverMajor, uint* outMinDriverMinor);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_hdr_create(nint session, uint width, uint height, out nint outHdr);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_hdr_set_colorspace(nint hdr, int matrix, int fullRange);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_hdr_set_settings(nint hdr, uint contrast, uint saturation,
        uint middleGray, uint maxLuminance);

    [LibraryImport(LibraryName)]
    public static partial int rtxenh_hdr_process(nint hdr, RtxenhFrame* inFrame, RtxenhFrame* outFrame);

    [LibraryImport(LibraryName)]
    public static partial void rtxenh_hdr_destroy(nint hdr);
}

// RTXENH_SESSION_NO_VSR: the session does not initialise NGX / VSR; it can only do FRUC.
internal static class RtxenhSessionFlags
{
    public const uint NoVsr = 0x1u;
}

internal enum RtxenhStatus : int
{
    Ok = 0,
    ErrInvalidArg = 1,
    ErrNoNvidiaGpu = 2,
    ErrDevice = 3,
    ErrMissingDll = 4,
    ErrDriverTooOld = 5,
    ErrVsrUnavailable = 6,
    ErrOutOfMemory = 7,
    ErrNotImplemented = 8,
    ErrFrucUnavailable = 9,
    ErrHdrUnavailable = 10,
    ErrInternal = 100,
}

internal enum RtxenhMem : int
{
    Cpu = 0,
    D3D11 = 1,
}

internal enum RtxenhFormat : int
{
    Rgba8 = 0,
    Nv12 = 1,
    P010 = 2,
}

internal enum RtxenhMatrix : int
{
    Bt709 = 0,
    Bt601 = 1,
}

// rtxenh_frame
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RtxenhFrame
{
    public uint StructSize;     // sizeof(rtxenh_frame)
    public int Mem;             // rtxenh_mem
    public int Format;          // rtxenh_format
    public uint Width;
    public uint Height;
    public uint Stride;         // bytes per row; CPU only; >= width * 4
    public void* Data;          // CPU: first pixel. D3D11: ID3D11Texture2D*
    public double TimestampMs;  // unused by VSR
}

// rtxenh_capabilities
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct RtxenhCapabilities
{
    public uint StructSize;             // in: sizeof(rtxenh_capabilities)
    public fixed byte GpuName[128];     // UTF-8, NUL terminated
    public uint DriverMajor;
    public uint DriverMinor;
    public int VsrAvailable;           // 0 or 1
    public int FrucAvailable;          // 0 or 1
    public uint VsrMinDriverMajor;
    public uint VsrMinDriverMinor;
    public uint VsrQualityMin;
    public uint VsrQualityMax;
    public float VsrMaxScale;
    public uint MaxDimension;
}
