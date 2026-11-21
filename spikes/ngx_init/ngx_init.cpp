// Risk spike: where does the time of NGX start-up go, and can it be shortened?
// Usage: ngx_init <mode>
//   caps     Init + GetCapabilityParameters + VSR.Available + CreateFeature   (what the core does today)
//   alloc    Init + AllocateParameters + CreateFeature                        (no capability query)
//   reuse    like caps, then Shutdown and a second full pass in the same process
// Every step is timed. The feature is created for 1280x720 -> 2560x1440.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#define NGX_CLASS_USE
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>

#include <chrono>
#include <cstdio>
#include <cstring>
#include <string>

#include <nvsdk_ngx.h>
#include <nvsdk_ngx_defs.h>
#include <nvsdk_ngx_params.h>
#include <nvsdk_ngx_helpers.h>
#include <nvsdk_ngx_defs_vsr.h>
#include <nvsdk_ngx_helpers_vsr.h>

using Clock = std::chrono::steady_clock;

static double ms_since(Clock::time_point t0)
{
    return std::chrono::duration<double, std::milli>(Clock::now() - t0).count();
}

// Log mode: every NGX log line is stamped; lines that follow a gap of 40 ms or more are printed with the gap.
static Clock::time_point g_last;
static bool g_log = false;
static void NVSDK_CONV on_log(const char* message, NVSDK_NGX_Logging_Level, NVSDK_NGX_Feature)
{
    const double gap = ms_since(g_last);
    g_last = Clock::now();
    static std::string previous;
    if (gap >= 40.0 && message) {
        const size_t pc = previous.find("] [");
        std::printf("    after : %.110s", pc == std::string::npos ? previous.c_str() : previous.c_str() + pc + 2);
        if (previous.empty() || previous.back() != 10) std::putchar(10);
        std::string line(message);
        const size_t cut = line.find("] [");
        std::printf("    +%7.1f ms before: %.110s", gap, cut == std::string::npos ? line.c_str() : line.c_str() + cut + 2);
        if (line.empty() || line.back() != 10) std::putchar(10);
    }
    if (message) previous = message;
}

static IDXGIAdapter1* find_nvidia()
{
    IDXGIFactory1* factory = nullptr;
    if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(&factory)))) return nullptr;
    IDXGIAdapter1* adapter = nullptr;
    for (UINT i = 0; factory->EnumAdapters1(i, &adapter) != DXGI_ERROR_NOT_FOUND; ++i) {
        DXGI_ADAPTER_DESC1 d = {};
        adapter->GetDesc1(&d);
        if (d.VendorId == 0x10DE) break;
        adapter->Release();
        adapter = nullptr;
    }
    factory->Release();
    return adapter;
}

static bool pass(const char* mode, const std::wstring& dir, ID3D11Device* device, ID3D11DeviceContext* ctx)
{
    const bool alloc = std::strcmp(mode, "alloc") == 0;

    const wchar_t* paths[] = { dir.c_str() };
    NVSDK_NGX_FeatureCommonInfo common = {};
    common.PathListInfo.Path = paths;
    common.PathListInfo.Length = 1;
    if (g_log) {
        common.LoggingInfo.LoggingCallback = on_log;
        common.LoggingInfo.MinimumLoggingLevel = NVSDK_NGX_LOGGING_LEVEL_VERBOSE;
        common.LoggingInfo.DisableOtherLoggingSinks = true;
        g_last = Clock::now();
    }

    auto t = Clock::now();
    NVSDK_NGX_Result r = std::strcmp(mode, "project") == 0
        ? NVSDK_NGX_D3D11_Init_with_ProjectID("a0f57b54-1daf-4934-90ae-c4035c19df04", NVSDK_NGX_ENGINE_TYPE_CUSTOM, "1.0",
                                              dir.c_str(), device, &common, NVSDK_NGX_Version_API)
        : NVSDK_NGX_D3D11_Init(0, dir.c_str(), device, &common, NVSDK_NGX_Version_API);
    std::printf("  Init                     %8.1f ms  (0x%08X)\n", ms_since(t), static_cast<unsigned>(r));
    if (NVSDK_NGX_FAILED(r)) return false;

    NVSDK_NGX_Parameter* params = nullptr;
    t = Clock::now();
    if (alloc) {
        r = NVSDK_NGX_D3D11_AllocateParameters(&params);
        std::printf("  AllocateParameters       %8.1f ms  (0x%08X)\n", ms_since(t), static_cast<unsigned>(r));
    } else {
        r = NVSDK_NGX_D3D11_GetCapabilityParameters(&params);
        std::printf("  GetCapabilityParameters  %8.1f ms  (0x%08X)\n", ms_since(t), static_cast<unsigned>(r));
    }
    if (NVSDK_NGX_FAILED(r) || !params) return false;

    t = Clock::now();
    int available = -1;
    r = params->Get(NVSDK_NGX_Parameter_VSR_Available, &available);
    std::printf("  Get VSR.Available        %8.1f ms  (0x%08X) available=%d\n", ms_since(t), static_cast<unsigned>(r),
                available);

    NVSDK_NGX_Feature_Create_Params create = {};
    create.InWidth = 1280;
    create.InHeight = 720;
    create.InTargetWidth = 2560;
    create.InTargetHeight = 1440;
    NVSDK_NGX_Handle* feature = nullptr;
    t = Clock::now();
    r = NGX_D3D11_CREATE_VSR_EXT(ctx, &feature, params, &create);
    std::printf("  CreateFeature VSR        %8.1f ms  (0x%08X)\n", ms_since(t), static_cast<unsigned>(r));
    const bool ok = NVSDK_NGX_SUCCEED(r);

    t = Clock::now();
    if (feature) NVSDK_NGX_D3D11_ReleaseFeature(feature);
    if (alloc) NVSDK_NGX_D3D11_DestroyParameters(params);
    NVSDK_NGX_D3D11_Shutdown1(device);
    std::printf("  Release + Shutdown       %8.1f ms\n", ms_since(t));
    return ok;
}

int main(int argc, char** argv)
{
    const char* mode = argc > 1 ? argv[1] : "caps";
    g_log = argc > 2 && std::strcmp(argv[2], "log") == 0;
    const auto t_all = Clock::now();

    wchar_t exe[MAX_PATH];
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    std::wstring dir(exe);
    dir.resize(dir.find_last_of(L'\\'));

    auto t = Clock::now();
    IDXGIAdapter1* adapter = find_nvidia();
    if (!adapter) { std::printf("no NVIDIA adapter\n"); return 2; }
    std::printf("  find adapter             %8.1f ms\n", ms_since(t));

    t = Clock::now();
    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    const D3D_FEATURE_LEVEL want = D3D_FEATURE_LEVEL_11_0;
    D3D_FEATURE_LEVEL got = D3D_FEATURE_LEVEL_11_0;
    if (FAILED(D3D11CreateDevice(adapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0, &want, 1, D3D11_SDK_VERSION, &device, &got,
                                 &ctx))) {
        std::printf("D3D11CreateDevice failed\n");
        return 2;
    }
    std::printf("  D3D11CreateDevice        %8.1f ms\n", ms_since(t));

    bool ok = pass(mode, dir, device, ctx);
    if (std::strcmp(mode, "reuse") == 0) {
        std::printf(" second pass, same process:\n");
        ok = pass("caps", dir, device, ctx) && ok;
    }

    std::printf("  TOTAL                    %8.1f ms  mode=%s ok=%d\n", ms_since(t_all), mode, ok ? 1 : 0);
    ctx->Release();
    device->Release();
    adapter->Release();
    return ok ? 0 : 1;
}
