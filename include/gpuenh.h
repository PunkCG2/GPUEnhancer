#ifndef GPUENH_H
#define GPUENH_H
#include <stdint.h>
#include <wchar.h>

#ifdef GPUENH_EXPORTS
#define GPUENH_API __declspec(dllexport)
#else
#define GPUENH_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define GPUENH_ABI_VERSION 1u

typedef enum gpuenh_status {
    GPUENH_OK = 0,
    GPUENH_ERR_INVALID_ARG = 1,
    GPUENH_ERR_NO_NVIDIA_GPU = 2,
    GPUENH_ERR_DEVICE = 3,
    GPUENH_ERR_MISSING_DLL = 4,
    GPUENH_ERR_DRIVER_TOO_OLD = 5,
    GPUENH_ERR_VSR_UNAVAILABLE = 6,
    GPUENH_ERR_OUT_OF_MEMORY = 7,
    GPUENH_ERR_NOT_IMPLEMENTED = 8,
    GPUENH_ERR_FRUC_UNAVAILABLE = 9,
    GPUENH_ERR_HDR_UNAVAILABLE = 10,
    GPUENH_ERR_INTERNAL = 100
} gpuenh_status;

typedef enum gpuenh_mem { GPUENH_MEM_CPU = 0, GPUENH_MEM_D3D11 = 1 } gpuenh_mem;
/* P010: like NV12 with 16-bit little-endian samples, the 10 significant bits in the high bits. Only the output of
   gpuenh_hdr_process uses it; its stride is in bytes and is >= width * 2. */
typedef enum gpuenh_format { GPUENH_FMT_RGBA8 = 0, GPUENH_FMT_NV12 = 1, GPUENH_FMT_P010 = 2 } gpuenh_format;

typedef struct gpuenh_session gpuenh_session;
typedef struct gpuenh_vsr gpuenh_vsr;

typedef struct gpuenh_frame {
    uint32_t struct_size;   /* sizeof(gpuenh_frame) */
    int32_t  mem;           /* gpuenh_mem */
    int32_t  format;        /* gpuenh_format */
    uint32_t width;
    uint32_t height;
    uint32_t stride;        /* bytes per row; CPU only; >= width * 4 */
    void*    data;          /* CPU: first pixel. D3D11: ID3D11Texture2D* */
    double   timestamp_ms;  /* unused by VSR */
} gpuenh_frame;

typedef struct gpuenh_capabilities {
    uint32_t struct_size;           /* in: sizeof(gpuenh_capabilities) */
    char     gpu_name[128];         /* UTF-8, NUL terminated */
    uint32_t driver_major;          /* 621 for driver 621.14 */
    uint32_t driver_minor;          /* 14 for driver 621.14 */
    int32_t  vsr_available;         /* 0 or 1 */
    int32_t  fruc_available;        /* 0 or 1 */
    uint32_t vsr_min_driver_major;  /* 0 if unknown */
    uint32_t vsr_min_driver_minor;
    uint32_t vsr_quality_min;       /* 1 */
    uint32_t vsr_quality_max;       /* 4 */
    float    vsr_max_scale;         /* 4.0 */
    uint32_t max_dimension;         /* 16384 */
} gpuenh_capabilities;

GPUENH_API uint32_t      gpuenh_abi_version(void);
GPUENH_API const char*   gpuenh_last_error_message(void);

GPUENH_API gpuenh_status gpuenh_session_create(const wchar_t* nvidia_dll_dir, gpuenh_session** out_session);
GPUENH_API void          gpuenh_session_destroy(gpuenh_session* session);
GPUENH_API gpuenh_status gpuenh_query_capabilities(gpuenh_session* session, gpuenh_capabilities* out_caps);

/* Index of the first NVIDIA adapter in IDXGIFactory1::EnumAdapters1 order, the adapter a session uses; -1 when there
   is none or DXGI cannot be initialised. The DirectML device_id of ONNX Runtime uses the same order. */
GPUENH_API int32_t       gpuenh_nvidia_adapter_index(void);

GPUENH_API gpuenh_status gpuenh_vsr_create(gpuenh_session* session,
                                           uint32_t in_width, uint32_t in_height,
                                           uint32_t out_width, uint32_t out_height,
                                           uint32_t quality, gpuenh_vsr** out_vsr);
GPUENH_API gpuenh_status gpuenh_vsr_process(gpuenh_vsr* vsr, const gpuenh_frame* in_frame, gpuenh_frame* out_frame);
GPUENH_API void          gpuenh_vsr_destroy(gpuenh_vsr* vsr);

typedef enum gpuenh_matrix { GPUENH_MATRIX_BT709 = 0, GPUENH_MATRIX_BT601 = 1 } gpuenh_matrix;

/* Colour interpretation of NV12 frames, input and output alike. Default: BT.709, limited range. */
GPUENH_API gpuenh_status gpuenh_vsr_set_colorspace(gpuenh_vsr* vsr, int32_t matrix, int32_t full_range);

typedef struct gpuenh_fruc gpuenh_fruc;

/* One FRUC instance per process. Frames are RGBA8 or NV12 in CPU memory. */
GPUENH_API gpuenh_status gpuenh_fruc_create(gpuenh_session* session, uint32_t width, uint32_t height,
                                            gpuenh_fruc** out_fruc);
GPUENH_API gpuenh_status gpuenh_fruc_set_colorspace(gpuenh_fruc* fruc, int32_t matrix, int32_t full_range);

/* Feeds the next source frame; its time is frame->timestamp_ms and must increase strictly.
   out_frame != NULL: receives the frame interpolated at out_timestamp_ms, which must lie strictly
   between the previous frame's timestamp and this one. *out_repeated is set to 1 when the library
   returned the previous frame instead of an interpolation, else 0.
   out_frame == NULL: only advances the state. The first frame must be fed this way. */
GPUENH_API gpuenh_status gpuenh_fruc_process(gpuenh_fruc* fruc, const gpuenh_frame* frame,
                                             double out_timestamp_ms, gpuenh_frame* out_frame,
                                             int32_t* out_repeated);
GPUENH_API void          gpuenh_fruc_destroy(gpuenh_fruc* fruc);

#define GPUENH_SESSION_NO_VSR 0x1u   /* do not initialise NGX / VSR; the session can only do FRUC */

/* Like gpuenh_session_create, with flags. flags == 0 behaves exactly like gpuenh_session_create. */
GPUENH_API gpuenh_status gpuenh_session_create_ex(const wchar_t* nvidia_dll_dir, uint32_t flags,
                                                  gpuenh_session** out_session);

typedef struct gpuenh_hdr gpuenh_hdr;

/* SDR to HDR10 with RTX Video TrueHDR. *out_available is 1 when a session can create the converter (nvngx_truehdr.dll
   is next to gpuenh.dll and the driver has the feature). The minimum driver is 0.0 when NGX does not say. A session
   created with GPUENH_SESSION_NO_VSR never has it. Any of the three output pointers may be NULL. */
GPUENH_API gpuenh_status gpuenh_hdr_query(gpuenh_session* session, int32_t* out_available,
                                          uint32_t* out_min_driver_major, uint32_t* out_min_driver_minor);

/* One converter for frames of a fixed size; width and height must be even. */
GPUENH_API gpuenh_status gpuenh_hdr_create(gpuenh_session* session, uint32_t width, uint32_t height,
                                           gpuenh_hdr** out_hdr);

/* Colour interpretation of the NV12 input. Default: BT.709, limited range. */
GPUENH_API gpuenh_status gpuenh_hdr_set_colorspace(gpuenh_hdr* hdr, int32_t matrix, int32_t full_range);

/* contrast and saturation: 0..200 (100 = neutral). middle_gray: 10..100 (default 50). max_luminance: 400..2000 nits,
   the peak of the display the result is made for (default 1000). They apply from the next frame. */
GPUENH_API gpuenh_status gpuenh_hdr_set_settings(gpuenh_hdr* hdr, uint32_t contrast, uint32_t saturation,
                                                 uint32_t middle_gray, uint32_t max_luminance);

/* in_frame: NV12, CPU memory, SDR. out_frame: P010, CPU memory, same size: HDR10, that is PQ (SMPTE ST 2084) with
   BT.2020 primaries, BT.2020 non-constant-luminance matrix, limited range. */
GPUENH_API gpuenh_status gpuenh_hdr_process(gpuenh_hdr* hdr, const gpuenh_frame* in_frame, gpuenh_frame* out_frame);
GPUENH_API void          gpuenh_hdr_destroy(gpuenh_hdr* hdr);

#ifdef __cplusplus
}
#endif
#endif
