// fruc.cpp - NVIDIA FRUC (NvOFFRUC) frame interpolation on the session's Direct3D 11 device (see rtxenh.h).
// Only one instance may exist per process. Sequence and sync pattern follow spikes/fruc (single instance) and
// spikes/fruc_multi (fence waits with timeout, Flush after each Signal).

#include "convert.h"
#include "error.h"
#include "session.h"

#include <d3d11_4.h>

#include "NvOFFRUC.h"

#include <cmath>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <memory>
#include <mutex>
#include <string>
#include <system_error>

namespace fs = std::filesystem;

using rtxenh_core::clear_error;
using rtxenh_core::ColorConverter;
using rtxenh_core::guarded;
using rtxenh_core::MultithreadLock;
using rtxenh_core::NV12Colour;
using rtxenh_core::set_error;
using rtxenh_core::to_utf8;

namespace {

constexpr wchar_t kFrucDllName[] = L"NvOFFRUC.dll";
constexpr wchar_t kCudartDllName[] = L"cudart64_110.dll";
constexpr DWORD kFenceTimeoutMs = 10000;  // no CPU wait on the fence may last longer than this

// NvOFFRUC entry points, resolved from NvOFFRUC.dll.
struct FrucApi {
    HMODULE module_handle = nullptr;
    PtrToFuncNvOFFRUCCreate create = nullptr;
    PtrToFuncNvOFFRUCRegisterResource register_resource = nullptr;
    PtrToFuncNvOFFRUCUnregisterResource unregister_resource = nullptr;
    PtrToFuncNvOFFRUCProcess process = nullptr;
    PtrToFuncNvOFFRUCDestroy destroy = nullptr;
};

// Process-wide state. The library runs only one instance per process, so creation is claimed here.
std::mutex g_instance_mutex;      // guards g_instance_claimed and g_api
bool g_instance_claimed = false;  // true while a rtxenh_fruc object exists
FrucApi g_api;                    // loaded once, kept for the life of the process

}  // namespace

// One FRUC instance. The three shared textures are the library's inputs and output; the staging textures move
// frames between CPU memory and the GPU. Input frames alternate between render[0] and render[1].
struct rtxenh_fruc {
    rtxenh_session* session = nullptr;   // not owned
    uint32_t width = 0;
    uint32_t height = 0;
    ID3D11Device5* dev5 = nullptr;
    ID3D11DeviceContext4* ctx4 = nullptr;
    ID3D11Fence* fence = nullptr;        // shared; the library signals it when a call is done
    ID3D11Texture2D* render[2] = { nullptr, nullptr };  // SHARED, R8G8B8A8_UNORM: input frames
    ID3D11Texture2D* interp = nullptr;   // SHARED, R8G8B8A8_UNORM: interpolated output
    ID3D11Texture2D* stage_up = nullptr;    // STAGING, CPU write
    ID3D11Texture2D* stage_down = nullptr;  // STAGING, CPU read
    ID3D11Texture2D* conv_in = nullptr;     // DEFAULT, RENDER_TARGET | SHADER_RESOURCE: converter input (RGBA)
    ID3D11Texture2D* conv_out = nullptr;    // DEFAULT, RENDER_TARGET | SHADER_RESOURCE: converter output (RGBA)
    std::unique_ptr<ColorConverter> converter;  // NV12 <-> RGBA; created on the first NV12 frame
    NvOFFRUCHandle handle = nullptr;
    bool registered = false;             // resources registered with handle
    bool claimed = false;                // this object holds the process-wide instance claim
    bool dead = false;                   // a library call failed or a fence wait timed out
    uint64_t fv = 0;                     // last fence value used (wait and signal values)
    int cur = 0;                         // index in render[] that receives the next input frame
    bool has_prev = false;               // a frame has been fed
    double prev_ts = 0.0;                // timestamp of the last fed frame, ms
    int32_t matrix = RTXENH_MATRIX_BT709;
    bool full_range = false;
};

namespace {

// Loads NvOFFRUC.dll from `dir` on first use and resolves its exports. Only the instance that holds the
// process-wide claim calls this, so there is no race on g_api.
rtxenh_status load_api(const std::wstring& dir)
{
    if (g_api.module_handle) {
        return RTXENH_OK;
    }
    const std::wstring path = (fs::path(dir) / kFrucDllName).wstring();
    HMODULE m = LoadLibraryExW(path.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!m) {
        set_error(RTXENH_ERR_MISSING_DLL, "No se pudo cargar NvOFFRUC.dll (error de Windows %lu).",
                  static_cast<unsigned long>(GetLastError()));
        return RTXENH_ERR_MISSING_DLL;
    }
    FrucApi api;
    api.module_handle = m;
    api.create = reinterpret_cast<PtrToFuncNvOFFRUCCreate>(GetProcAddress(m, CreateProcName));
    api.register_resource = reinterpret_cast<PtrToFuncNvOFFRUCRegisterResource>(GetProcAddress(m, RegisterResourceProcName));
    api.unregister_resource = reinterpret_cast<PtrToFuncNvOFFRUCUnregisterResource>(GetProcAddress(m, UnregisterResourceProcName));
    api.process = reinterpret_cast<PtrToFuncNvOFFRUCProcess>(GetProcAddress(m, ProcessProcName));
    api.destroy = reinterpret_cast<PtrToFuncNvOFFRUCDestroy>(GetProcAddress(m, DestroyProcName));
    if (!api.create || !api.register_resource || !api.unregister_resource || !api.process || !api.destroy) {
        FreeLibrary(m);
        set_error(RTXENH_ERR_MISSING_DLL, "NvOFFRUC.dll no exporta todas las funciones NvOFFRUC* necesarias.");
        return RTXENH_ERR_MISSING_DLL;
    }
    g_api = api;
    return RTXENH_OK;
}

// Releases everything the object owns, in the order the library requires, then the object.
// Safe on partially built objects.
void release_fruc(rtxenh_fruc* f) noexcept
{
    if (!f) {
        return;
    }
    f->converter.reset();  // before the textures it refers to
    if (f->handle) {
        if (f->registered && g_api.unregister_resource) {
            NvOFFRUC_UNREGISTER_RESOURCE_PARAM u = {};
            u.pArrResource[0] = f->interp;
            u.pArrResource[1] = f->render[0];
            u.pArrResource[2] = f->render[1];
            u.uiCount = 3;
            g_api.unregister_resource(f->handle, &u);
        }
        if (g_api.destroy) {
            g_api.destroy(f->handle);
        }
        f->handle = nullptr;
    }
    auto drop = [](auto*& p) noexcept {
        if (p) {
            p->Release();
            p = nullptr;
        }
    };
    drop(f->conv_out);
    drop(f->conv_in);
    drop(f->stage_down);
    drop(f->stage_up);
    drop(f->interp);
    drop(f->render[1]);
    drop(f->render[0]);
    drop(f->fence);
    drop(f->ctx4);
    drop(f->dev5);
    if (f->claimed) {
        std::lock_guard<std::mutex> lock(g_instance_mutex);
        g_instance_claimed = false;
        f->claimed = false;
    }
    delete f;
}

rtxenh_status create_texture(ID3D11Device* device, const D3D11_TEXTURE2D_DESC& desc, ID3D11Texture2D** out, const char* what)
{
    const HRESULT hr = device->CreateTexture2D(&desc, nullptr, out);
    if (FAILED(hr)) {
        set_error(RTXENH_ERR_DEVICE, "No se pudo crear la textura de FRUC (%s, HRESULT 0x%08lX).",
                  what, static_cast<unsigned long>(hr));
        return RTXENH_ERR_DEVICE;
    }
    return RTXENH_OK;
}

// Frame checks, same rules as rtxenh_vsr_process (vsr.cpp keeps its own copy).
rtxenh_status check_frame(const rtxenh_frame& f, uint32_t width, uint32_t height, const char* which)
{
    if (f.format != RTXENH_FMT_RGBA8 && f.format != RTXENH_FMT_NV12) {
        set_error(RTXENH_ERR_INVALID_ARG, "Formato de %s no soportado: solo RGBA8 y NV12.", which);
        return RTXENH_ERR_INVALID_ARG;
    }
    if (f.width != width || f.height != height) {
        set_error(RTXENH_ERR_INVALID_ARG,
                  "Las dimensiones de %s (%ux%u) no coinciden con las de creación (%ux%u).",
                  which, static_cast<unsigned>(f.width), static_cast<unsigned>(f.height),
                  static_cast<unsigned>(width), static_cast<unsigned>(height));
        return RTXENH_ERR_INVALID_ARG;
    }
    if (f.data == nullptr) {
        set_error(RTXENH_ERR_INVALID_ARG, "El puntero de datos de %s es nulo.", which);
        return RTXENH_ERR_INVALID_ARG;
    }
    if (f.format == RTXENH_FMT_NV12) {
        if (f.width % 2u != 0 || f.height % 2u != 0) {
            set_error(RTXENH_ERR_INVALID_ARG, "NV12 requiere ancho y alto pares; %s es de %ux%u.",
                      which, static_cast<unsigned>(f.width), static_cast<unsigned>(f.height));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (f.stride < f.width) {
            set_error(RTXENH_ERR_INVALID_ARG, "El stride NV12 de %s (%u) es menor que el ancho.",
                      which, static_cast<unsigned>(f.stride));
            return RTXENH_ERR_INVALID_ARG;
        }
        return RTXENH_OK;
    }
    if (static_cast<uint64_t>(f.stride) < static_cast<uint64_t>(f.width) * 4u) {
        set_error(RTXENH_ERR_INVALID_ARG, "El stride de %s (%u) es menor que width * 4.",
                  which, static_cast<unsigned>(f.stride));
        return RTXENH_ERR_INVALID_ARG;
    }
    return RTXENH_OK;
}

// Creates the NV12 converter of `f` on first use. Its RGBA textures are plain textures, not shared: the
// library's textures keep their description and frames are copied between the two.
rtxenh_status ensure_converter(rtxenh_fruc* f)
{
    if (f->converter) {
        return RTXENH_OK;
    }
    ID3D11Device* device = f->session->device;
    D3D11_TEXTURE2D_DESC d = {};
    d.Width = f->width;
    d.Height = f->height;
    d.MipLevels = 1;
    d.ArraySize = 1;
    d.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    d.SampleDesc.Count = 1;
    d.Usage = D3D11_USAGE_DEFAULT;
    d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    if (!f->conv_in) {
        rtxenh_status st = create_texture(device, d, &f->conv_in, "conversión NV12 entrada");
        if (st != RTXENH_OK) return st;
    }
    if (!f->conv_out) {
        rtxenh_status st = create_texture(device, d, &f->conv_out, "conversión NV12 salida");
        if (st != RTXENH_OK) return st;
    }
    auto conv = std::make_unique<ColorConverter>();
    const rtxenh_status st = conv->init(f->session, f->width, f->height, f->width, f->height, f->conv_in, f->conv_out);
    if (st != RTXENH_OK) {
        return st;
    }
    f->converter = std::move(conv);
    return RTXENH_OK;
}

NV12Colour colour_of(const rtxenh_fruc* f)
{
    NV12Colour c;
    c.bt601 = f->matrix == RTXENH_MATRIX_BT601;
    c.full_range = f->full_range;
    return c;
}

// Puts `frame` into `dst`, one of the shared input textures. The copy waits until the library's previous
// work is done (fence value fv) and signals the next value; Flush after Signal so the library sees it.
rtxenh_status upload(rtxenh_fruc* f, const rtxenh_frame& frame, ID3D11Texture2D* dst)
{
    ID3D11DeviceContext* ctx = f->session->context;
    ID3D11Texture2D* source = nullptr;
    if (frame.format == RTXENH_FMT_NV12) {
        const rtxenh_status st = f->converter->nv12_to_rgba(static_cast<const uint8_t*>(frame.data), frame.stride,
                                                            colour_of(f));
        if (st != RTXENH_OK) {
            return st;
        }
        source = f->conv_in;
    } else {
        D3D11_MAPPED_SUBRESOURCE m = {};
        const HRESULT hr = ctx->Map(f->stage_up, 0, D3D11_MAP_WRITE, 0, &m);
        if (FAILED(hr)) {
            set_error(RTXENH_ERR_DEVICE, "No se pudo preparar la subida RGBA a la GPU para FRUC (HRESULT 0x%08lX).",
                      static_cast<unsigned long>(hr));
            return RTXENH_ERR_DEVICE;
        }
        const size_t row_bytes = size_t(f->width) * 4u;
        const uint8_t* src = static_cast<const uint8_t*>(frame.data);
        uint8_t* base = static_cast<uint8_t*>(m.pData);
        for (uint32_t y = 0; y < f->height; ++y) {
            std::memcpy(base + size_t(y) * m.RowPitch, src + size_t(y) * frame.stride, row_bytes);
        }
        ctx->Unmap(f->stage_up, 0);
        source = f->stage_up;
    }

    HRESULT hr = f->ctx4->Wait(f->fence, f->fv);
    if (FAILED(hr)) {
        set_error(RTXENH_ERR_DEVICE, "No se pudo encolar la espera del fence de FRUC (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return RTXENH_ERR_DEVICE;
    }
    f->fv += 1;
    ctx->CopyResource(dst, source);
    hr = f->ctx4->Signal(f->fence, f->fv);
    if (FAILED(hr)) {
        set_error(RTXENH_ERR_DEVICE, "No se pudo encolar la señal del fence de FRUC (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return RTXENH_ERR_DEVICE;
    }
    ctx->Flush();
    return RTXENH_OK;
}

// CPU-side wait until the fence reaches `value`, at most kFenceTimeoutMs. On timeout the object is marked dead.
rtxenh_status wait_fence(rtxenh_fruc* f, uint64_t value)
{
    f->session->context->Flush();
    if (f->fence->GetCompletedValue() >= value) {
        return RTXENH_OK;
    }
    HANDLE ev = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    if (!ev) {
        set_error(RTXENH_ERR_INTERNAL, "No se pudo crear el evento de espera de FRUC (error de Windows %lu).",
                  static_cast<unsigned long>(GetLastError()));
        return RTXENH_ERR_INTERNAL;
    }
    if (FAILED(f->fence->SetEventOnCompletion(value, ev))) {
        CloseHandle(ev);
        f->dead = true;
        set_error(RTXENH_ERR_INTERNAL, "No se pudo registrar la espera del fence de FRUC (valor %llu).",
                  static_cast<unsigned long long>(value));
        return RTXENH_ERR_INTERNAL;
    }
    const DWORD r = WaitForSingleObject(ev, kFenceTimeoutMs);
    CloseHandle(ev);
    if (r != WAIT_OBJECT_0) {
        f->dead = true;
        set_error(RTXENH_ERR_INTERNAL, "FRUC no señalizó el fence %llu en %lu ms (completado: %llu).",
                  static_cast<unsigned long long>(value), static_cast<unsigned long>(kFenceTimeoutMs),
                  static_cast<unsigned long long>(f->fence->GetCompletedValue()));
        return RTXENH_ERR_INTERNAL;
    }
    return RTXENH_OK;
}

// Copies the library's output (the fence is already signalled) into `out`, converting to NV12 when asked.
rtxenh_status readback(rtxenh_fruc* f, rtxenh_frame& out, bool nv12)
{
    ID3D11DeviceContext* ctx = f->session->context;
    if (nv12) {
        ctx->CopyResource(f->conv_out, f->interp);
        return f->converter->rgba_to_nv12(static_cast<uint8_t*>(out.data), out.stride, colour_of(f));
    }
    ctx->CopyResource(f->stage_down, f->interp);
    D3D11_MAPPED_SUBRESOURCE m = {};
    const HRESULT hr = ctx->Map(f->stage_down, 0, D3D11_MAP_READ, 0, &m);
    if (FAILED(hr)) {
        set_error(RTXENH_ERR_DEVICE, "No se pudo leer la imagen interpolada de la GPU (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return RTXENH_ERR_DEVICE;
    }
    const size_t row_bytes = size_t(f->width) * 4u;
    const uint8_t* src = static_cast<const uint8_t*>(m.pData);
    uint8_t* dst = static_cast<uint8_t*>(out.data);
    for (uint32_t y = 0; y < f->height; ++y) {
        std::memcpy(dst + size_t(y) * out.stride, src + size_t(y) * m.RowPitch, row_bytes);
    }
    ctx->Unmap(f->stage_down, 0);
    return RTXENH_OK;
}

}  // namespace

namespace rtxenh_core {

const wchar_t* missing_fruc_dll(const std::wstring& dir)
{
    std::error_code ec;
    if (!fs::is_regular_file(fs::path(dir) / kFrucDllName, ec)) {
        return kFrucDllName;
    }
    ec.clear();
    if (!fs::is_regular_file(fs::path(dir) / kCudartDllName, ec)) {
        return kCudartDllName;
    }
    return nullptr;
}

}  // namespace rtxenh_core

extern "C" {

RTXENH_API rtxenh_status rtxenh_fruc_create(rtxenh_session* session, uint32_t width, uint32_t height,
                                            rtxenh_fruc** out_fruc)
{
    return guarded([&]() -> rtxenh_status {
        if (!out_fruc) {
            set_error(RTXENH_ERR_INVALID_ARG, "Falta el puntero de salida de rtxenh_fruc_create.");
            return RTXENH_ERR_INVALID_ARG;
        }
        *out_fruc = nullptr;
        if (!session) {
            set_error(RTXENH_ERR_INVALID_ARG, "Sesión nula en rtxenh_fruc_create.");
            return RTXENH_ERR_INVALID_ARG;
        }
        const uint32_t max_dim = rtxenh_core::kMaxDimension;
        if (width == 0 || height == 0 || width > max_dim || height > max_dim) {
            set_error(RTXENH_ERR_INVALID_ARG, "Dimensiones FRUC fuera de rango: cada lado debe estar entre 1 y %u (recibido %ux%u).",
                      static_cast<unsigned>(max_dim), static_cast<unsigned>(width), static_cast<unsigned>(height));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (const wchar_t* missing = rtxenh_core::missing_fruc_dll(session->dll_dir)) {
            set_error(RTXENH_ERR_MISSING_DLL, "No se encuentra %s en la carpeta: %s",
                      to_utf8(missing).c_str(), to_utf8(session->dll_dir.c_str()).c_str());
            return RTXENH_ERR_MISSING_DLL;
        }

        std::unique_ptr<rtxenh_fruc, void (*)(rtxenh_fruc*)> f(new rtxenh_fruc(), &release_fruc);
        {
            std::lock_guard<std::mutex> lock(g_instance_mutex);
            if (g_instance_claimed) {
                set_error(RTXENH_ERR_FRUC_UNAVAILABLE,
                          "Ya existe una instancia de FRUC en este proceso; la biblioteca solo admite una.");
                return RTXENH_ERR_FRUC_UNAVAILABLE;
            }
            g_instance_claimed = true;
        }
        f->claimed = true;
        f->session = session;
        f->width = width;
        f->height = height;

        rtxenh_status st = load_api(session->dll_dir);
        if (st != RTXENH_OK) {
            return st;
        }

        ID3D11Device* device = session->device;
        if (FAILED(device->QueryInterface(__uuidof(ID3D11Device5), reinterpret_cast<void**>(&f->dev5)))) {
            set_error(RTXENH_ERR_DEVICE, "El dispositivo Direct3D 11 no ofrece ID3D11Device5, necesario para FRUC.");
            return RTXENH_ERR_DEVICE;
        }
        if (FAILED(session->context->QueryInterface(__uuidof(ID3D11DeviceContext4),
                                                    reinterpret_cast<void**>(&f->ctx4)))) {
            set_error(RTXENH_ERR_DEVICE, "El contexto Direct3D 11 no ofrece ID3D11DeviceContext4, necesario para FRUC.");
            return RTXENH_ERR_DEVICE;
        }
        if (FAILED(f->dev5->CreateFence(0, D3D11_FENCE_FLAG_SHARED, __uuidof(ID3D11Fence),
                                        reinterpret_cast<void**>(&f->fence)))) {
            set_error(RTXENH_ERR_DEVICE, "No se pudo crear el fence compartido de FRUC.");
            return RTXENH_ERR_DEVICE;
        }

        // Shared textures with the description NvOFFRUCSample uses: R8G8B8A8_UNORM, SHARED | SHARED_NTHANDLE.
        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = width;
        desc.Height = height;
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = 0;
        desc.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
        st = create_texture(device, desc, &f->render[0], "entrada compartida 0");
        if (st != RTXENH_OK) return st;
        st = create_texture(device, desc, &f->render[1], "entrada compartida 1");
        if (st != RTXENH_OK) return st;
        st = create_texture(device, desc, &f->interp, "interpolada compartida");
        if (st != RTXENH_OK) return st;

        D3D11_TEXTURE2D_DESC sd = desc;
        sd.MiscFlags = 0;
        sd.Usage = D3D11_USAGE_STAGING;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ | D3D11_CPU_ACCESS_WRITE;
        st = create_texture(device, sd, &f->stage_up, "subida");
        if (st != RTXENH_OK) return st;
        st = create_texture(device, sd, &f->stage_down, "lectura");
        if (st != RTXENH_OK) return st;

        // Creation and registration as in fruc_multi. The first Register after a cleanly destroyed handle
        // returns NvOFFRUC_ERR_INVALID_HANDLE on this machine; that handle is leaked on purpose and the
        // call is retried once with a new handle.
        NvOFFRUC_CREATE_PARAM cp = {};
        cp.uiWidth = width;
        cp.uiHeight = height;
        cp.pDevice = f->dev5;
        cp.eResourceType = DirectX11Resource;
        cp.eSurfaceFormat = ARGBSurface;
        cp.eCUDAResourceType = CudaResourceTypeUndefined;

        // Same order as NvOFFRUCSample: interpolate first, then the two render textures.
        NvOFFRUC_REGISTER_RESOURCE_PARAM reg = {};
        reg.pArrResource[0] = f->interp;
        reg.pArrResource[1] = f->render[0];
        reg.pArrResource[2] = f->render[1];
        reg.pD3D11FenceObj = f->fence;
        reg.uiCount = 3;

        for (int attempt = 1; attempt <= 2; ++attempt) {
            NvOFFRUCHandle h = nullptr;
            const NvOFFRUC_STATUS cs = g_api.create(&cp, &h);
            if (cs != NvOFFRUC_SUCCESS) {
                set_error(RTXENH_ERR_FRUC_UNAVAILABLE, "NvOFFRUCCreate devolvió el estado %d (la GPU o el controlador no admiten FRUC).",
                          static_cast<int>(cs));
                return RTXENH_ERR_FRUC_UNAVAILABLE;
            }
            f->handle = h;
            const NvOFFRUC_STATUS rs = g_api.register_resource(h, &reg);
            if (rs == NvOFFRUC_SUCCESS) {
                f->registered = true;
                break;
            }
            if (rs == NvOFFRUC_ERR_INVALID_HANDLE && attempt == 1) {
                f->handle = nullptr;  // leaked on purpose, see above
                continue;
            }
            g_api.destroy(h);
            f->handle = nullptr;
            set_error(RTXENH_ERR_FRUC_UNAVAILABLE, "NvOFFRUCRegisterResource devolvió el estado %d.", static_cast<int>(rs));
            return RTXENH_ERR_FRUC_UNAVAILABLE;
        }

        *out_fruc = f.release();
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_fruc_set_colorspace(rtxenh_fruc* fruc, int32_t matrix, int32_t full_range)
{
    return guarded([&]() -> rtxenh_status {
        if (!fruc) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_fruc_set_colorspace.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (matrix != RTXENH_MATRIX_BT709 && matrix != RTXENH_MATRIX_BT601) {
            set_error(RTXENH_ERR_INVALID_ARG, "Matriz de color no válida (%d): use BT.709 o BT.601.", static_cast<int>(matrix));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (full_range != 0 && full_range != 1) {
            set_error(RTXENH_ERR_INVALID_ARG, "El rango de color debe ser 0 (limitado) o 1 (completo), no %d.",
                      static_cast<int>(full_range));
            return RTXENH_ERR_INVALID_ARG;
        }
        fruc->matrix = matrix;
        fruc->full_range = full_range == 1;
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_fruc_process(rtxenh_fruc* f, const rtxenh_frame* frame, double out_timestamp_ms,
                                             rtxenh_frame* out_frame, int32_t* out_repeated)
{
    return guarded([&]() -> rtxenh_status {
        if (!f || !frame) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_fruc_process.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (frame->struct_size != sizeof(rtxenh_frame) || (out_frame && out_frame->struct_size != sizeof(rtxenh_frame))) {
            set_error(RTXENH_ERR_INVALID_ARG, "struct_size de rtxenh_frame incorrecto.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (frame->mem == RTXENH_MEM_D3D11 || (out_frame && out_frame->mem == RTXENH_MEM_D3D11)) {
            set_error(RTXENH_ERR_NOT_IMPLEMENTED, "Las imágenes en memoria Direct3D 11 todavía no están soportadas.");
            return RTXENH_ERR_NOT_IMPLEMENTED;
        }
        if (frame->mem != RTXENH_MEM_CPU || (out_frame && out_frame->mem != RTXENH_MEM_CPU)) {
            set_error(RTXENH_ERR_INVALID_ARG, "Tipo de memoria de fotograma no válido.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (f->dead) {
            set_error(RTXENH_ERR_INTERNAL, "La instancia de FRUC quedó inválida tras un fallo; destrúyala y cree otra.");
            return RTXENH_ERR_INTERNAL;
        }

        rtxenh_status st = check_frame(*frame, f->width, f->height, "entrada");
        if (st != RTXENH_OK) return st;

        // Every check happens before any state changes, so a rejected call leaves the instance as it was.
        const double ts = frame->timestamp_ms;
        if (!std::isfinite(ts)) {
            set_error(RTXENH_ERR_INVALID_ARG, "La marca de tiempo del fotograma no es finita.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (f->has_prev && !(ts > f->prev_ts)) {
            set_error(RTXENH_ERR_INVALID_ARG, "La marca de tiempo debe crecer: %.3f ms no es posterior a %.3f ms.",
                      ts, f->prev_ts);
            return RTXENH_ERR_INVALID_ARG;
        }
        if (out_frame) {
            if (!f->has_prev) {
                set_error(RTXENH_ERR_INVALID_ARG, "El primer fotograma solo puede alimentarse con out_frame == NULL.");
                return RTXENH_ERR_INVALID_ARG;
            }
            if (!out_repeated) {
                set_error(RTXENH_ERR_INVALID_ARG, "Falta out_repeated cuando se pide un fotograma interpolado.");
                return RTXENH_ERR_INVALID_ARG;
            }
            st = check_frame(*out_frame, f->width, f->height, "salida");
            if (st != RTXENH_OK) return st;
            if (!(out_timestamp_ms > f->prev_ts && out_timestamp_ms < ts)) {
                set_error(RTXENH_ERR_INVALID_ARG,
                          "El instante de salida %.3f ms debe estar estrictamente entre %.3f y %.3f ms.",
                          out_timestamp_ms, f->prev_ts, ts);
                return RTXENH_ERR_INVALID_ARG;
            }
        }

        MultithreadLock lock(f->session->multithread);

        const bool nv12_in = frame->format == RTXENH_FMT_NV12;
        const bool nv12_out = out_frame && out_frame->format == RTXENH_FMT_NV12;
        if (nv12_in || nv12_out) {
            st = ensure_converter(f);
            if (st != RTXENH_OK) return st;
        }

        ID3D11Texture2D* in_tex = f->render[f->cur];
        st = upload(f, *frame, in_tex);
        if (st != RTXENH_OK) return st;

        NvOFFRUC_PROCESS_IN_PARAMS pin = {};
        NvOFFRUC_PROCESS_OUT_PARAMS pout = {};
        bool repeated = false;
        pin.stFrameDataInput.pFrame = in_tex;
        pin.stFrameDataInput.nTimeStamp = ts;
        pin.bSkipWarp = out_frame ? 0u : 1u;
        pin.uSyncWait.FenceWaitValue.uiFenceValueToWaitOn = f->fv;
        pout.stFrameDataOutput.pFrame = f->interp;
        pout.stFrameDataOutput.nTimeStamp = out_frame ? out_timestamp_ms : ts;
        pout.stFrameDataOutput.bHasFrameRepetitionOccurred = &repeated;
        pout.uSyncSignal.FenceSignalValue.uiFenceValueToSignalOn = ++f->fv;
        f->session->context->Flush();

        const NvOFFRUC_STATUS ns = g_api.process(f->handle, &pin, &pout);
        if (ns != NvOFFRUC_SUCCESS) {
            f->dead = true;
            set_error(RTXENH_ERR_INTERNAL, "NvOFFRUCProcess devolvió el estado %d.", static_cast<int>(ns));
            return RTXENH_ERR_INTERNAL;
        }

        // The library now holds in_tex as the previous frame: the next input goes to the other texture.
        f->cur ^= 1;
        f->has_prev = true;
        f->prev_ts = ts;

        st = wait_fence(f, f->fv);
        if (st != RTXENH_OK) return st;

        if (out_frame) {
            st = readback(f, *out_frame, nv12_out);
            if (st != RTXENH_OK) return st;
            out_frame->timestamp_ms = out_timestamp_ms;
            *out_repeated = repeated ? 1 : 0;
        }
        return RTXENH_OK;
    });
}

RTXENH_API void rtxenh_fruc_destroy(rtxenh_fruc* fruc)
{
    clear_error();
    release_fruc(fruc);
}

}  // extern "C"
