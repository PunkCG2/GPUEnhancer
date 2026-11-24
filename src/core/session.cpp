// session.cpp - session lifetime: adapter choice, D3D11 device, NGX initialisation and capabilities.

#include "error.h"
#include "session.h"

#include <dxgi.h>

#include <cstdio>
#include <cstring>
#include <filesystem>
#include <memory>
#include <string>
#include <system_error>
#include <vector>

namespace fs = std::filesystem;

using rtxenh_core::clear_error;
using rtxenh_core::guarded;
using rtxenh_core::last_error;
using rtxenh_core::set_error;
using rtxenh_core::to_utf8;

namespace {

constexpr wchar_t kVsrDllName[] = L"nvngx_vsr.dll";
constexpr wchar_t kHdrDllName[] = L"nvngx_truehdr.dll";
constexpr unsigned long long kNgxApplicationId = 0;  // APP_ID in the NGX samples
constexpr uint32_t kNvidiaVendorId = 0x10DE;
constexpr uint32_t kKnownSessionFlags = RTXENH_SESSION_NO_VSR;

// Folder that contains this module (rtxenh.dll), without trailing separator.
std::wstring module_dir()
{
    HMODULE self = nullptr;
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                            reinterpret_cast<LPCWSTR>(&rtxenh_session_create), &self)) {
        return std::wstring();
    }
    std::vector<wchar_t> buf(MAX_PATH);
    for (;;) {
        const DWORD n = GetModuleFileNameW(self, buf.data(), static_cast<DWORD>(buf.size()));
        if (n == 0) {
            return std::wstring();
        }
        if (n < buf.size()) {
            break;
        }
        buf.resize(buf.size() * 2);
    }
    return fs::path(buf.data()).parent_path().wstring();
}

// Index in EnumAdapters1 order of the first adapter whose vendor is NVIDIA, or -1. When out_adapter is not null it
// receives that adapter (nullptr when there is none); the caller owns the reference.
int32_t find_nvidia_adapter(IDXGIAdapter1** out_adapter)
{
    if (out_adapter) {
        *out_adapter = nullptr;
    }
    IDXGIFactory1* factory = nullptr;
    if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(&factory)))) {
        return -1;
    }
    int32_t chosen_index = -1;
    IDXGIAdapter1* chosen = nullptr;
    for (UINT i = 0;; ++i) {
        IDXGIAdapter1* adapter = nullptr;
        if (FAILED(factory->EnumAdapters1(i, &adapter))) {
            break;
        }
        DXGI_ADAPTER_DESC1 desc = {};
        adapter->GetDesc1(&desc);
        if (!chosen && desc.VendorId == kNvidiaVendorId) {
            chosen = adapter;
            chosen_index = static_cast<int32_t>(i);
        } else {
            adapter->Release();
        }
    }
    factory->Release();
    if (out_adapter) {
        *out_adapter = chosen;
    } else if (chosen) {
        chosen->Release();
    }
    return chosen_index;
}

// Driver version from the user-mode driver, as NVIDIA reports it: a.b.c.d with
// v = (c % 10) * 10000 + d, major = v / 100, minor = v % 100 (32.0.16.2114 -> 621.14).
void read_driver_version(IDXGIAdapter1* adapter, uint32_t& major, uint32_t& minor)
{
    major = 0;
    minor = 0;
    // ID3D11Device is reported as unsupported by DXGI on this driver; IDXGIDevice is the interface that
    // carries the user-mode driver version. ID3D10Device is the fallback.
    LARGE_INTEGER umd = {};
    HRESULT hr = adapter->CheckInterfaceSupport(__uuidof(IDXGIDevice), &umd);
    if (FAILED(hr)) {
        umd = LARGE_INTEGER{};
        hr = adapter->CheckInterfaceSupport(__uuidof(ID3D10Device), &umd);
    }
    if (FAILED(hr)) {
        return;
    }
    const uint32_t low = static_cast<uint32_t>(umd.LowPart);
    const uint32_t c = low >> 16;
    const uint32_t d = low & 0xFFFFu;
    const uint32_t v = (c % 10u) * 10000u + d;
    major = v / 100u;
    minor = v % 100u;
}

// Releases everything the session owns, in the order NGX requires. Does not touch the error message.
void release_session(rtxenh_session* s) noexcept
{
    // Parameters first: DestroyParameters is only valid while NGX is still initialized.
    if (s->ngx_params) {
        NVSDK_NGX_D3D11_DestroyParameters(s->ngx_params);
        s->ngx_params = nullptr;
    }
    if (s->ngx_initialized) {
        NVSDK_NGX_D3D11_Shutdown1(s->device);
        s->ngx_initialized = false;
    }
    if (s->video_context) {
        s->video_context->Release();
        s->video_context = nullptr;
    }
    if (s->video_device) {
        s->video_device->Release();
        s->video_device = nullptr;
    }
    if (s->multithread) {
        s->multithread->Release();
        s->multithread = nullptr;
    }
    if (s->context) {
        s->context->Release();
        s->context = nullptr;
    }
    if (s->device) {
        s->device->Release();
        s->device = nullptr;
    }
    if (s->adapter) {
        s->adapter->Release();
        s->adapter = nullptr;
    }
    delete s;
}

}  // namespace

extern "C" {

RTXENH_API uint32_t rtxenh_abi_version(void)
{
    clear_error();
    return RTXENH_ABI_VERSION;
}

RTXENH_API const char* rtxenh_last_error_message(void)
{
    return last_error();
}

RTXENH_API int32_t rtxenh_nvidia_adapter_index(void)
{
    return find_nvidia_adapter(nullptr);
}

namespace {

// Path of the NGX log file, read once from the environment (empty: no log).
const std::wstring& ngx_log_path()
{
    static const std::wstring path = [] {
        wchar_t buf[1024];
        const DWORD n = GetEnvironmentVariableW(L"RTXENH_NGX_LOG", buf, 1024);
        return (n > 0 && n < 1024) ? std::wstring(buf, n) : std::wstring();
    }();
    return path;
}

bool ngx_log_enabled() { return !ngx_log_path().empty(); }

// Called by NGX from any thread: each line is appended with its own open/close, which is atomic enough for a log.
void NVSDK_CONV ngx_log_callback(const char* message, NVSDK_NGX_Logging_Level, NVSDK_NGX_Feature)
{
    if (!message) {
        return;
    }
    FILE* f = nullptr;
    if (_wfopen_s(&f, ngx_log_path().c_str(), L"ab") == 0 && f) {
        std::fputs(message, f);
        std::fclose(f);
    }
}

} // namespace

RTXENH_API rtxenh_status rtxenh_session_create(const wchar_t* nvidia_dll_dir, rtxenh_session** out_session)
{
    return rtxenh_session_create_ex(nvidia_dll_dir, 0, out_session);
}

RTXENH_API rtxenh_status rtxenh_session_create_ex(const wchar_t* nvidia_dll_dir, uint32_t flags,
                                                   rtxenh_session** out_session)
{
    return guarded([&]() -> rtxenh_status {
        if (!out_session) {
            set_error(RTXENH_ERR_INVALID_ARG, "Falta el puntero de salida de la sesión.");
            return RTXENH_ERR_INVALID_ARG;
        }
        *out_session = nullptr;

        if (flags & ~kKnownSessionFlags) {
            set_error(RTXENH_ERR_INVALID_ARG, "Banderas de sesión desconocidas: 0x%08lX.",
                      static_cast<unsigned long>(flags & ~kKnownSessionFlags));
            return RTXENH_ERR_INVALID_ARG;
        }
        const bool no_vsr = (flags & RTXENH_SESSION_NO_VSR) != 0;

        const std::wstring dir = nvidia_dll_dir ? std::wstring(nvidia_dll_dir) : module_dir();
        if (dir.empty()) {
            set_error(RTXENH_ERR_INTERNAL, "No se pudo determinar la carpeta de rtxenh.dll.");
            return RTXENH_ERR_INTERNAL;
        }

        // Without VSR, nvngx_vsr.dll is not needed at all: the session only serves FRUC.
        if (!no_vsr) {
            const fs::path dll_path = fs::path(dir) / kVsrDllName;
            std::error_code ec;
            if (!fs::is_regular_file(dll_path, ec)) {
                set_error(RTXENH_ERR_MISSING_DLL,
                          "No se encuentra nvngx_vsr.dll en la carpeta: %s", to_utf8(dir.c_str()).c_str());
                return RTXENH_ERR_MISSING_DLL;
            }
        }

        std::unique_ptr<rtxenh_session, void (*)(rtxenh_session*)> s(new rtxenh_session(), &release_session);
        s->dll_dir = dir;
        s->vsr_disabled = no_vsr;
        s->fruc_dlls_present = rtxenh_core::missing_fruc_dll(dir) == nullptr;

        find_nvidia_adapter(&s->adapter);
        if (!s->adapter) {
            set_error(RTXENH_ERR_NO_NVIDIA_GPU, "No se encontró ninguna GPU NVIDIA en este equipo.");
            return RTXENH_ERR_NO_NVIDIA_GPU;
        }
        DXGI_ADAPTER_DESC1 desc = {};
        s->adapter->GetDesc1(&desc);
        s->gpu_name = to_utf8(desc.Description);
        read_driver_version(s->adapter, s->driver_major, s->driver_minor);

        const D3D_FEATURE_LEVEL requested = D3D_FEATURE_LEVEL_11_0;
        D3D_FEATURE_LEVEL obtained = D3D_FEATURE_LEVEL_11_0;
        const HRESULT hr = D3D11CreateDevice(s->adapter, D3D_DRIVER_TYPE_UNKNOWN, nullptr, 0,
                                             &requested, 1, D3D11_SDK_VERSION,
                                             &s->device, &obtained, &s->context);
        if (FAILED(hr)) {
            set_error(RTXENH_ERR_DEVICE,
                      "No se pudo crear el dispositivo Direct3D 11 (HRESULT 0x%08lX).",
                      static_cast<unsigned long>(hr));
            return RTXENH_ERR_DEVICE;
        }

        // Same protection as CDx11NGXVSR.cpp: the device is multithread-protected and NGX calls enter its lock.
        if (SUCCEEDED(s->context->QueryInterface(__uuidof(ID3D10Multithread),
                                                 reinterpret_cast<void**>(&s->multithread)))) {
            s->multithread->SetMultithreadProtected(TRUE);
        }

        // Video processor interfaces for NV12 <-> RGBA conversion (convert.cpp). Optional: when absent,
        // NV12 frames fail with RTXENH_ERR_DEVICE and RGBA frames still work.
        if (FAILED(s->device->QueryInterface(__uuidof(ID3D11VideoDevice),
                                             reinterpret_cast<void**>(&s->video_device)))) {
            s->video_device = nullptr;
        }
        if (FAILED(s->context->QueryInterface(__uuidof(ID3D11VideoContext1),
                                              reinterpret_cast<void**>(&s->video_context)))) {
            s->video_context = nullptr;
        }

        // NGX is initialised only for sessions that may use VSR. A NO_VSR session makes no NGX call at all.
        if (!no_vsr) {
            // NGX: the DLL folder is both the application path and the feature search path.
            const wchar_t* search_paths[] = { s->dll_dir.c_str() };
            NVSDK_NGX_FeatureCommonInfo common = {};
            common.PathListInfo.Path = search_paths;
            common.PathListInfo.Length = 1;
            // Diagnostics: with RTXENH_NGX_LOG set to a file path, NGX appends its verbose log there.
            if (ngx_log_enabled()) {
                common.LoggingInfo.LoggingCallback = ngx_log_callback;
                common.LoggingInfo.MinimumLoggingLevel = NVSDK_NGX_LOGGING_LEVEL_VERBOSE;
            }
            const NVSDK_NGX_Result init = NVSDK_NGX_D3D11_Init(kNgxApplicationId, s->dll_dir.c_str(), s->device,
                                                               &common, NVSDK_NGX_Version_API);
            if (NVSDK_NGX_SUCCEED(init)) {
                s->ngx_initialized = true;
                if (NVSDK_NGX_SUCCEED(NVSDK_NGX_D3D11_GetCapabilityParameters(&s->ngx_params)) && s->ngx_params) {
                    int available = 0;
                    if (NVSDK_NGX_SUCCEED(s->ngx_params->Get(NVSDK_NGX_Parameter_VSR_Available, &available))) {
                        s->vsr_available = available != 0;
                    }
                    unsigned int min_major = 0;
                    unsigned int min_minor = 0;
                    if (NVSDK_NGX_SUCCEED(s->ngx_params->Get(NVSDK_NGX_Parameter_VSR_MinDriverVersionMajor, &min_major))) {
                        s->vsr_min_driver_major = min_major;
                    }
                    if (NVSDK_NGX_SUCCEED(s->ngx_params->Get(NVSDK_NGX_Parameter_VSR_MinDriverVersionMinor, &min_minor))) {
                        s->vsr_min_driver_minor = min_minor;
                    }

                    // TrueHDR is a second NGX feature with its own library. Without the file it is not offered,
                    // whatever the driver says.
                    std::error_code hdr_ec;
                    if (fs::is_regular_file(fs::path(dir) / kHdrDllName, hdr_ec)) {
                        int hdr_available = 0;
                        if (NVSDK_NGX_SUCCEED(s->ngx_params->Get(NVSDK_NGX_Parameter_TrueHDR_Available, &hdr_available))) {
                            s->hdr_available = hdr_available != 0;
                        }
                    }
                    unsigned int hdr_major = 0;
                    unsigned int hdr_minor = 0;
                    if (NVSDK_NGX_SUCCEED(s->ngx_params->Get(NVSDK_NGX_Parameter_TrueHDR_MinDriverVersionMajor, &hdr_major))) {
                        s->hdr_min_driver_major = hdr_major;
                    }
                    if (NVSDK_NGX_SUCCEED(s->ngx_params->Get(NVSDK_NGX_Parameter_TrueHDR_MinDriverVersionMinor, &hdr_minor))) {
                        s->hdr_min_driver_minor = hdr_minor;
                    }
                }
            }
            // If NGX did not initialise, the session still exists and reports VSR as unavailable.
        }

        *out_session = s.release();
        return RTXENH_OK;
    });
}

RTXENH_API void rtxenh_session_destroy(rtxenh_session* session)
{
    clear_error();
    if (session) {
        release_session(session);
    }
}

RTXENH_API rtxenh_status rtxenh_query_capabilities(rtxenh_session* session, rtxenh_capabilities* out_caps)
{
    return guarded([&]() -> rtxenh_status {
        if (!session || !out_caps) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_query_capabilities.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (out_caps->struct_size != sizeof(rtxenh_capabilities)) {
            set_error(RTXENH_ERR_INVALID_ARG, "struct_size de rtxenh_capabilities incorrecto: %u (se esperaba %u).",
                      static_cast<unsigned>(out_caps->struct_size),
                      static_cast<unsigned>(sizeof(rtxenh_capabilities)));
            return RTXENH_ERR_INVALID_ARG;
        }

        rtxenh_capabilities caps = {};
        caps.struct_size = sizeof(rtxenh_capabilities);

        // gpu_name is a 128-byte buffer: cut at a character boundary so the UTF-8 stays valid.
        std::string name = session->gpu_name;
        if (name.size() > sizeof(caps.gpu_name) - 1) {
            size_t n = sizeof(caps.gpu_name) - 1;
            while (n > 0 && (static_cast<unsigned char>(name[n]) & 0xC0u) == 0x80u) {
                --n;
            }
            name.resize(n);
        }
        std::memcpy(caps.gpu_name, name.data(), name.size());
        caps.gpu_name[name.size()] = '\0';

        caps.driver_major = session->driver_major;
        caps.driver_minor = session->driver_minor;
        caps.vsr_available = session->vsr_available ? 1 : 0;
        caps.fruc_available = session->fruc_dlls_present ? 1 : 0;
        caps.vsr_min_driver_major = session->vsr_min_driver_major;
        caps.vsr_min_driver_minor = session->vsr_min_driver_minor;
        caps.vsr_quality_min = rtxenh_core::kQualityMin;
        caps.vsr_quality_max = rtxenh_core::kQualityMax;
        caps.vsr_max_scale = rtxenh_core::kVsrMaxScale;
        caps.max_dimension = rtxenh_core::kMaxDimension;

        *out_caps = caps;
        return RTXENH_OK;
    });
}

}  // extern "C"
