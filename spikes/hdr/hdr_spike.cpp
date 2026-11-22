// hdr_spike.cpp - throwaway spike: does RTX Video TrueHDR run outside a player, alone and together with VSR?
//
// Usage:
//   hdr_spike.exe <inW> <inH> <outW> <outH> <vsr 0-4> <contrast> <saturation> <middleGray> <maxLuminance>
//
// stdin:  raw RGBA8 frames (R8G8B8A8, width*4 bytes per row, no header), SDR.
// stdout: raw R10G10B10A2 frames of the output size (ffmpeg calls it x2bgr10le), HDR10 (PQ, BT.2020).
// vsr 0 = TrueHDR only (the sizes must then be equal); 1..4 = VSR at that quality first, then TrueHDR.
// stderr: "INFO ..." lines, then "OK frames=<n> ms_per_frame=<x>" (exit 0), or "FAIL <reason>" (exit 1).

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <fcntl.h>
#include <io.h>

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <string>
#include <vector>

#include "rtx_video_api.h"

namespace fs = std::filesystem;

[[noreturn]] static void fail(const std::string& msg)
{
    fprintf(stderr, "FAIL %s\n", msg.c_str());
    exit(1);
}

static void check_hr(HRESULT hr, const char* what)
{
    if (FAILED(hr))
    {
        char buf[256];
        snprintf(buf, sizeof(buf), "%s failed hr=0x%08lX", what, (unsigned long)hr);
        fail(buf);
    }
}

static bool read_all(uint8_t* data, size_t count)
{
    size_t done = 0;
    while (done < count)
    {
        const size_t got = fread(data + done, 1, count - done, stdin);
        if (got == 0) return false;
        done += got;
    }
    return true;
}

int main(int argc, char** argv)
{
    if (argc < 10) fail("usage: hdr_spike.exe <inW> <inH> <outW> <outH> <vsr 0-4> <contrast> <saturation> <middleGray> <maxLuminance>");
    const UINT inW = strtoul(argv[1], nullptr, 10), inH = strtoul(argv[2], nullptr, 10);
    const UINT outW = strtoul(argv[3], nullptr, 10), outH = strtoul(argv[4], nullptr, 10);
    const UINT vsrLevel = strtoul(argv[5], nullptr, 10);
    API_THDR_Setting hdr = {};
    hdr.Contrast = strtoul(argv[6], nullptr, 10);
    hdr.Saturation = strtoul(argv[7], nullptr, 10);
    hdr.MiddleGray = strtoul(argv[8], nullptr, 10);
    hdr.MaxLuminance = strtoul(argv[9], nullptr, 10);
    if (inW == 0 || inH == 0 || outW == 0 || outH == 0) fail("dimensions must be > 0");
    if (vsrLevel > 4) fail("vsr must be 0..4");
    if (vsrLevel == 0 && (inW != outW || inH != outH)) fail("without VSR the sizes must be equal");

    _setmode(_fileno(stdin), _O_BINARY);
    _setmode(_fileno(stdout), _O_BINARY);

    // NGX loads its libraries from the application folder.
    wchar_t exePathW[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exePathW, MAX_PATH);
    const fs::path exeDir = fs::path(exePathW).parent_path();
    if (!fs::exists(exeDir / L"nvngx_truehdr.dll")) fail("missing nvngx_truehdr.dll next to the executable");
    SetCurrentDirectoryW(exeDir.c_str());

    IDXGIFactory1* factory = nullptr;
    check_hr(CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory), "CreateDXGIFactory1");
    IDXGIAdapter1* chosen = nullptr;
    for (UINT i = 0;; ++i)
    {
        IDXGIAdapter1* a = nullptr;
        if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 desc = {};
        a->GetDesc1(&desc);
        if (!chosen && desc.VendorId == 0x10DE) chosen = a; else a->Release();
    }
    if (!chosen) fail("no NVIDIA adapter found");

    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    D3D_FEATURE_LEVEL requested = D3D_FEATURE_LEVEL_11_0, got = D3D_FEATURE_LEVEL_11_0;
    check_hr(D3D11CreateDevice(chosen, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, &requested, 1, D3D11_SDK_VERSION,
                               &dev, &got, &ctx), "D3D11CreateDevice");

    if (!rtx_video_api_dx11_create(dev, 1 /*THDR*/, vsrLevel > 0 ? 1 : 0 /*VSR*/))
        fail("rtx_video_api_dx11_create returned FAIL (TrueHDR or VSR not available here)");
    fprintf(stderr, "INFO created: TrueHDR%s\n", vsrLevel > 0 ? " + VSR" : "");

    D3D11_TEXTURE2D_DESC td = {};
    td.Width = inW; td.Height = inH; td.MipLevels = 1; td.ArraySize = 1;
    td.Format = DXGI_FORMAT_R8G8B8A8_UNORM; td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT; td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    ID3D11Texture2D* texIn = nullptr;
    check_hr(dev->CreateTexture2D(&td, nullptr, &texIn), "CreateTexture2D(input)");

    td.Width = outW; td.Height = outH; td.Format = DXGI_FORMAT_R10G10B10A2_UNORM;
    td.BindFlags = D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE;
    ID3D11Texture2D* texOut = nullptr;
    check_hr(dev->CreateTexture2D(&td, nullptr, &texOut), "CreateTexture2D(output)");

    td.Usage = D3D11_USAGE_STAGING; td.BindFlags = 0; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ID3D11Texture2D* staging = nullptr;
    check_hr(dev->CreateTexture2D(&td, nullptr, &staging), "CreateTexture2D(staging)");

    API_RECT inRect = {0, 0, inW, inH};
    API_RECT outRect = {0, 0, outW, outH};
    API_VSR_Setting vsr = {};
    vsr.QualityLevel = vsrLevel;

    std::vector<uint8_t> frameIn(size_t(inW) * inH * 4);
    std::vector<uint8_t> frameOut(size_t(outW) * outH * 4);
    LARGE_INTEGER freq = {}, t0 = {}, t1 = {};
    QueryPerformanceFrequency(&freq);
    double gpuMs = 0.0;
    long frames = 0;
    while (read_all(frameIn.data(), frameIn.size()))
    {
        QueryPerformanceCounter(&t0);
        ctx->UpdateSubresource(texIn, 0, nullptr, frameIn.data(), inW * 4, 0);
        if (!rtx_video_api_dx11_evaluate(texIn, texOut, inRect, outRect, vsrLevel > 0 ? &vsr : nullptr, &hdr))
            fail("rtx_video_api_dx11_evaluate returned FAIL at frame " + std::to_string(frames));
        ctx->CopyResource(staging, texOut);
        D3D11_MAPPED_SUBRESOURCE mapped = {};
        check_hr(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &mapped), "Map(staging)");
        for (UINT y = 0; y < outH; ++y)
            memcpy(&frameOut[size_t(y) * outW * 4], static_cast<const uint8_t*>(mapped.pData) + size_t(y) * mapped.RowPitch,
                   size_t(outW) * 4);
        ctx->Unmap(staging, 0);
        QueryPerformanceCounter(&t1);
        // The first frame pays the creation of the features: it is not timed.
        if (frames > 0) gpuMs += double(t1.QuadPart - t0.QuadPart) * 1000.0 / double(freq.QuadPart);
        if (fwrite(frameOut.data(), 1, frameOut.size(), stdout) != frameOut.size()) fail("write to stdout failed");
        ++frames;
    }
    fflush(stdout);

    rtx_video_api_dx11_shutdown();
    staging->Release(); texOut->Release(); texIn->Release(); ctx->Release(); dev->Release();
    chosen->Release(); factory->Release();

    fprintf(stderr, "OK frames=%ld ms_per_frame=%.3f\n", frames, frames > 1 ? gpuMs / (frames - 1) : 0.0);
    return 0;
}
