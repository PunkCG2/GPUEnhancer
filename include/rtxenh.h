#ifndef RTXENH_H
#define RTXENH_H
#include <stdint.h>
#include <wchar.h>

#ifdef RTXENH_EXPORTS
#define RTXENH_API __declspec(dllexport)
#else
#define RTXENH_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

#define RTXENH_ABI_VERSION 1u

typedef enum rtxenh_status {
    RTXENH_OK = 0,
    RTXENH_ERR_INVALID_ARG = 1,
    RTXENH_ERR_NO_NVIDIA_GPU = 2,
    RTXENH_ERR_DEVICE = 3,
    RTXENH_ERR_MISSING_DLL = 4,
    RTXENH_ERR_DRIVER_TOO_OLD = 5,
    RTXENH_ERR_VSR_UNAVAILABLE = 6,
    RTXENH_ERR_OUT_OF_MEMORY = 7,
    RTXENH_ERR_NOT_IMPLEMENTED = 8,
    RTXENH_ERR_FRUC_UNAVAILABLE = 9,
    RTXENH_ERR_INTERNAL = 100
} rtxenh_status;

typedef enum rtxenh_mem { RTXENH_MEM_CPU = 0, RTXENH_MEM_D3D11 = 1 } rtxenh_mem;
typedef enum rtxenh_format { RTXENH_FMT_RGBA8 = 0, RTXENH_FMT_NV12 = 1 } rtxenh_format;

typedef struct rtxenh_session rtxenh_session;
typedef struct rtxenh_vsr rtxenh_vsr;

typedef struct rtxenh_frame {
    uint32_t struct_size;   /* sizeof(rtxenh_frame) */
    int32_t  mem;           /* rtxenh_mem */
    int32_t  format;        /* rtxenh_format */
    uint32_t width;
    uint32_t height;
    uint32_t stride;        /* bytes per row; CPU only; >= width * 4 */
    void*    data;          /* CPU: first pixel. D3D11: ID3D11Texture2D* */
    double   timestamp_ms;  /* unused by VSR */
} rtxenh_frame;

typedef struct rtxenh_capabilities {
    uint32_t struct_size;           /* in: sizeof(rtxenh_capabilities) */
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
} rtxenh_capabilities;

RTXENH_API uint32_t      rtxenh_abi_version(void);
RTXENH_API const char*   rtxenh_last_error_message(void);

RTXENH_API rtxenh_status rtxenh_session_create(const wchar_t* nvidia_dll_dir, rtxenh_session** out_session);
RTXENH_API void          rtxenh_session_destroy(rtxenh_session* session);
RTXENH_API rtxenh_status rtxenh_query_capabilities(rtxenh_session* session, rtxenh_capabilities* out_caps);

RTXENH_API rtxenh_status rtxenh_vsr_create(rtxenh_session* session,
                                           uint32_t in_width, uint32_t in_height,
                                           uint32_t out_width, uint32_t out_height,
                                           uint32_t quality, rtxenh_vsr** out_vsr);
RTXENH_API rtxenh_status rtxenh_vsr_process(rtxenh_vsr* vsr, const rtxenh_frame* in_frame, rtxenh_frame* out_frame);
RTXENH_API void          rtxenh_vsr_destroy(rtxenh_vsr* vsr);

typedef enum rtxenh_matrix { RTXENH_MATRIX_BT709 = 0, RTXENH_MATRIX_BT601 = 1 } rtxenh_matrix;

/* Colour interpretation of NV12 frames, input and output alike. Default: BT.709, limited range. */
RTXENH_API rtxenh_status rtxenh_vsr_set_colorspace(rtxenh_vsr* vsr, int32_t matrix, int32_t full_range);

typedef struct rtxenh_fruc rtxenh_fruc;

/* One FRUC instance per process. Frames are RGBA8 or NV12 in CPU memory. */
RTXENH_API rtxenh_status rtxenh_fruc_create(rtxenh_session* session, uint32_t width, uint32_t height,
                                            rtxenh_fruc** out_fruc);
RTXENH_API rtxenh_status rtxenh_fruc_set_colorspace(rtxenh_fruc* fruc, int32_t matrix, int32_t full_range);

/* Feeds the next source frame; its time is frame->timestamp_ms and must increase strictly.
   out_frame != NULL: receives the frame interpolated at out_timestamp_ms, which must lie strictly
   between the previous frame's timestamp and this one. *out_repeated is set to 1 when the library
   returned the previous frame instead of an interpolation, else 0.
   out_frame == NULL: only advances the state. The first frame must be fed this way. */
RTXENH_API rtxenh_status rtxenh_fruc_process(rtxenh_fruc* fruc, const rtxenh_frame* frame,
                                             double out_timestamp_ms, rtxenh_frame* out_frame,
                                             int32_t* out_repeated);
RTXENH_API void          rtxenh_fruc_destroy(rtxenh_fruc* fruc);

#define RTXENH_SESSION_NO_VSR 0x1u   /* do not initialise NGX / VSR; the session can only do FRUC */

/* Like rtxenh_session_create, with flags. flags == 0 behaves exactly like rtxenh_session_create. */
RTXENH_API rtxenh_status rtxenh_session_create_ex(const wchar_t* nvidia_dll_dir, uint32_t flags,
                                                  rtxenh_session** out_session);

#ifdef __cplusplus
}
#endif
#endif
