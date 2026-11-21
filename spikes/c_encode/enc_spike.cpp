// enc_spike.cpp - throwaway NVENC D3D11 spike.
// Modes:
//   enc_spike.exe caps
//   enc_spike.exe encode --codec hevc|h264 --fmt nv12|abgr|argb --w W --h H --n N
//                        [--src raw] [--out file.h265] [--bind rt|sr|none|rtsr] [--ring 8]
//                        [--fps 30/1] [--vui none|709|601] [--qp 20] [--gop 60]
//   enc_spike.exe speed  --codec hevc|h264 --fmt nv12|abgr --w W --h H --n N [--ring 8] [--warm 10]
// Every NVENC call result is printed by name. Output lines are "Q1 ...", "ENC ...", "SPEED ...",
// "NVSTATUS ..." (failed call) and "INFO ...".

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>

#include "nvEncodeAPI.h"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <map>
#include <string>
#include <vector>

static NV_ENCODE_API_FUNCTION_LIST g_nv = {};
static void* g_enc = nullptr;
static ID3D11Device* g_dev = nullptr;
static ID3D11DeviceContext* g_ctx = nullptr;

static const char* nvname(NVENCSTATUS s)
{
    switch (s)
    {
#define C(x) case x: return #x;
        C(NV_ENC_SUCCESS) C(NV_ENC_ERR_NO_ENCODE_DEVICE) C(NV_ENC_ERR_UNSUPPORTED_DEVICE)
        C(NV_ENC_ERR_INVALID_ENCODERDEVICE) C(NV_ENC_ERR_INVALID_DEVICE) C(NV_ENC_ERR_DEVICE_NOT_EXIST)
        C(NV_ENC_ERR_INVALID_PTR) C(NV_ENC_ERR_INVALID_EVENT) C(NV_ENC_ERR_INVALID_PARAM)
        C(NV_ENC_ERR_INVALID_CALL) C(NV_ENC_ERR_OUT_OF_MEMORY) C(NV_ENC_ERR_ENCODER_NOT_INITIALIZED)
        C(NV_ENC_ERR_UNSUPPORTED_PARAM) C(NV_ENC_ERR_LOCK_BUSY) C(NV_ENC_ERR_NOT_ENOUGH_BUFFER)
        C(NV_ENC_ERR_INVALID_VERSION) C(NV_ENC_ERR_MAP_FAILED) C(NV_ENC_ERR_NEED_MORE_INPUT)
        C(NV_ENC_ERR_ENCODER_BUSY) C(NV_ENC_ERR_EVENT_NOT_REGISTERD) C(NV_ENC_ERR_GENERIC)
        C(NV_ENC_ERR_INCOMPATIBLE_CLIENT_KEY) C(NV_ENC_ERR_UNIMPLEMENTED)
        C(NV_ENC_ERR_RESOURCE_REGISTER_FAILED) C(NV_ENC_ERR_RESOURCE_NOT_REGISTERED)
        C(NV_ENC_ERR_RESOURCE_NOT_MAPPED) C(NV_ENC_ERR_NEED_MORE_OUTPUT)
#undef C
    default: return "NV_ENC_STATUS_UNKNOWN";
    }
}

static NVENCSTATUS chk(NVENCSTATUS st, const char* call)
{
    if (st != NV_ENC_SUCCESS)
    {
        const char* last = (g_enc && g_nv.nvEncGetLastErrorString) ? g_nv.nvEncGetLastErrorString(g_enc) : "";
        printf("NVSTATUS %s returned %d %s last_error=\"%s\"\n", call, (int)st, nvname(st), last ? last : "");
    }
    return st;
}

static void print_guid(const GUID& g)
{
    printf("{%08lX-%04X-%04X-%02X%02X-%02X%02X%02X%02X%02X%02X}", (unsigned long)g.Data1, g.Data2, g.Data3,
           g.Data4[0], g.Data4[1], g.Data4[2], g.Data4[3], g.Data4[4], g.Data4[5], g.Data4[6], g.Data4[7]);
}

static const char* guid_name(const GUID& g)
{
    if (memcmp(&g, &NV_ENC_CODEC_H264_GUID, sizeof(GUID)) == 0) return "H264";
    if (memcmp(&g, &NV_ENC_CODEC_HEVC_GUID, sizeof(GUID)) == 0) return "HEVC";
    return "other";
}

static const char* fmt_name(uint32_t f)
{
    switch (f)
    {
    case NV_ENC_BUFFER_FORMAT_NV12: return "NV12";
    case NV_ENC_BUFFER_FORMAT_YV12: return "YV12";
    case NV_ENC_BUFFER_FORMAT_IYUV: return "IYUV";
    case NV_ENC_BUFFER_FORMAT_YUV444: return "YUV444";
    case NV_ENC_BUFFER_FORMAT_YUV420_10BIT: return "P010";
    case NV_ENC_BUFFER_FORMAT_ARGB: return "ARGB";
    case NV_ENC_BUFFER_FORMAT_ARGB10: return "ARGB10";
    case NV_ENC_BUFFER_FORMAT_AYUV: return "AYUV";
    case NV_ENC_BUFFER_FORMAT_ABGR: return "ABGR";
    case NV_ENC_BUFFER_FORMAT_ABGR10: return "ABGR10";
    case NV_ENC_BUFFER_FORMAT_NV16: return "NV16";
    case NV_ENC_BUFFER_FORMAT_P210: return "P210";
    default: return "?";
    }
}

static bool create_device()
{
    IDXGIFactory1* factory = nullptr;
    HRESULT hr = CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory);
    if (FAILED(hr)) { printf("INFO CreateDXGIFactory1 hr=0x%08lX\n", (unsigned long)hr); return false; }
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
            printf("INFO adapter VendorId=0x%04X DeviceId=0x%04X name=%ls dedicatedVRAM=%llu MB\n", d.VendorId,
                   d.DeviceId, d.Description, (unsigned long long)(d.DedicatedVideoMemory / (1024 * 1024)));
        }
        else
        {
            a->Release();
        }
    }
    factory->Release();
    if (!chosen) { printf("INFO no NVIDIA adapter found\n"); return false; }
    D3D_FEATURE_LEVEL req = D3D_FEATURE_LEVEL_11_0, got = D3D_FEATURE_LEVEL_11_0;
    hr = D3D11CreateDevice(chosen, D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, &req, 1,
                           D3D11_SDK_VERSION, &g_dev, &got, &g_ctx);
    chosen->Release();
    printf("INFO D3D11CreateDevice hr=0x%08lX featureLevel=0x%04X\n", (unsigned long)hr, (unsigned)got);
    return SUCCEEDED(hr);
}

static NVENCSTATUS open_session()
{
    uint32_t maxv = 0;
    NVENCSTATUS st = NvEncodeAPIGetMaxSupportedVersion(&maxv);
    printf("INFO NvEncodeAPIGetMaxSupportedVersion=%u.%u (raw 0x%X) status=%s; header NVENCAPI_VERSION=%u.%u\n",
           maxv >> 4, maxv & 0xF, maxv, nvname(st), (unsigned)NVENCAPI_MAJOR_VERSION, (unsigned)NVENCAPI_MINOR_VERSION);
    g_nv.version = NV_ENCODE_API_FUNCTION_LIST_VER;
    st = NvEncodeAPICreateInstance(&g_nv);
    if (st != NV_ENC_SUCCESS) { printf("NVSTATUS NvEncodeAPICreateInstance returned %d %s\n", (int)st, nvname(st)); return st; }
    NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS op = {};
    op.version = NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS_VER;
    op.deviceType = NV_ENC_DEVICE_TYPE_DIRECTX;
    op.device = g_dev;
    op.apiVersion = NVENCAPI_VERSION;
    g_enc = nullptr;
    return chk(g_nv.nvEncOpenEncodeSessionEx(&op, &g_enc), "nvEncOpenEncodeSessionEx");
}

static void close_session()
{
    if (g_enc) { chk(g_nv.nvEncDestroyEncoder(g_enc), "nvEncDestroyEncoder"); g_enc = nullptr; }
}

static int get_cap(const GUID& codec, NV_ENC_CAPS cap, int* val)
{
    NV_ENC_CAPS_PARAM cp = {};
    cp.version = NV_ENC_CAPS_PARAM_VER;
    cp.capsToQuery = cap;
    *val = 0;
    return (int)chk(g_nv.nvEncGetEncodeCaps(g_enc, codec, &cp, val), "nvEncGetEncodeCaps");
}

static int run_caps()
{
    if (open_session() != NV_ENC_SUCCESS)
    {
        printf("Q1 session=FAILED (see NVSTATUS line above)\n");
        return 1;
    }
    printf("Q1 session=OK api_negotiated_header=%u.%u (0x%08X) device=D3D11 NVIDIA adapter type=NV_ENC_DEVICE_TYPE_DIRECTX\n",
           (unsigned)NVENCAPI_MAJOR_VERSION, (unsigned)NVENCAPI_MINOR_VERSION, (unsigned)NVENCAPI_VERSION);
    uint32_t n = 0;
    NVENCSTATUS st = chk(g_nv.nvEncGetEncodeGUIDCount(g_enc, &n), "nvEncGetEncodeGUIDCount");
    std::vector<GUID> guids(n + 1);
    uint32_t got = 0;
    st = chk(g_nv.nvEncGetEncodeGUIDs(g_enc, guids.data(), n, &got), "nvEncGetEncodeGUIDs");
    n = got;
    printf("Q1 GUIDs status=%s count=%u\n", nvname(st), (unsigned)n);
    for (uint32_t i = 0; i < n; ++i)
    {
        printf("Q1   guid[%u]=", i);
        print_guid(guids[i]);
        printf(" (%s)\n", guid_name(guids[i]));
    }
    const GUID codecs[2] = {NV_ENC_CODEC_HEVC_GUID, NV_ENC_CODEC_H264_GUID};
    for (const GUID& c : codecs)
    {
        uint32_t fmts[32] = {};
        uint32_t fc = 0;
        st = chk(g_nv.nvEncGetInputFormats(g_enc, c, (NV_ENC_BUFFER_FORMAT*)fmts, 32, &fc), "nvEncGetInputFormats");
        printf("Q1 %s inputFormats status=%s count=%u:", guid_name(c), nvname(st), (unsigned)fc);
        for (uint32_t i = 0; i < fc; ++i) printf(" %s(0x%X)", fmt_name(fmts[i]), (unsigned)fmts[i]);
        printf("\n");
        int wmax = 0, hmax = 0, fieldsOk = 0;
        fieldsOk += get_cap(c, NV_ENC_CAPS_WIDTH_MAX, &wmax) == 0;
        fieldsOk += get_cap(c, NV_ENC_CAPS_HEIGHT_MAX, &hmax) == 0;
        printf("Q1 %s caps WIDTH_MAX=%d HEIGHT_MAX=%d (queries ok=%d/2)\n", guid_name(c), wmax, hmax, fieldsOk);
    }
    close_session();
    return 0;
}

// ---- encode ----------------------------------------------------------------------------------

struct Run
{
    bool hevc = true;
    int w = 1920, h = 1080;
    int fmtKind = 0;   // 0 NV12, 1 ABGR (R8G8B8A8 texture), 2 ARGB (B8G8R8A8 texture)
    int bindKind = 0;  // 0 RENDER_TARGET, 1 SHADER_RESOURCE, 2 none, 3 RENDER_TARGET|SHADER_RESOURCE
    uint32_t fn = 30, fd = 1;
    int vui = 0;       // 0 none, 1 BT.709, 2 BT.601 (SMPTE170M)
    int qp = 20;
    int gop = 60;
    int ring = 8;
    int n = 120;
    int warm = 0;
    bool speed = false;
    std::string src, out;
};

static NV_ENC_BUFFER_FORMAT nvfmt(int k)
{
    return k == 0 ? NV_ENC_BUFFER_FORMAT_NV12 : (k == 1 ? NV_ENC_BUFFER_FORMAT_ABGR : NV_ENC_BUFFER_FORMAT_ARGB);
}
static DXGI_FORMAT dxfmt(int k)
{
    return k == 0 ? DXGI_FORMAT_NV12 : (k == 1 ? DXGI_FORMAT_R8G8B8A8_UNORM : DXGI_FORMAT_B8G8R8A8_UNORM);
}
static UINT bind_flags(int b)
{
    switch (b)
    {
    case 0: return D3D11_BIND_RENDER_TARGET;
    case 1: return D3D11_BIND_SHADER_RESOURCE;
    case 2: return 0;
    default: return D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    }
}
static const char* bind_name(int b)
{
    static const char* names[] = {"RT", "SR", "none", "RT+SR"};
    return names[b & 3];
}
static size_t frame_bytes(const Run& r)
{
    return r.fmtKind == 0 ? size_t(r.w) * r.h * 3 / 2 : size_t(r.w) * r.h * 4;
}
static UINT row_pitch(const Run& r)
{
    return r.fmtKind == 0 ? UINT(r.w) : UINT(r.w) * 4;
}

static void gpu_wait()
{
    static ID3D11Query* q = nullptr;
    if (!q)
    {
        D3D11_QUERY_DESC qd = {};
        qd.Query = D3D11_QUERY_EVENT;
        g_dev->CreateQuery(&qd, &q);
    }
    g_ctx->End(q);
    BOOL done = FALSE;
    while (g_ctx->GetData(q, &done, sizeof(done), 0) == S_FALSE) {}
}

static void make_pattern(std::vector<uint8_t>& b, const Run& r, int seed)
{
    if (r.fmtKind == 0)
    {
        for (int y = 0; y < r.h; ++y)
            for (int x = 0; x < r.w; ++x)
                b[size_t(y) * r.w + x] = uint8_t((x + y + seed * 7) & 255);
        uint8_t* uv = b.data() + size_t(r.w) * r.h;
        for (int y = 0; y < r.h / 2; ++y)
            for (int x = 0; x < r.w / 2; ++x)
            {
                uv[size_t(y) * r.w + 2 * x] = uint8_t(128 + ((x * 3 + seed) & 63));
                uv[size_t(y) * r.w + 2 * x + 1] = uint8_t(128 + ((y * 5) & 63));
            }
    }
    else
    {
        for (int y = 0; y < r.h; ++y)
            for (int x = 0; x < r.w; ++x)
            {
                uint8_t* p = b.data() + (size_t(y) * r.w + x) * 4;
                p[0] = uint8_t((x + seed * 10) & 255);
                p[1] = uint8_t((y + seed * 10) & 255);
                p[2] = uint8_t((x ^ y) & 255);
                p[3] = 255;
            }
    }
}

static void fill_vui(NV_ENC_CONFIG_H264_VUI_PARAMETERS& v, int kind)
{
    v.videoSignalTypePresentFlag = 1;
    v.videoFormat = NV_ENC_VUI_VIDEO_FORMAT_UNSPECIFIED;
    v.videoFullRangeFlag = 0;
    v.colourDescriptionPresentFlag = 1;
    if (kind == 1)
    {
        v.colourPrimaries = NV_ENC_VUI_COLOR_PRIMARIES_BT709;
        v.transferCharacteristics = NV_ENC_VUI_TRANSFER_CHARACTERISTIC_BT709;
        v.colourMatrix = NV_ENC_VUI_MATRIX_COEFFS_BT709;
    }
    else
    {
        v.colourPrimaries = NV_ENC_VUI_COLOR_PRIMARIES_SMPTE170M;
        v.transferCharacteristics = NV_ENC_VUI_TRANSFER_CHARACTERISTIC_SMPTE170M;
        v.colourMatrix = NV_ENC_VUI_MATRIX_COEFFS_SMPTE170M;
    }
}

static int run_encode(const Run& r)
{
    const char* cname = r.hevc ? "HEVC" : "H264";
    const GUID codec = r.hevc ? NV_ENC_CODEC_HEVC_GUID : NV_ENC_CODEC_H264_GUID;
    const char* fname = r.fmtKind == 0 ? "NV12" : (r.fmtKind == 1 ? "ABGR" : "ARGB");
    const char* vuiname = r.vui == 0 ? "none" : (r.vui == 1 ? "BT709" : "BT601");
    char tag[256];
    snprintf(tag, sizeof(tag), "codec=%s fmt=%s bind=%s size=%dx%d n=%d fps=%u/%u vui=%s qp=%d gop=%d ring=%d",
             cname, fname, bind_name(r.bindKind), r.w, r.h, r.n, r.fn, r.fd, vuiname, r.qp, r.gop, r.ring);

    if (open_session() != NV_ENC_SUCCESS)
    {
        printf("ENC RESULT %s open_session=FAILED\n", tag);
        return 1;
    }

    NV_ENC_PRESET_CONFIG pc = {};
    pc.version = NV_ENC_PRESET_CONFIG_VER;
    pc.presetCfg.version = NV_ENC_CONFIG_VER;
    NVENCSTATUS st = chk(g_nv.nvEncGetEncodePresetConfigEx(g_enc, codec, NV_ENC_PRESET_P5_GUID,
                                                           NV_ENC_TUNING_INFO_HIGH_QUALITY, &pc),
                         "nvEncGetEncodePresetConfigEx");
    if (st != NV_ENC_SUCCESS) { printf("ENC RESULT %s preset=%s\n", tag, nvname(st)); close_session(); return 1; }

    NV_ENC_CONFIG cfg = pc.presetCfg;
    cfg.version = NV_ENC_CONFIG_VER;
    cfg.gopLength = r.gop;
    cfg.frameIntervalP = 1; // 1 = no B-frames
    cfg.rcParams.rateControlMode = NV_ENC_PARAMS_RC_CONSTQP;
    cfg.rcParams.constQP.qpInterP = r.qp;
    cfg.rcParams.constQP.qpInterB = r.qp;
    cfg.rcParams.constQP.qpIntra = r.qp;
    if (r.hevc)
    {
        cfg.encodeCodecConfig.hevcConfig.idrPeriod = r.gop;
        if (r.vui) fill_vui(cfg.encodeCodecConfig.hevcConfig.hevcVUIParameters, r.vui);
    }
    else
    {
        cfg.encodeCodecConfig.h264Config.idrPeriod = r.gop;
        if (r.vui) fill_vui(cfg.encodeCodecConfig.h264Config.h264VUIParameters, r.vui);
    }

    NV_ENC_INITIALIZE_PARAMS ip = {};
    ip.version = NV_ENC_INITIALIZE_PARAMS_VER;
    ip.encodeGUID = codec;
    ip.presetGUID = NV_ENC_PRESET_P5_GUID;
    ip.encodeWidth = r.w;
    ip.encodeHeight = r.h;
    ip.darWidth = r.w;
    ip.darHeight = r.h;
    ip.frameRateNum = r.fn;
    ip.frameRateDen = r.fd;
    ip.enableEncodeAsync = 0;
    ip.enablePTD = 1;
    ip.encodeConfig = &cfg;
    ip.tuningInfo = NV_ENC_TUNING_INFO_HIGH_QUALITY;
    st = chk(g_nv.nvEncInitializeEncoder(g_enc, &ip), "nvEncInitializeEncoder");
    printf("ENC INIT %s init=%s\n", tag, nvname(st));
    if (st != NV_ENC_SUCCESS) { printf("ENC RESULT %s\n", tag); close_session(); return 1; }

    // Output bitstream pool.
    std::vector<NV_ENC_OUTPUT_PTR> allBs, bsFree;
    for (int j = 0; j < 8; ++j)
    {
        NV_ENC_CREATE_BITSTREAM_BUFFER cb = {};
        cb.version = NV_ENC_CREATE_BITSTREAM_BUFFER_VER;
        cb.size = 32u * 1024u * 1024u;
        cb.memoryHeap = NV_ENC_MEMORY_HEAP_SYSMEM_CACHED;
        st = chk(g_nv.nvEncCreateBitstreamBuffer(g_enc, &cb), "nvEncCreateBitstreamBuffer");
        if (st != NV_ENC_SUCCESS) { printf("ENC RESULT %s bitstream=%s\n", tag, nvname(st)); close_session(); return 1; }
        allBs.push_back(cb.bitstreamBuffer);
        bsFree.push_back(cb.bitstreamBuffer);
    }

    // Input ring: D3D11 textures registered once.
    std::vector<ID3D11Texture2D*> tex;
    std::vector<NV_ENC_REGISTERED_PTR> reg;
    auto cleanup = [&]() {
        for (auto p : reg) chk(g_nv.nvEncUnregisterResource(g_enc, p), "nvEncUnregisterResource");
        for (auto t : tex) t->Release();
        for (auto b : allBs) chk(g_nv.nvEncDestroyBitstreamBuffer(g_enc, b), "nvEncDestroyBitstreamBuffer");
        close_session();
    };
    for (int k = 0; k < r.ring; ++k)
    {
        D3D11_TEXTURE2D_DESC td = {};
        td.Width = r.w;
        td.Height = r.h;
        td.MipLevels = 1;
        td.ArraySize = 1;
        td.Format = dxfmt(r.fmtKind);
        td.SampleDesc.Count = 1;
        td.Usage = D3D11_USAGE_DEFAULT;
        td.BindFlags = bind_flags(r.bindKind);
        ID3D11Texture2D* t = nullptr;
        HRESULT hr = g_dev->CreateTexture2D(&td, nullptr, &t);
        if (FAILED(hr))
        {
            printf("ENC RESULT %s CreateTexture2D(format=%d bind=%s) hr=0x%08lX\n", tag, (int)td.Format, bind_name(r.bindKind), (unsigned long)hr);
            cleanup();
            return 1;
        }
        tex.push_back(t);
        NV_ENC_REGISTER_RESOURCE rr = {};
        rr.version = NV_ENC_REGISTER_RESOURCE_VER;
        rr.resourceType = NV_ENC_INPUT_RESOURCE_TYPE_DIRECTX;
        rr.width = r.w;
        rr.height = r.h;
        rr.pitch = 0;
        rr.subResourceIndex = 0;
        rr.resourceToRegister = t;
        rr.bufferFormat = nvfmt(r.fmtKind);
        rr.bufferUsage = NV_ENC_INPUT_IMAGE;
        st = chk(g_nv.nvEncRegisterResource(g_enc, &rr), "nvEncRegisterResource");
        if (st != NV_ENC_SUCCESS)
        {
            printf("ENC RESULT %s register(texture %d)=%s\n", tag, k, nvname(st));
            cleanup();
            return 1;
        }
        reg.push_back(rr.registeredResource);
    }

    // Input data.
    const size_t fb = frame_bytes(r);
    const UINT rp = row_pitch(r);
    std::vector<uint8_t> buf(fb);
    FILE* fin = nullptr;
    if (!r.speed && !r.src.empty())
    {
        fin = fopen(r.src.c_str(), "rb");
        if (!fin) { printf("ENC RESULT %s cannot open src %s\n", tag, r.src.c_str()); cleanup(); return 1; }
    }
    if (r.speed || r.src.empty())
    {
        for (int k = 0; k < r.ring; ++k)
        {
            make_pattern(buf, r, k);
            g_ctx->UpdateSubresource(tex[k], 0, nullptr, buf.data(), rp, 0);
        }
        gpu_wait();
    }
    FILE* fout = (!r.out.empty()) ? fopen(r.out.c_str(), "wb") : nullptr;
    if (!r.out.empty() && !fout) { printf("ENC RESULT %s cannot create out %s\n", tag, r.out.c_str()); cleanup(); return 1; }

    uint64_t bytes = 0;
    int packets = 0, needMore = 0, encodes = 0, nonSuccess = 0;
    std::deque<NV_ENC_OUTPUT_PTR> pend;
    auto lockwrite = [&](NV_ENC_OUTPUT_PTR bs) -> bool {
        NV_ENC_LOCK_BITSTREAM lb = {};
        lb.version = NV_ENC_LOCK_BITSTREAM_VER;
        lb.outputBitstream = bs;
        NVENCSTATUS ls = chk(g_nv.nvEncLockBitstream(g_enc, &lb), "nvEncLockBitstream");
        if (ls != NV_ENC_SUCCESS) return false;
        bytes += lb.bitstreamSizeInBytes;
        ++packets;
        if (fout) fwrite(lb.bitstreamBufferPtr, 1, lb.bitstreamSizeInBytes, fout);
        chk(g_nv.nvEncUnlockBitstream(g_enc, bs), "nvEncUnlockBitstream");
        bsFree.push_back(bs);
        return true;
    };

    LARGE_INTEGER freq = {}, t0 = {}, t1 = {};
    QueryPerformanceFrequency(&freq);
    const int total = r.warm + r.n;
    bool ok = true;
    for (int i = 0; i < total && ok; ++i)
    {
        if (i == r.warm) QueryPerformanceCounter(&t0);
        const int k = i % r.ring;
        if (fin)
        {
            if (fread(buf.data(), 1, fb, fin) != fb) { printf("ENC RESULT %s short read at frame %d\n", tag, i); ok = false; break; }
            g_ctx->UpdateSubresource(tex[k], 0, nullptr, buf.data(), rp, 0);
            gpu_wait();
        }
        NV_ENC_MAP_INPUT_RESOURCE mp = {};
        mp.version = NV_ENC_MAP_INPUT_RESOURCE_VER;
        mp.registeredResource = reg[k];
        st = chk(g_nv.nvEncMapInputResource(g_enc, &mp), "nvEncMapInputResource");
        if (st != NV_ENC_SUCCESS) { ok = false; break; }
        if (bsFree.empty())
        {
            NV_ENC_OUTPUT_PTR o = pend.front();
            pend.pop_front();
            if (!lockwrite(o)) { ok = false; break; }
        }
        NV_ENC_OUTPUT_PTR bs = bsFree.back();
        bsFree.pop_back();
        NV_ENC_PIC_PARAMS pp = {};
        pp.version = NV_ENC_PIC_PARAMS_VER;
        pp.inputWidth = r.w;
        pp.inputHeight = r.h;
        pp.inputPitch = 0;
        pp.inputBuffer = mp.mappedResource;
        pp.bufferFmt = mp.mappedBufferFmt;
        pp.outputBitstream = bs;
        pp.inputTimeStamp = (uint64_t)i;
        pp.frameIdx = (uint32_t)i;
        pp.pictureStruct = NV_ENC_PIC_STRUCT_FRAME;
        st = g_nv.nvEncEncodePicture(g_enc, &pp);
        ++encodes;
        if (st != NV_ENC_SUCCESS && st != NV_ENC_ERR_NEED_MORE_INPUT)
        {
            chk(st, "nvEncEncodePicture");
            ++nonSuccess;
            ok = false;
            break;
        }
        chk(g_nv.nvEncUnmapInputResource(g_enc, mp.mappedResource), "nvEncUnmapInputResource");
        pend.push_back(bs);
        if (st == NV_ENC_SUCCESS)
        {
            NV_ENC_OUTPUT_PTR o = pend.front();
            pend.pop_front();
            if (!lockwrite(o)) { ok = false; break; }
        }
        else
        {
            ++needMore;
        }
    }
    if (ok)
    {
        NV_ENC_PIC_PARAMS eos = {};
        eos.version = NV_ENC_PIC_PARAMS_VER;
        eos.encodePicFlags = NV_ENC_PIC_FLAG_EOS;
        st = chk(g_nv.nvEncEncodePicture(g_enc, &eos), "nvEncEncodePicture(EOS)");
        while (!pend.empty() && ok)
        {
            NV_ENC_OUTPUT_PTR o = pend.front();
            pend.pop_front();
            if (!lockwrite(o)) ok = false;
        }
    }
    QueryPerformanceCounter(&t1);
    const double ms = double(t1.QuadPart - t0.QuadPart) * 1000.0 / double(freq.QuadPart);
    if (fout) fclose(fout);
    if (fin) fclose(fin);

    if (r.speed)
    {
        printf("SPEED %s timed_frames=%d ms=%.2f fps=%.2f packets=%d bytes_per_frame=%.0f needMoreInput=%d status=%s\n",
               tag, r.n, ms, r.n * 1000.0 / ms, packets, bytes / double(packets ? packets : 1), needMore, ok ? "OK" : "FAILED");
    }
    else
    {
        printf("ENC RESULT %s frames_in=%d encodes=%d packets_out=%d bytes=%llu needMoreInput=%d nonSuccessEncodes=%d status=%s out=%s\n",
               tag, total, encodes, packets, (unsigned long long)bytes, needMore, nonSuccess, ok ? "OK" : "FAILED",
               r.out.empty() ? "(none)" : r.out.c_str());
    }
    cleanup();
    return ok ? 0 : 1;
}

// ---- main ----------------------------------------------------------------------------------

int main(int argc, char** argv)
{
    if (argc < 2)
    {
        printf("usage: enc_spike caps | encode ... | speed ...\n");
        return 2;
    }
    std::string mode = argv[1];
    std::map<std::string, std::string> a;
    for (int i = 2; i + 1 < argc; i += 2) a[argv[i] + 2] = argv[i + 1];
    auto get = [&](const char* k, const char* def) { return a.count(k) ? a[k] : std::string(def); };

    if (!create_device()) return 1;
    if (mode == "caps") return run_caps();

    Run r;
    r.speed = (mode == "speed");
    r.hevc = get("codec", "hevc") == "hevc";
    std::string f = get("fmt", "nv12");
    r.fmtKind = f == "nv12" ? 0 : (f == "abgr" ? 1 : 2);
    r.w = atoi(get("w", "1920").c_str());
    r.h = atoi(get("h", "1080").c_str());
    r.n = atoi(get("n", "120").c_str());
    r.ring = atoi(get("ring", "8").c_str());
    r.warm = atoi(get("warm", "0").c_str());
    r.qp = atoi(get("qp", "20").c_str());
    r.gop = atoi(get("gop", "60").c_str());
    std::string b = get("bind", "rt");
    r.bindKind = b == "rt" ? 0 : (b == "sr" ? 1 : (b == "none" ? 2 : 3));
    std::string fps = get("fps", "30/1");
    unsigned fn = 30, fd = 1;
    if (sscanf(fps.c_str(), "%u/%u", &fn, &fd) != 2) { fn = atoi(fps.c_str()); fd = 1; }
    r.fn = fn;
    r.fd = fd;
    std::string v = get("vui", "none");
    r.vui = v == "709" ? 1 : (v == "601" ? 2 : 0);
    r.src = get("src", "");
    r.out = get("out", "");
    if (mode == "speed" && r.warm == 0) r.warm = 10;
    printf("INFO mode=%s\n", mode.c_str());
    return run_encode(r);
}
