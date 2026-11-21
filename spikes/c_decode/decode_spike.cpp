// decode_spike.cpp - throwaway risk spike: NVDEC (cuvid) without CUDA Toolkit.
//
// Modes (argv[1]):
//   decode  : parse+decode, map/unmap each frame, no copy. (Q1 + decode-only speed)
//   host    : decode, map, cuMemcpy2D device->HOST every frame. Checks frames 0,150,299 (Q2). Speed incl. host copy (Q6 host path).
//   bridge  : decode, map, cuMemcpy2D device->CUarray of two D3D11 textures (R8 Y, R8G8 UV) every frame.
//             Checks frames 0,150,299 via staging readback (Q3/Q4). Speed incl. bridge copy (Q6 bridge).
//   nv12    : decode, register ONE DXGI_FORMAT_NV12 texture with CUDA, copy planes via subresource 0/1 (Q5).
//
// Usage:
//   decode_spike.exe <mode> <bitstream> <h264|hevc> <W> <H> <ref.nv12|-> <ctx: dev|d3d|plain> <outPrefix|-> <bind: srv|uav> <regflags>
//
// nvcuda.dll is loaded at runtime; every cu* driver/interop function is resolved with cuGetProcAddress.
// nvcuvid.lib (import of nvcuvid.dll from the display driver) is linked directly. No cuda.lib, no nvcc.
// Timing starts when the decoder has been created and stops after cuCtxSynchronize (+ D3D query).
// Readback time for correctness checks is subtracted from the timed interval.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <cuda.h>
#include <nvcuvid.h>

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>
#include <vector>

#define CUDA_API_VER 11040

// ---------------------------------------------------------------- dynamically resolved CUDA driver API
#define CU_FN(ret, name, args) static ret(CUDAAPI* fp_##name) args = nullptr;

typedef CUresult(CUDAAPI* PFN_cuGetProcAddress)(const char*, void**, int, cuuint64_t);
static PFN_cuGetProcAddress fp_cuGetProcAddress = nullptr;

CU_FN(CUresult, cuInit, (unsigned int))
CU_FN(CUresult, cuDeviceGetCount, (int*))
CU_FN(CUresult, cuDriverGetVersion, (int*))
CU_FN(CUresult, cuDeviceGet, (CUdevice*, int))
CU_FN(CUresult, cuDeviceGetName, (char*, int, CUdevice))
CU_FN(CUresult, cuCtxCreate, (CUcontext*, unsigned int, CUdevice))
CU_FN(CUresult, cuCtxDestroy, (CUcontext))
CU_FN(CUresult, cuCtxSynchronize, (void))
CU_FN(CUresult, cuGetErrorName, (CUresult, const char**))
CU_FN(CUresult, cuMemcpy2D, (const CUDA_MEMCPY2D*))
CU_FN(CUresult, cuD3D11GetDevice, (CUdevice*, IDXGIAdapter*))
CU_FN(CUresult, cuD3D11CtxCreate, (CUcontext*, CUdevice*, unsigned int, ID3D11Device*))
CU_FN(CUresult, cuGraphicsD3D11RegisterResource, (CUgraphicsResource*, ID3D11Resource*, unsigned int))
CU_FN(CUresult, cuGraphicsUnregisterResource, (CUgraphicsResource))
CU_FN(CUresult, cuGraphicsMapResources, (unsigned int, CUgraphicsResource*, CUstream))
CU_FN(CUresult, cuGraphicsUnmapResources, (unsigned int, CUgraphicsResource*, CUstream))
CU_FN(CUresult, cuGraphicsSubResourceGetMappedArray, (CUarray*, CUgraphicsResource, unsigned int, unsigned int))

static HMODULE g_nvcuda = nullptr;
static int g_resolveFail = 0;

static bool resolveFn(const char* name, void** out)
{
    CUresult r = fp_cuGetProcAddress(name, out, CUDA_API_VER, CU_GET_PROC_ADDRESS_DEFAULT);
    if (r != CUDA_SUCCESS || *out == nullptr)
    {
        printf("RESOLVE_FAIL %s cuGetProcAddress=%d\n", name, (int)r);
        g_resolveFail++;
        return false;
    }
    return true;
}

#define RESOLVE(name) resolveFn(#name, (void**)&fp_##name)

static bool loadCuda()
{
    g_nvcuda = LoadLibraryW(L"nvcuda.dll");
    if (!g_nvcuda) { printf("FAIL LoadLibrary(nvcuda.dll) err=%lu\n", GetLastError()); return false; }
    fp_cuGetProcAddress = (PFN_cuGetProcAddress)GetProcAddress(g_nvcuda, "cuGetProcAddress");
    if (!fp_cuGetProcAddress) { printf("FAIL GetProcAddress(cuGetProcAddress)\n"); return false; }
    RESOLVE(cuInit);
    RESOLVE(cuDeviceGetCount);
    RESOLVE(cuDriverGetVersion);
    RESOLVE(cuDeviceGet);
    RESOLVE(cuDeviceGetName);
    RESOLVE(cuCtxCreate);
    RESOLVE(cuCtxDestroy);
    RESOLVE(cuCtxSynchronize);
    RESOLVE(cuGetErrorName);
    RESOLVE(cuMemcpy2D);
    RESOLVE(cuD3D11GetDevice);
    RESOLVE(cuD3D11CtxCreate);
    RESOLVE(cuGraphicsD3D11RegisterResource);
    RESOLVE(cuGraphicsUnregisterResource);
    RESOLVE(cuGraphicsMapResources);
    RESOLVE(cuGraphicsUnmapResources);
    RESOLVE(cuGraphicsSubResourceGetMappedArray);
    return g_resolveFail == 0;
}

static const char* cuErrName(CUresult r)
{
    const char* s = "?";
    if (fp_cuGetErrorName) fp_cuGetErrorName(r, &s);
    return s;
}

// Prints a line for any non-success CUresult; returns true on success.
static bool cuOk(CUresult r, const char* what)
{
    if (r == CUDA_SUCCESS) return true;
    printf("CUERR call=%s result=%d name=%s\n", what, (int)r, cuErrName(r));
    return false;
}

static void hrPrint(HRESULT hr, const char* what)
{
    printf("HRERR call=%s hr=0x%08lX\n", what, (unsigned long)hr);
}

// ---------------------------------------------------------------- state
enum class Mode { Decode, Host, Bridge, Nv12 };

struct Ctx
{
    Mode mode = Mode::Decode;
    std::string file, codecName, ctxMode, outPrefix, bindMode;
    cudaVideoCodec codec = cudaVideoCodec_H264;
    unsigned W = 0, H = 0;
    unsigned regFlags = 0;
    bool useUav = false;

    CUcontext cuctx = nullptr;
    CUdevice cudev = 0;
    CUvideoparser parser = nullptr;
    CUvideodecoder dec = nullptr;
    unsigned numDecodeSurf = 0;
    unsigned surfH = 0;            // decoder surface height (coded height, 16-aligned): UV plane offset = pitch * surfH
    bool decCreated = false;
    bool failed = false;
    int displayed = 0;
    int decodedPics = 0;

    LARGE_INTEGER freq{}, tStart{}, tEnd{};
    double excludedSec = 0.0;

    std::vector<uint8_t> ref;      // frames 0,150,299 from ffmpeg, concatenated NV12
    std::vector<uint8_t> hostFrame; // host copy target (NV12, tight)
    bool haveRef = false;

    // D3D11 bridge
    ID3D11Device* d3d = nullptr;
    ID3D11DeviceContext* d3dctx = nullptr;
    ID3D11Texture2D* texY = nullptr;
    ID3D11Texture2D* texUV = nullptr;
    ID3D11Texture2D* texNV = nullptr;
    CUgraphicsResource resY = nullptr, resUV = nullptr, resNV = nullptr;
    ID3D11Query* query = nullptr;
};

static const int kCheck[3] = {0, 150, 299};

static int checkPos(int idx)
{
    for (int i = 0; i < 3; ++i) if (kCheck[i] == idx) return i;
    return -1;
}

static double nowSec(const LARGE_INTEGER& freq)
{
    LARGE_INTEGER t; QueryPerformanceCounter(&t);
    return double(t.QuadPart) / double(freq.QuadPart);
}

static void fmtPsnr(char* buf, size_t n, double mse)
{
    if (mse <= 0.0) snprintf(buf, n, "inf");
    else snprintf(buf, n, "%.2f", 10.0 * log10(255.0 * 255.0 / mse));
}

static double mseOf(const uint8_t* a, const uint8_t* b, size_t n)
{
    double se = 0.0;
    for (size_t i = 0; i < n; ++i) { double d = double(a[i]) - double(b[i]); se += d * d; }
    return n ? se / double(n) : 0.0;
}

static void writeFile(const std::string& path, const uint8_t* p, size_t n)
{
    FILE* f = fopen(path.c_str(), "wb");
    if (!f) { printf("WARN cannot write %s\n", path.c_str()); return; }
    fwrite(p, 1, n, f);
    fclose(f);
}

// Compare a NV12 frame (tight layout, W*H + W*H/2 bytes) to ref frame at checkPos(idx).
static void compareToRef(Ctx& s, int idx, const uint8_t* frame, const char* tag)
{
    int pos = checkPos(idx);
    if (pos < 0 || !s.haveRef) return;
    size_t fsz = size_t(s.W) * s.H * 3 / 2;
    size_t ysz = size_t(s.W) * s.H;
    const uint8_t* r = s.ref.data() + size_t(pos) * fsz;
    char py[32], puv[32], pall[32];
    double mY = mseOf(frame, r, ysz);
    double mUV = mseOf(frame + ysz, r + ysz, fsz - ysz);
    double mAll = mseOf(frame, r, fsz);
    fmtPsnr(py, sizeof py, mY);
    fmtPsnr(puv, sizeof puv, mUV);
    fmtPsnr(pall, sizeof pall, mAll);
    printf("CHECK %s display_idx=%d psnr_y=%s psnr_uv=%s psnr_all=%s (ref=ffmpeg) %s\n",
           tag, idx, py, puv, pall, (mAll <= 0.0) ? "IDENTICAL" : "");
    if (s.outPrefix != "-")
    {
        char name[512];
        snprintf(name, sizeof name, "%s_%s_f%d.nv12", s.outPrefix.c_str(), tag, idx);
        writeFile(name, frame, fsz);
    }
}

// ---------------------------------------------------------------- D3D11 helpers
static HRESULT mkTex(ID3D11Device* dev, DXGI_FORMAT fmt, UINT w, UINT h, UINT bind, D3D11_USAGE usage,
                     UINT cpu, ID3D11Texture2D** out)
{
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = w;
    td.Height = h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = fmt;
    td.SampleDesc.Count = 1;
    td.Usage = usage;
    td.BindFlags = bind;
    td.CPUAccessFlags = cpu;
    return dev->CreateTexture2D(&td, nullptr, out);
}

// Copies a D3D11 texture to a staging texture and copies its rows into dst (tight rows of rowBytes).
static bool readbackTex(Ctx& s, ID3D11Texture2D* src, DXGI_FORMAT fmt, UINT w, UINT h, UINT bpp,
                        uint8_t* dst, size_t dstRowBytesStride)
{
    ID3D11Texture2D* stg = nullptr;
    HRESULT hr = mkTex(s.d3d, fmt, w, h, 0, D3D11_USAGE_STAGING, D3D11_CPU_ACCESS_READ, &stg);
    if (FAILED(hr)) { hrPrint(hr, "CreateTexture2D(staging)"); return false; }
    s.d3dctx->CopyResource(stg, src);
    D3D11_MAPPED_SUBRESOURCE ms = {};
    hr = s.d3dctx->Map(stg, 0, D3D11_MAP_READ, 0, &ms);
    if (FAILED(hr)) { hrPrint(hr, "ID3D11DeviceContext::Map(staging)"); stg->Release(); return false; }
    const size_t rowBytes = size_t(w) * bpp;
    for (UINT y = 0; y < h; ++y)
        memcpy(dst + y * dstRowBytesStride, (const uint8_t*)ms.pData + size_t(y) * ms.RowPitch, rowBytes);
    s.d3dctx->Unmap(stg, 0);
    stg->Release();
    return true;
}

static bool readbackNV12(Ctx& s, uint8_t* dst)
{
    ID3D11Texture2D* stg = nullptr;
    HRESULT hr = mkTex(s.d3d, DXGI_FORMAT_NV12, s.W, s.H, 0, D3D11_USAGE_STAGING, D3D11_CPU_ACCESS_READ, &stg);
    if (FAILED(hr)) { hrPrint(hr, "CreateTexture2D(NV12 staging)"); return false; }
    s.d3dctx->CopyResource(stg, s.texNV);
    D3D11_MAPPED_SUBRESOURCE ms = {};
    hr = s.d3dctx->Map(stg, 0, D3D11_MAP_READ, 0, &ms);
    if (FAILED(hr)) { hrPrint(hr, "Map(NV12 staging)"); stg->Release(); return false; }
    const uint8_t* base = (const uint8_t*)ms.pData;
    for (unsigned y = 0; y < s.H; ++y) memcpy(dst + size_t(y) * s.W, base + size_t(y) * ms.RowPitch, s.W);
    const uint8_t* uv = base + size_t(ms.RowPitch) * s.H; // UV plane follows Y plane (H rows)
    for (unsigned y = 0; y < s.H / 2; ++y)
        memcpy(dst + size_t(s.W) * s.H + size_t(y) * s.W, uv + size_t(y) * ms.RowPitch, s.W);
    s.d3dctx->Unmap(stg, 0);
    stg->Release();
    return true;
}

// Waits for all queued D3D work with an event query; 10 s timeout.
static bool d3dFinish(Ctx& s)
{
    if (!s.d3dctx || !s.query) return true;
    s.d3dctx->End(s.query);
    s.d3dctx->Flush();
    DWORD t0 = GetTickCount();
    for (;;)
    {
        BOOL done = FALSE;
        HRESULT hr = s.d3dctx->GetData(s.query, &done, sizeof(done), 0);
        if (hr == S_OK && done) return true;
        if (FAILED(hr)) { hrPrint(hr, "ID3D11DeviceContext::GetData(query)"); return false; }
        if (GetTickCount() - t0 > 10000) { printf("TIMEOUT d3d query 10s\n"); return false; }
    }
}

// ---------------------------------------------------------------- per-frame work
static bool copyDevToHostPlanes(Ctx& s, unsigned long long devPtr, unsigned pitch)
{
    const size_t ysz = size_t(s.W) * s.H;
    CUDA_MEMCPY2D m = {};
    m.srcMemoryType = CU_MEMORYTYPE_DEVICE;
    m.srcDevice = (CUdeviceptr)devPtr;
    m.srcPitch = pitch;
    m.dstMemoryType = CU_MEMORYTYPE_HOST;
    m.dstHost = s.hostFrame.data();
    m.dstPitch = s.W;
    m.WidthInBytes = s.W;
    m.Height = s.H;
    if (!cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(Y dev->host)")) return false;
    m.srcDevice = (CUdeviceptr)(devPtr + (unsigned long long)pitch * s.surfH);
    m.dstHost = s.hostFrame.data() + ysz;
    m.Height = s.H / 2;
    return cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(UV dev->host)");
}

static bool copyPlanesToArrays(Ctx& s, unsigned long long devPtr, unsigned pitch, CUarray aY, CUarray aUV)
{
    CUDA_MEMCPY2D m = {};
    m.srcMemoryType = CU_MEMORYTYPE_DEVICE;
    m.srcDevice = (CUdeviceptr)devPtr;
    m.srcPitch = pitch;
    m.dstMemoryType = CU_MEMORYTYPE_ARRAY;
    m.dstArray = aY;
    m.WidthInBytes = s.W;
    m.Height = s.H;
    if (!cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(Y dev->array)")) return false;
    m.srcDevice = (CUdeviceptr)(devPtr + (unsigned long long)pitch * s.surfH);
    m.dstArray = aUV;
    m.WidthInBytes = s.W;   // R8G8 plane: W/2 texels x 2 bytes = W bytes per row
    m.Height = s.H / 2;
    return cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(UV dev->array)");
}

static bool copyToBridgeA(Ctx& s, unsigned long long devPtr, unsigned pitch)
{
    CUgraphicsResource res[2] = {s.resY, s.resUV};
    if (!cuOk(fp_cuGraphicsMapResources(2, res, nullptr), "cuGraphicsMapResources(Y,UV)")) return false;
    CUarray aY = nullptr, aUV = nullptr;
    bool ok = cuOk(fp_cuGraphicsSubResourceGetMappedArray(&aY, s.resY, 0, 0), "cuGraphicsSubResourceGetMappedArray(Y)");
    ok = ok && cuOk(fp_cuGraphicsSubResourceGetMappedArray(&aUV, s.resUV, 0, 0), "cuGraphicsSubResourceGetMappedArray(UV)");
    if (ok) ok = copyPlanesToArrays(s, devPtr, pitch, aY, aUV);
    ok = cuOk(fp_cuGraphicsUnmapResources(2, res, nullptr), "cuGraphicsUnmapResources(Y,UV)") && ok;
    return ok;
}

static bool copyToBridgeB(Ctx& s, unsigned long long devPtr, unsigned pitch)
{
    CUgraphicsResource res[1] = {s.resNV};
    if (!cuOk(fp_cuGraphicsMapResources(1, res, nullptr), "cuGraphicsMapResources(NV12)")) return false;
    CUarray aY = nullptr, aUV = nullptr;
    bool ok = cuOk(fp_cuGraphicsSubResourceGetMappedArray(&aY, s.resNV, 0, 0), "cuGraphicsSubResourceGetMappedArray(NV12 plane0)");
    if (getenv("NV12_YONLY"))
    {
        // Diagnostic: copy only the luma plane (subresource 0) to see whether it is usable.
        if (ok)
        {
            CUDA_MEMCPY2D m = {};
            m.srcMemoryType = CU_MEMORYTYPE_DEVICE;
            m.srcDevice = (CUdeviceptr)devPtr;
            m.srcPitch = pitch;
            m.dstMemoryType = CU_MEMORYTYPE_ARRAY;
            m.dstArray = aY;
            m.WidthInBytes = s.W;
            m.Height = s.H;
            ok = cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(Y dev->NV12 plane0 array)");
        }
    }
    else
    {
        ok = ok && cuOk(fp_cuGraphicsSubResourceGetMappedArray(&aUV, s.resNV, 1, 0), "cuGraphicsSubResourceGetMappedArray(NV12 plane1)");
        if (ok) ok = copyPlanesToArrays(s, devPtr, pitch, aY, aUV);
    }
    ok = cuOk(fp_cuGraphicsUnmapResources(1, res, nullptr), "cuGraphicsUnmapResources(NV12)") && ok;
    return ok;
}

// ---------------------------------------------------------------- NVDEC callbacks
static int CUDAAPI onSequence(void* user, CUVIDEOFORMAT* f)
{
    Ctx* s = (Ctx*)user;
    if (s->decCreated)
    {
        printf("INFO second sequence callback ignored (spike handles one sequence)\n");
        return (int)s->numDecodeSurf;
    }
    CUVIDDECODECREATEINFO ci = {};
    ci.ulWidth = f->coded_width;
    ci.ulHeight = f->coded_height;
    ci.ulNumDecodeSurfaces = f->min_num_decode_surfaces > 2 ? f->min_num_decode_surfaces : 2;
    ci.CodecType = f->codec;
    ci.ChromaFormat = cudaVideoChromaFormat_420;
    ci.ulCreationFlags = cudaVideoCreate_PreferCUVID;
    ci.bitDepthMinus8 = f->bit_depth_luma_minus8;
    ci.ulIntraDecodeOnly = 0;
    ci.ulMaxWidth = f->coded_width;
    ci.ulMaxHeight = f->coded_height;
    ci.display_area.left = 0;
    ci.display_area.top = 0;
    ci.display_area.right = (short)f->coded_width;
    ci.display_area.bottom = (short)f->coded_height;
    ci.OutputFormat = cudaVideoSurfaceFormat_NV12;
    ci.DeinterlaceMode = cudaVideoDeinterlaceMode_Weave;
    ci.ulTargetWidth = f->coded_width;
    ci.ulTargetHeight = f->coded_height;
    ci.ulNumOutputSurfaces = 2;
    ci.vidLock = nullptr;
    CUresult r = cuvidCreateDecoder(&s->dec, &ci);
    if (r != CUDA_SUCCESS)
    {
        printf("CUERR call=cuvidCreateDecoder result=%d name=%s (coded %lux%lu surfaces=%lu)\n",
               (int)r, cuErrName(r), ci.ulWidth, ci.ulHeight, ci.ulNumDecodeSurfaces);
        s->failed = true;
        return 0;
    }
    s->decCreated = true;
    s->numDecodeSurf = (unsigned)ci.ulNumDecodeSurfaces;
    s->surfH = (unsigned)f->coded_height;
    printf("INFO decoder created coded=%lux%lu surfaces=%lu min_surfaces=%u\n",
           ci.ulWidth, ci.ulHeight, ci.ulNumDecodeSurfaces, (unsigned)f->min_num_decode_surfaces);
    QueryPerformanceCounter(&s->tStart); // timed interval starts after decoder creation
    return (int)s->numDecodeSurf;
}

static int CUDAAPI onDecode(void* user, CUVIDPICPARAMS* p)
{
    Ctx* s = (Ctx*)user;
    if (s->failed) return 0;
    CUresult r = cuvidDecodePicture(s->dec, p);
    if (r != CUDA_SUCCESS)
    {
        printf("CUERR call=cuvidDecodePicture result=%d name=%s\n", (int)r, cuErrName(r));
        s->failed = true;
        return 0;
    }
    s->decodedPics++;
    return 1;
}

static int CUDAAPI onDisplay(void* user, CUVIDPARSERDISPINFO* d)
{
    Ctx* s = (Ctx*)user;
    if (!d) return 1;
    if (s->failed) return 0;

    CUVIDPROCPARAMS vpp;
    memset(&vpp, 0, sizeof(vpp));
    vpp.progressive_frame = d->progressive_frame;
    vpp.second_field = d->repeat_first_field + 1;
    vpp.top_field_first = d->top_field_first;

    unsigned long long devPtr = 0;
    unsigned pitch = 0;
    CUresult r = cuvidMapVideoFrame64(s->dec, d->picture_index, &devPtr, &pitch, &vpp);
    if (r != CUDA_SUCCESS)
    {
        printf("CUERR call=cuvidMapVideoFrame64 result=%d name=%s display_idx=%d\n", (int)r, cuErrName(r), s->displayed);
        s->failed = true;
        return 0;
    }

    const int idx = s->displayed;
    bool ok = true;
    switch (s->mode)
    {
    case Mode::Decode: break;
    case Mode::Host: ok = copyDevToHostPlanes(*s, devPtr, pitch); break;
    case Mode::Bridge: ok = copyToBridgeA(*s, devPtr, pitch); break;
    case Mode::Nv12: ok = copyToBridgeB(*s, devPtr, pitch); break;
    }

    if (ok && s->haveRef && checkPos(idx) >= 0)
    {
        double t0 = nowSec(s->freq);
        // Synchronise CUDA work before any D3D read; excluded from timing.
        if (s->mode == Mode::Host)
        {
            fp_cuCtxSynchronize();
            compareToRef(*s, idx, s->hostFrame.data(), "host");
        }
        else if (s->mode == Mode::Bridge)
        {
            ok = cuOk(fp_cuCtxSynchronize(), "cuCtxSynchronize(pre-readback)");
            const size_t ysz = size_t(s->W) * s->H;
            std::vector<uint8_t> out(ysz * 3 / 2);
            ok = ok && readbackTex(*s, s->texY, DXGI_FORMAT_R8_UNORM, s->W, s->H, 1, out.data(), s->W);
            ok = ok && readbackTex(*s, s->texUV, DXGI_FORMAT_R8G8_UNORM, s->W / 2, s->H / 2, 2, out.data() + ysz, s->W);
            if (ok) compareToRef(*s, idx, out.data(), "bridgeA");
        }
        else if (s->mode == Mode::Nv12)
        {
            ok = cuOk(fp_cuCtxSynchronize(), "cuCtxSynchronize(pre-readback)");
            std::vector<uint8_t> out(size_t(s->W) * s->H * 3 / 2);
            ok = ok && readbackNV12(*s, out.data());
            if (ok) compareToRef(*s, idx, out.data(), "nv12B");
        }
        s->excludedSec += nowSec(s->freq) - t0;
    }

    CUresult ru = cuvidUnmapVideoFrame64(s->dec, devPtr);
    if (!cuOk(ru, "cuvidUnmapVideoFrame64")) ok = false;
    s->displayed++;
    if (!ok) s->failed = true;
    return ok ? 1 : 0;
}

// ---------------------------------------------------------------- D3D11 device on the NVIDIA adapter
static bool createD3D(Ctx& s, IDXGIAdapter** outAdapter)
{
    IDXGIFactory1* factory = nullptr;
    HRESULT hr = CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory);
    if (FAILED(hr)) { hrPrint(hr, "CreateDXGIFactory1"); return false; }
    IDXGIAdapter1* chosen = nullptr;
    for (UINT i = 0;; ++i)
    {
        IDXGIAdapter1* a = nullptr;
        if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 desc = {};
        a->GetDesc1(&desc);
        if (!chosen && desc.VendorId == 0x10DE) { chosen = a; continue; }
        a->Release();
    }
    factory->Release();
    if (!chosen) { printf("FAIL no NVIDIA DXGI adapter\n"); return false; }
    D3D_FEATURE_LEVEL req = D3D_FEATURE_LEVEL_11_0, got = D3D_FEATURE_LEVEL_11_0;
    hr = D3D11CreateDevice(chosen, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, &req, 1, D3D11_SDK_VERSION,
                           &s.d3d, &got, &s.d3dctx);
    if (FAILED(hr)) { hrPrint(hr, "D3D11CreateDevice"); chosen->Release(); return false; }
    *outAdapter = chosen; // caller releases
    return true;
}

// Creates the CUDA context according to ctxMode; sets s.cuctx / s.cudev.
static bool createCudaContext(Ctx& s, IDXGIAdapter* adapter)
{
    if (!cuOk(fp_cuInit(0), "cuInit(0)")) return false;
    if (s.ctxMode == "dev")
    {
        if (!cuOk(fp_cuD3D11GetDevice(&s.cudev, adapter), "cuD3D11GetDevice(adapter)")) return false;
        printf("INFO cuD3D11GetDevice -> CUdevice=%d\n", (int)s.cudev);
        if (!cuOk(fp_cuCtxCreate(&s.cuctx, 0, s.cudev), "cuCtxCreate(dev from cuD3D11GetDevice)")) return false;
    }
    else if (s.ctxMode == "d3d")
    {
        if (!cuOk(fp_cuD3D11CtxCreate(&s.cuctx, &s.cudev, 0, s.d3d), "cuD3D11CtxCreate(d3d device)")) return false;
    }
    else // plain
    {
        if (!cuOk(fp_cuDeviceGet(&s.cudev, 0), "cuDeviceGet(0)")) return false;
        if (!cuOk(fp_cuCtxCreate(&s.cuctx, 0, s.cudev), "cuCtxCreate(plain device 0)")) return false;
    }
    char name[256] = {};
    fp_cuDeviceGetName(name, sizeof name, s.cudev);
    printf("INFO ctx=%s cudevice=%d name=%s\n", s.ctxMode.c_str(), (int)s.cudev, name);
    return true;
}

int main(int argc, char** argv)
{
    if (argc < 8)
    {
        printf("usage: decode_spike.exe <decode|host|bridge|nv12> <bitstream> <h264|hevc> <W> <H> <ref.nv12|-> "
               "<dev|d3d|plain> <outPrefix|-> [srv|uav] [regflags]\n");
        return 2;
    }
    Ctx s;
    std::string modeStr = argv[1];
    if (modeStr == "decode") s.mode = Mode::Decode;
    else if (modeStr == "host") s.mode = Mode::Host;
    else if (modeStr == "bridge") s.mode = Mode::Bridge;
    else if (modeStr == "nv12") s.mode = Mode::Nv12;
    else { printf("FAIL unknown mode %s\n", modeStr.c_str()); return 2; }
    s.file = argv[2];
    s.codecName = argv[3];
    s.codec = (s.codecName == "hevc") ? cudaVideoCodec_HEVC : cudaVideoCodec_H264;
    s.W = (unsigned)strtoul(argv[4], nullptr, 10);
    s.H = (unsigned)strtoul(argv[5], nullptr, 10);
    std::string refPath = argv[6];
    s.ctxMode = argv[7];
    s.outPrefix = (argc >= 9) ? argv[8] : "-";
    s.bindMode = (argc >= 10) ? argv[9] : "srv";
    s.regFlags = (argc >= 11) ? (unsigned)strtoul(argv[10], nullptr, 10) : 0;
    s.useUav = (s.bindMode == "uav");
    if (s.mode == Mode::Decode || s.mode == Mode::Host) s.ctxMode = "plain";
    QueryPerformanceFrequency(&s.freq);

    const char* modeTag = modeStr.c_str();
    printf("RUN mode=%s file=%s codec=%s size=%ux%u ctx=%s bind=%s regflags=%u\n", modeTag, s.file.c_str(),
           s.codecName.c_str(), s.W, s.H, s.ctxMode.c_str(), s.bindMode.c_str(), s.regFlags);

    if (refPath != "-")
    {
        FILE* f = fopen(refPath.c_str(), "rb");
        if (!f) { printf("FAIL cannot open ref %s\n", refPath.c_str()); return 2; }
        fseek(f, 0, SEEK_END);
        long n = ftell(f);
        fseek(f, 0, SEEK_SET);
        s.ref.resize((size_t)n);
        size_t got = fread(s.ref.data(), 1, (size_t)n, f);
        fclose(f);
        s.haveRef = (got == (size_t)n) && (size_t)n == size_t(s.W) * s.H * 3 / 2 * 3;
        if (!s.haveRef) { printf("FAIL ref size %ld != 3 frames of NV12 %ux%u\n", n, s.W, s.H); return 2; }
    }
    s.hostFrame.resize(size_t(s.W) * s.H * 3 / 2);

    if (!loadCuda()) { printf("FAIL loadCuda (resolve failures=%d)\n", g_resolveFail); return 1; }

    IDXGIAdapter* adapter = nullptr;
    if (s.mode == Mode::Decode || s.mode == Mode::Host)
    {
        if (!cuOk(fp_cuInit(0), "cuInit(0)")) return 1;
        if (!cuOk(fp_cuDeviceGet(&s.cudev, 0), "cuDeviceGet(0)")) return 1;
        {
            int cnt = -1, drv = -1;
            CUresult rc = CUDA_SUCCESS;
            if (!getenv("SPIKE_SKIP_COUNT")) rc = fp_cuDeviceGetCount(&cnt);
            if (!getenv("SPIKE_SKIP_QUERY")) fp_cuDriverGetVersion(&drv);
            printf("DBG getCount=%d(%d) driverVersion=%d cudev=%d\n", cnt, (int)rc, drv, (int)s.cudev);
        }
        if (!cuOk(fp_cuCtxCreate(&s.cuctx, 0, s.cudev), "cuCtxCreate(plain device 0)")) return 1;
        char name[256] = {};
        fp_cuDeviceGetName(name, sizeof name, s.cudev);
        printf("INFO ctx=plain cudevice=%d name=%s\n", (int)s.cudev, name);
    }
    else
    {
        if (s.ctxMode == "devfirst")
        {
            // Variant: create the CUDA context from cuD3D11GetDevice BEFORE any D3D11 device exists.
            IDXGIAdapter* early = nullptr;
            {
                IDXGIFactory1* factory = nullptr;
                CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory);
                for (UINT i = 0;; ++i)
                {
                    IDXGIAdapter1* a = nullptr;
                    if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
                    DXGI_ADAPTER_DESC1 desc = {};
                    a->GetDesc1(&desc);
                    if (!early && desc.VendorId == 0x10DE) { early = a; continue; }
                    a->Release();
                }
                factory->Release();
            }
            if (!early) { printf("FAIL no NVIDIA adapter\n"); return 1; }
            if (!cuOk(fp_cuInit(0), "cuInit(0)")) return 1;
            if (!cuOk(fp_cuD3D11GetDevice(&s.cudev, early), "cuD3D11GetDevice(adapter) before D3D device")) return 1;
            printf("INFO devfirst cuD3D11GetDevice -> CUdevice=%d\n", (int)s.cudev);
            if (!cuOk(fp_cuCtxCreate(&s.cuctx, 0, s.cudev), "cuCtxCreate(dev, before D3D device)")) return 1;
            printf("INFO devfirst cuCtxCreate OK before any D3D11 device\n");
            early->Release();
            if (!createD3D(s, &adapter)) return 1;
            printf("INFO D3D11 device created AFTER cuCtxCreate\n");
        }
        else
        {
            if (!createD3D(s, &adapter)) return 1;
            printf("INFO D3D11 device created on NVIDIA adapter\n");
            if (!createCudaContext(s, adapter)) { adapter->Release(); return 1; }
        }
    }

    // Bridge textures and registration.
    if (s.mode == Mode::Bridge)
    {
        UINT bind = s.useUav ? (D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS) : D3D11_BIND_SHADER_RESOURCE;
        HRESULT hr = mkTex(s.d3d, DXGI_FORMAT_R8_UNORM, s.W, s.H, bind, D3D11_USAGE_DEFAULT, 0, &s.texY);
        if (FAILED(hr)) { hrPrint(hr, "CreateTexture2D(R8 Y)"); return 1; }
        hr = mkTex(s.d3d, DXGI_FORMAT_R8G8_UNORM, s.W / 2, s.H / 2, bind, D3D11_USAGE_DEFAULT, 0, &s.texUV);
        if (FAILED(hr)) { hrPrint(hr, "CreateTexture2D(R8G8 UV)"); return 1; }
        if (!cuOk(fp_cuGraphicsD3D11RegisterResource(&s.resY, s.texY, s.regFlags), "cuGraphicsD3D11RegisterResource(Y)")) return 1;
        if (!cuOk(fp_cuGraphicsD3D11RegisterResource(&s.resUV, s.texUV, s.regFlags), "cuGraphicsD3D11RegisterResource(UV)")) return 1;
        printf("INFO registered R8 and R8G8 textures (bind=%s regflags=%u)\n", s.bindMode.c_str(), s.regFlags);
    }
    if (s.mode == Mode::Nv12)
    {
        UINT bind = s.useUav ? (D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_UNORDERED_ACCESS) : D3D11_BIND_SHADER_RESOURCE;
        HRESULT hr = mkTex(s.d3d, DXGI_FORMAT_NV12, s.W, s.H, bind, D3D11_USAGE_DEFAULT, 0, &s.texNV);
        if (FAILED(hr)) { hrPrint(hr, "CreateTexture2D(NV12)"); return 1; }
        CUresult r = fp_cuGraphicsD3D11RegisterResource(&s.resNV, s.texNV, s.regFlags);
        if (r != CUDA_SUCCESS)
        {
            printf("Q5 nv12_direct_register result=%d name=%s bind=%s regflags=%u\n", (int)r, cuErrName(r),
                   s.bindMode.c_str(), s.regFlags);
            return 3;
        }
        printf("Q5 nv12_direct_register result=0 name=CUDA_SUCCESS bind=%s regflags=%u\n", s.bindMode.c_str(), s.regFlags);
    }
    if (s.mode == Mode::Bridge || s.mode == Mode::Nv12)
    {
        D3D11_QUERY_DESC qd = {};
        qd.Query = D3D11_QUERY_EVENT;
        HRESULT hr = s.d3d->CreateQuery(&qd, &s.query);
        if (FAILED(hr)) { hrPrint(hr, "CreateQuery"); return 1; }
    }

    // Parser.
    CUVIDPARSERPARAMS pp = {};
    pp.CodecType = s.codec;
    pp.ulMaxNumDecodeSurfaces = 1;
    pp.ulClockRate = 10000000;
    pp.ulErrorThreshold = 100;
    pp.ulMaxDisplayDelay = 4;
    pp.pUserData = &s;
    pp.pfnSequenceCallback = onSequence;
    pp.pfnDecodePicture = onDecode;
    pp.pfnDisplayPicture = onDisplay;
    CUresult rp = cuvidCreateVideoParser(&s.parser, &pp);
    if (rp != CUDA_SUCCESS) { printf("CUERR call=cuvidCreateVideoParser result=%d name=%s\n", (int)rp, cuErrName(rp)); return 1; }

    // Feed the elementary stream in 256 KiB chunks straight from the file.
    FILE* bf = fopen(s.file.c_str(), "rb");
    if (!bf) { printf("FAIL cannot open %s\n", s.file.c_str()); return 1; }
    std::vector<uint8_t> chunk(256 * 1024);
    int parseErrors = 0;
    for (;;)
    {
        size_t n = fread(chunk.data(), 1, chunk.size(), bf);
        if (n == 0) break;
        CUVIDSOURCEDATAPACKET pkt = {};
        pkt.payload = chunk.data();
        pkt.payload_size = (unsigned long)n;
        CUresult r = cuvidParseVideoData(s.parser, &pkt);
        if (r != CUDA_SUCCESS || s.failed)
        {
            printf("CUERR call=cuvidParseVideoData result=%d name=%s\n", (int)r, cuErrName(r));
            parseErrors++;
            break;
        }
    }
    fclose(bf);
    if (!s.failed && parseErrors == 0)
    {
        CUVIDSOURCEDATAPACKET eos = {};
        eos.flags = CUVID_PKT_ENDOFSTREAM;
        CUresult r = cuvidParseVideoData(s.parser, &eos);
        if (r != CUDA_SUCCESS) printf("CUERR call=cuvidParseVideoData(EOS) result=%d name=%s\n", (int)r, cuErrName(r));
    }

    // Finish: wait for CUDA and D3D work, then stop the clock.
    bool syncOk = cuOk(fp_cuCtxSynchronize(), "cuCtxSynchronize(final)");
    bool d3dOk = true;
    if (s.d3d) d3dOk = d3dFinish(s);
    LARGE_INTEGER tEnd; QueryPerformanceCounter(&tEnd);
    double elapsed = double(tEnd.QuadPart - s.tStart.QuadPart) / double(s.freq.QuadPart) - s.excludedSec;
    double fps = (elapsed > 0 && s.displayed > 0) ? s.displayed / elapsed : 0.0;

    bool allOk = !s.failed && parseErrors == 0 && syncOk && d3dOk && s.displayed == 300;
    const char* tagQ = (s.mode == Mode::Decode) ? "Q1" : (s.mode == Mode::Host) ? "Q2/Q6-host" :
                       (s.mode == Mode::Bridge) ? "Q3/Q4/Q6-bridge" : "Q5-copy";
    printf("%s mode=%s codec=%s file=%s size=%ux%u frames_delivered=%d decoded_pics=%d expected=300 "
           "fps=%.2f elapsed_ms=%.1f excluded_readback_ms=%.1f status=%s\n",
           tagQ, modeTag, s.codecName.c_str(), s.file.c_str(), s.W, s.H, s.displayed, s.decodedPics, fps,
           elapsed * 1000.0, s.excludedSec * 1000.0, allOk ? "OK" : "PARTIAL_OR_FAILED");

    // Cleanup (best effort; results are already printed).
    if (s.parser) cuvidDestroyVideoParser(s.parser);
    if (s.dec) cuvidDestroyDecoder(s.dec);
    if (s.resY) fp_cuGraphicsUnregisterResource(s.resY);
    if (s.resUV) fp_cuGraphicsUnregisterResource(s.resUV);
    if (s.resNV) fp_cuGraphicsUnregisterResource(s.resNV);
    if (s.cuctx) fp_cuCtxDestroy(s.cuctx);
    if (s.query) s.query->Release();
    if (s.texY) s.texY->Release();
    if (s.texUV) s.texUV->Release();
    if (s.texNV) s.texNV->Release();
    if (s.d3dctx) s.d3dctx->Release();
    if (s.d3d) s.d3d->Release();
    if (adapter) adapter->Release();
    return allOk ? 0 : 1;
}
