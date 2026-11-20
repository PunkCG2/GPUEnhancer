// vsr_spike.cpp - throwaway M0 spike: RTX Video Super Resolution on one RGBA8 frame.
//
// Usage:
//   vsr_spike.exe <in.rgba> <inW> <inH> <outW> <outH> <quality 0-4> <out.rgba> [iterations]
//
// Raw format: 8 bits per channel, 4 channels (R8G8B8A8_UNORM), stride = width*4, no header.
// stdout: "INFO ..." lines, then "OK ms_per_frame=<n>" on success (exit 0).
// stderr: "FAIL <reason>" and exit 1 on failure.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iterator>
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

static unsigned long parse_ul(const char* s)
{
    return strtoul(s, nullptr, 10);
}

int main(int argc, char** argv)
{
    if (argc < 8)
    {
        fail("usage: vsr_spike.exe <in.rgba> <inW> <inH> <outW> <outH> <quality> <out.rgba> [iterations]");
    }

    const fs::path inPath  = fs::absolute(argv[1]);
    const UINT inW         = (UINT)parse_ul(argv[2]);
    const UINT inH         = (UINT)parse_ul(argv[3]);
    const UINT outW        = (UINT)parse_ul(argv[4]);
    const UINT outH        = (UINT)parse_ul(argv[5]);
    const UINT quality     = (UINT)parse_ul(argv[6]);
    const fs::path outPath = fs::absolute(argv[7]);
    int iterations         = (argc >= 9) ? atoi(argv[8]) : 20;

    if (inW == 0 || inH == 0 || outW == 0 || outH == 0) fail("dimensions must be > 0");
    if (quality > 4) fail("quality must be 0..4 (0=bicubic,1=low,2=medium,3=high,4=ultra)");
    if (iterations < 2) iterations = 2; // first iteration is discarded

    // The NGX runtime loads nvngx_vsr.dll from the application folder (APP_PATH is ".").
    // Check the DLL first and name it explicitly if missing.
    wchar_t exePathW[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exePathW, MAX_PATH);
    const fs::path exeDir = fs::path(exePathW).parent_path();
    if (!fs::exists(exeDir / L"nvngx_vsr.dll"))
    {
        fail("missing DLL: nvngx_vsr.dll is not next to vsr_spike.exe (" + exeDir.string() + ")");
    }
    SetCurrentDirectoryW(exeDir.c_str());

    // Read input frame.
    std::vector<uint8_t> inData;
    {
        std::ifstream f(inPath, std::ios::binary);
        if (!f) fail("cannot open input file " + inPath.string());
        inData.assign(std::istreambuf_iterator<char>(f), std::istreambuf_iterator<char>());
    }
    const size_t expectedIn = size_t(inW) * inH * 4;
    if (inData.size() != expectedIn)
    {
        fail("input size " + std::to_string(inData.size()) + " != inW*inH*4 = " + std::to_string(expectedIn));
    }

    // Pick the first NVIDIA adapter (VendorId 0x10DE), not the default adapter.
    IDXGIFactory1* factory = nullptr;
    check_hr(CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory), "CreateDXGIFactory1");
    IDXGIAdapter1* chosen = nullptr;
    for (UINT i = 0;; ++i)
    {
        IDXGIAdapter1* a = nullptr;
        if (factory->EnumAdapters1(i, &a) == DXGI_ERROR_NOT_FOUND) break;
        DXGI_ADAPTER_DESC1 desc = {};
        a->GetDesc1(&desc);
        if (!chosen && desc.VendorId == 0x10DE)
        {
            chosen = a;
            printf("INFO adapter vendor=0x%04x device=0x%04x\n", desc.VendorId, desc.DeviceId);
        }
        else
        {
            a->Release();
        }
    }
    if (!chosen) fail("no NVIDIA adapter (VendorId 0x10DE) found");

    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    D3D_FEATURE_LEVEL requested = D3D_FEATURE_LEVEL_11_0;
    D3D_FEATURE_LEVEL got = D3D_FEATURE_LEVEL_11_0;
    check_hr(D3D11CreateDevice(chosen, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, &requested, 1,
                               D3D11_SDK_VERSION, &dev, &got, &ctx),
             "D3D11CreateDevice");

    if (!rtx_video_api_dx11_create(dev, 0 /*THDR*/, 1 /*VSR*/))
    {
        fail("rtx_video_api_dx11_create returned FAIL (VSR unavailable on this GPU/driver or NGX init failed; "
             "the SDK does not expose the NGX status code)");
    }

    // Input texture (sampled only), initialised from the raw frame.
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = inW;
    td.Height = inH;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    D3D11_SUBRESOURCE_DATA sd = {};
    sd.pSysMem = inData.data();
    sd.SysMemPitch = inW * 4;
    ID3D11Texture2D* texIn = nullptr;
    check_hr(dev->CreateTexture2D(&td, &sd, &texIn), "CreateTexture2D(input)");

    // Output texture: UAV + SRV, as the SDK recommends.
    td.Width = outW;
    td.Height = outH;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE;
    td.CPUAccessFlags = 0;
    ID3D11Texture2D* texOut = nullptr;
    check_hr(dev->CreateTexture2D(&td, nullptr, &texOut), "CreateTexture2D(output)");

    API_RECT inRect = {0, 0, inW, inH};
    API_RECT outRect = {0, 0, outW, outH};
    API_VSR_Setting vsr = {};
    vsr.QualityLevel = quality;

    // GPU-completion sync via an event query, so each timed call measures finished work.
    D3D11_QUERY_DESC qd = {};
    qd.Query = D3D11_QUERY_EVENT;
    ID3D11Query* query = nullptr;
    check_hr(dev->CreateQuery(&qd, &query), "CreateQuery");
    auto syncGpu = [&]() {
        ctx->End(query);
        BOOL done = FALSE;
        while (ctx->GetData(query, &done, sizeof(done), 0) == S_FALSE)
        {
        }
    };

    LARGE_INTEGER freq = {}, t0 = {}, t1 = {};
    QueryPerformanceFrequency(&freq);
    double totalMs = 0.0;
    int timed = 0;
    for (int i = 0; i < iterations; ++i)
    {
        QueryPerformanceCounter(&t0);
        if (!rtx_video_api_dx11_evaluate(texIn, texOut, inRect, outRect, &vsr, nullptr))
        {
            char buf[160];
            snprintf(buf, sizeof(buf), "rtx_video_api_dx11_evaluate returned FAIL at iteration %d "
                     "(in %ux%u out %ux%u quality %u)", i, inW, inH, outW, outH, quality);
            fail(buf);
        }
        syncGpu();
        QueryPerformanceCounter(&t1);
        if (i > 0)
        {
            totalMs += double(t1.QuadPart - t0.QuadPart) * 1000.0 / double(freq.QuadPart);
            ++timed;
        }
    }
    const double msPerFrame = totalMs / timed;

    // Read back the output through a staging texture, row by row, honouring RowPitch.
    td.Width = outW;
    td.Height = outH;
    td.Usage = D3D11_USAGE_STAGING;
    td.BindFlags = 0;
    td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ID3D11Texture2D* staging = nullptr;
    check_hr(dev->CreateTexture2D(&td, nullptr, &staging), "CreateTexture2D(staging)");
    ctx->CopyResource(staging, texOut);
    D3D11_MAPPED_SUBRESOURCE mapped = {};
    check_hr(ctx->Map(staging, 0, D3D11_MAP_READ, 0, &mapped), "Map(staging)");
    std::vector<uint8_t> outData(size_t(outW) * outH * 4);
    for (UINT y = 0; y < outH; ++y)
    {
        memcpy(&outData[size_t(y) * outW * 4],
               static_cast<const uint8_t*>(mapped.pData) + size_t(y) * mapped.RowPitch,
               size_t(outW) * 4);
    }
    ctx->Unmap(staging, 0);

    {
        std::ofstream f(outPath, std::ios::binary);
        if (!f) fail("cannot open output file " + outPath.string());
        f.write(reinterpret_cast<const char*>(outData.data()), (std::streamsize)outData.size());
        if (!f) fail("write failed for " + outPath.string());
    }

    // Teardown: SDK first (it uses the device), then our COM objects.
    rtx_video_api_dx11_shutdown();
    staging->Release();
    query->Release();
    texOut->Release();
    texIn->Release();
    ctx->Release();
    dev->Release();
    chosen->Release();
    factory->Release();

    printf("OK ms_per_frame=%.3f\n", msPerFrame);
    return 0;
}
