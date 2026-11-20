#define _CRT_SECURE_NO_WARNINGS
// fruc_spike.cpp - M0 risk spike: does NvOFFRUC (FRUC) run on this D3D11 device?
//
// Usage: fruc_spike.exe <a.raw> <b.raw> <W> <H> <out.raw> [iterations]
//
// Raw file format: 8-bit RGBA, 4 bytes/pixel, row stride W*4, no header.
// Surface: NvOFFRUC ARGBSurface -> DXGI_FORMAT_R8G8B8A8_UNORM (as in NvOFFRUCSample).
//   ffmpeg pixel format for these files: -pix_fmt rgba
// Timestamps are milliseconds (NvOFFRUCSample uses ms, render interval 1 ms).
// Sync path: ID3D11Fence (shared), as in NvOFFRUCSample FrameGeneratorD3D11.
//
// Sequence follows NvOFFRUCSample (FrameGenerator.cpp, NvOFFRUCSample.cpp):
//   D3D11 device on NVIDIA adapter -> Device5/Context4 -> shared fence ->
//   2 render textures + 1 interpolate texture (R8G8B8A8_UNORM, SHARED|SHARED_NTHANDLE)
//   -> NvOFFRUCCreate -> NvOFFRUCRegisterResource (3 resources) ->
//   per frame: upload to render tex, NvOFFRUCProcess, read interpolate tex.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d3d11_4.h>
#include <dxgi.h>
#include <wrl/client.h>
#include <cstdint>
#include <cstdio>
#include <cstdarg>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>
#include "NvOFFRUC.h"

using Microsoft::WRL::ComPtr;

[[noreturn]] static void Fail(const char* fmt, ...)
{
    char buf[1024];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    fprintf(stderr, "FAIL %s\n", buf);
    exit(1);
}

static const char* StatusName(int s)
{
    static const char* names[] = {
        "NvOFFRUC_SUCCESS",
        "NvOFFRUC_ERR_NvOFFRUC_NOT_SUPPORTED",
        "NvOFFRUC_ERR_INVALID_PTR",
        "NvOFFRUC_ERR_INVALID_PARAM",
        "NvOFFRUC_ERR_INVALID_HANDLE",
        "NvOFFRUC_ERR_OUT_OF_SYSTEM_MEMORY",
        "NvOFFRUC_ERR_OUT_OF_VIDEO_MEMORY",
        "NvOFFRUC_ERR_OPENCV_NOT_AVAILABLE",
        "NvOFFRUC_ERR_UNIMPLEMENTED",
        "NvOFFRUC_ERR_OF_FAILURE",
        "NvOFFRUC_ERR_DUPLICATE_RESOURCE",
        "NvOFFRUC_ERR_UNREGISTERED_RESOURCE",
        "NvOFFRUC_ERR_INCORRECT_API_SEQUENCE",
        "NvOFFRUC_ERR_WRITE_TODISK_FAILED",
        "NvOFFRUC_ERR_PIPELINE_EXECUTION_FAILURE",
        "NvOFFRUC_ERR_SYNC_WRITE_FAILED",
        "NvOFFRUC_ERR_GENERIC",
    };
    if (s >= 0 && s < (int)(sizeof(names) / sizeof(names[0])))
        return names[s];
    return "UNKNOWN_NvOFFRUC_STATUS";
}

static void Check(HRESULT hr, const char* what)
{
    if (FAILED(hr))
        Fail("%s failed, HRESULT=0x%08lX", what, (unsigned long)hr);
}

static void CheckFruc(NvOFFRUC_STATUS st, const char* what)
{
    if (st != NvOFFRUC_SUCCESS)
        Fail("%s returned NvOFFRUC_STATUS=%d (%s)", what, (int)st, StatusName((int)st));
}

static std::vector<uint8_t> ReadRawFile(const char* path, size_t expected)
{
    FILE* f = nullptr;
    if (fopen_s(&f, path, "rb") != 0 || !f)
        Fail("cannot open input file %s", path);
    _fseeki64(f, 0, SEEK_END);
    long long size = _ftelli64(f);
    _fseeki64(f, 0, SEEK_SET);
    if ((size_t)size != expected)
    {
        fclose(f);
        Fail("%s has %lld bytes, expected %zu (W*H*4)", path, size, expected);
    }
    std::vector<uint8_t> v(expected);
    size_t n = fread(v.data(), 1, expected, f);
    fclose(f);
    if (n != expected)
        Fail("short read on %s", path);
    return v;
}

static void WriteRawFile(const char* path, const std::vector<uint8_t>& v)
{
    FILE* f = nullptr;
    if (fopen_s(&f, path, "wb") != 0 || !f)
        Fail("cannot open output file %s", path);
    fwrite(v.data(), 1, v.size(), f);
    fclose(f);
}

static std::wstring ExeDir()
{
    wchar_t p[MAX_PATH];
    GetModuleFileNameW(nullptr, p, MAX_PATH);
    std::wstring s(p);
    return s.substr(0, s.find_last_of(L'\\'));
}

static bool FileExists(const std::wstring& p)
{
    return GetFileAttributesW(p.c_str()) != INVALID_FILE_ATTRIBUTES;
}

static ComPtr<IDXGIAdapter1> FindNvidiaAdapter()
{
    ComPtr<IDXGIFactory1> factory;
    Check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)), "CreateDXGIFactory1");
    for (UINT i = 0;; i++)
    {
        ComPtr<IDXGIAdapter1> a;
        if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND)
            break;
        DXGI_ADAPTER_DESC1 d = {};
        a->GetDesc1(&d);
        if (d.VendorId == 0x10DE)
        {
            char name[256] = {};
            WideCharToMultiByte(CP_UTF8, 0, d.Description, -1, name, sizeof(name), nullptr, nullptr);
            printf("INFO adapter=%s vendor=0x%04X device=0x%04X\n", name, d.VendorId, d.DeviceId);
            return a;
        }
    }
    Fail("no NVIDIA adapter (VendorId 0x10DE) found");
}

int main(int argc, char** argv)
{
    if (argc < 6)
        Fail("usage: fruc_spike <a.raw> <b.raw> <W> <H> <out.raw> [iterations]");

    const char* pathA = argv[1];
    const char* pathB = argv[2];
    const int W = atoi(argv[3]);
    const int H = atoi(argv[4]);
    const char* pathOut = argv[5];
    int iters = (argc > 6) ? atoi(argv[6]) : 5;
    if (W <= 0 || H <= 0)
        Fail("invalid size %dx%d", W, H);
    if (iters < 1)
        iters = 1;

    const size_t rowBytes = (size_t)W * 4;
    const size_t frameBytes = rowBytes * (size_t)H;

    // Missing-DLL check: name the file that is absent.
    const std::wstring dir = ExeDir();
    if (!FileExists(dir + L"\\NvOFFRUC.dll"))
        Fail("missing DLL NvOFFRUC.dll next to fruc_spike.exe");
    if (!FileExists(dir + L"\\cudart64_110.dll"))
        Fail("missing DLL cudart64_110.dll next to fruc_spike.exe (needed by NvOFFRUC.dll)");

    std::vector<uint8_t> inA = ReadRawFile(pathA, frameBytes);
    std::vector<uint8_t> inB = ReadRawFile(pathB, frameBytes);

    HMODULE hDll = LoadLibraryW((dir + L"\\NvOFFRUC.dll").c_str());
    if (!hDll)
        Fail("LoadLibrary NvOFFRUC.dll failed, GetLastError=%lu", GetLastError());

    auto pCreate = reinterpret_cast<PtrToFuncNvOFFRUCCreate>(GetProcAddress(hDll, CreateProcName));
    auto pRegister = reinterpret_cast<PtrToFuncNvOFFRUCRegisterResource>(GetProcAddress(hDll, RegisterResourceProcName));
    auto pUnregister = reinterpret_cast<PtrToFuncNvOFFRUCUnregisterResource>(GetProcAddress(hDll, UnregisterResourceProcName));
    auto pProcess = reinterpret_cast<PtrToFuncNvOFFRUCProcess>(GetProcAddress(hDll, ProcessProcName));
    auto pDestroy = reinterpret_cast<PtrToFuncNvOFFRUCDestroy>(GetProcAddress(hDll, DestroyProcName));
    if (!pCreate || !pRegister || !pUnregister || !pProcess || !pDestroy)
        Fail("NvOFFRUC.dll is missing one of the NvOFFRUC* exports");

    // Device on the NVIDIA adapter (not the default adapter).
    ComPtr<IDXGIAdapter1> adapter = FindNvidiaAdapter();
    const D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0 };
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    D3D_FEATURE_LEVEL got = D3D_FEATURE_LEVEL_11_0;
    Check(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, levels,
                            (UINT)(sizeof(levels) / sizeof(levels[0])), D3D11_SDK_VERSION,
                            &dev, &got, &ctx),
          "D3D11CreateDevice");
    printf("INFO feature_level=0x%X\n", (unsigned)got);

    ComPtr<ID3D11Device5> dev5;
    Check(dev.As(&dev5), "QueryInterface ID3D11Device5");
    ComPtr<ID3D11DeviceContext4> ctx4;
    Check(ctx.As(&ctx4), "QueryInterface ID3D11DeviceContext4");
    ComPtr<ID3D11Fence> fence;
    Check(dev5->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&fence)), "CreateFence");

    // Shared textures: 2 render + 1 interpolate, same description as NvOFFRUCSample.
    D3D11_TEXTURE2D_DESC desc = {};
    desc.Width = (UINT)W;
    desc.Height = (UINT)H;
    desc.MipLevels = 1;
    desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = 0;
    desc.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
    ComPtr<ID3D11Texture2D> render[2];
    ComPtr<ID3D11Texture2D> interp;
    Check(dev->CreateTexture2D(&desc, nullptr, &render[0]), "CreateTexture2D render[0]");
    Check(dev->CreateTexture2D(&desc, nullptr, &render[1]), "CreateTexture2D render[1]");
    Check(dev->CreateTexture2D(&desc, nullptr, &interp), "CreateTexture2D interp");

    // Staging textures: one for CPU upload, one for CPU readback.
    D3D11_TEXTURE2D_DESC sd = desc;
    sd.MiscFlags = 0;
    sd.Usage = D3D11_USAGE_STAGING;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ | D3D11_CPU_ACCESS_WRITE;
    ComPtr<ID3D11Texture2D> stageUp, stageDown;
    Check(dev->CreateTexture2D(&sd, nullptr, &stageUp), "CreateTexture2D staging upload");
    Check(dev->CreateTexture2D(&sd, nullptr, &stageDown), "CreateTexture2D staging readback");

    NvOFFRUC_CREATE_PARAM cp = {};
    cp.uiWidth = (uint32_t)W;
    cp.uiHeight = (uint32_t)H;
    cp.pDevice = dev5.Get();
    cp.eResourceType = DirectX11Resource;
    cp.eSurfaceFormat = ARGBSurface;
    cp.eCUDAResourceType = CudaResourceTypeUndefined;
    NvOFFRUCHandle h = nullptr;
    CheckFruc(pCreate(&cp, &h), "NvOFFRUCCreate");

    // Same order as NvOFFRUCSample::GetResource: interpolate first, then the 2 render textures.
    NvOFFRUC_REGISTER_RESOURCE_PARAM reg = {};
    reg.pArrResource[0] = interp.Get();
    reg.pArrResource[1] = render[0].Get();
    reg.pArrResource[2] = render[1].Get();
    reg.uiCount = 3;
    reg.pD3D11FenceObj = fence.Get();
    CheckFruc(pRegister(h, &reg), "NvOFFRUCRegisterResource");
    printf("INFO resources_registered=%u\n", reg.uiCount);

    // Fence value bookkeeping mirrors FrameGeneratorD3D11::m_uiFenceValue.
    uint64_t fv = 0;

    auto upload = [&](ID3D11Texture2D* dst, const std::vector<uint8_t>& src) {
        D3D11_MAPPED_SUBRESOURCE m = {};
        Check(ctx->Map(stageUp.Get(), 0, D3D11_MAP_WRITE, 0, &m), "Map upload staging");
        for (int y = 0; y < H; y++)
            memcpy((uint8_t*)m.pData + (size_t)y * m.RowPitch, src.data() + (size_t)y * rowBytes, rowBytes);
        ctx->Unmap(stageUp.Get(), 0);
        Check(ctx4->Wait(fence.Get(), fv++), "fence Wait (upload)");
        ctx->CopyResource(dst, stageUp.Get());
        Check(ctx4->Signal(fence.Get(), fv), "fence Signal (upload)");
    };

    auto process = [&](ID3D11Texture2D* in, double tsIn, double tsOut, BOOL& repeated) -> void {
        NvOFFRUC_PROCESS_IN_PARAMS pin = {};
        NvOFFRUC_PROCESS_OUT_PARAMS pout = {};
        bool rep = false;
        pin.stFrameDataInput.pFrame = in;
        pin.stFrameDataInput.nTimeStamp = tsIn;
        pin.uSyncWait.FenceWaitValue.uiFenceValueToWaitOn = fv;
        pout.stFrameDataOutput.pFrame = interp.Get();
        pout.stFrameDataOutput.nTimeStamp = tsOut;
        pout.stFrameDataOutput.bHasFrameRepetitionOccurred = &rep;
        pout.uSyncSignal.FenceSignalValue.uiFenceValueToSignalOn = ++fv;
        CheckFruc(pProcess(h, &pin, &pout), "NvOFFRUCProcess");
        repeated = rep ? TRUE : FALSE;
    };

    auto readback = [&](std::vector<uint8_t>& dst) {
        Check(ctx4->Wait(fence.Get(), fv++), "fence Wait (readback)");
        ctx->CopyResource(stageDown.Get(), interp.Get());
        Check(ctx4->Signal(fence.Get(), fv), "fence Signal (readback)");
        D3D11_MAPPED_SUBRESOURCE m = {};
        Check(ctx->Map(stageDown.Get(), 0, D3D11_MAP_READ, 0, &m), "Map readback staging");
        for (int y = 0; y < H; y++)
            memcpy(dst.data() + (size_t)y * rowBytes, (uint8_t*)m.pData + (size_t)y * m.RowPitch, rowBytes);
        ctx->Unmap(stageDown.Get(), 0);
    };

    LARGE_INTEGER freq, t0, t1;
    QueryPerformanceFrequency(&freq);
    double totalMs = 0.0;
    std::vector<uint8_t> out(frameBytes);
    std::vector<uint8_t> scratch(frameBytes);
    BOOL repeated = FALSE;

    for (int it = 0; it < iters; it++)
    {
        // Timestamps (ms): A at base, B at base+33.333, interpolated frame at base+16.667 (midpoint).
        const char* sc = getenv("FRUC_TSCALE"); const double S = sc ? atof(sc) : 1.0;
        const double base = it * 66.666 * S;
        const double tsA = base;
        const double tsB = base + 33.333 * S;
        const char* fr = getenv("FRUC_FRAC"); const double tsOut = base + 33.333 * S * (fr ? atof(fr) : 0.5);

        // Frame A: its output is discarded, we only need the call to succeed and to sync the interp texture.
        upload(render[0].Get(), inA);
        process(render[0].Get(), tsA, tsOut, repeated);
        readback(scratch);

        // Frame B: the interpolated frame between A and B is the result. Timed.
        upload(render[1].Get(), inB);
        QueryPerformanceCounter(&t0);
        process(render[1].Get(), tsB, tsOut, repeated);
        readback(out);
        QueryPerformanceCounter(&t1);
        totalMs += (double)(t1.QuadPart - t0.QuadPart) * 1000.0 / (double)freq.QuadPart;
        printf("INFO iter=%d frame_repeat=%d\n", it, (int)repeated);
    }

    // Unregister and destroy, as NvOFFRUCSample does.
    NvOFFRUC_UNREGISTER_RESOURCE_PARAM ureg = {};
    memcpy(ureg.pArrResource, reg.pArrResource, sizeof(reg.pArrResource));
    ureg.uiCount = reg.uiCount;
    CheckFruc(pUnregister(h, &ureg), "NvOFFRUCUnregisterResource");
    CheckFruc(pDestroy(h), "NvOFFRUCDestroy");

    WriteRawFile(pathOut, out);
    printf("OK ms_per_frame=%.3f\n", totalMs / iters);
    return 0;
}
