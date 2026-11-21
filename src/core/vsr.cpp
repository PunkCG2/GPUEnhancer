// vsr.cpp - RTX Video Super Resolution: create, process and destroy one VSR feature for fixed sizes.

#include "convert.h"
#include "error.h"
#include "session.h"

#include <d3d11.h>

#include <cstdint>
#include <cstring>
#include <memory>

using rtxenh_core::clear_error;
using rtxenh_core::ColorConverter;
using rtxenh_core::guarded;
using rtxenh_core::MultithreadLock;
using rtxenh_core::NV12Colour;
using rtxenh_core::set_error;

struct rtxenh_vsr {
    rtxenh_session* session = nullptr;
    uint32_t in_width = 0;
    uint32_t in_height = 0;
    uint32_t out_width = 0;
    uint32_t out_height = 0;
    uint32_t quality = 0;
    NVSDK_NGX_Handle* feature = nullptr;   // NGX VSR feature instance
    ID3D11Texture2D* tex_in = nullptr;     // DEFAULT, RENDER_TARGET | SHADER_RESOURCE: receives the input frame
    ID3D11Texture2D* tex_out = nullptr;    // DEFAULT, RENDER_TARGET | UNORDERED_ACCESS | SHADER_RESOURCE: NGX output
    ID3D11Texture2D* staging = nullptr;    // STAGING, CPU read: copy of tex_out for readback
    int32_t matrix = RTXENH_MATRIX_BT709;  // colour interpretation of NV12 frames
    bool full_range = false;
    std::unique_ptr<ColorConverter> converter;  // NV12 <-> RGBA on the GPU; created on the first NV12 frame
};

namespace {

// Releases the NGX feature and the textures, then the object. Safe on partially built objects.
void release_vsr(rtxenh_vsr* v) noexcept
{
    v->converter.reset();  // before the RGBA textures it refers to
    if (v->feature) {
        NVSDK_NGX_D3D11_ReleaseFeature(v->feature);
        v->feature = nullptr;
    }
    if (v->staging) {
        v->staging->Release();
        v->staging = nullptr;
    }
    if (v->tex_out) {
        v->tex_out->Release();
        v->tex_out = nullptr;
    }
    if (v->tex_in) {
        v->tex_in->Release();
        v->tex_in = nullptr;
    }
    delete v;
}

rtxenh_status texture_failure(HRESULT hr, const char* what)
{
    if (hr == E_OUTOFMEMORY) {
        set_error(RTXENH_ERR_OUT_OF_MEMORY, "Memoria insuficiente al crear la textura de %s.", what);
        return RTXENH_ERR_OUT_OF_MEMORY;
    }
    set_error(RTXENH_ERR_DEVICE, "No se pudo crear la textura de %s (HRESULT 0x%08lX).",
              what, static_cast<unsigned long>(hr));
    return RTXENH_ERR_DEVICE;
}

// Frame checks shared by process: sizes, format and stride. Memory type is checked by the caller.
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

// Creates the NV12 converter of `v` on first use.
rtxenh_status ensure_converter(rtxenh_vsr* v)
{
    if (v->converter) {
        return RTXENH_OK;
    }
    auto conv = std::make_unique<ColorConverter>();
    const rtxenh_status st = conv->init(v->session, v->in_width, v->in_height, v->out_width, v->out_height,
                                        v->tex_in, v->tex_out);
    if (st != RTXENH_OK) {
        return st;
    }
    v->converter = std::move(conv);
    return RTXENH_OK;
}

NV12Colour colour_of(const rtxenh_vsr* v)
{
    NV12Colour c;
    c.bt601 = v->matrix == RTXENH_MATRIX_BT601;
    c.full_range = v->full_range;
    return c;
}

}  // namespace

extern "C" {

RTXENH_API rtxenh_status rtxenh_vsr_create(rtxenh_session* session,
                                           uint32_t in_width, uint32_t in_height,
                                           uint32_t out_width, uint32_t out_height,
                                           uint32_t quality, rtxenh_vsr** out_vsr)
{
    return guarded([&]() -> rtxenh_status {
        if (!out_vsr) {
            set_error(RTXENH_ERR_INVALID_ARG, "Falta el puntero de salida de rtxenh_vsr_create.");
            return RTXENH_ERR_INVALID_ARG;
        }
        *out_vsr = nullptr;
        if (!session) {
            set_error(RTXENH_ERR_INVALID_ARG, "Sesión nula en rtxenh_vsr_create.");
            return RTXENH_ERR_INVALID_ARG;
        }

        const uint32_t max_dim = rtxenh_core::kMaxDimension;
        if (in_width == 0 || in_height == 0 || out_width == 0 || out_height == 0 ||
            in_width > max_dim || in_height > max_dim || out_width > max_dim || out_height > max_dim) {
            set_error(RTXENH_ERR_INVALID_ARG, "Dimensiones fuera de rango: cada lado debe estar entre 1 y %u.",
                      static_cast<unsigned>(max_dim));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (quality < rtxenh_core::kQualityMin || quality > rtxenh_core::kQualityMax) {
            set_error(RTXENH_ERR_INVALID_ARG, "La calidad VSR debe estar entre 1 y 4 (recibido %u).",
                      static_cast<unsigned>(quality));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (out_width < in_width || out_height < in_height) {
            set_error(RTXENH_ERR_INVALID_ARG, "La salida (%ux%u) es menor que la entrada (%ux%u) en algún eje.",
                      static_cast<unsigned>(out_width), static_cast<unsigned>(out_height),
                      static_cast<unsigned>(in_width), static_cast<unsigned>(in_height));
            return RTXENH_ERR_INVALID_ARG;
        }
        const uint64_t max_scale = static_cast<uint64_t>(rtxenh_core::kVsrMaxScale);
        if (static_cast<uint64_t>(out_width) > static_cast<uint64_t>(in_width) * max_scale ||
            static_cast<uint64_t>(out_height) > static_cast<uint64_t>(in_height) * max_scale) {
            set_error(RTXENH_ERR_INVALID_ARG, "La escala supera 4,0 en algún eje: %ux%u -> %ux%u.",
                      static_cast<unsigned>(in_width), static_cast<unsigned>(in_height),
                      static_cast<unsigned>(out_width), static_cast<unsigned>(out_height));
            return RTXENH_ERR_INVALID_ARG;
        }

        if (session->vsr_disabled) {
            set_error(RTXENH_ERR_VSR_UNAVAILABLE,
                      "La sesión se creó sin VSR (RTXENH_SESSION_NO_VSR); cree otra sesión para escalar.");
            return RTXENH_ERR_VSR_UNAVAILABLE;
        }
        if (!session->vsr_available || !session->ngx_initialized || !session->ngx_params) {
            set_error(RTXENH_ERR_VSR_UNAVAILABLE, "VSR no está disponible en esta GPU o con este controlador.");
            return RTXENH_ERR_VSR_UNAVAILABLE;
        }

        std::unique_ptr<rtxenh_vsr, void (*)(rtxenh_vsr*)> v(new rtxenh_vsr(), &release_vsr);
        v->session = session;
        v->in_width = in_width;
        v->in_height = in_height;
        v->out_width = out_width;
        v->out_height = out_height;
        v->quality = quality;

        NVSDK_NGX_Feature_Create_Params create_params = {};
        create_params.InWidth = in_width;
        create_params.InHeight = in_height;
        create_params.InTargetWidth = out_width;
        create_params.InTargetHeight = out_height;

        NVSDK_NGX_Result ngx = NVSDK_NGX_Result_Fail;
        {
            MultithreadLock lock(session->multithread);
            ngx = NGX_D3D11_CREATE_VSR_EXT(session->context, &v->feature, session->ngx_params, &create_params);
        }
        if (NVSDK_NGX_FAILED(ngx)) {
            int needs_update = 0;
            session->ngx_params->Get(NVSDK_NGX_Parameter_VSR_NeedsUpdatedDriver, &needs_update);
            if (ngx == NVSDK_NGX_Result_FAIL_OutOfDate || needs_update != 0) {
                if (session->vsr_min_driver_major != 0) {
                    set_error(RTXENH_ERR_DRIVER_TOO_OLD,
                              "El controlador NVIDIA es demasiado antiguo para VSR (NGX 0x%08lX). Se necesita %u.%u o superior.",
                              static_cast<unsigned long>(ngx),
                              static_cast<unsigned>(session->vsr_min_driver_major),
                              static_cast<unsigned>(session->vsr_min_driver_minor));
                } else {
                    set_error(RTXENH_ERR_DRIVER_TOO_OLD,
                              "El controlador NVIDIA es demasiado antiguo para VSR (NGX 0x%08lX). Actualícelo.",
                              static_cast<unsigned long>(ngx));
                }
                return RTXENH_ERR_DRIVER_TOO_OLD;
            }
            set_error(RTXENH_ERR_VSR_UNAVAILABLE, "No se pudo crear la función VSR (NGX 0x%08lX).",
                      static_cast<unsigned long>(ngx));
            return RTXENH_ERR_VSR_UNAVAILABLE;
        }

        ID3D11Device* device = session->device;
        HRESULT hr = S_OK;

        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = in_width;
        desc.Height = in_height;
        desc.MipLevels = 1;
        desc.ArraySize = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.Usage = D3D11_USAGE_DEFAULT;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;  // RENDER_TARGET: NV12 -> RGBA target
        hr = device->CreateTexture2D(&desc, nullptr, &v->tex_in);
        if (FAILED(hr)) {
            return texture_failure(hr, "entrada");
        }

        desc.Width = out_width;
        desc.Height = out_height;
        desc.BindFlags = D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        hr = device->CreateTexture2D(&desc, nullptr, &v->tex_out);
        if (FAILED(hr)) {
            return texture_failure(hr, "salida");
        }

        desc.Usage = D3D11_USAGE_STAGING;
        desc.BindFlags = 0;
        desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        hr = device->CreateTexture2D(&desc, nullptr, &v->staging);
        if (FAILED(hr)) {
            return texture_failure(hr, "lectura");
        }

        *out_vsr = v.release();
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_vsr_process(rtxenh_vsr* vsr, const rtxenh_frame* in_frame, rtxenh_frame* out_frame)
{
    return guarded([&]() -> rtxenh_status {
        if (!vsr || !in_frame || !out_frame) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_vsr_process.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (in_frame->struct_size != sizeof(rtxenh_frame) || out_frame->struct_size != sizeof(rtxenh_frame)) {
            set_error(RTXENH_ERR_INVALID_ARG, "struct_size de rtxenh_frame incorrecto.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (in_frame->mem == RTXENH_MEM_D3D11 || out_frame->mem == RTXENH_MEM_D3D11) {
            set_error(RTXENH_ERR_NOT_IMPLEMENTED, "Las imágenes en memoria Direct3D 11 todavía no están soportadas.");
            return RTXENH_ERR_NOT_IMPLEMENTED;
        }
        if (in_frame->mem != RTXENH_MEM_CPU || out_frame->mem != RTXENH_MEM_CPU) {
            set_error(RTXENH_ERR_INVALID_ARG, "Tipo de memoria de fotograma no válido.");
            return RTXENH_ERR_INVALID_ARG;
        }

        rtxenh_status st = check_frame(*in_frame, vsr->in_width, vsr->in_height, "entrada");
        if (st != RTXENH_OK) return st;
        st = check_frame(*out_frame, vsr->out_width, vsr->out_height, "salida");
        if (st != RTXENH_OK) return st;

        rtxenh_session* s = vsr->session;
        ID3D11DeviceContext* ctx = s->context;

        MultithreadLock lock(s->multithread);

        const bool nv12_in = in_frame->format == RTXENH_FMT_NV12;
        const bool nv12_out = out_frame->format == RTXENH_FMT_NV12;
        if (nv12_in || nv12_out) {
            st = ensure_converter(vsr);
            if (st != RTXENH_OK) return st;
        }

        if (nv12_in) {
            // NV12 -> RGBA on the GPU, straight into tex_in.
            st = vsr->converter->nv12_to_rgba(static_cast<const uint8_t*>(in_frame->data), in_frame->stride,
                                              colour_of(vsr));
            if (st != RTXENH_OK) return st;
        } else {
            // Upload the input honouring the caller's stride.
            ctx->UpdateSubresource(vsr->tex_in, 0, nullptr, in_frame->data, in_frame->stride, 0);
        }

        NVSDK_NGX_D3D11_VSR_Eval_Params eval = {};
        eval.pInput = vsr->tex_in;
        eval.pOutput = vsr->tex_out;
        eval.InputSubrectBase.X = 0;
        eval.InputSubrectBase.Y = 0;
        eval.InputSubrectSize.Width = vsr->in_width;
        eval.InputSubrectSize.Height = vsr->in_height;
        eval.OutputSubrectBase.X = 0;
        eval.OutputSubrectBase.Y = 0;
        eval.OutputSubrectSize.Width = vsr->out_width;
        eval.OutputSubrectSize.Height = vsr->out_height;
        eval.QualityLevel = static_cast<NVSDK_NGX_VSR_QualityLevel>(vsr->quality);

        const NVSDK_NGX_Result ngx = NGX_D3D11_EVALUATE_VSR_EXT(ctx, vsr->feature, s->ngx_params, &eval);
        if (NVSDK_NGX_FAILED(ngx)) {
            set_error(RTXENH_ERR_INTERNAL, "Fallo al evaluar VSR (NGX 0x%08lX).", static_cast<unsigned long>(ngx));
            return RTXENH_ERR_INTERNAL;
        }

        if (nv12_out) {
            // RGBA -> NV12 on the GPU, read back into the caller's NV12 buffer.
            return vsr->converter->rgba_to_nv12(static_cast<uint8_t*>(out_frame->data), out_frame->stride,
                                                colour_of(vsr));
        }

        ctx->CopyResource(vsr->staging, vsr->tex_out);

        // Map blocks until the GPU has finished the copy.
        D3D11_MAPPED_SUBRESOURCE mapped = {};
        const HRESULT hr = ctx->Map(vsr->staging, 0, D3D11_MAP_READ, 0, &mapped);
        if (FAILED(hr)) {
            set_error(RTXENH_ERR_DEVICE, "No se pudo leer la imagen de la GPU (HRESULT 0x%08lX).",
                      static_cast<unsigned long>(hr));
            return RTXENH_ERR_DEVICE;
        }

        const size_t row_bytes = static_cast<size_t>(vsr->out_width) * 4u;
        const uint8_t* src = static_cast<const uint8_t*>(mapped.pData);
        uint8_t* dst = static_cast<uint8_t*>(out_frame->data);
        for (uint32_t y = 0; y < vsr->out_height; ++y) {
            std::memcpy(dst + size_t(y) * out_frame->stride,
                        src + size_t(y) * mapped.RowPitch,
                        row_bytes);
        }
        ctx->Unmap(vsr->staging, 0);

        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_vsr_set_colorspace(rtxenh_vsr* vsr, int32_t matrix, int32_t full_range)
{
    return guarded([&]() -> rtxenh_status {
        if (!vsr) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_vsr_set_colorspace.");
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
        vsr->matrix = matrix;
        vsr->full_range = full_range == 1;
        return RTXENH_OK;
    });
}

RTXENH_API void rtxenh_vsr_destroy(rtxenh_vsr* vsr)
{
    clear_error();
    if (vsr) {
        release_vsr(vsr);
    }
}

}  // extern "C"
