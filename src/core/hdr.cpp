// hdr.cpp - RTX Video TrueHDR: one converter from SDR frames (NV12) to HDR10 frames (P010) of a fixed size.
//
// The whole frame stays on the GPU between the upload and the readback:
//   NV12 --video processor--> RGBA8 --TrueHDR--> R10G10B10A2 (PQ, BT.2020) --pixel shaders--> P010.
//
// The last step is a shader of our own because nothing else does it right (measured on driver 621.14):
// the Direct3D 11 video processor copies the three channels into Y, Cb and Cr without converting, and NVENC
// converts packed RGB with the BT.601 matrix whatever the stream is tagged with.

#include "convert.h"
#include "error.h"
#include "session.h"

#include <d3d11.h>
#include <d3dcompiler.h>

#include <cstdint>
#include <cstring>
#include <memory>

using rtxenh_core::blt;
using rtxenh_core::clear_error;
using rtxenh_core::format_supported;
using rtxenh_core::guarded;
using rtxenh_core::make_processor;
using rtxenh_core::MultithreadLock;
using rtxenh_core::NV12Colour;
using rtxenh_core::set_colour;
using rtxenh_core::set_error;
using rtxenh_core::ycbcr_space;

struct rtxenh_hdr {
    rtxenh_session* session = nullptr;
    uint32_t width = 0;
    uint32_t height = 0;
    NVSDK_NGX_Handle* feature = nullptr;       // NGX TrueHDR feature instance
    ID3D11Texture2D* stage_in = nullptr;       // STAGING, CPU write: the NV12 frame on its way up
    ID3D11Texture2D* tex_nv12 = nullptr;       // DEFAULT, DECODER | SHADER_RESOURCE: video processor input
    ID3D11Texture2D* tex_sdr = nullptr;        // RGBA8, RENDER_TARGET | SHADER_RESOURCE: TrueHDR input
    ID3D11Texture2D* tex_hdr = nullptr;        // R10G10B10A2, UNORDERED_ACCESS | SHADER_RESOURCE: TrueHDR output
    ID3D11Texture2D* tex_p010 = nullptr;       // P010, RENDER_TARGET: written plane by plane by the shaders
    ID3D11Texture2D* stage_out = nullptr;      // STAGING, CPU read: the P010 frame on its way down
    ID3D11VideoProcessorEnumerator* enumerator = nullptr;
    ID3D11VideoProcessor* proc_in = nullptr;   // NV12 -> RGBA8
    ID3D11VideoProcessorInputView* view_nv12 = nullptr;
    ID3D11VideoProcessorOutputView* view_sdr = nullptr;
    ID3D11ShaderResourceView* srv_hdr = nullptr;   // tex_hdr as the shaders read it
    ID3D11RenderTargetView* rtv_luma = nullptr;    // luma plane of tex_p010 (R16)
    ID3D11RenderTargetView* rtv_chroma = nullptr;  // chroma plane of tex_p010 (R16G16), half size
    ID3D11VertexShader* vs = nullptr;
    ID3D11PixelShader* ps_luma = nullptr;
    ID3D11PixelShader* ps_chroma = nullptr;
    ID3D11RasterizerState* raster = nullptr;       // no culling: one triangle covers the target
    int32_t matrix = RTXENH_MATRIX_BT709;      // colour interpretation of the NV12 input
    bool full_range = false;
    uint32_t contrast = 100;
    uint32_t saturation = 100;
    uint32_t middle_gray = 50;
    uint32_t max_luminance = 1000;
};

namespace {

// RGB (PQ-coded, full range, BT.2020 primaries) to Y'CbCr with the BT.2020 non-constant-luminance matrix, limited
// range, 10 bits. A P010 sample holds its 10-bit code in the high bits of 16, so a code c is written as c * 64 / 65535.
// Chroma is the mean of each 2x2 block.
const char kShaderSource[] = R"hlsl(
Texture2D<float4> src : register(t0);

static const float3 kLuma = float3(0.2627, 0.6780, 0.0593);
static const float kCode = 64.0 / 65535.0;

float4 vs_main(uint id : SV_VertexID) : SV_Position
{
    float2 p = float2((id << 1) & 2, id & 2);
    return float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
}

float ps_luma(float4 pos : SV_Position) : SV_Target
{
    float3 rgb = src.Load(int3(pos.xy, 0)).rgb;
    return round(64.0 + 876.0 * dot(rgb, kLuma)) * kCode;
}

float2 ps_chroma(float4 pos : SV_Position) : SV_Target
{
    int2 p = int2(pos.xy) * 2;
    float3 rgb = (src.Load(int3(p, 0)).rgb + src.Load(int3(p + int2(1, 0), 0)).rgb +
                  src.Load(int3(p + int2(0, 1), 0)).rgb + src.Load(int3(p + int2(1, 1), 0)).rgb) * 0.25;
    float y = dot(rgb, kLuma);
    float2 c = float2((rgb.b - y) / 1.8814, (rgb.r - y) / 1.4746);
    return round(512.0 + 896.0 * c) * kCode;
}
)hlsl";

template <class T>
void drop(T*& p) noexcept
{
    if (p) {
        p->Release();
        p = nullptr;
    }
}

// Releases the NGX feature and every Direct3D object, then the converter. Safe on partially built converters.
void release_hdr(rtxenh_hdr* h) noexcept
{
    drop(h->raster);
    drop(h->ps_chroma);
    drop(h->ps_luma);
    drop(h->vs);
    drop(h->rtv_chroma);
    drop(h->rtv_luma);
    drop(h->srv_hdr);
    drop(h->view_sdr);
    drop(h->view_nv12);
    drop(h->proc_in);
    drop(h->enumerator);
    if (h->feature) {
        NVSDK_NGX_D3D11_ReleaseFeature(h->feature);
        h->feature = nullptr;
    }
    drop(h->stage_out);
    drop(h->tex_p010);
    drop(h->tex_hdr);
    drop(h->tex_sdr);
    drop(h->tex_nv12);
    drop(h->stage_in);
    delete h;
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

rtxenh_status device_failure(HRESULT hr, const char* what)
{
    set_error(RTXENH_ERR_DEVICE, "No se pudo crear %s de la conversión a HDR (HRESULT 0x%08lX).",
              what, static_cast<unsigned long>(hr));
    return RTXENH_ERR_DEVICE;
}

// Sizes, format, pointer and stride of one frame. `sample_bytes` is 1 for NV12 and 2 for P010.
rtxenh_status check_frame(const rtxenh_frame& f, int32_t format, uint32_t sample_bytes,
                          uint32_t width, uint32_t height, const char* which, const char* format_name)
{
    if (f.format != format) {
        set_error(RTXENH_ERR_INVALID_ARG, "El fotograma de %s de la conversión a HDR debe ser %s.", which, format_name);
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
    if (static_cast<uint64_t>(f.stride) < static_cast<uint64_t>(width) * sample_bytes) {
        set_error(RTXENH_ERR_INVALID_ARG, "El stride de %s (%u) es menor que el ancho en bytes (%u).",
                  which, static_cast<unsigned>(f.stride), static_cast<unsigned>(width * sample_bytes));
        return RTXENH_ERR_INVALID_ARG;
    }
    return RTXENH_OK;
}

// Compiles one entry point of kShaderSource. The caller releases *out_code.
rtxenh_status compile(const char* entry, const char* target, ID3DBlob** out_code)
{
    ID3DBlob* errors = nullptr;
    const HRESULT hr = D3DCompile(kShaderSource, sizeof(kShaderSource) - 1, "hdr", nullptr, nullptr, entry, target,
                                  D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, out_code, &errors);
    if (FAILED(hr)) {
        const char* text = errors ? static_cast<const char*>(errors->GetBufferPointer()) : "sin detalle";
        set_error(RTXENH_ERR_INTERNAL, "No se pudo compilar el sombreador %s de la conversión a HDR (HRESULT 0x%08lX): %s",
                  entry, static_cast<unsigned long>(hr), text);
        if (errors) errors->Release();
        return RTXENH_ERR_INTERNAL;
    }
    if (errors) errors->Release();
    return RTXENH_OK;
}

rtxenh_status create_shaders(rtxenh_hdr* h)
{
    ID3D11Device* device = h->session->device;
    ID3DBlob* code = nullptr;

    rtxenh_status st = compile("vs_main", "vs_5_0", &code);
    if (st != RTXENH_OK) return st;
    HRESULT hr = device->CreateVertexShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &h->vs);
    code->Release();
    if (FAILED(hr)) return device_failure(hr, "el sombreador de vértices");

    st = compile("ps_luma", "ps_5_0", &code);
    if (st != RTXENH_OK) return st;
    hr = device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &h->ps_luma);
    code->Release();
    if (FAILED(hr)) return device_failure(hr, "el sombreador de luminancia");

    st = compile("ps_chroma", "ps_5_0", &code);
    if (st != RTXENH_OK) return st;
    hr = device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &h->ps_chroma);
    code->Release();
    if (FAILED(hr)) return device_failure(hr, "el sombreador de croma");

    D3D11_RASTERIZER_DESC rd = {};
    rd.FillMode = D3D11_FILL_SOLID;
    rd.CullMode = D3D11_CULL_NONE;
    rd.DepthClipEnable = TRUE;
    hr = device->CreateRasterizerState(&rd, &h->raster);
    if (FAILED(hr)) return device_failure(hr, "el estado de rasterizado");
    return RTXENH_OK;
}

// The textures, the video processor of the input, the views and the shaders.
rtxenh_status create_resources(rtxenh_hdr* h)
{
    rtxenh_session* s = h->session;
    ID3D11Device* device = s->device;
    ID3D11VideoDevice* vdev = s->video_device;

    rtxenh_status st = make_processor(vdev, h->width, h->height, &h->enumerator, &h->proc_in);
    if (st != RTXENH_OK) return st;
    if (!format_supported(h->enumerator, DXGI_FORMAT_NV12, D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) ||
        !format_supported(h->enumerator, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT)) {
        set_error(RTXENH_ERR_DEVICE, "El procesador de video no admite la conversión NV12 -> RGBA8 en este dispositivo.");
        return RTXENH_ERR_DEVICE;
    }
    // Automatic processing (denoise, sharpen, ...) would alter the picture; this is a pure colour conversion.
    s->video_context->VideoProcessorSetStreamAutoProcessingMode(h->proc_in, 0, FALSE);

    D3D11_TEXTURE2D_DESC td = {};
    td.Width = h->width;
    td.Height = h->height;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.SampleDesc.Count = 1;

    td.Format = DXGI_FORMAT_NV12;
    td.Usage = D3D11_USAGE_STAGING;
    td.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    HRESULT hr = device->CreateTexture2D(&td, nullptr, &h->stage_in);
    if (FAILED(hr)) return texture_failure(hr, "subida NV12");

    td.Usage = D3D11_USAGE_DEFAULT;
    td.CPUAccessFlags = 0;
    td.BindFlags = D3D11_BIND_DECODER | D3D11_BIND_SHADER_RESOURCE;  // DECODER: video processor input surface
    hr = device->CreateTexture2D(&td, nullptr, &h->tex_nv12);
    if (FAILED(hr)) return texture_failure(hr, "entrada NV12");

    td.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
    hr = device->CreateTexture2D(&td, nullptr, &h->tex_sdr);
    if (FAILED(hr)) return texture_failure(hr, "entrada SDR");

    // NGX writes its output through an unordered-access view; the shaders then read the same texture.
    td.Format = DXGI_FORMAT_R10G10B10A2_UNORM;
    td.BindFlags = D3D11_BIND_UNORDERED_ACCESS | D3D11_BIND_SHADER_RESOURCE;
    hr = device->CreateTexture2D(&td, nullptr, &h->tex_hdr);
    if (FAILED(hr)) return texture_failure(hr, "salida HDR");

    td.Format = DXGI_FORMAT_P010;
    td.BindFlags = D3D11_BIND_RENDER_TARGET;
    hr = device->CreateTexture2D(&td, nullptr, &h->tex_p010);
    if (FAILED(hr)) return texture_failure(hr, "salida P010");

    td.Usage = D3D11_USAGE_STAGING;
    td.BindFlags = 0;
    td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    hr = device->CreateTexture2D(&td, nullptr, &h->stage_out);
    if (FAILED(hr)) return texture_failure(hr, "lectura P010");

    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv = {};
    iv.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    hr = vdev->CreateVideoProcessorInputView(h->tex_nv12, h->enumerator, &iv, &h->view_nv12);
    if (FAILED(hr)) return device_failure(hr, "la vista de entrada NV12");
    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov = {};
    ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    hr = vdev->CreateVideoProcessorOutputView(h->tex_sdr, h->enumerator, &ov, &h->view_sdr);
    if (FAILED(hr)) return device_failure(hr, "la vista de salida SDR");

    hr = device->CreateShaderResourceView(h->tex_hdr, nullptr, &h->srv_hdr);
    if (FAILED(hr)) return device_failure(hr, "la vista de lectura HDR");

    // A view of a P010 texture selects a plane by its format: R16 is the luma plane, R16G16 the chroma plane.
    D3D11_RENDER_TARGET_VIEW_DESC rv = {};
    rv.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
    rv.Format = DXGI_FORMAT_R16_UNORM;
    hr = device->CreateRenderTargetView(h->tex_p010, &rv, &h->rtv_luma);
    if (FAILED(hr)) return device_failure(hr, "la vista del plano de luminancia");
    rv.Format = DXGI_FORMAT_R16G16_UNORM;
    hr = device->CreateRenderTargetView(h->tex_p010, &rv, &h->rtv_chroma);
    if (FAILED(hr)) return device_failure(hr, "la vista del plano de croma");

    return create_shaders(h);
}

// Draws one plane of the P010 texture from tex_hdr. Leaves nothing of ours bound: NGX writes tex_hdr again next frame.
void draw_plane(ID3D11DeviceContext* ctx, ID3D11RenderTargetView* target, ID3D11PixelShader* shader,
                uint32_t width, uint32_t height)
{
    D3D11_VIEWPORT vp = {};
    vp.Width = static_cast<float>(width);
    vp.Height = static_cast<float>(height);
    vp.MaxDepth = 1.0f;
    ctx->OMSetRenderTargets(1, &target, nullptr);
    ctx->RSSetViewports(1, &vp);
    ctx->PSSetShader(shader, nullptr, 0);
    ctx->Draw(3, 0);
}

void convert_to_p010(ID3D11DeviceContext* ctx, rtxenh_hdr* h)
{
    // The context is shared with NGX and the video processor, which leave their own state behind: set all we use.
    ctx->ClearState();
    ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ctx->VSSetShader(h->vs, nullptr, 0);
    ctx->RSSetState(h->raster);
    ctx->PSSetShaderResources(0, 1, &h->srv_hdr);
    draw_plane(ctx, h->rtv_luma, h->ps_luma, h->width, h->height);
    draw_plane(ctx, h->rtv_chroma, h->ps_chroma, h->width / 2, h->height / 2);
    ctx->ClearState();
}

}  // namespace

extern "C" {

RTXENH_API rtxenh_status rtxenh_hdr_query(rtxenh_session* session, int32_t* out_available,
                                          uint32_t* out_min_driver_major, uint32_t* out_min_driver_minor)
{
    return guarded([&]() -> rtxenh_status {
        if (!session) {
            set_error(RTXENH_ERR_INVALID_ARG, "Sesión nula en rtxenh_hdr_query.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (out_available) *out_available = session->hdr_available ? 1 : 0;
        if (out_min_driver_major) *out_min_driver_major = session->hdr_min_driver_major;
        if (out_min_driver_minor) *out_min_driver_minor = session->hdr_min_driver_minor;
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_hdr_create(rtxenh_session* session, uint32_t width, uint32_t height,
                                           rtxenh_hdr** out_hdr)
{
    return guarded([&]() -> rtxenh_status {
        if (!out_hdr) {
            set_error(RTXENH_ERR_INVALID_ARG, "Falta el puntero de salida de rtxenh_hdr_create.");
            return RTXENH_ERR_INVALID_ARG;
        }
        *out_hdr = nullptr;
        if (!session) {
            set_error(RTXENH_ERR_INVALID_ARG, "Sesión nula en rtxenh_hdr_create.");
            return RTXENH_ERR_INVALID_ARG;
        }
        const uint32_t max_dim = rtxenh_core::kMaxDimension;
        if (width == 0 || height == 0 || width > max_dim || height > max_dim) {
            set_error(RTXENH_ERR_INVALID_ARG, "Dimensiones fuera de rango: cada lado debe estar entre 1 y %u.",
                      static_cast<unsigned>(max_dim));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (width % 2u != 0 || height % 2u != 0) {
            set_error(RTXENH_ERR_INVALID_ARG, "La conversión a HDR requiere ancho y alto pares; se pidió %ux%u.",
                      static_cast<unsigned>(width), static_cast<unsigned>(height));
            return RTXENH_ERR_INVALID_ARG;
        }
        if (!session->hdr_available || !session->ngx_initialized || !session->ngx_params) {
            set_error(RTXENH_ERR_HDR_UNAVAILABLE,
                      "La conversión a HDR (RTX Video HDR) no está disponible en esta GPU o con este controlador.");
            return RTXENH_ERR_HDR_UNAVAILABLE;
        }
        if (!session->video_device || !session->video_context) {
            set_error(RTXENH_ERR_DEVICE,
                      "El dispositivo Direct3D 11 no ofrece el procesador de video (ID3D11VideoDevice); no se puede convertir a HDR.");
            return RTXENH_ERR_DEVICE;
        }

        std::unique_ptr<rtxenh_hdr, void (*)(rtxenh_hdr*)> h(new rtxenh_hdr(), &release_hdr);
        h->session = session;
        h->width = width;
        h->height = height;

        NVSDK_NGX_Feature_Create_Params create_params = {};
        NVSDK_NGX_Result ngx = NVSDK_NGX_Result_Fail;
        {
            MultithreadLock lock(session->multithread);
            ngx = NGX_D3D11_CREATE_TRUEHDR_EXT(session->context, &h->feature, session->ngx_params, &create_params);
        }
        if (NVSDK_NGX_FAILED(ngx)) {
            int needs_update = 0;
            session->ngx_params->Get(NVSDK_NGX_Parameter_TrueHDR_NeedsUpdatedDriver, &needs_update);
            if (ngx == NVSDK_NGX_Result_FAIL_OutOfDate || needs_update != 0) {
                set_error(RTXENH_ERR_DRIVER_TOO_OLD,
                          "El controlador NVIDIA es demasiado antiguo para la conversión a HDR (NGX 0x%08lX). Actualícelo.",
                          static_cast<unsigned long>(ngx));
                return RTXENH_ERR_DRIVER_TOO_OLD;
            }
            set_error(RTXENH_ERR_HDR_UNAVAILABLE, "No se pudo crear la función de conversión a HDR (NGX 0x%08lX).",
                      static_cast<unsigned long>(ngx));
            return RTXENH_ERR_HDR_UNAVAILABLE;
        }

        const rtxenh_status st = create_resources(h.get());
        if (st != RTXENH_OK) return st;

        *out_hdr = h.release();
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_hdr_set_colorspace(rtxenh_hdr* hdr, int32_t matrix, int32_t full_range)
{
    return guarded([&]() -> rtxenh_status {
        if (!hdr) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_hdr_set_colorspace.");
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
        hdr->matrix = matrix;
        hdr->full_range = full_range == 1;
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_hdr_set_settings(rtxenh_hdr* hdr, uint32_t contrast, uint32_t saturation,
                                                 uint32_t middle_gray, uint32_t max_luminance)
{
    return guarded([&]() -> rtxenh_status {
        if (!hdr) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_hdr_set_settings.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (contrast > 200 || saturation > 200) {
            set_error(RTXENH_ERR_INVALID_ARG, "El contraste y la saturación de HDR deben estar entre 0 y 200.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (middle_gray < 10 || middle_gray > 100) {
            set_error(RTXENH_ERR_INVALID_ARG, "El gris medio de HDR debe estar entre 10 y 100.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (max_luminance < 400 || max_luminance > 2000) {
            set_error(RTXENH_ERR_INVALID_ARG, "El brillo máximo de HDR debe estar entre 400 y 2000 nits.");
            return RTXENH_ERR_INVALID_ARG;
        }
        hdr->contrast = contrast;
        hdr->saturation = saturation;
        hdr->middle_gray = middle_gray;
        hdr->max_luminance = max_luminance;
        return RTXENH_OK;
    });
}

RTXENH_API rtxenh_status rtxenh_hdr_process(rtxenh_hdr* hdr, const rtxenh_frame* in_frame, rtxenh_frame* out_frame)
{
    return guarded([&]() -> rtxenh_status {
        if (!hdr || !in_frame || !out_frame) {
            set_error(RTXENH_ERR_INVALID_ARG, "Argumento nulo en rtxenh_hdr_process.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (in_frame->struct_size != sizeof(rtxenh_frame) || out_frame->struct_size != sizeof(rtxenh_frame)) {
            set_error(RTXENH_ERR_INVALID_ARG, "struct_size de rtxenh_frame incorrecto.");
            return RTXENH_ERR_INVALID_ARG;
        }
        if (in_frame->mem != RTXENH_MEM_CPU || out_frame->mem != RTXENH_MEM_CPU) {
            set_error(RTXENH_ERR_NOT_IMPLEMENTED, "La conversión a HDR solo admite fotogramas en memoria de CPU.");
            return RTXENH_ERR_NOT_IMPLEMENTED;
        }
        rtxenh_status st = check_frame(*in_frame, RTXENH_FMT_NV12, 1, hdr->width, hdr->height, "entrada", "NV12");
        if (st != RTXENH_OK) return st;
        st = check_frame(*out_frame, RTXENH_FMT_P010, 2, hdr->width, hdr->height, "salida", "P010");
        if (st != RTXENH_OK) return st;

        rtxenh_session* s = hdr->session;
        ID3D11DeviceContext* ctx = s->context;
        ID3D11VideoContext1* vctx = s->video_context;
        const uint32_t w = hdr->width;
        const uint32_t h = hdr->height;

        MultithreadLock lock(s->multithread);

        // 1. Upload the NV12 frame: Y rows, then the UV rows starting at RowPitch * height.
        D3D11_MAPPED_SUBRESOURCE m = {};
        HRESULT hr = ctx->Map(hdr->stage_in, 0, D3D11_MAP_WRITE, 0, &m);
        if (FAILED(hr)) {
            set_error(RTXENH_ERR_DEVICE, "No se pudo preparar la subida NV12 a la GPU (HRESULT 0x%08lX).",
                      static_cast<unsigned long>(hr));
            return RTXENH_ERR_DEVICE;
        }
        {
            const uint8_t* src = static_cast<const uint8_t*>(in_frame->data);
            uint8_t* dst = static_cast<uint8_t*>(m.pData);
            for (uint32_t y = 0; y < h; ++y) {
                std::memcpy(dst + size_t(y) * m.RowPitch, src + size_t(y) * in_frame->stride, w);
            }
            const uint8_t* src_uv = src + size_t(in_frame->stride) * h;
            uint8_t* dst_uv = dst + size_t(m.RowPitch) * h;
            for (uint32_t y = 0; y < h / 2; ++y) {
                std::memcpy(dst_uv + size_t(y) * m.RowPitch, src_uv + size_t(y) * in_frame->stride, w);
            }
        }
        ctx->Unmap(hdr->stage_in, 0);
        ctx->CopyResource(hdr->tex_nv12, hdr->stage_in);

        // 2. NV12 -> RGBA8, SDR.
        NV12Colour colour;
        colour.bt601 = hdr->matrix == RTXENH_MATRIX_BT601;
        colour.full_range = hdr->full_range;
        set_colour(vctx, hdr->proc_in, ycbcr_space(colour), DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
        st = blt(vctx, hdr->proc_in, hdr->view_nv12, hdr->view_sdr);
        if (st != RTXENH_OK) return st;

        // 3. TrueHDR: SDR RGBA8 -> HDR10 RGB (PQ, BT.2020) in 10 bits. The rectangles are left, top, right, bottom.
        NVSDK_NGX_D3D11_TRUEHDR_Eval_Params eval = {};
        eval.pInput = hdr->tex_sdr;
        eval.pOutput = hdr->tex_hdr;
        eval.InputSubrectTL.X = 0;
        eval.InputSubrectTL.Y = 0;
        eval.InputSubrectBR.Width = w;
        eval.InputSubrectBR.Height = h;
        eval.OutputSubrectTL.X = 0;
        eval.OutputSubrectTL.Y = 0;
        eval.OutputSubrectBR.Width = w;
        eval.OutputSubrectBR.Height = h;
        eval.Contrast = hdr->contrast;
        eval.Saturation = hdr->saturation;
        eval.MiddleGray = hdr->middle_gray;
        eval.MaxLuminance = hdr->max_luminance;
        const NVSDK_NGX_Result ngx = NGX_D3D11_EVALUATE_TRUEHDR_EXT(ctx, hdr->feature, s->ngx_params, &eval);
        if (NVSDK_NGX_FAILED(ngx)) {
            set_error(RTXENH_ERR_INTERNAL, "Fallo al convertir a HDR (NGX 0x%08lX).", static_cast<unsigned long>(ngx));
            return RTXENH_ERR_INTERNAL;
        }

        // 4. HDR10 RGB -> P010 with our shaders.
        convert_to_p010(ctx, hdr);

        // 5. Read the P010 frame back. Map blocks until the GPU has finished the copy.
        ctx->CopyResource(hdr->stage_out, hdr->tex_p010);
        hr = ctx->Map(hdr->stage_out, 0, D3D11_MAP_READ, 0, &m);
        if (FAILED(hr)) {
            set_error(RTXENH_ERR_DEVICE, "No se pudo leer la imagen HDR de la GPU (HRESULT 0x%08lX).",
                      static_cast<unsigned long>(hr));
            return RTXENH_ERR_DEVICE;
        }
        {
            const size_t row_bytes = size_t(w) * 2u;
            const uint8_t* src = static_cast<const uint8_t*>(m.pData);
            uint8_t* dst = static_cast<uint8_t*>(out_frame->data);
            for (uint32_t y = 0; y < h; ++y) {
                std::memcpy(dst + size_t(y) * out_frame->stride, src + size_t(y) * m.RowPitch, row_bytes);
            }
            const uint8_t* src_uv = src + size_t(m.RowPitch) * h;
            uint8_t* dst_uv = dst + size_t(out_frame->stride) * h;
            for (uint32_t y = 0; y < h / 2; ++y) {
                std::memcpy(dst_uv + size_t(y) * out_frame->stride, src_uv + size_t(y) * m.RowPitch, row_bytes);
            }
        }
        ctx->Unmap(hdr->stage_out, 0);
        return RTXENH_OK;
    });
}

RTXENH_API void rtxenh_hdr_destroy(rtxenh_hdr* hdr)
{
    clear_error();
    if (hdr) {
        release_hdr(hdr);
    }
}

}  // extern "C"
