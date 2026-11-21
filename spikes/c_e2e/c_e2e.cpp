// c_e2e.cpp - throwaway risk spike: fully-on-GPU path
//   H.264/HEVC elementary stream -> NVDEC (CUDA NV12) -> cuMemcpy2D into two D3D11 textures (R8, R8G8)
//   -> pixel shader NV12->RGBA (BT.709 limited -> full RGB) -> optional RTX VSR -> NVENC HEVC (from D3D11 RGBA).
//
// Usage:
//   c_e2e.exe <run|stage> <in.h264|in.hevc> <h264|hevc> <inW> <inH> <outW> <outH> <vsrQ|-1> <out.hevc|-> [loops=1] [warm=10]
//
// run   : headline measurement. Clock starts at the display callback of frame index `warm` and stops
//         after the last bitstream packet is written, the NVENC EOS flush is drained and the GPU is idle.
// stage : same pipeline with extra GPU syncs after each stage, for a per-stage breakdown only.
//
// nvcuda.dll is loaded at runtime and cu* functions are resolved with cuGetProcAddress (no CUDA Toolkit).
// nvcuvid.lib and nvencodeapi.lib are linked directly. The RTX VSR wrapper is compiled in place.
// Output lines: RUN, RESULT, CPU, STAGE, INFO, and failure lines CUERR / NVSTATUS / HRERR / FAIL / TIMEOUT.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <mmsystem.h>
#pragma comment(lib, "winmm.lib")
#include <d3d11.h>
#include <dxgi.h>
#include <d3dcompiler.h>
#include <cuda.h>
#include <nvcuvid.h>
#include "nvEncodeAPI.h"
#include "rtx_video_api.h"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <string>
#include <vector>

#define CUDA_API_VER 11040

// ------------------------------------------------------------------ dynamically resolved CUDA driver API
#define CU_FN(ret, name, args) static ret(CUDAAPI* fp_##name) args = nullptr;

typedef CUresult(CUDAAPI* PFN_cuGetProcAddress)(const char*, void**, int, cuuint64_t);
static PFN_cuGetProcAddress fp_cuGetProcAddress = nullptr;

CU_FN(CUresult, cuInit, (unsigned int))
CU_FN(CUresult, cuGetErrorName, (CUresult, const char**))
CU_FN(CUresult, cuCtxSynchronize, (void))
CU_FN(CUresult, cuCtxDestroy, (CUcontext))
CU_FN(CUresult, cuMemcpy2D, (const CUDA_MEMCPY2D*))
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
    RESOLVE(cuGetErrorName);
    RESOLVE(cuCtxSynchronize);
    RESOLVE(cuCtxDestroy);
    RESOLVE(cuMemcpy2D);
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

static bool cuOk(CUresult r, const char* what)
{
    if (r == CUDA_SUCCESS) return true;
    printf("CUERR call=%s result=%d name=%s\n", what, (int)r, cuErrName(r));
    return false;
}

// ------------------------------------------------------------------ timing helpers
static LARGE_INTEGER g_qpcFreq;
static double nowMs()
{
    LARGE_INTEGER t;
    QueryPerformanceCounter(&t);
    return double(t.QuadPart) * 1000.0 / double(g_qpcFreq.QuadPart);
}
static double procCpuSec()
{
    FILETIME c, e, k, u;
    GetProcessTimes(GetCurrentProcess(), &c, &e, &k, &u);
    ULARGE_INTEGER kk, uu;
    kk.LowPart = k.dwLowDateTime; kk.HighPart = k.dwHighDateTime;
    uu.LowPart = u.dwLowDateTime; uu.HighPart = u.dwHighDateTime;
    return double(kk.QuadPart + uu.QuadPart) * 1e-7;
}

// ------------------------------------------------------------------ HLSL: NV12 -> RGBA8, BT.709 limited -> full RGB
static const char* kHlsl = R"HLSL(
Texture2D<float>  texY  : register(t0);
Texture2D<float2> texUV : register(t1);
SamplerState sPoint  : register(s0);
SamplerState sLinear : register(s1);

struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.uv = p;
    o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float4 PSMain(VSOut i) : SV_Target
{
    float Yc = texY.Sample(sPoint, i.uv);          // code/255
    float2 c = texUV.Sample(sLinear, i.uv);        // Cb, Cr code/255
    float y  = (Yc * 255.0 - 16.0) / 219.0;
    float cb = (c.x * 255.0 - 128.0) / 224.0;
    float cr = (c.y * 255.0 - 128.0) / 224.0;
    float3 rgb = float3(y + 1.5748 * cr,
                        y - 0.1873 * cb - 0.4681 * cr,
                        y + 1.8556 * cb);
    return float4(saturate(rgb), 1.0);
}
)HLSL";

// ------------------------------------------------------------------ application state
struct App
{
    bool stage = false;
    bool vsrOn = false;
    bool hevcIn = false;
    unsigned W = 0, H = 0, OW = 0, OH = 0;
    int vsrQ = -1;
    int loops = 1, warm = 10;
    std::string inPath, outPath;
    std::vector<uint8_t> es;

    // NVDEC
    CUcontext cuctx = nullptr;
    CUdevice cudev = 0;
    CUvideoparser parser = nullptr;
    CUvideodecoder dec = nullptr;
    unsigned numSurf = 0, surfH = 0;
    bool decCreated = false, failed = false;
    int displayed = 0, decodedPics = 0;
    CUgraphicsResource resY = nullptr, resUV = nullptr;

    // D3D11
    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    ID3D11Texture2D *texY = nullptr, *texUV = nullptr, *texIn = nullptr, *texOut = nullptr;
    ID3D11ShaderResourceView *srvY = nullptr, *srvUV = nullptr;
    ID3D11RenderTargetView* rtvIn = nullptr;
    ID3D11VertexShader* vs = nullptr;
    ID3D11PixelShader* ps = nullptr;
    ID3D11SamplerState *sPt = nullptr, *sLin = nullptr;
    ID3D11RasterizerState* rs = nullptr;
    ID3D11Query* query = nullptr;

    // RTX VSR
    bool vsrCreated = false;

    // NVENC
    NV_ENCODE_API_FUNCTION_LIST nv{};
    void* enc = nullptr;
    NV_ENC_REGISTERED_PTR reg = nullptr;
    std::vector<NV_ENC_OUTPUT_PTR> allBs, bsFree;
    std::deque<NV_ENC_OUTPUT_PTR> pend;
    FILE* fout = nullptr;
    uint64_t bytes = 0;
    int packets = 0;

    // timing
    bool timerStarted = false;
    double tWarm = 0.0, tEnd = 0.0, cpuWarm = 0.0, cpuEnd = 0.0;
    // stage sums (ms); *Timed counted over frames with display index >= warm
    double sDecode = 0, sCopy = 0, sShader = 0, sVsr = 0, sNvenc = 0;
    int nDecodeTimed = 0, nDispTimed = 0;
    double sParseAll = 0, sDecodeAll = 0, sDispAll = 0;
};
static App A;

// ------------------------------------------------------------------ NVENC helpers
static const char* nvStatusName(NVENCSTATUS s)
{
    switch (s)
    {
    case NV_ENC_SUCCESS: return "NV_ENC_SUCCESS";
    case NV_ENC_ERR_NEED_MORE_INPUT: return "NV_ENC_ERR_NEED_MORE_INPUT";
    case NV_ENC_ERR_INVALID_PARAM: return "NV_ENC_ERR_INVALID_PARAM";
    case NV_ENC_ERR_UNSUPPORTED_PARAM: return "NV_ENC_ERR_UNSUPPORTED_PARAM";
    case NV_ENC_ERR_RESOURCE_REGISTER_FAILED: return "NV_ENC_ERR_RESOURCE_REGISTER_FAILED";
    case NV_ENC_ERR_INVALID_DEVICE: return "NV_ENC_ERR_INVALID_DEVICE";
    case NV_ENC_ERR_OUT_OF_MEMORY: return "NV_ENC_ERR_OUT_OF_MEMORY";
    case NV_ENC_ERR_INVALID_CALL: return "NV_ENC_ERR_INVALID_CALL";
    case NV_ENC_ERR_GENERIC: return "NV_ENC_ERR_GENERIC";
    case NV_ENC_ERR_UNSUPPORTED_DEVICE: return "NV_ENC_ERR_UNSUPPORTED_DEVICE";
    case NV_ENC_ERR_INVALID_PTR: return "NV_ENC_ERR_INVALID_PTR";
    case NV_ENC_ERR_NOT_ENOUGH_BUFFER: return "NV_ENC_ERR_NOT_ENOUGH_BUFFER";
    case NV_ENC_ERR_NEED_MORE_OUTPUT: return "NV_ENC_ERR_NEED_MORE_OUTPUT";
    case NV_ENC_ERR_ENCODER_NOT_INITIALIZED: return "NV_ENC_ERR_ENCODER_NOT_INITIALIZED";
    default: return "NV_ENC_STATUS_OTHER";
    }
}

static NVENCSTATUS nvChk(NVENCSTATUS st, const char* call)
{
    if (st != NV_ENC_SUCCESS)
    {
        const char* last = (A.enc && A.nv.nvEncGetLastErrorString) ? A.nv.nvEncGetLastErrorString(A.enc) : "";
        printf("NVSTATUS call=%s result=%d name=%s last_error=\"%s\"\n", call, (int)st, nvStatusName(st), last ? last : "");
    }
    return st;
}

static bool hrChk(HRESULT hr, const char* call)
{
    if (FAILED(hr)) { printf("HRERR call=%s hr=0x%08lX\n", call, (unsigned long)hr); return false; }
    return true;
}

// ------------------------------------------------------------------ D3D11 setup
static bool createDevice()
{
    IDXGIFactory1* factory = nullptr;
    if (!hrChk(CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory), "CreateDXGIFactory1")) return false;
    IDXGIAdapter1* chosen = nullptr;
    for (UINT i = 0;; ++i)
    {
        IDXGIAdapter1* a = nullptr;
        if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 d = {};
        a->GetDesc1(&d);
        if (!chosen && d.VendorId == 0x10DE)
        {
            chosen = a;
            printf("INFO adapter vendor=0x%04X device=0x%04X name=%ls\n", d.VendorId, d.DeviceId, d.Description);
        }
        else
        {
            a->Release();
        }
    }
    factory->Release();
    if (!chosen) { printf("FAIL no NVIDIA DXGI adapter\n"); return false; }
    D3D_FEATURE_LEVEL req = D3D_FEATURE_LEVEL_11_0, got = D3D_FEATURE_LEVEL_11_0;
    HRESULT hr = D3D11CreateDevice(chosen, D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, &req, 1,
                                   D3D11_SDK_VERSION, &A.dev, &got, &A.ctx);
    chosen->Release();
    if (!hrChk(hr, "D3D11CreateDevice")) return false;
    printf("INFO D3D11 device created featureLevel=0x%04X\n", (unsigned)got);
    return true;
}

static bool mkTex(DXGI_FORMAT fmt, UINT w, UINT h, UINT bind, ID3D11Texture2D** out, const char* tag)
{
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = w;
    td.Height = h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = fmt;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = bind;
    return hrChk(A.dev->CreateTexture2D(&td, nullptr, out), tag);
}

static bool createPipeline()
{
    ID3DBlob *bvs = nullptr, *bps = nullptr, *err = nullptr;
    HRESULT hr = D3DCompile(kHlsl, strlen(kHlsl), "nv12rgba.hlsl", nullptr, nullptr, "VSMain", "vs_5_0",
                            D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &bvs, &err);
    if (FAILED(hr))
    {
        printf("HRERR call=D3DCompile(VSMain) hr=0x%08lX %s\n", (unsigned long)hr,
               err ? (const char*)err->GetBufferPointer() : "");
        return false;
    }
    hr = D3DCompile(kHlsl, strlen(kHlsl), "nv12rgba.hlsl", nullptr, nullptr, "PSMain", "ps_5_0",
                    D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &bps, &err);
    if (FAILED(hr))
    {
        printf("HRERR call=D3DCompile(PSMain) hr=0x%08lX %s\n", (unsigned long)hr,
               err ? (const char*)err->GetBufferPointer() : "");
        return false;
    }
    if (!hrChk(A.dev->CreateVertexShader(bvs->GetBufferPointer(), bvs->GetBufferSize(), nullptr, &A.vs), "CreateVertexShader")) return false;
    if (!hrChk(A.dev->CreatePixelShader(bps->GetBufferPointer(), bps->GetBufferSize(), nullptr, &A.ps), "CreatePixelShader")) return false;
    bvs->Release();
    bps->Release();

    D3D11_SAMPLER_DESC sd = {};
    sd.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
    sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sd.ComparisonFunc = D3D11_COMPARISON_NEVER;
    sd.MaxLOD = D3D11_FLOAT32_MAX;
    if (!hrChk(A.dev->CreateSamplerState(&sd, &A.sPt), "CreateSamplerState(point)")) return false;
    sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    if (!hrChk(A.dev->CreateSamplerState(&sd, &A.sLin), "CreateSamplerState(linear)")) return false;

    D3D11_RASTERIZER_DESC rd = {};
    rd.FillMode = D3D11_FILL_SOLID;
    rd.CullMode = D3D11_CULL_NONE;
    rd.DepthClipEnable = TRUE;
    if (!hrChk(A.dev->CreateRasterizerState(&rd, &A.rs), "CreateRasterizerState")) return false;

    if (!hrChk(A.dev->CreateShaderResourceView(A.texY, nullptr, &A.srvY), "CreateShaderResourceView(Y)")) return false;
    if (!hrChk(A.dev->CreateShaderResourceView(A.texUV, nullptr, &A.srvUV), "CreateShaderResourceView(UV)")) return false;
    if (!hrChk(A.dev->CreateRenderTargetView(A.texIn, nullptr, &A.rtvIn), "CreateRenderTargetView(rgba in)")) return false;

    D3D11_QUERY_DESC qd = {};
    qd.Query = D3D11_QUERY_EVENT;
    if (!hrChk(A.dev->CreateQuery(&qd, &A.query), "CreateQuery")) return false;
    return true;
}

// Draws the full-screen triangle that converts NV12 planes into texIn (RGBA8, W x H).
static void drawNV12()
{
    A.ctx->OMSetRenderTargets(1, &A.rtvIn, nullptr);
    D3D11_VIEWPORT vp = {0.0f, 0.0f, (FLOAT)A.W, (FLOAT)A.H, 0.0f, 1.0f};
    A.ctx->RSSetViewports(1, &vp);
    A.ctx->RSSetState(A.rs);
    A.ctx->IASetInputLayout(nullptr);
    A.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    A.ctx->VSSetShader(A.vs, nullptr, 0);
    A.ctx->PSSetShader(A.ps, nullptr, 0);
    ID3D11ShaderResourceView* srvs[2] = {A.srvY, A.srvUV};
    A.ctx->PSSetShaderResources(0, 2, srvs);
    ID3D11SamplerState* smp[2] = {A.sPt, A.sLin};
    A.ctx->PSSetSamplers(0, 2, smp);
    A.ctx->Draw(3, 0);
    ID3D11ShaderResourceView* nullSrv[2] = {nullptr, nullptr};
    A.ctx->PSSetShaderResources(0, 2, nullSrv);
    ID3D11RenderTargetView* nullRtv = nullptr;
    A.ctx->OMSetRenderTargets(1, &nullRtv, nullptr);
}

// Event query wait: returns when all queued D3D11 work on the immediate context has finished.
static bool waitGpu(const char* what)
{
    A.ctx->End(A.query);
    A.ctx->Flush();
    DWORD t0 = GetTickCount();
    for (;;)
    {
        BOOL done = FALSE;
        HRESULT hr = A.ctx->GetData(A.query, &done, sizeof(done), 0);
        if (SUCCEEDED(hr) && done) return true;
        if (FAILED(hr)) { printf("HRERR call=GetData(query) at %s hr=0x%08lX\n", what, (unsigned long)hr); return false; }
        if (GetTickCount() - t0 > 10000) { printf("TIMEOUT waitGpu %s 10s\n", what); return false; }
    }
}

// Copies the NV12 planes of a mapped NVDEC surface into the two registered D3D11 textures (GPU to GPU).
static bool copyNV12ToTextures(unsigned long long devPtr, unsigned pitch)
{
    CUgraphicsResource res[2] = {A.resY, A.resUV};
    if (!cuOk(fp_cuGraphicsMapResources(2, res, nullptr), "cuGraphicsMapResources(Y,UV)")) return false;
    CUarray aY = nullptr, aUV = nullptr;
    bool ok = cuOk(fp_cuGraphicsSubResourceGetMappedArray(&aY, A.resY, 0, 0), "cuGraphicsSubResourceGetMappedArray(Y)");
    ok = ok && cuOk(fp_cuGraphicsSubResourceGetMappedArray(&aUV, A.resUV, 0, 0), "cuGraphicsSubResourceGetMappedArray(UV)");
    if (ok)
    {
        CUDA_MEMCPY2D m = {};
        m.srcMemoryType = CU_MEMORYTYPE_DEVICE;
        m.srcDevice = (CUdeviceptr)devPtr;
        m.srcPitch = pitch;
        m.dstMemoryType = CU_MEMORYTYPE_ARRAY;
        m.dstArray = aY;
        m.WidthInBytes = A.W;
        m.Height = A.H;
        ok = cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(Y dev->array)");
        if (ok)
        {
            m.srcDevice = (CUdeviceptr)(devPtr + (unsigned long long)pitch * A.surfH);
            m.dstArray = aUV;
            m.WidthInBytes = A.W;   // R8G8 plane: W/2 texels x 2 bytes
            m.Height = A.H / 2;
            ok = cuOk(fp_cuMemcpy2D(&m), "cuMemcpy2D(UV dev->array)");
        }
    }
    if (ok) ok = cuOk(fp_cuCtxSynchronize(), "cuCtxSynchronize(after copy)");
    ok = cuOk(fp_cuGraphicsUnmapResources(2, res, nullptr), "cuGraphicsUnmapResources(Y,UV)") && ok;
    return ok;
}

static bool evalVsr()
{
    API_RECT inR = {0, 0, A.W, A.H};
    API_RECT outR = {0, 0, A.OW, A.OH};
    API_VSR_Setting v = {};
    v.QualityLevel = (uint32_t)A.vsrQ;
    if (!rtx_video_api_dx11_evaluate(A.texIn, A.texOut, inR, outR, &v, nullptr))
    {
        printf("FAIL rtx_video_api_dx11_evaluate returned API_BOOL_FAIL (in %ux%u out %ux%u quality %d)\n",
               A.W, A.H, A.OW, A.OH, A.vsrQ);
        return false;
    }
    return true;
}

// ------------------------------------------------------------------ NVENC
static void fillVui(NV_ENC_CONFIG_H264_VUI_PARAMETERS& v)
{
    // BT.709 primaries, transfer and matrix, limited range (videoFullRangeFlag = 0).
    v.videoSignalTypePresentFlag = 1;
    v.videoFormat = NV_ENC_VUI_VIDEO_FORMAT_UNSPECIFIED;
    v.videoFullRangeFlag = 0;
    v.colourDescriptionPresentFlag = 1;
    v.colourPrimaries = NV_ENC_VUI_COLOR_PRIMARIES_BT709;
    v.transferCharacteristics = NV_ENC_VUI_TRANSFER_CHARACTERISTIC_BT709;
    v.colourMatrix = NV_ENC_VUI_MATRIX_COEFFS_BT709;
}

static bool nvencOpenInit()
{
    uint32_t maxv = 0;
    NVENCSTATUS st = NvEncodeAPIGetMaxSupportedVersion(&maxv);
    printf("INFO NvEncodeAPIGetMaxSupportedVersion=%u.%u status=%s\n", maxv >> 4, maxv & 0xF, nvStatusName(st));
    A.nv.version = NV_ENCODE_API_FUNCTION_LIST_VER;
    st = NvEncodeAPICreateInstance(&A.nv);
    if (st != NV_ENC_SUCCESS) { nvChk(st, "NvEncodeAPICreateInstance"); return false; }

    NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS op = {};
    op.version = NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS_VER;
    op.deviceType = NV_ENC_DEVICE_TYPE_DIRECTX;
    op.device = A.dev;
    op.apiVersion = NVENCAPI_VERSION;
    if (nvChk(A.nv.nvEncOpenEncodeSessionEx(&op, &A.enc), "nvEncOpenEncodeSessionEx") != NV_ENC_SUCCESS) return false;

    NV_ENC_PRESET_CONFIG pc = {};
    pc.version = NV_ENC_PRESET_CONFIG_VER;
    pc.presetCfg.version = NV_ENC_CONFIG_VER;
    if (nvChk(A.nv.nvEncGetEncodePresetConfigEx(A.enc, NV_ENC_CODEC_HEVC_GUID, NV_ENC_PRESET_P5_GUID,
                                                NV_ENC_TUNING_INFO_HIGH_QUALITY, &pc), "nvEncGetEncodePresetConfigEx") != NV_ENC_SUCCESS)
        return false;

    NV_ENC_CONFIG cfg = pc.presetCfg;
    cfg.version = NV_ENC_CONFIG_VER;
    cfg.gopLength = 60;
    cfg.frameIntervalP = 1;
    cfg.rcParams.rateControlMode = NV_ENC_PARAMS_RC_CONSTQP;
    cfg.rcParams.constQP.qpInterP = 20;
    cfg.rcParams.constQP.qpInterB = 20;
    cfg.rcParams.constQP.qpIntra = 20;
    cfg.encodeCodecConfig.hevcConfig.idrPeriod = 60;
    fillVui(cfg.encodeCodecConfig.hevcConfig.hevcVUIParameters);

    NV_ENC_INITIALIZE_PARAMS ip = {};
    ip.version = NV_ENC_INITIALIZE_PARAMS_VER;
    ip.encodeGUID = NV_ENC_CODEC_HEVC_GUID;
    ip.presetGUID = NV_ENC_PRESET_P5_GUID;
    ip.encodeWidth = A.OW;
    ip.encodeHeight = A.OH;
    ip.darWidth = A.OW;
    ip.darHeight = A.OH;
    ip.frameRateNum = 30;
    ip.frameRateDen = 1;
    ip.enableEncodeAsync = 0;
    ip.enablePTD = 1;
    ip.encodeConfig = &cfg;
    ip.tuningInfo = NV_ENC_TUNING_INFO_HIGH_QUALITY;
    if (nvChk(A.nv.nvEncInitializeEncoder(A.enc, &ip), "nvEncInitializeEncoder") != NV_ENC_SUCCESS) return false;

    for (int j = 0; j < 8; ++j)
    {
        NV_ENC_CREATE_BITSTREAM_BUFFER cb = {};
        cb.version = NV_ENC_CREATE_BITSTREAM_BUFFER_VER;
        cb.size = 32u * 1024u * 1024u;
        cb.memoryHeap = NV_ENC_MEMORY_HEAP_SYSMEM_CACHED;
        if (nvChk(A.nv.nvEncCreateBitstreamBuffer(A.enc, &cb), "nvEncCreateBitstreamBuffer") != NV_ENC_SUCCESS) return false;
        A.allBs.push_back(cb.bitstreamBuffer);
        A.bsFree.push_back(cb.bitstreamBuffer);
    }

    // The RGBA texture that feeds NVENC is registered once (ABGR == DXGI R8G8B8A8_UNORM byte order).
    NV_ENC_REGISTER_RESOURCE rr = {};
    rr.version = NV_ENC_REGISTER_RESOURCE_VER;
    rr.resourceType = NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX;
    rr.width = A.OW;
    rr.height = A.OH;
    rr.pitch = 0;
    rr.subResourceIndex = 0;
    rr.resourceToRegister = A.texOut;
    rr.bufferFormat = NV_ENC_BUFFER_FORMAT_ABGR;
    rr.bufferUsage = NV_ENC_INPUT_IMAGE;
    if (nvChk(A.nv.nvEncRegisterResource(A.enc, &rr), "nvEncRegisterResource(RGBA texture)") != NV_ENC_SUCCESS) return false;
    A.reg = rr.registeredResource;
    printf("INFO NVENC session+encoder ok, RGBA texture registered (ABGR, %ux%u)\n", A.OW, A.OH);
    return true;
}

static void lockWrite(NV_ENC_OUTPUT_PTR bs)
{
    NV_ENC_LOCK_BITSTREAM lb = {};
    lb.version = NV_ENC_LOCK_BITSTREAM_VER;
    lb.outputBitstream = bs;
    if (nvChk(A.nv.nvEncLockBitstream(A.enc, &lb), "nvEncLockBitstream") != NV_ENC_SUCCESS) { A.bsFree.push_back(bs); return; }
    A.bytes += lb.bitstreamSizeInBytes;
    A.packets++;
    if (A.fout) fwrite(lb.bitstreamBufferPtr, 1, lb.bitstreamSizeInBytes, A.fout);
    nvChk(A.nv.nvEncUnlockBitstream(A.enc, bs), "nvEncUnlockBitstream");
    A.bsFree.push_back(bs);
}

static bool encodeFrame(int idx)
{
    NV_ENC_MAP_INPUT_RESOURCE mp = {};
    mp.version = NV_ENC_MAP_INPUT_RESOURCE_VER;
    mp.registeredResource = A.reg;
    if (nvChk(A.nv.nvEncMapInputResource(A.enc, &mp), "nvEncMapInputResource") != NV_ENC_SUCCESS) return false;
    if (A.bsFree.empty())
    {
        NV_ENC_OUTPUT_PTR o = A.pend.front();
        A.pend.pop_front();
        lockWrite(o);
    }
    NV_ENC_OUTPUT_PTR bs = A.bsFree.back();
    A.bsFree.pop_back();
    NV_ENC_PIC_PARAMS pp = {};
    pp.version = NV_ENC_PIC_PARAMS_VER;
    pp.inputWidth = A.OW;
    pp.inputHeight = A.OH;
    pp.inputPitch = 0;
    pp.inputBuffer = mp.mappedResource;
    pp.bufferFmt = mp.mappedBufferFmt;
    pp.outputBitstream = bs;
    pp.inputTimeStamp = (uint64_t)idx;
    pp.frameIdx = (uint32_t)idx;
    pp.pictureStruct = NV_ENC_PIC_STRUCT_FRAME;
    NVENCSTATUS st = A.nv.nvEncEncodePicture(A.enc, &pp);
    if (st != NV_ENC_SUCCESS && st != NV_ENC_ERR_NEED_MORE_INPUT)
    {
        nvChk(st, "nvEncEncodePicture");
        nvChk(A.nv.nvEncUnmapInputResource(A.enc, mp.mappedResource), "nvEncUnmapInputResource");
        return false;
    }
    nvChk(A.nv.nvEncUnmapInputResource(A.enc, mp.mappedResource), "nvEncUnmapInputResource");
    A.pend.push_back(bs);
    if (st == NV_ENC_SUCCESS)
    {
        NV_ENC_OUTPUT_PTR o = A.pend.front();
        A.pend.pop_front();
        lockWrite(o);
    }
    return true;
}

// ------------------------------------------------------------------ NVDEC callbacks
static int CUDAAPI onSequence(void* user, CUVIDEOFORMAT* f)
{
    App* a = (App*)user;
    printf("INFO seq codec=%d coded=%ux%u display=%ldx%ld min_surfaces=%u bitdepth=%u\n", (int)f->codec,
           (unsigned)f->coded_width, (unsigned)f->coded_height,
           (long)(f->display_area.right - f->display_area.left), (long)(f->display_area.bottom - f->display_area.top),
           (unsigned)f->min_num_decode_surfaces, (unsigned)f->bit_depth_luma_minus8 + 8);
    if (a->decCreated) return (int)a->numSurf;
    if (a->failed) return 0;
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
    CUresult r = cuvidCreateDecoder(&a->dec, &ci);
    if (r != CUDA_SUCCESS)
    {
        printf("CUERR call=cuvidCreateDecoder result=%d name=%s\n", (int)r, cuErrName(r));
        a->failed = true;
        return 0;
    }
    a->decCreated = true;
    a->numSurf = (unsigned)ci.ulNumDecodeSurfaces;
    a->surfH = (unsigned)f->coded_height;
    printf("INFO decoder created surfaces=%lu\n", ci.ulNumDecodeSurfaces);
    return (int)a->numSurf;
}

static int CUDAAPI onDecode(void* user, CUVIDPICPARAMS* p)
{
    App* a = (App*)user;
    if (a->failed) return 0;
    double t0 = nowMs();
    CUresult r = cuvidDecodePicture(a->dec, p);
    if (r != CUDA_SUCCESS)
    {
        printf("CUERR call=cuvidDecodePicture result=%d name=%s\n", (int)r, cuErrName(r));
        a->failed = true;
        return 0;
    }
    if (a->stage)
    {
        if (!cuOk(fp_cuCtxSynchronize(), "cuCtxSynchronize(after decode, stage)")) { a->failed = true; return 0; }
        double dt = nowMs() - t0;
        a->sDecodeAll += dt;
        if (a->decodedPics >= a->warm) { a->sDecode += dt; a->nDecodeTimed++; }
    }
    a->decodedPics++;
    return 1;
}

static int CUDAAPI onDisplay(void* user, CUVIDPARSERDISPINFO* d)
{
    App* a = (App*)user;
    if (!d) return 1;               // end-of-stream marker
    if (a->failed) return 0;

    const int idx = a->displayed;
    if (idx == a->warm && !a->timerStarted)
    {
        a->tWarm = nowMs();
        a->cpuWarm = procCpuSec();
        a->timerStarted = true;
    }
    const bool timed = idx >= a->warm;
    bool ok = true;
    const double tA = nowMs();

    CUVIDPROCPARAMS vpp;
    memset(&vpp, 0, sizeof(vpp));
    vpp.progressive_frame = d->progressive_frame;
    vpp.second_field = d->repeat_first_field + 1;
    vpp.top_field_first = d->top_field_first;
    unsigned long long devPtr = 0;
    unsigned pitch = 0;
    CUresult r = cuvidMapVideoFrame64(a->dec, d->picture_index, &devPtr, &pitch, &vpp);
    if (r != CUDA_SUCCESS)
    {
        printf("CUERR call=cuvidMapVideoFrame64 result=%d name=%s display_idx=%d\n", (int)r, cuErrName(r), idx);
        a->failed = true;
        return 0;
    }

    // Stage: NVDEC surface -> two D3D11 textures (copy + sync + unmap).
    ok = copyNV12ToTextures(devPtr, pitch);
    ok = cuOk(cuvidUnmapVideoFrame64(a->dec, devPtr), "cuvidUnmapVideoFrame64") && ok;
    const double tB = nowMs();

    // Stage: NV12 -> RGBA shader. Stage mode waits for it, run mode waits once below.
    if (ok) drawNV12();
    if (ok && a->stage) ok = waitGpu("shader");
    const double tC = nowMs();

    // Stage: RTX VSR evaluate (x2 upscale).
    if (ok && a->vsrOn)
    {
        ok = evalVsr();
        if (ok && a->stage) ok = waitGpu("vsr");
    }
    const double tD = nowMs();

    // Run mode: one GPU-complete wait before NVENC reads its input texture.
    if (ok && !a->stage) ok = waitGpu("frame (before NVENC)");

    // Stage: NVENC encode + bitstream lock/write.
    if (ok) ok = encodeFrame(idx);
    const double tE = nowMs();

    if (timed)
    {
        a->sCopy += tB - tA;
        if (a->stage)
        {
            a->sShader += tC - tB;
            if (a->vsrOn) a->sVsr += tD - tC;
            a->sNvenc += tE - tD;
        }
        a->nDispTimed++;
    }
    a->sDispAll += tE - tA;

    a->displayed++;
    if (!ok) a->failed = true;
    return ok ? 1 : 0;
}

// ------------------------------------------------------------------ main
int main(int argc, char** argv)
{
    // Main-model experiment: 1 ms timer resolution, to test whether the 15.6 ms plateaus are timer-tick waits.
    if (getenv("E2E_TIMER1MS")) timeBeginPeriod(1);

    setvbuf(stdout, nullptr, _IONBF, 0);
    if (argc < 10)
    {
        printf("usage: c_e2e.exe <run|stage> <in> <h264|hevc> <inW> <inH> <outW> <outH> <vsrQ|-1> <out.hevc|-> [loops] [warm]\n");
        return 2;
    }
    QueryPerformanceFrequency(&g_qpcFreq);

    // Resolve file arguments before changing the working directory.
    auto absPath = [](const char* p) {
        char buf[MAX_PATH * 2] = {};
        DWORD n = GetFullPathNameA(p, sizeof(buf), buf, nullptr);
        return (n > 0 && n < sizeof(buf)) ? std::string(buf) : std::string(p);
    };
    A.stage = strcmp(argv[1], "stage") == 0;
    A.inPath = absPath(argv[2]);
    A.hevcIn = strcmp(argv[3], "hevc") == 0;
    A.W = (unsigned)strtoul(argv[4], nullptr, 10);
    A.H = (unsigned)strtoul(argv[5], nullptr, 10);
    A.OW = (unsigned)strtoul(argv[6], nullptr, 10);
    A.OH = (unsigned)strtoul(argv[7], nullptr, 10);
    A.vsrQ = atoi(argv[8]);
    A.outPath = (strcmp(argv[9], "-") == 0) ? std::string("-") : absPath(argv[9]);
    A.loops = (argc >= 11) ? atoi(argv[10]) : 1;
    A.warm = (argc >= 12) ? atoi(argv[11]) : 10;
    A.vsrOn = A.vsrQ >= 0;
    if (!A.vsrOn && (A.OW != A.W || A.OH != A.H)) { printf("FAIL without VSR the output size must equal the input size\n"); return 2; }
    if (A.W % 2 || A.H % 2) { printf("FAIL W and H must be even\n"); return 2; }

    printf("RUN mode=%s in=%s codec=%s in_size=%ux%u out_size=%ux%u vsr_quality=%d loops=%d warm=%d out=%s\n",
           argv[1], A.inPath.c_str(), A.hevcIn ? "hevc" : "h264", A.W, A.H, A.OW, A.OH, A.vsrQ, A.loops, A.warm,
           A.outPath.c_str());

    {
        FILE* f = fopen(A.inPath.c_str(), "rb");
        if (!f) { printf("FAIL cannot open %s\n", A.inPath.c_str()); return 2; }
        fseek(f, 0, SEEK_END);
        long n = ftell(f);
        fseek(f, 0, SEEK_SET);
        A.es.resize((size_t)n);
        size_t got = fread(A.es.data(), 1, (size_t)n, f);
        fclose(f);
        if (got != (size_t)n) { printf("FAIL short read\n"); return 2; }
    }

    if (!loadCuda()) { printf("FAIL loadCuda resolve failures=%d\n", g_resolveFail); return 1; }
    if (!createDevice()) return 1;

    // CUDA context on the D3D11 device (plain cuCtxCreate fails with CUDA_ERROR_INVALID_DEVICE here).
    if (!cuOk(fp_cuInit(0), "cuInit(0)")) return 1;
    if (!cuOk(fp_cuD3D11CtxCreate(&A.cuctx, &A.cudev, 0, A.dev), "cuD3D11CtxCreate(d3d device)")) return 1;

    // Textures: NV12 planes (CUDA target, SRV) and RGBA (shader target, VSR input, NVENC input).
    if (!mkTex(DXGI_FORMAT_R8_UNORM, A.W, A.H, D3D11_BIND_SHADER_RESOURCE, &A.texY, "CreateTexture2D(R8 Y)")) return 1;
    if (!mkTex(DXGI_FORMAT_R8G8_UNORM, A.W / 2, A.H / 2, D3D11_BIND_SHADER_RESOURCE, &A.texUV, "CreateTexture2D(R8G8 UV)")) return 1;
    if (!cuOk(fp_cuGraphicsD3D11RegisterResource(&A.resY, A.texY, 0), "cuGraphicsD3D11RegisterResource(Y)")) return 1;
    if (!cuOk(fp_cuGraphicsD3D11RegisterResource(&A.resUV, A.texUV, 0), "cuGraphicsD3D11RegisterResource(UV)")) return 1;
    if (!mkTex(DXGI_FORMAT_R8G8B8A8_UNORM, A.W, A.H, D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE, &A.texIn, "CreateTexture2D(RGBA in)")) return 1;
    if (A.vsrOn)
    {
        if (!mkTex(DXGI_FORMAT_R8G8B8A8_UNORM, A.OW, A.OH, D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE, &A.texOut, "CreateTexture2D(VSR out)")) return 1;
    }
    else
    {
        A.texOut = A.texIn;
        A.texOut->AddRef();
    }
    if (!createPipeline()) return 1;

    if (A.vsrOn)
    {
        // NGX looks for nvngx_vsr.dll in the working directory (APP_PATH); run from the exe folder.
        wchar_t exePathW[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, exePathW, MAX_PATH);
        wchar_t* slash = wcsrchr(exePathW, L'\\');
        if (slash) { *slash = 0; SetCurrentDirectoryW(exePathW); }
        if (!rtx_video_api_dx11_create(A.dev, 0 /*THDR off*/, 1 /*VSR on*/))
        {
            printf("FAIL rtx_video_api_dx11_create returned API_BOOL_FAIL (VSR unavailable or NGX init failed)\n");
            return 1;
        }
        A.vsrCreated = true;
        printf("INFO RTX VSR created (quality %d)\n", A.vsrQ);
    }

    if (!nvencOpenInit()) return 1;
    if (A.outPath != "-")
    {
        A.fout = fopen(A.outPath.c_str(), "wb");
        if (!A.fout) { printf("FAIL cannot create %s\n", A.outPath.c_str()); return 1; }
    }

    // Parser.
    CUVIDPARSERPARAMS pp = {};
    pp.CodecType = A.hevcIn ? cudaVideoCodec_HEVC : cudaVideoCodec_H264;
    pp.ulMaxNumDecodeSurfaces = 1;
    pp.ulClockRate = 10000000;
    pp.ulErrorThreshold = 100;
    pp.ulMaxDisplayDelay = 4;
    pp.pUserData = &A;
    pp.pfnSequenceCallback = onSequence;
    pp.pfnDecodePicture = onDecode;
    pp.pfnDisplayPicture = onDisplay;
    CUresult rp = cuvidCreateVideoParser(&A.parser, &pp);
    if (rp != CUDA_SUCCESS) { printf("CUERR call=cuvidCreateVideoParser result=%d name=%s\n", (int)rp, cuErrName(rp)); return 1; }

    // Feed the stream in 256 KiB packets, `loops` times (concatenated copies of the same stream).
    const size_t chunk = 256 * 1024;
    for (int L = 0; L < A.loops && !A.failed; ++L)
    {
        size_t off = 0;
        while (off < A.es.size() && !A.failed)
        {
            size_t n = A.es.size() - off < chunk ? A.es.size() - off : chunk;
            CUVIDSOURCEDATAPACKET pkt = {};
            pkt.payload = A.es.data() + off;
            pkt.payload_size = (unsigned long)n;
            double tp = nowMs();
            CUresult r = cuvidParseVideoData(A.parser, &pkt);
            if (A.stage) A.sParseAll += nowMs() - tp;
            if (r != CUDA_SUCCESS || A.failed)
            {
                printf("CUERR call=cuvidParseVideoData result=%d name=%s\n", (int)r, cuErrName(r));
                A.failed = true;
                break;
            }
            off += n;
        }
    }
    if (!A.failed)
    {
        CUVIDSOURCEDATAPACKET eos = {};
        eos.flags = CUVID_PKT_ENDOFSTREAM;
        CUresult r = cuvidParseVideoData(A.parser, &eos);
        if (r != CUDA_SUCCESS) printf("CUERR call=cuvidParseVideoData(EOS) result=%d name=%s\n", (int)r, cuErrName(r));
    }

    // Final: all CUDA and D3D work done, NVENC EOS flush drained.
    bool fin = cuOk(fp_cuCtxSynchronize(), "cuCtxSynchronize(final)");
    fin = fin && waitGpu("final");
    if (!A.failed && fin)
    {
        NV_ENC_PIC_PARAMS eos = {};
        eos.version = NV_ENC_PIC_PARAMS_VER;
        eos.encodePicFlags = NV_ENC_PIC_FLAG_EOS;
        NVENCSTATUS st = A.nv.nvEncEncodePicture(A.enc, &eos);
        if (st != NV_ENC_SUCCESS && st != NV_ENC_ERR_NEED_MORE_INPUT) nvChk(st, "nvEncEncodePicture(EOS)");
        while (!A.pend.empty())
        {
            NV_ENC_OUTPUT_PTR o = A.pend.front();
            A.pend.pop_front();
            lockWrite(o);
        }
    }
    A.cpuEnd = procCpuSec();
    A.tEnd = nowMs();

    const int timedFrames = A.displayed - A.warm;
    const double elapsedMs = A.tEnd - A.tWarm;
    const double fps = (A.timerStarted && timedFrames > 0 && elapsedMs > 0) ? timedFrames * 1000.0 / elapsedMs : 0.0;
    const int expected = 300 * A.loops;
    const bool ok = !A.failed && fin && A.displayed == expected && A.packets == A.displayed;
    printf("RESULT mode=%s in=%s size=%ux%u out=%ux%u vsr_quality=%d loops=%d frames_displayed=%d expected=%d packets=%d "
           "timed_frames=%d elapsed_ms=%.2f fps=%.3f bytes=%llu status=%s\n",
           argv[1], A.inPath.c_str(), A.W, A.H, A.OW, A.OH, A.vsrQ, A.loops, A.displayed, expected, A.packets,
           timedFrames, elapsedMs, fps, (unsigned long long)A.bytes, ok ? "OK" : "FAILED_OR_PARTIAL");
    const double cpuSec = A.cpuEnd - A.cpuWarm;
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    const double wallSec = elapsedMs / 1000.0;
    printf("CPU timed_cpu_sec=%.3f wall_sec=%.3f logical_cores=%u cpu_pct_of_all_cores=%.1f\n", cpuSec, wallSec,
           (unsigned)si.dwNumberOfProcessors, wallSec > 0 ? 100.0 * cpuSec / wallSec / si.dwNumberOfProcessors : 0.0);
    if (A.stage && A.nDispTimed > 0)
    {
        const double dec = A.nDecodeTimed ? A.sDecode / A.nDecodeTimed : 0.0;
        const double disp = A.nDispTimed;
        printf("STAGE decode_ms=%.3f copy_ms=%.3f shader_ms=%.3f vsr_ms=%.3f nvenc_ms=%.3f (per timed frame; "
               "decode = cuvidDecodePicture + cuCtxSynchronize inside onDecode; copy = map+cuMemcpy2D+sync+unmap)\n",
               dec, A.sCopy / disp, A.sShader / disp, A.sVsr / disp, A.sNvenc / disp);
    }
    if (A.stage && A.displayed > 0)
    {
        printf("STAGE parse_other_ms_all_frames=%.3f (cuvidParseVideoData time minus onDecode and onDisplay, whole run)\n",
               (A.sParseAll - A.sDecodeAll - A.sDispAll) / A.displayed);
    }

    // Cleanup (best effort).
    if (A.fout) fclose(A.fout);
    if (A.parser) cuvidDestroyVideoParser(A.parser);
    if (A.dec) cuvidDestroyDecoder(A.dec);
    if (A.resY) fp_cuGraphicsUnregisterResource(A.resY);
    if (A.resUV) fp_cuGraphicsUnregisterResource(A.resUV);
    if (A.vsrCreated) rtx_video_api_dx11_shutdown();
    if (A.enc)
    {
        if (A.reg) A.nv.nvEncUnregisterResource(A.enc, A.reg);
        for (auto b : A.allBs) A.nv.nvEncDestroyBitstreamBuffer(A.enc, b);
        A.nv.nvEncDestroyEncoder(A.enc);
    }
    if (A.cuctx) fp_cuCtxDestroy(A.cuctx);
    return ok ? 0 : 1;
}
