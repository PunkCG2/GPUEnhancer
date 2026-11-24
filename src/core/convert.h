// convert.h - NV12 <-> RGBA8 colour conversion on the GPU with the Direct3D 11 video processor.
#ifndef RTXENH_CORE_CONVERT_H
#define RTXENH_CORE_CONVERT_H

#include "rtxenh.h"
#include "session.h"

#include <d3d11.h>
#include <d3d11_1.h>

#include <cstdint>

namespace rtxenh_core {

// Colour interpretation of the NV12 side of a conversion.
struct NV12Colour {
    bool bt601 = false;       // false: BT.709
    bool full_range = false;  // false: limited (studio) range
};

// Building blocks of a colour conversion with the video processor, shared by ColorConverter and the HDR converter.

// YCbCr colour space of an NV12 buffer for the given matrix and range.
DXGI_COLOR_SPACE_TYPE ycbcr_space(NV12Colour c);

// Enumerator and processor for one conversion; input and output sizes are equal (pure colour conversion).
rtxenh_status make_processor(ID3D11VideoDevice* vdev, uint32_t w, uint32_t h,
                             ID3D11VideoProcessorEnumerator** out_enum, ID3D11VideoProcessor** out_proc);

// True when the enumerator's processor takes `format` as input or gives it as output (D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_*).
bool format_supported(ID3D11VideoProcessorEnumerator* e, DXGI_FORMAT format, UINT capability);

// One blit: stream 0 from `in` to `out`, no scaling.
rtxenh_status blt(ID3D11VideoContext1* vctx, ID3D11VideoProcessor* proc,
                  ID3D11VideoProcessorInputView* in, ID3D11VideoProcessorOutputView* out);

// Colour spaces of the stream (input) and of the output of a processor.
void set_colour(ID3D11VideoContext1* vctx, ID3D11VideoProcessor* proc,
                DXGI_COLOR_SPACE_TYPE stream_space, DXGI_COLOR_SPACE_TYPE output_space);

// Frame checks shared by rtxenh_vsr_process and rtxenh_fruc_process: format (RGBA8 or NV12), sizes, data pointer
// and stride. `which` names the frame in messages ("entrada" or "salida"). Memory type is checked by the caller.
rtxenh_status check_frame(const rtxenh_frame& f, uint32_t width, uint32_t height, const char* which);

// Checks the matrix (BT.709 or BT.601) and the range (0 or 1) of a set_colorspace call. The caller stores them.
rtxenh_status check_colour_space(int32_t matrix, int32_t full_range);

// Status and message for a failed CreateTexture2D. `what` names the texture in the message.
rtxenh_status texture_failure(HRESULT hr, const char* what);

// Uploads an NV12 frame of w x h pixels, Y rows then UV rows (stride from `data`), through the staging texture
// into `target`. The staging texture must be D3D11_USAGE_STAGING with CPU write access.
rtxenh_status upload_nv12(ID3D11DeviceContext* ctx, ID3D11Texture2D* staging, ID3D11Texture2D* target,
                          const uint8_t* data, uint32_t stride, uint32_t w, uint32_t h);

// NV12 <-> RGBA8 conversion at fixed sizes, with two video processors:
//   NV12 -> RGBA at the input size, writing into the caller's RGBA input texture;
//   RGBA -> NV12 at the output size, reading the caller's RGBA output texture.
// The RGBA textures belong to the caller (rtxenh_vsr) and must outlive this object.
// Not thread-safe: the caller holds the device's multithread lock around each call.
class ColorConverter {
public:
    ColorConverter() = default;
    ~ColorConverter();
    ColorConverter(const ColorConverter&) = delete;
    ColorConverter& operator=(const ColorConverter&) = delete;

    // rgba_in: RENDER_TARGET | SHADER_RESOURCE, input size. rgba_out: RENDER_TARGET | SHADER_RESOURCE, output size.
    // Sets the error and returns RTXENH_ERR_DEVICE if the device or the video processor cannot do this.
    rtxenh_status init(rtxenh_session* session, uint32_t in_width, uint32_t in_height,
                       uint32_t out_width, uint32_t out_height,
                       ID3D11Texture2D* rgba_in, ID3D11Texture2D* rgba_out);

    // Uploads an NV12 frame (validated by the caller: even sizes, stride >= width) and converts it into rgba_in.
    rtxenh_status nv12_to_rgba(const uint8_t* data, uint32_t stride, NV12Colour colour);

    // Converts rgba_out to NV12 and writes it to data (validated by the caller: stride >= width).
    rtxenh_status rgba_to_nv12(uint8_t* data, uint32_t stride, NV12Colour colour);

private:
    void release() noexcept;

    rtxenh_session* session_ = nullptr;   // not owned
    ID3D11DeviceContext* ctx_ = nullptr;  // not owned (session)
    ID3D11VideoContext1* vctx_ = nullptr; // not owned (session)
    uint32_t in_w_ = 0, in_h_ = 0, out_w_ = 0, out_h_ = 0;
    ID3D11Texture2D* rgba_in_ = nullptr;  // not owned (vsr)
    ID3D11Texture2D* rgba_out_ = nullptr; // not owned (vsr)

    ID3D11VideoProcessorEnumerator* enum_in_ = nullptr;
    ID3D11VideoProcessorEnumerator* enum_out_ = nullptr;
    ID3D11VideoProcessor* proc_in_ = nullptr;   // NV12 -> RGBA
    ID3D11VideoProcessor* proc_out_ = nullptr;  // RGBA -> NV12
    ID3D11VideoProcessorInputView* view_nv12_in_ = nullptr;
    ID3D11VideoProcessorOutputView* view_rgba_in_ = nullptr;
    ID3D11VideoProcessorInputView* view_rgba_out_ = nullptr;
    ID3D11VideoProcessorOutputView* view_nv12_out_ = nullptr;

    ID3D11Texture2D* tex_nv12_in_ = nullptr;   // DEFAULT, SHADER_RESOURCE
    ID3D11Texture2D* tex_nv12_out_ = nullptr;  // DEFAULT, RENDER_TARGET
    ID3D11Texture2D* stage_in_ = nullptr;      // STAGING, CPU write
    ID3D11Texture2D* stage_out_ = nullptr;     // STAGING, CPU read
};

}  // namespace rtxenh_core

#endif
