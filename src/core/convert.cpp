// convert.cpp - NV12 <-> RGBA8 colour conversion with the Direct3D 11 video processor (see convert.h).

#include "convert.h"

#include "error.h"

#include <cstring>

using gpuenh_core::set_error;

namespace gpuenh_core {

// The helpers below are shared by vsr.cpp, fruc.cpp and hdr.cpp (declared in convert.h).

// YCbCr colour space of an NV12 buffer for the given matrix and range.
DXGI_COLOR_SPACE_TYPE ycbcr_space(NV12Colour c)
{
    if (c.bt601) {
        return c.full_range ? DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P601 : DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P601;
    }
    return c.full_range ? DXGI_COLOR_SPACE_YCBCR_FULL_G22_LEFT_P709 : DXGI_COLOR_SPACE_YCBCR_STUDIO_G22_LEFT_P709;
}

// Enumerator and processor for one conversion; input and output sizes are equal (pure colour conversion).
gpuenh_status make_processor(ID3D11VideoDevice* vdev, uint32_t w, uint32_t h,
                             ID3D11VideoProcessorEnumerator** out_enum, ID3D11VideoProcessor** out_proc)
{
    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc = {};
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputFrameRate.Numerator = 30;
    desc.InputFrameRate.Denominator = 1;
    desc.InputWidth = w;
    desc.InputHeight = h;
    desc.OutputFrameRate.Numerator = 30;
    desc.OutputFrameRate.Denominator = 1;
    desc.OutputWidth = w;
    desc.OutputHeight = h;
    desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    HRESULT hr = vdev->CreateVideoProcessorEnumerator(&desc, out_enum);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear el enumerador del procesador de video (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return GPUENH_ERR_DEVICE;
    }
    hr = vdev->CreateVideoProcessor(*out_enum, 0, out_proc);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear el procesador de video (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return GPUENH_ERR_DEVICE;
    }
    return GPUENH_OK;
}

bool format_supported(ID3D11VideoProcessorEnumerator* e, DXGI_FORMAT format, UINT capability)
{
    UINT flags = 0;
    if (FAILED(e->CheckVideoProcessorFormat(format, &flags))) {
        return false;
    }
    return (flags & capability) != 0;
}

// One blit: stream 0 from `in` to `out`, no scaling, automatic processing already disabled.
gpuenh_status blt(ID3D11VideoContext1* vctx, ID3D11VideoProcessor* proc,
                  ID3D11VideoProcessorInputView* in, ID3D11VideoProcessorOutputView* out)
{
    D3D11_VIDEO_PROCESSOR_STREAM stream = {};
    stream.Enable = TRUE;
    stream.pInputSurface = in;
    const HRESULT hr = vctx->VideoProcessorBlt(proc, out, 0, 1, &stream);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "El procesador de video no pudo convertir el color (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return GPUENH_ERR_DEVICE;
    }
    return GPUENH_OK;
}

void set_colour(ID3D11VideoContext1* vctx, ID3D11VideoProcessor* proc,
                DXGI_COLOR_SPACE_TYPE stream_space, DXGI_COLOR_SPACE_TYPE output_space)
{
    vctx->VideoProcessorSetStreamColorSpace1(proc, 0, stream_space);
    vctx->VideoProcessorSetOutputColorSpace1(proc, output_space);
}

// Frame checks, same rules for every frame that goes through a conversion or a processing call.
gpuenh_status check_frame(const gpuenh_frame& f, uint32_t width, uint32_t height, const char* which)
{
    if (f.format != GPUENH_FMT_RGBA8 && f.format != GPUENH_FMT_NV12) {
        set_error(GPUENH_ERR_INVALID_ARG, "Formato de %s no soportado: solo RGBA8 y NV12.", which);
        return GPUENH_ERR_INVALID_ARG;
    }
    if (f.width != width || f.height != height) {
        set_error(GPUENH_ERR_INVALID_ARG,
                  "Las dimensiones de %s (%ux%u) no coinciden con las de creación (%ux%u).",
                  which, static_cast<unsigned>(f.width), static_cast<unsigned>(f.height),
                  static_cast<unsigned>(width), static_cast<unsigned>(height));
        return GPUENH_ERR_INVALID_ARG;
    }
    if (f.data == nullptr) {
        set_error(GPUENH_ERR_INVALID_ARG, "El puntero de datos de %s es nulo.", which);
        return GPUENH_ERR_INVALID_ARG;
    }
    if (f.format == GPUENH_FMT_NV12) {
        if (f.width % 2u != 0 || f.height % 2u != 0) {
            set_error(GPUENH_ERR_INVALID_ARG, "NV12 requiere ancho y alto pares; %s es de %ux%u.",
                      which, static_cast<unsigned>(f.width), static_cast<unsigned>(f.height));
            return GPUENH_ERR_INVALID_ARG;
        }
        if (f.stride < f.width) {
            set_error(GPUENH_ERR_INVALID_ARG, "El stride NV12 de %s (%u) es menor que el ancho.",
                      which, static_cast<unsigned>(f.stride));
            return GPUENH_ERR_INVALID_ARG;
        }
        return GPUENH_OK;
    }
    if (static_cast<uint64_t>(f.stride) < static_cast<uint64_t>(f.width) * 4u) {
        set_error(GPUENH_ERR_INVALID_ARG, "El stride de %s (%u) es menor que width * 4.",
                  which, static_cast<unsigned>(f.stride));
        return GPUENH_ERR_INVALID_ARG;
    }
    return GPUENH_OK;
}

gpuenh_status check_colour_space(int32_t matrix, int32_t full_range)
{
    if (matrix != GPUENH_MATRIX_BT709 && matrix != GPUENH_MATRIX_BT601) {
        set_error(GPUENH_ERR_INVALID_ARG, "Matriz de color no válida (%d): use BT.709 o BT.601.", static_cast<int>(matrix));
        return GPUENH_ERR_INVALID_ARG;
    }
    if (full_range != 0 && full_range != 1) {
        set_error(GPUENH_ERR_INVALID_ARG, "El rango de color debe ser 0 (limitado) o 1 (completo), no %d.",
                  static_cast<int>(full_range));
        return GPUENH_ERR_INVALID_ARG;
    }
    return GPUENH_OK;
}

gpuenh_status texture_failure(HRESULT hr, const char* what)
{
    if (hr == E_OUTOFMEMORY) {
        set_error(GPUENH_ERR_OUT_OF_MEMORY, "Memoria insuficiente al crear la textura de %s.", what);
        return GPUENH_ERR_OUT_OF_MEMORY;
    }
    set_error(GPUENH_ERR_DEVICE, "No se pudo crear la textura de %s (HRESULT 0x%08lX).",
              what, static_cast<unsigned long>(hr));
    return GPUENH_ERR_DEVICE;
}

gpuenh_status upload_nv12(ID3D11DeviceContext* ctx, ID3D11Texture2D* staging, ID3D11Texture2D* target,
                          const uint8_t* data, uint32_t stride, uint32_t w, uint32_t h)
{
    // Y rows, then the UV rows starting at RowPitch * height.
    D3D11_MAPPED_SUBRESOURCE m = {};
    const HRESULT hr = ctx->Map(staging, 0, D3D11_MAP_WRITE, 0, &m);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo preparar la subida NV12 a la GPU (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return GPUENH_ERR_DEVICE;
    }
    uint8_t* dst = static_cast<uint8_t*>(m.pData);
    for (uint32_t y = 0; y < h; ++y) {
        std::memcpy(dst + size_t(y) * m.RowPitch, data + size_t(y) * stride, size_t(w));
    }
    uint8_t* dst_uv = dst + size_t(m.RowPitch) * h;
    const uint8_t* src_uv = data + size_t(stride) * h;
    for (uint32_t y = 0; y < h / 2; ++y) {
        std::memcpy(dst_uv + size_t(y) * m.RowPitch, src_uv + size_t(y) * stride, size_t(w));
    }
    ctx->Unmap(staging, 0);
    ctx->CopyResource(target, staging);
    return GPUENH_OK;
}

ColorConverter::~ColorConverter()
{
    release();
}

void ColorConverter::release() noexcept
{
    auto drop = [](auto*& p) noexcept {
        if (p) {
            p->Release();
            p = nullptr;
        }
    };
    drop(view_nv12_out_);
    drop(view_rgba_out_);
    drop(view_rgba_in_);
    drop(view_nv12_in_);
    drop(proc_out_);
    drop(proc_in_);
    drop(enum_out_);
    drop(enum_in_);
    drop(stage_out_);
    drop(stage_in_);
    drop(tex_nv12_out_);
    drop(tex_nv12_in_);
    session_ = nullptr;
    ctx_ = nullptr;
    vctx_ = nullptr;
    rgba_in_ = nullptr;
    rgba_out_ = nullptr;
}

gpuenh_status ColorConverter::init(gpuenh_session* s, uint32_t in_w, uint32_t in_h,
                                   uint32_t out_w, uint32_t out_h,
                                   ID3D11Texture2D* rgba_in, ID3D11Texture2D* rgba_out)
{
    release();
    if (!s->video_device || !s->video_context) {
        set_error(GPUENH_ERR_DEVICE,
                  "El dispositivo Direct3D 11 no ofrece el procesador de video (ID3D11VideoDevice); no se puede convertir NV12.");
        return GPUENH_ERR_DEVICE;
    }
    session_ = s;
    ctx_ = s->context;
    vctx_ = s->video_context;
    in_w_ = in_w;
    in_h_ = in_h;
    out_w_ = out_w;
    out_h_ = out_h;
    rgba_in_ = rgba_in;
    rgba_out_ = rgba_out;

    ID3D11Device* device = s->device;
    ID3D11VideoDevice* vdev = s->video_device;
    HRESULT hr = S_OK;
    gpuenh_status st = make_processor(vdev, in_w, in_h, &enum_in_, &proc_in_);
    if (st == GPUENH_OK) {
        st = make_processor(vdev, out_w, out_h, &enum_out_, &proc_out_);
    }
    if (st != GPUENH_OK) {
        release();
        return st;
    }

    if (!format_supported(enum_in_, DXGI_FORMAT_NV12, D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) ||
        !format_supported(enum_in_, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) ||
        !format_supported(enum_out_, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) ||
        !format_supported(enum_out_, DXGI_FORMAT_NV12, D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT)) {
        set_error(GPUENH_ERR_DEVICE, "El procesador de video no admite la conversión NV12 <-> RGBA8 en este dispositivo.");
        release();
        return GPUENH_ERR_DEVICE;
    }

    // Automatic processing (denoise, sharpen, ...) would alter the picture; the colour conversion must be exact.
    vctx_->VideoProcessorSetStreamAutoProcessingMode(proc_in_, 0, FALSE);
    vctx_->VideoProcessorSetStreamAutoProcessingMode(proc_out_, 0, FALSE);

    D3D11_TEXTURE2D_DESC td = {};
    td.Width = in_w;
    td.Height = in_h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_NV12;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_DECODER | D3D11_BIND_SHADER_RESOURCE;  // DECODER: video processor input surface
    hr = device->CreateTexture2D(&td, nullptr, &tex_nv12_in_);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear la textura NV12 de entrada (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        release();
        return GPUENH_ERR_DEVICE;
    }

    td.Width = out_w;
    td.Height = out_h;
    td.BindFlags = D3D11_BIND_RENDER_TARGET;
    hr = device->CreateTexture2D(&td, nullptr, &tex_nv12_out_);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear la textura NV12 de salida (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        release();
        return GPUENH_ERR_DEVICE;
    }

    td.Width = in_w;
    td.Height = in_h;
    td.Usage = D3D11_USAGE_STAGING;
    td.BindFlags = 0;
    td.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    hr = device->CreateTexture2D(&td, nullptr, &stage_in_);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear la textura de subida NV12 (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        release();
        return GPUENH_ERR_DEVICE;
    }

    td.Width = out_w;
    td.Height = out_h;
    td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    hr = device->CreateTexture2D(&td, nullptr, &stage_out_);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear la textura de lectura NV12 (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        release();
        return GPUENH_ERR_DEVICE;
    }

    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv = {};
    iv.FourCC = 0;
    iv.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    iv.Texture2D.MipSlice = 0;
    iv.Texture2D.ArraySlice = 0;
    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov = {};
    ov.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    ov.Texture2D.MipSlice = 0;

    const char* failed_view = nullptr;
    hr = vdev->CreateVideoProcessorInputView(tex_nv12_in_, enum_in_, &iv, &view_nv12_in_);
    if (FAILED(hr)) failed_view = "entrada NV12";
    if (!failed_view) {
        hr = vdev->CreateVideoProcessorOutputView(rgba_in_, enum_in_, &ov, &view_rgba_in_);
        if (FAILED(hr)) failed_view = "salida RGBA de entrada";
    }
    if (!failed_view) {
        hr = vdev->CreateVideoProcessorInputView(rgba_out_, enum_out_, &iv, &view_rgba_out_);
        if (FAILED(hr)) failed_view = "entrada RGBA de salida";
    }
    if (!failed_view) {
        hr = vdev->CreateVideoProcessorOutputView(tex_nv12_out_, enum_out_, &ov, &view_nv12_out_);
        if (FAILED(hr)) failed_view = "salida NV12";
    }
    if (failed_view) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo crear la vista del procesador de video (%s, HRESULT 0x%08lX).",
                  failed_view, static_cast<unsigned long>(hr));
        release();
        return GPUENH_ERR_DEVICE;
    }
    return GPUENH_OK;
}

gpuenh_status ColorConverter::nv12_to_rgba(const uint8_t* data, uint32_t stride, NV12Colour colour)
{
    gpuenh_status st = upload_nv12(ctx_, stage_in_, tex_nv12_in_, data, stride, in_w_, in_h_);
    if (st != GPUENH_OK) {
        return st;
    }

    set_colour(vctx_, proc_in_, ycbcr_space(colour), DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709);
    return blt(vctx_, proc_in_, view_nv12_in_, view_rgba_in_);
}

gpuenh_status ColorConverter::rgba_to_nv12(uint8_t* data, uint32_t stride, NV12Colour colour)
{
    set_colour(vctx_, proc_out_, DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709, ycbcr_space(colour));
    gpuenh_status st = blt(vctx_, proc_out_, view_rgba_out_, view_nv12_out_);
    if (st != GPUENH_OK) {
        return st;
    }
    ctx_->CopyResource(stage_out_, tex_nv12_out_);

    // Map blocks until the GPU has finished the copy.
    D3D11_MAPPED_SUBRESOURCE m = {};
    const HRESULT hr = ctx_->Map(stage_out_, 0, D3D11_MAP_READ, 0, &m);
    if (FAILED(hr)) {
        set_error(GPUENH_ERR_DEVICE, "No se pudo leer la imagen NV12 de la GPU (HRESULT 0x%08lX).",
                  static_cast<unsigned long>(hr));
        return GPUENH_ERR_DEVICE;
    }
    const size_t w = out_w_;
    const uint8_t* src = static_cast<const uint8_t*>(m.pData);
    for (uint32_t y = 0; y < out_h_; ++y) {
        std::memcpy(data + size_t(y) * stride, src + size_t(y) * m.RowPitch, w);
    }
    const uint8_t* src_uv = src + size_t(m.RowPitch) * out_h_;
    uint8_t* dst_uv = data + size_t(stride) * out_h_;
    for (uint32_t y = 0; y < out_h_ / 2; ++y) {
        std::memcpy(dst_uv + size_t(y) * stride, src_uv + size_t(y) * m.RowPitch, w);
    }
    ctx_->Unmap(stage_out_, 0);
    return GPUENH_OK;
}

}  // namespace gpuenh_core
