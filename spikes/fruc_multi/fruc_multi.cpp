// fruc_multi.cpp - throwaway risk spike for NvOFFRUC (FRUC) behaviour questions Q1..Q6.
// Built from the working spikes\fruc\fruc_spike.cpp approach (D3D11 on NVIDIA adapter,
// ID3D11Device5 + shared ID3D11Fence, shared R8G8B8A8 or NV12 textures, staging readback).
// Test content is generated in code. Output: stdout + spikes\out\fruc_multi_log.txt.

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
#include <cmath>
#include <string>
#include <vector>
#include "NvOFFRUC.h"

using Microsoft::WRL::ComPtr;

static const int W = 1280;
static const int HT = 720;
static const int SQ = 64;
static const int SQY = 300;

static FILE* g_log = nullptr;

static void Log(const char* fmt, ...)
{
    char buf[1024];
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(buf, sizeof(buf), fmt, ap);
    va_end(ap);
    printf("%s\n", buf);
    fflush(stdout);
    if (g_log) { fprintf(g_log, "%s\n", buf); fflush(g_log); }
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

static const char* SName(NvOFFRUC_STATUS s) { return StatusName((int)s); }

static bool OkHr(HRESULT hr, const char* tag, const char* what)
{
    if (FAILED(hr)) { Log("%s %s HRESULT=0x%08lX", tag, what, (unsigned long)hr); return false; }
    return true;
}

// ---------------------------------------------------------------- function pointers / device
static PtrToFuncNvOFFRUCCreate g_Create = nullptr;
static PtrToFuncNvOFFRUCRegisterResource g_Register = nullptr;
static PtrToFuncNvOFFRUCUnregisterResource g_Unregister = nullptr;
static PtrToFuncNvOFFRUCProcess g_Process = nullptr;
static PtrToFuncNvOFFRUCDestroy g_Destroy = nullptr;

static ComPtr<ID3D11Device> g_dev;
static ComPtr<ID3D11Device5> g_dev5;
static ComPtr<ID3D11DeviceContext> g_ctx;
static ComPtr<ID3D11DeviceContext4> g_ctx4;

// ---------------------------------------------------------------- test content
struct Frame
{
    std::vector<uint8_t> rgba;  // W*HT*4, R8G8B8A8
    std::vector<uint8_t> nv12;  // W*HT Y, then W*HT/2 interleaved UV
};

// BT.709 limited-range luma; chroma neutral (U=V=128) for all content used here.
static void FinishNV12(Frame& f)
{
    f.nv12.resize((size_t)W * HT * 3 / 2);
    for (size_t i = 0; i < (size_t)W * HT; i++)
    {
        const uint8_t* p = &f.rgba[i * 4];
        double lum = 0.2126 * p[0] + 0.7152 * p[1] + 0.0722 * p[2];
        f.nv12[i] = (uint8_t)std::lround(16.0 + 219.0 * lum / 255.0);
    }
    for (size_t i = (size_t)W * HT; i < f.nv12.size(); i++) f.nv12[i] = 128;
}

// Smooth gray gradient (RGB 118..138) with one white 64x64 square at (sqx, 300).
static Frame MakeTestFrame(int sqx)
{
    Frame f;
    f.rgba.resize((size_t)W * HT * 4);
    for (int y = 0; y < HT; y++)
        for (int x = 0; x < W; x++)
        {
            bool sq = x >= sqx && x < sqx + SQ && y >= SQY && y < SQY + SQ;
            uint8_t v = sq ? 255 : (uint8_t)(118 + (x * 20) / (W - 1));
            uint8_t* p = &f.rgba[((size_t)y * W + x) * 4];
            p[0] = p[1] = p[2] = v;
            p[3] = 255;
        }
    FinishNV12(f);
    return f;
}

static Frame MakeSolid(uint8_t r, uint8_t g, uint8_t b)
{
    Frame f;
    f.rgba.resize((size_t)W * HT * 4);
    for (size_t i = 0; i < (size_t)W * HT; i++)
    {
        f.rgba[i * 4 + 0] = r;
        f.rgba[i * 4 + 1] = g;
        f.rgba[i * 4 + 2] = b;
        f.rgba[i * 4 + 3] = 255;
    }
    FinishNV12(f);
    return f;
}

// ---------------------------------------------------------------- measurements
struct Cent { long long n; double cx; };

static Cent CentroidRGBA(const std::vector<uint8_t>& p)
{
    Cent c{0, 0.0};
    double s = 0.0;
    for (int y = 0; y < HT; y++)
        for (int x = 0; x < W; x++)
        {
            const uint8_t* q = &p[((size_t)y * W + x) * 4];
            if (q[0] > 200 && q[1] > 200 && q[2] > 200) { c.n++; s += x; }
        }
    c.cx = c.n ? s / (double)c.n : 0.0;
    return c;
}

static Cent CentroidY(const std::vector<uint8_t>& p)
{
    Cent c{0, 0.0};
    double s = 0.0;
    for (int y = 0; y < HT; y++)
        for (int x = 0; x < W; x++)
            if (p[(size_t)y * W + x] > 200) { c.n++; s += x; }
    c.cx = c.n ? s / (double)c.n : 0.0;
    return c;
}

static long long CountEqRGBA(const std::vector<uint8_t>& p, uint8_t r, uint8_t g, uint8_t b)
{
    long long n = 0;
    for (size_t i = 0; i < (size_t)W * HT; i++)
        if (p[i * 4] == r && p[i * 4 + 1] == g && p[i * 4 + 2] == b) n++;
    return n;
}

static std::string CentStr(const Cent& c)
{
    char b[96];
    if (c.n == 0) snprintf(b, sizeof(b), "centroid_x=none white_px=0");
    else snprintf(b, sizeof(b), "centroid_x=%.2f white_px=%lld", c.cx, c.n);
    return b;
}

// ---------------------------------------------------------------- handle lifecycle
struct Handle
{
    NvOFFRUCSurfaceFormat fmt = ARGBSurface;
    NvOFFRUCHandle h = nullptr;
    ComPtr<ID3D11Fence> fence;
    uint64_t fv = 0;
    ComPtr<ID3D11Texture2D> render[2];
    ComPtr<ID3D11Texture2D> interp;
    ComPtr<ID3D11Texture2D> stageUp;
    ComPtr<ID3D11Texture2D> stageDown;
    NvOFFRUC_REGISTER_RESOURCE_PARAM reg = NvOFFRUC_REGISTER_RESOURCE_PARAM();
    bool registered = false;
    bool dead = false;  // set after a failed Process or fence timeout: no more GPU waits on this fence
};

static bool CreateHandle(Handle& hd, NvOFFRUCSurfaceFormat fmt, const char* tag)
{
    hd.fmt = fmt;
    const DXGI_FORMAT dxf = (fmt == NV12Surface) ? DXGI_FORMAT_NV12 : DXGI_FORMAT_R8G8B8A8_UNORM;

    HRESULT hr = g_dev5->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&hd.fence));
    if (!OkHr(hr, tag, "CreateFence")) return false;

    D3D11_TEXTURE2D_DESC d = {};
    d.Width = W;
    d.Height = HT;
    d.MipLevels = 1;
    d.ArraySize = 1;
    d.Format = dxf;
    d.SampleDesc.Count = 1;
    d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = 0;
    d.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
    for (int i = 0; i < 2; i++)
    {
        char what[64];
        snprintf(what, sizeof(what), "CreateTexture2D render[%d] format=%d", i, (int)dxf);
        hr = g_dev->CreateTexture2D(&d, nullptr, &hd.render[i]);
        if (!OkHr(hr, tag, what)) return false;
    }
    hr = g_dev->CreateTexture2D(&d, nullptr, &hd.interp);
    if (!OkHr(hr, tag, "CreateTexture2D interp")) return false;

    D3D11_TEXTURE2D_DESC sd = d;
    sd.MiscFlags = 0;
    sd.Usage = D3D11_USAGE_STAGING;
    sd.BindFlags = 0;
    sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ | D3D11_CPU_ACCESS_WRITE;
    hr = g_dev->CreateTexture2D(&sd, nullptr, &hd.stageUp);
    if (!OkHr(hr, tag, "CreateTexture2D staging upload")) return false;
    hr = g_dev->CreateTexture2D(&sd, nullptr, &hd.stageDown);
    if (!OkHr(hr, tag, "CreateTexture2D staging readback")) return false;

    NvOFFRUC_CREATE_PARAM cp = {};
    cp.uiWidth = W;
    cp.uiHeight = HT;
    cp.pDevice = g_dev5.Get();
    cp.eResourceType = DirectX11Resource;
    cp.eSurfaceFormat = fmt;
    cp.eCUDAResourceType = CudaResourceTypeUndefined;

    // Observed (see log): the first Register after a cleanly destroyed handle returns
    // INVALID_HANDLE. Retry once with a new Create; the failed handle is leaked on purpose.
    for (int attempt = 1; attempt <= 2; attempt++)
    {
        NvOFFRUC_STATUS st = g_Create(&cp, &hd.h);
        Log("%s NvOFFRUCCreate attempt=%d status=%d (%s)", tag, attempt, (int)st, SName(st));
        if (st != NvOFFRUC_SUCCESS) return false;

        // Same order as NvOFFRUCSample: interpolate first, then the two render textures.
        hd.reg = NvOFFRUC_REGISTER_RESOURCE_PARAM();
        hd.reg.pArrResource[0] = hd.interp.Get();
        hd.reg.pArrResource[1] = hd.render[0].Get();
        hd.reg.pArrResource[2] = hd.render[1].Get();
        hd.reg.pD3D11FenceObj = hd.fence.Get();
        hd.reg.uiCount = 3;
        st = g_Register(hd.h, &hd.reg);
        Log("%s NvOFFRUCRegisterResource attempt=%d status=%d (%s) count=3 fence=yes", tag, attempt, (int)st, SName(st));
        if (st == NvOFFRUC_SUCCESS) { hd.registered = true; return true; }
        if (st != NvOFFRUC_ERR_INVALID_HANDLE || attempt == 2) return false;
        Log("%s NOTE: leaking handle after INVALID_HANDLE, creating a new one", tag);
        hd.h = nullptr;
    }
    return false;
}

static void DestroyHandle(Handle& hd, const char* tag)
{
    if (!hd.h) return;
    if (hd.registered)
    {
        NvOFFRUC_UNREGISTER_RESOURCE_PARAM u = {};
        memcpy(u.pArrResource, hd.reg.pArrResource, sizeof(hd.reg.pArrResource));
        u.uiCount = 3;
        NvOFFRUC_STATUS st = g_Unregister(hd.h, &u);
        Log("%s teardown NvOFFRUCUnregisterResource status=%d (%s)", tag, (int)st, SName(st));
        hd.registered = false;
    }
    NvOFFRUC_STATUS st = g_Destroy(hd.h);
    Log("%s teardown NvOFFRUCDestroy status=%d (%s)", tag, (int)st, SName(st));
    hd.h = nullptr;
    for (int i = 0; i < 2; i++) hd.render[i].Reset();
    hd.interp.Reset();
    hd.stageUp.Reset();
    hd.stageDown.Reset();
    hd.fence.Reset();
}

// Write a frame into dst (one of the handle's shared textures) via the staging texture.
// Same fence pattern as fruc_spike.cpp: GPU-side wait, copy, signal.
static bool Upload(Handle& hd, ID3D11Texture2D* dst, const Frame& f, const char* tag)
{
    if (hd.dead) return false;
    D3D11_MAPPED_SUBRESOURCE m = {};
    HRESULT hr = g_ctx->Map(hd.stageUp.Get(), 0, D3D11_MAP_WRITE, 0, &m);
    if (!OkHr(hr, tag, "Map(upload staging)")) return false;
    uint8_t* base = (uint8_t*)m.pData;
    if (hd.fmt == ARGBSurface)
    {
        for (int y = 0; y < HT; y++)
            memcpy(base + (size_t)y * m.RowPitch, f.rgba.data() + (size_t)y * W * 4, (size_t)W * 4);
    }
    else
    {
        for (int y = 0; y < HT; y++)
            memcpy(base + (size_t)y * m.RowPitch, f.nv12.data() + (size_t)y * W, (size_t)W);
        for (int y = 0; y < HT / 2; y++)
            memcpy(base + (size_t)(HT + y) * m.RowPitch, f.nv12.data() + (size_t)W * HT + (size_t)y * W, (size_t)W);
    }
    g_ctx->Unmap(hd.stageUp.Get(), 0);
    hr = g_ctx4->Wait(hd.fence.Get(), hd.fv);
    if (!OkHr(hr, tag, "fence Wait(upload)")) return false;
    hd.fv++;
    g_ctx->CopyResource(dst, hd.stageUp.Get());
    hr = g_ctx4->Signal(hd.fence.Get(), hd.fv);
    if (!OkHr(hr, tag, "fence Signal(upload)")) return false;
    g_ctx->Flush();  // without this the Signal may never reach the GPU and the library waits forever
    return true;
}

static bool WaitCPU(Handle& hd, uint64_t v, const char* tag);

// One NvOFFRUCProcess call. Marks the handle dead if the library returns a failure,
// because the fence value it was asked to signal may never arrive.
static NvOFFRUC_STATUS Process(Handle& hd, ID3D11Texture2D* in, double tsIn, bool skip, double tsOut, bool& rep)
{
    NvOFFRUC_PROCESS_IN_PARAMS pin = {};
    NvOFFRUC_PROCESS_OUT_PARAMS pout = {};
    bool r = false;
    pin.stFrameDataInput.pFrame = in;
    pin.stFrameDataInput.nTimeStamp = tsIn;
    pin.bSkipWarp = skip ? 1u : 0u;
    pin.uSyncWait.FenceWaitValue.uiFenceValueToWaitOn = hd.fv;
    pout.stFrameDataOutput.pFrame = hd.interp.Get();
    pout.stFrameDataOutput.nTimeStamp = tsOut;
    pout.stFrameDataOutput.bHasFrameRepetitionOccurred = &r;
    pout.uSyncSignal.FenceSignalValue.uiFenceValueToSignalOn = ++hd.fv;
    g_ctx->Flush();
    NvOFFRUC_STATUS st = g_Process(hd.h, &pin, &pout);
    rep = r;
    if (st != NvOFFRUC_SUCCESS) { hd.dead = true; return st; }
    // Synchronous: wait until the library has signalled this call's output fence before any
    // further upload/process on this handle (an unfinished call overlapping the next one hung
    // the process in an earlier run).
    WaitCPU(hd, hd.fv, "Process-complete");
    return st;
}

// CPU-side wait with timeout so a library that never signals cannot hang the GPU queue.
static bool WaitCPU(Handle& hd, uint64_t v, const char* tag)
{
    if (hd.dead) return false;
    g_ctx->Flush();
    if (hd.fence->GetCompletedValue() >= v) return true;
    HANDLE ev = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    hd.fence->SetEventOnCompletion(v, ev);
    DWORD r = WaitForSingleObject(ev, 10000);
    CloseHandle(ev);
    if (r != WAIT_OBJECT_0)
    {
        Log("%s FENCE_TIMEOUT waiting for value %llu (completed=%llu)", tag,
            (unsigned long long)v, (unsigned long long)hd.fence->GetCompletedValue());
        hd.dead = true;
        return false;
    }
    return true;
}

// Copy the handle's interpolate texture to CPU (rows honour RowPitch).
static bool Readback(Handle& hd, std::vector<uint8_t>& out, const char* tag)
{
    if (hd.dead) return false;
    g_ctx->Flush();
    if (!WaitCPU(hd, hd.fv, tag)) return false;
    size_t total = (hd.fmt == ARGBSurface) ? (size_t)W * HT * 4 : (size_t)W * HT * 3 / 2;
    out.resize(total);
    HRESULT hr = g_ctx4->Wait(hd.fence.Get(), hd.fv);
    if (!OkHr(hr, tag, "fence Wait(readback)")) return false;
    hd.fv++;
    g_ctx->CopyResource(hd.stageDown.Get(), hd.interp.Get());
    hr = g_ctx4->Signal(hd.fence.Get(), hd.fv);
    if (!OkHr(hr, tag, "fence Signal(readback)")) return false;
    D3D11_MAPPED_SUBRESOURCE m = {};
    hr = g_ctx->Map(hd.stageDown.Get(), 0, D3D11_MAP_READ, 0, &m);
    if (!OkHr(hr, tag, "Map(readback staging)")) return false;
    const uint8_t* base = (const uint8_t*)m.pData;
    if (hd.fmt == ARGBSurface)
    {
        for (int y = 0; y < HT; y++)
            memcpy(out.data() + (size_t)y * W * 4, base + (size_t)y * m.RowPitch, (size_t)W * 4);
    }
    else
    {
        for (int y = 0; y < HT; y++)
            memcpy(out.data() + (size_t)y * W, base + (size_t)y * m.RowPitch, (size_t)W);
        for (int y = 0; y < HT / 2; y++)
            memcpy(out.data() + (size_t)W * HT + (size_t)y * W, base + (size_t)(HT + y) * m.RowPitch, (size_t)W);
    }
    g_ctx->Unmap(hd.stageDown.Get(), 0);
    return true;
}

static std::string CentFor(const Handle& hd, const std::vector<uint8_t>& out)
{
    return hd.fmt == NV12Surface ? CentStr(CentroidY(out)) : CentStr(CentroidRGBA(out));
}

// ---------------------------------------------------------------- memory snapshots
static std::string RunCmd(const char* cmd)
{
    std::string out;
    FILE* p = _popen(cmd, "r");
    if (!p) return out;
    char buf[512];
    size_t n;
    while ((n = fread(buf, 1, sizeof(buf), p)) > 0) out.append(buf, n);
    _pclose(p);
    return out;
}

static void MemSnap(const char* label)
{
    std::string g = RunCmd("nvidia-smi --query-gpu=memory.used --format=csv,noheader,nounits 2>&1");
    while (!g.empty() && (g.back() == '\n' || g.back() == '\r' || g.back() == ' ')) g.pop_back();

    DWORD pid = GetCurrentProcessId();
    std::string pidPrefix = std::to_string((unsigned long)pid) + ",";
    std::string c = RunCmd("nvidia-smi --query-compute-apps=pid,used_memory --format=csv,noheader,nounits 2>&1");
    std::string ourLine = "(not listed)";
    size_t pos = 0;
    while (pos < c.size())
    {
        size_t e = c.find('\n', pos);
        if (e == std::string::npos) e = c.size();
        std::string line = c.substr(pos, e - pos);
        size_t s = line.find_first_not_of(" \t");
        if (s != std::string::npos && line.compare(s, pidPrefix.size(), pidPrefix) == 0)
        {
            ourLine = line.substr(s);
            while (!ourLine.empty() && (ourLine.back() == '\r' || ourLine.back() == ' ')) ourLine.pop_back();
        }
        pos = e + 1;
    }

    // Windows per-process dedicated GPU memory (WDDM); nvidia-smi often cannot show it.
    std::string pc = RunCmd("powershell -NoProfile -Command \"(Get-Counter '\\GPU Process Memory(*)\\Dedicated Usage' -ErrorAction SilentlyContinue).CounterSamples | ForEach-Object { $_.InstanceName + ' ' + $_.CookedValue }\" 2>&1");
    double ourBytes = 0.0;
    int ourRows = 0;
    std::string key = "pid_" + std::to_string((unsigned long)pid) + "_";
    pos = 0;
    while (pos < pc.size())
    {
        size_t e = pc.find('\n', pos);
        if (e == std::string::npos) e = pc.size();
        std::string line = pc.substr(pos, e - pos);
        if (line.find(key) != std::string::npos)
        {
            size_t sp = line.find_last_of(' ');
            if (sp != std::string::npos)
            {
                ourBytes += atof(line.c_str() + sp + 1);
                ourRows++;
            }
        }
        pos = e + 1;
    }
    Log("Q5 mem label=\"%s\" gpu_memory_used_MiB_total=%s compute_apps_line=\"%s\" perfcounter_process_dedicated_MiB=%.1f (rows=%d)",
        label, g.c_str(), ourLine.c_str(), ourBytes / (1024.0 * 1024.0), ourRows);
}

// ---------------------------------------------------------------- experiments
static void RunQ1()
{
    Handle hs[3];
    char tags[3][64];
    for (int i = 0; i < 3; i++) snprintf(tags[i], sizeof(tags[i]), "Q1 handle=%d", i);
    Frame A = MakeTestFrame(200), B = MakeTestFrame(280), C = MakeTestFrame(360);
    std::vector<uint8_t> out;

    for (int i = 0; i < 3; i++) CreateHandle(hs[i], ARGBSurface, tags[i]);

    // Feed frame A to every handle (first call: returns the input frame).
    for (int i = 0; i < 3; i++)
    {
        if (!hs[i].h || hs[i].dead) continue;
        bool rep = false;
        if (!Upload(hs[i], hs[i].render[0].Get(), A, tags[i])) continue;
        NvOFFRUC_STATUS st = Process(hs[i], hs[i].render[0].Get(), 0.0, false, 0.0, rep);
        Log("Q1 handle=%d call=A in_ts=0 out_ts=0 status=%d(%s) rep=%d", i, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hs[i], out, tags[i]))
            Log("Q1 handle=%d call=A readback %s", i, CentFor(hs[i], out).c_str());
    }

    // Feed frame B to every handle, each with its own output timestamp.
    for (int i = 0; i < 3; i++)
    {
        if (!hs[i].h || hs[i].dead) continue;
        bool rep = false;
        double outTs = 10.0 + 10.0 * i;
        if (!Upload(hs[i], hs[i].render[1].Get(), B, tags[i])) continue;
        NvOFFRUC_STATUS st = Process(hs[i], hs[i].render[1].Get(), 40.0, false, outTs, rep);
        Log("Q1 handle=%d call=B in_ts=40 out_ts=%.0f status=%d(%s) rep=%d", i, outTs, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hs[i], out, tags[i]))
            Log("Q1 handle=%d call=B out_ts=%.0f %s", i, outTs, CentFor(hs[i], out).c_str());
    }

    // Feed frame C to every handle, output timestamps 50/60/70.
    for (int i = 0; i < 3; i++)
    {
        if (!hs[i].h || hs[i].dead) continue;
        bool rep = false;
        double outTs = 50.0 + 10.0 * i;
        if (!Upload(hs[i], hs[i].render[0].Get(), C, tags[i])) continue;
        NvOFFRUC_STATUS st = Process(hs[i], hs[i].render[0].Get(), 80.0, false, outTs, rep);
        Log("Q1 handle=%d call=C in_ts=80 out_ts=%.0f status=%d(%s) rep=%d", i, outTs, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hs[i], out, tags[i]))
            Log("Q1 handle=%d call=C out_ts=%.0f %s", i, outTs, CentFor(hs[i], out).c_str());
    }

    for (int i = 0; i < 3; i++) DestroyHandle(hs[i], tags[i]);
}

// Q2 variants. All: fresh handle, A (x=200, ts 0), sentinel solid blue written into the
// interpolate texture, X call (ts 40, out 20), then C (x=360, ts 80, out 60) normal.
//   spec:           X = B (x=280), skip=1.
//   decoy_skip:     X = decoy (x=600), skip=1. If skipped frame became cache, C interpolates
//                   decoy->C at 60 ms (centroid ~511.5). If not, A->C (~351.5).
//   decoy_control:  X = decoy (x=600), skip=0. Expect ~511.5 (validates the decoy test).
static void RunQ2(const char* variant, int decoyX, bool skip)
{
    char tag[96];
    snprintf(tag, sizeof(tag), "Q2 variant=%s", variant);
    Handle hd;
    if (!CreateHandle(hd, ARGBSurface, tag)) { DestroyHandle(hd, tag); return; }

    Frame A = MakeTestFrame(200);
    Frame X = MakeTestFrame(decoyX < 0 ? 280 : decoyX);
    Frame C = MakeTestFrame(360);
    Frame S = MakeSolid(0, 0, 255);
    std::vector<uint8_t> out;
    bool rep = false;

    if (Upload(hd, hd.render[0].Get(), A, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[0].Get(), 0.0, false, 0.0, rep);
        Log("%s call=A in_ts=0 out_ts=0 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
    }
    // Sentinel solid blue into the interpolate texture (not a library output).
    bool sentinelOk = Upload(hd, hd.interp.Get(), S, tag);
    if (sentinelOk) Log("%s sentinel_written=solid_RGB(0,0,255) into interp texture", tag);

    const char* xName = (decoyX < 0) ? "B(skip)" : (skip ? "decoy(skip)" : "decoy(normal)");
    if (decoyX < 0) xName = skip ? "B(skip)" : "B(normal)";
    if (!hd.dead && Upload(hd, hd.render[1].Get(), X, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[1].Get(), 40.0, skip, 20.0, rep);
        Log("%s call=%s in_ts=40 out_ts=20 bSkipWarp=%d status=%d(%s) rep=%d",
            tag, xName, skip ? 1 : 0, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=%s readback_interp sentinel_px=%lld/%d %s",
                tag, xName, CountEqRGBA(out, 0, 0, 255), W * HT, CentFor(hd, out).c_str());
    }
    if (!hd.dead && Upload(hd, hd.render[0].Get(), C, tag))
    {
        bool r2 = false;
        NvOFFRUC_STATUS st = Process(hd, hd.render[0].Get(), 80.0, false, 60.0, r2);
        Log("%s call=C in_ts=80 out_ts=60 bSkipWarp=0 status=%d(%s) rep=%d",
            tag, (int)st, SName(st), (int)r2);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=C readback %s", tag, CentFor(hd, out).c_str());
    }
    DestroyHandle(hd, tag);
}

// Q3: frame B, then the same B pixels again with the same timestamp 40 and output 30.
static void RunQ3()
{
    const char* tag = "Q3";
    Handle hd;
    if (!CreateHandle(hd, ARGBSurface, tag)) { DestroyHandle(hd, tag); return; }
    Frame A = MakeTestFrame(200), B = MakeTestFrame(280);
    std::vector<uint8_t> out;
    bool rep = false;

    if (Upload(hd, hd.render[0].Get(), A, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[0].Get(), 0.0, false, 0.0, rep);
        Log("%s call=A in_ts=0 out_ts=0 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
    }
    if (!hd.dead && Upload(hd, hd.render[1].Get(), B, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[1].Get(), 40.0, false, 10.0, rep);
        Log("%s call=B1 in_ts=40 out_ts=10 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=B1 readback %s", tag, CentFor(hd, out).c_str());
    }
    if (!hd.dead && Upload(hd, hd.render[1].Get(), B, tag))  // same pixels, re-uploaded
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[1].Get(), 40.0, false, 30.0, rep);
        Log("%s call=B2(repeat) in_ts=40 out_ts=30 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=B2(repeat) readback %s", tag, CentFor(hd, out).c_str());
    }
    DestroyHandle(hd, tag);
}

// Q4: NV12 surfaces on D3D11, same flags as the sample.
static void RunQ4()
{
    const char* tag = "Q4 NV12";
    Handle hd;
    if (!CreateHandle(hd, NV12Surface, tag)) { DestroyHandle(hd, tag); return; }
    Frame A = MakeTestFrame(200), B = MakeTestFrame(280);
    std::vector<uint8_t> out;
    bool rep = false;

    if (Upload(hd, hd.render[0].Get(), A, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[0].Get(), 0.0, false, 0.0, rep);
        Log("%s call=A in_ts=0 out_ts=0 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
    }
    if (!hd.dead && Upload(hd, hd.render[1].Get(), B, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[1].Get(), 40.0, false, 20.0, rep);
        Log("%s call=B in_ts=40 out_ts=20 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=B readback Y_plane %s", tag, CentFor(hd, out).c_str());
    }
    DestroyHandle(hd, tag);
}

// Warm-up: frame A then B on each handle (not timed).
static bool WarmUp(Handle* hs[], int n, const char* tag)
{
    Frame A = MakeTestFrame(200), B = MakeTestFrame(280);
    for (int i = 0; i < n; i++)
    {
        bool rep = false;
        if (!Upload(*hs[i], hs[i]->render[0].Get(), A, tag)) return false;
        NvOFFRUC_STATUS st = Process(*hs[i], hs[i]->render[0].Get(), 0.0, false, 0.0, rep);
        if (st != NvOFFRUC_SUCCESS) { Log("%s warmup A handle=%d status=%d(%s)", tag, i, (int)st, SName(st)); return false; }
        if (!Upload(*hs[i], hs[i]->render[1].Get(), B, tag)) return false;
        st = Process(*hs[i], hs[i]->render[1].Get(), 40.0, false, 20.0, rep);
        if (st != NvOFFRUC_SUCCESS) { Log("%s warmup B handle=%d status=%d(%s)", tag, i, (int)st, SName(st)); return false; }
    }
    return true;
}

// Timed: each iteration feeds one frame (alternating B-like / C-like) to every handle and reads back every output.
static void TimedRun(Handle* hs[], int n, const char* tag, int iters)
{
    Frame FB = MakeTestFrame(280), FC = MakeTestFrame(360);
    std::vector<std::vector<uint8_t>> outs(n, std::vector<uint8_t>((size_t)W * HT * 4));
    LARGE_INTEGER freq, t0, t1;
    QueryPerformanceFrequency(&freq);
    double sum = 0.0, mn = 1e18, mx = 0.0;
    int okIters = 0, errs = 0;
    for (int it = 0; it < iters; it++)
    {
        const Frame& fr = (it % 2 == 0) ? FB : FC;
        const int r = it % 2;
        const double ts = 80.0 + 40.0 * it;
        int errsBefore = errs;
        QueryPerformanceCounter(&t0);
        for (int i = 0; i < n; i++)
        {
            Handle& hd = *hs[i];
            bool rep = false;
            ID3D11Texture2D* rt = hd.render[r].Get();
            if (!Upload(hd, rt, fr, tag)) { errs++; continue; }
            NvOFFRUC_STATUS st = Process(hd, rt, ts, false, ts - 20.0, rep);
            if (st != NvOFFRUC_SUCCESS) { errs++; Log("%s iter=%d handle=%d process status=%d(%s)", tag, it, i, (int)st, SName(st)); continue; }
            if (!Readback(hd, outs[i], tag)) errs++;
        }
        QueryPerformanceCounter(&t1);
        double ms = (double)(t1.QuadPart - t0.QuadPart) * 1000.0 / (double)freq.QuadPart;
        if (errs == errsBefore) { sum += ms; if (ms < mn) mn = ms; if (ms > mx) mx = ms; okIters++; }
    }
    double avg = okIters ? sum / okIters : 0.0;
    Log("%s iters=%d ok_iters=%d avg_ms_per_iter=%.3f avg_ms_per_handle=%.3f min_ms=%.3f max_ms=%.3f errors=%d",
        tag, iters, okIters, avg, avg / n, okIters ? mn : 0.0, mx, errs);
}

// Diagnostic (not one of Q1..Q6): 3 handles alive, A fed in reverse order 2,1,0, no readback.
// Shows whether the GENERIC on the first Process is tied to call order or to several instances.
static void RunDiagOrder()
{
    Handle hs[3];
    char tags[3][64];
    for (int i = 0; i < 3; i++) snprintf(tags[i], sizeof(tags[i]), "DIAG handle=%d", i);
    for (int i = 0; i < 3; i++) CreateHandle(hs[i], ARGBSurface, tags[i]);
    Frame A = MakeTestFrame(200);
    const int order[3] = { 2, 1, 0 };
    for (int k = 0; k < 3; k++)
    {
        int i = order[k];
        if (!hs[i].h || hs[i].dead) { Log("DIAG step=%d handle=%d skipped (no handle or dead)", k, i); continue; }
        bool rep = false;
        if (!Upload(hs[i], hs[i].render[0].Get(), A, tags[i])) continue;
        NvOFFRUC_STATUS st = Process(hs[i], hs[i].render[0].Get(), 0.0, false, 0.0, rep);
        Log("DIAG step=%d handle=%d call=A status=%d(%s)", k, i, (int)st, SName(st));
    }
    for (int i = 0; i < 3; i++) DestroyHandle(hs[i], tags[i]);
}

// Diagnostic (not one of Q1..Q6): single handle, small motion (8 px/step, squares overlap).
// Tests whether the repetition flag in Q2..Q4 is caused by the 80 px step.
static void RunQ2Small()
{
    const char* tag = "Q2small";
    Handle hd;
    if (!CreateHandle(hd, ARGBSurface, tag)) { DestroyHandle(hd, tag); return; }
    Frame A = MakeTestFrame(200), B = MakeTestFrame(208), C = MakeTestFrame(216);
    std::vector<uint8_t> out;
    bool rep = false;
    if (Upload(hd, hd.render[0].Get(), A, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[0].Get(), 0.0, false, 0.0, rep);
        Log("%s call=A in_ts=0 out_ts=0 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
    }
    if (!hd.dead && Upload(hd, hd.render[1].Get(), B, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[1].Get(), 40.0, false, 20.0, rep);
        Log("%s call=B in_ts=40 out_ts=20 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=B readback %s (expect ~235.5 if interpolated)", tag, CentFor(hd, out).c_str());
    }
    if (!hd.dead && Upload(hd, hd.render[0].Get(), C, tag))
    {
        NvOFFRUC_STATUS st = Process(hd, hd.render[0].Get(), 80.0, false, 60.0, rep);
        Log("%s call=C in_ts=80 out_ts=60 status=%d(%s) rep=%d", tag, (int)st, SName(st), (int)rep);
        if (st == NvOFFRUC_SUCCESS && Readback(hd, out, tag))
            Log("%s call=C readback %s (expect ~243.5 if interpolated)", tag, CentFor(hd, out).c_str());
    }
    DestroyHandle(hd, tag);
}

// Diagnostic probe (not one of Q1..Q6): does the library signal the output fence of the first
// call, and when? Calls g_Process directly (no CPU wait) and polls the fence.
static void RunProbe()
{
    const char* tag = "PROBE";
    Handle hd;
    if (!CreateHandle(hd, ARGBSurface, tag)) { DestroyHandle(hd, tag); return; }
    Frame A = MakeTestFrame(200);
    if (Upload(hd, hd.render[0].Get(), A, tag))
    {
        NvOFFRUC_PROCESS_IN_PARAMS pin = {};
        NvOFFRUC_PROCESS_OUT_PARAMS pout = {};
        bool r = false;
        pin.stFrameDataInput.pFrame = hd.render[0].Get();
        pin.stFrameDataInput.nTimeStamp = 0.0;
        pin.uSyncWait.FenceWaitValue.uiFenceValueToWaitOn = hd.fv;
        pout.stFrameDataOutput.pFrame = hd.interp.Get();
        pout.stFrameDataOutput.nTimeStamp = 0.0;
        pout.stFrameDataOutput.bHasFrameRepetitionOccurred = &r;
        pout.uSyncSignal.FenceSignalValue.uiFenceValueToSignalOn = ++hd.fv;
        NvOFFRUC_STATUS st = g_Process(hd.h, &pin, &pout);
        Log("%s process status=%d(%s) signal_value=%llu upload_value=%llu", tag, (int)st, SName(st),
            (unsigned long long)hd.fv, (unsigned long long)(hd.fv - 1));
        for (int i = 0; i < 6; i++)
        {
            Sleep(500);
            Log("%s t=%.1fs completed(no flush)=%llu", tag, (i + 1) * 0.5, (unsigned long long)hd.fence->GetCompletedValue());
        }
        g_ctx->Flush();
        for (int i = 0; i < 4; i++)
        {
            Sleep(500);
            Log("%s after Flush t=%.1fs completed=%llu", tag, (i + 1) * 0.5, (unsigned long long)hd.fence->GetCompletedValue());
        }
        // Map the interp texture on the CPU (as the readback does); does that unblock it?
        D3D11_MAPPED_SUBRESOURCE m = {};
        g_ctx->CopyResource(hd.stageDown.Get(), hd.interp.Get());
        HRESULT hr = g_ctx->Map(hd.stageDown.Get(), 0, D3D11_MAP_READ, 0, &m);
        Log("%s after CPU Map(stageDown) hr=0x%08lX completed=%llu", tag, (unsigned long)hr,
            (unsigned long long)hd.fence->GetCompletedValue());
        if (SUCCEEDED(hr)) g_ctx->Unmap(hd.stageDown.Get(), 0);
    }
    // Do not destroy with an unsignalled call in flight if it can be avoided; destroy anyway and report.
    DestroyHandle(hd, tag);
}

static Handle g_q5[3];
static std::string g_sel;  // comma-separated experiment filter from argv[1]; empty = all

static bool Selected(const char* name)
{
    return g_sel.empty() || ("," + g_sel + ",").find(std::string(",") + name + ",") != std::string::npos;
}

static void RunQ5_1()
{
    Handle hd;
    const char* tag = "Q5 handles=1";
    if (!CreateHandle(hd, ARGBSurface, tag)) { DestroyHandle(hd, tag); return; }
    Handle* hs[1] = { &hd };
    if (WarmUp(hs, 1, tag)) TimedRun(hs, 1, tag, 30);
    DestroyHandle(hd, tag);
}

static void RunQ5_3()
{
    const char* tag = "Q5 handles=3";
    MemSnap("before 3 handles");
    bool ok = true;
    for (int i = 0; i < 3; i++)
    {
        char t[64];
        snprintf(t, sizeof(t), "%s handle=%d", tag, i);
        if (!CreateHandle(g_q5[i], ARGBSurface, t)) ok = false;
    }
    if (!ok) { Log("%s create failed, skipping timing", tag); return; }
    Handle* hs[3] = { &g_q5[0], &g_q5[1], &g_q5[2] };
    if (!WarmUp(hs, 3, tag)) { Log("%s warmup failed", tag); return; }
    MemSnap("after 3 handles registered + warmup");
    TimedRun(hs, 3, tag, 30);
    MemSnap("after 30 timed iterations (handles still alive)");
}

static void RunQ6()
{
    // Own the first three handles here (fresh process), then tear them down.
    for (int i = 0; i < 3; i++)
    {
        char t[64];
        snprintf(t, sizeof(t), "Q6 orig handle=%d", i);
        if (!CreateHandle(g_q5[i], ARGBSurface, t)) Log("Q6 orig handle=%d create failed", i);
    }
    for (int i = 0; i < 3; i++)
    {
        char t[64];
        snprintf(t, sizeof(t), "Q6 orig handle=%d", i);
        DestroyHandle(g_q5[i], t);
    }
    MemSnap("after Q6 teardown of 3 handles");

    Handle n[3];
    char tags[3][64];
    for (int i = 0; i < 3; i++) snprintf(tags[i], sizeof(tags[i]), "Q6 new handle=%d", i);
    bool created = true;
    for (int i = 0; i < 3; i++) if (!CreateHandle(n[i], ARGBSurface, tags[i])) created = false;
    Log("Q6 create_3_new_handles_ok=%d", created ? 1 : 0);

    Frame A = MakeTestFrame(200), B = MakeTestFrame(280);
    std::vector<uint8_t> out;
    for (int i = 0; i < 3; i++)
    {
        if (!n[i].h || n[i].dead) continue;
        bool rep = false;
        if (!Upload(n[i], n[i].render[0].Get(), A, tags[i])) continue;
        NvOFFRUC_STATUS st = Process(n[i], n[i].render[0].Get(), 0.0, false, 0.0, rep);
        Log("Q6 handle=%d call=A status=%d(%s)", i, (int)st, SName(st));
        if (!n[i].dead && Upload(n[i], n[i].render[1].Get(), B, tags[i]))
        {
            st = Process(n[i], n[i].render[1].Get(), 40.0, false, 20.0, rep);
            Log("Q6 handle=%d call=B in_ts=40 out_ts=20 status=%d(%s) rep=%d", i, (int)st, SName(st), (int)rep);
            if (st == NvOFFRUC_SUCCESS && Readback(n[i], out, tags[i]))
                Log("Q6 handle=%d call=B readback %s", i, CentFor(n[i], out).c_str());
        }
    }
    for (int i = 0; i < 3; i++) DestroyHandle(n[i], tags[i]);
}

// ---------------------------------------------------------------- main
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

int main(int argc, char** argv)
{
    if (argc > 1) g_sel = argv[1];
    const std::wstring dir = ExeDir();
    if (_wfopen_s(&g_log, (dir + L"\\..\\..\\out\\fruc_multi_log.txt").c_str(), L"a") != 0) g_log = nullptr;
    Log("=== run selector=\"%s\" ===", g_sel.empty() ? "all" : g_sel.c_str());

    if (!FileExists(dir + L"\\NvOFFRUC.dll") || !FileExists(dir + L"\\cudart64_110.dll"))
    {
        Log("FAIL NvOFFRUC.dll or cudart64_110.dll missing next to exe");
        return 1;
    }
    HMODULE hDll = LoadLibraryW((dir + L"\\NvOFFRUC.dll").c_str());
    if (!hDll) { Log("FAIL LoadLibrary NvOFFRUC.dll GetLastError=%lu", GetLastError()); return 1; }
    g_Create = reinterpret_cast<PtrToFuncNvOFFRUCCreate>(GetProcAddress(hDll, CreateProcName));
    g_Register = reinterpret_cast<PtrToFuncNvOFFRUCRegisterResource>(GetProcAddress(hDll, RegisterResourceProcName));
    g_Unregister = reinterpret_cast<PtrToFuncNvOFFRUCUnregisterResource>(GetProcAddress(hDll, UnregisterResourceProcName));
    g_Process = reinterpret_cast<PtrToFuncNvOFFRUCProcess>(GetProcAddress(hDll, ProcessProcName));
    g_Destroy = reinterpret_cast<PtrToFuncNvOFFRUCDestroy>(GetProcAddress(hDll, DestroyProcName));
    if (!g_Create || !g_Register || !g_Unregister || !g_Process || !g_Destroy)
    {
        Log("FAIL NvOFFRUC.dll missing an export");
        return 1;
    }

    // NVIDIA adapter, D3D11 device (as in fruc_spike.cpp).
    ComPtr<IDXGIFactory1> factory;
    if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory)))) { Log("FAIL CreateDXGIFactory1"); return 1; }
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT i = 0;; i++)
    {
        ComPtr<IDXGIAdapter1> a;
        if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 d = {};
        a->GetDesc1(&d);
        if (d.VendorId == 0x10DE) { adapter = a; break; }
    }
    if (!adapter) { Log("FAIL no NVIDIA adapter"); return 1; }

    const D3D_FEATURE_LEVEL levels[] = { D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_10_0 };
    D3D_FEATURE_LEVEL got = D3D_FEATURE_LEVEL_11_0;
    HRESULT hr = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, levels,
                                   (UINT)(sizeof(levels) / sizeof(levels[0])), D3D11_SDK_VERSION,
                                   &g_dev, &got, &g_ctx);
    if (FAILED(hr)) { Log("FAIL D3D11CreateDevice HRESULT=0x%08lX", (unsigned long)hr); return 1; }
    if (FAILED(g_dev.As(&g_dev5)) || FAILED(g_ctx.As(&g_ctx4))) { Log("FAIL Device5/Context4 QI"); return 1; }
    Log("INFO feature_level=0x%X device=single D3D11 device shared by all handles", (unsigned)got);

    MemSnap("M0 start: D3D11 device only, no NvOFFRUC handles");

    if (Selected("probe")) RunProbe();
    if (Selected("diag")) RunDiagOrder();
    if (Selected("q2small")) RunQ2Small();
    if (Selected("q1")) RunQ1();
    if (Selected("q2spec")) RunQ2("spec", -1, true);
    if (Selected("q2decoy")) RunQ2("decoy_skip", 600, true);
    if (Selected("q2ctrl")) RunQ2("decoy_control", 600, false);
    if (Selected("q3")) RunQ3();
    if (Selected("q4")) RunQ4();
    if (Selected("q5one")) RunQ5_1();
    if (Selected("q5three")) RunQ5_3();
    if (Selected("q6")) RunQ6();

    Log("DONE");
    if (g_log) fclose(g_log);
    return 0;
}
