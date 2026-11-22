// session.h - internal state of rtxenh_session, shared by session.cpp and vsr.cpp.
#ifndef RTXENH_CORE_SESSION_H
#define RTXENH_CORE_SESSION_H

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include "rtxenh.h"

#include <d3d11.h>
#include <d3d11_1.h>
#include <dxgi.h>

#include <cstdint>
#include <string>

#include <nvsdk_ngx.h>
#include <nvsdk_ngx_defs.h>
#include <nvsdk_ngx_params.h>
#include <nvsdk_ngx_helpers.h>
#include <nvsdk_ngx_defs_vsr.h>
#include <nvsdk_ngx_helpers_vsr.h>
#include <nvsdk_ngx_defs_truehdr.h>
#include <nvsdk_ngx_helpers_truehdr.h>

namespace rtxenh_core {

// Limits published in the capabilities and enforced by rtxenh_vsr_create.
constexpr uint32_t kQualityMin = 1;
constexpr uint32_t kQualityMax = 4;
constexpr float kVsrMaxScale = 4.0f;
constexpr uint32_t kMaxDimension = 16384;

// Name of the first FRUC runtime file (NvOFFRUC.dll, cudart64_110.dll) missing from `dir`, or nullptr when both
// are present. Does not load anything (fruc.cpp).
const wchar_t* missing_fruc_dll(const std::wstring& dir);

// Takes the device's ID3D10Multithread critical section for the lifetime of the object.
// Does nothing when `mt` is nullptr.
class MultithreadLock {
public:
    explicit MultithreadLock(ID3D10Multithread* mt) noexcept : mt_(mt)
    {
        if (mt_) mt_->Enter();
    }
    ~MultithreadLock()
    {
        if (mt_) mt_->Leave();
    }
    MultithreadLock(const MultithreadLock&) = delete;
    MultithreadLock& operator=(const MultithreadLock&) = delete;

private:
    ID3D10Multithread* mt_;
};

}  // namespace rtxenh_core

struct rtxenh_session {
    std::wstring dll_dir;                       // folder that holds nvngx_vsr.dll (no trailing separator)
    IDXGIAdapter1* adapter = nullptr;           // first adapter with VendorId 0x10DE
    ID3D11Device* device = nullptr;
    ID3D11DeviceContext* context = nullptr;
    ID3D10Multithread* multithread = nullptr;   // from context; device is set multithread-protected
    ID3D11VideoDevice* video_device = nullptr;  // QueryInterface of device; nullptr if unsupported
    ID3D11VideoContext1* video_context = nullptr;  // QueryInterface of context; nullptr if unsupported
    bool vsr_disabled = false;                  // created with RTXENH_SESSION_NO_VSR: NGX is never touched
    bool ngx_initialized = false;               // NVSDK_NGX_D3D11_Init succeeded
    NVSDK_NGX_Parameter* ngx_params = nullptr;  // capability parameters, owned by NGX
    bool vsr_available = false;
    bool fruc_dlls_present = false;             // NvOFFRUC.dll and cudart64_110.dll are in dll_dir
    uint32_t driver_major = 0;
    uint32_t driver_minor = 0;
    uint32_t vsr_min_driver_major = 0;
    uint32_t vsr_min_driver_minor = 0;
    bool hdr_available = false;                 // nvngx_truehdr.dll is in dll_dir and NGX reports TrueHDR
    uint32_t hdr_min_driver_major = 0;
    uint32_t hdr_min_driver_minor = 0;
    std::string gpu_name;                       // UTF-8
};

#endif
