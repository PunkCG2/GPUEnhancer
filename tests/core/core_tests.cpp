// core_tests.cpp - native tests for gpuenh.dll (real D3D11 device and NGX VSR on the GPU).
// No test framework: CHECK counts failures and prints file, line and expression.
// Each test is one function; main prints PASS <name> or FAIL <name> and returns 1 if any failed.

#include "gpuenh.h"

#include <windows.h>
#include <dxgi.h>

#pragma comment(lib, "dxgi.lib")

#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <random>
#include <string>
#include <utility>
#include <vector>

static int g_failures = 0;

#define CHECK(cond)                                                                 \
    do {                                                                            \
        if (!(cond)) {                                                              \
            ++g_failures;                                                           \
            std::printf("  %s:%d: CHECK failed: %s\n", __FILE__, __LINE__, #cond);  \
        }                                                                           \
    } while (0)

// ---------------------------------------------------------------------------
// Helpers

static gpuenh_frame make_frame(uint32_t w, uint32_t h, uint32_t stride, void* data)
{
    gpuenh_frame f = {};
    f.struct_size = sizeof(gpuenh_frame);
    f.mem = GPUENH_MEM_CPU;
    f.format = GPUENH_FMT_RGBA8;
    f.width = w;
    f.height = h;
    f.stride = stride;
    f.data = data;
    return f;
}

// RGBA8 gradient: R grows with x, G grows with y, B = 128, A = 255.
// Bytes between the end of each row's pixels and `stride` are set to `pad`.
static std::vector<uint8_t> make_gradient(uint32_t w, uint32_t h, uint32_t stride, uint8_t pad)
{
    std::vector<uint8_t> px(size_t(stride) * h, pad);
    for (uint32_t y = 0; y < h; ++y) {
        for (uint32_t x = 0; x < w; ++x) {
            uint8_t* p = &px[size_t(y) * stride + size_t(x) * 4];
            p[0] = (uint8_t)(w > 1 ? (x * 255u) / (w - 1) : 0u);
            p[1] = (uint8_t)(h > 1 ? (y * 255u) / (h - 1) : 0u);
            p[2] = 128;
            p[3] = 255;
        }
    }
    return px;
}

static double mean_r(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride)
{
    double sum = 0.0;
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            sum += px[size_t(y) * stride + size_t(x) * 4];
    return sum / (double(w) * double(h));
}

static bool rgb_equal(const std::vector<uint8_t>& a, const std::vector<uint8_t>& b, uint32_t w, uint32_t h)
{
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            for (uint32_t c = 0; c < 3; ++c)
                if (a[(size_t(y) * w + x) * 4 + c] != b[(size_t(y) * w + x) * 4 + c])
                    return false;
    return true;
}

static gpuenh_session* open_session()
{
    gpuenh_session* s = nullptr;
    gpuenh_status st = gpuenh_session_create(nullptr, &s);
    CHECK(st == GPUENH_OK);
    return st == GPUENH_OK ? s : nullptr;
}

// ---------------------------------------------------------------------------
// Tests

static void test_abi_version()
{
    CHECK(gpuenh_abi_version() == 1);
}

// The index is the first NVIDIA adapter in EnumAdapters1 order, the same adapter the session uses.
static void test_nvidia_adapter_index()
{
    const int32_t index = gpuenh_nvidia_adapter_index();
    CHECK(index >= 0);

    IDXGIFactory1* factory = nullptr;
    CHECK(SUCCEEDED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void**>(&factory))));
    if (!factory) return;
    int32_t expected = -1;
    for (UINT i = 0;; ++i) {
        IDXGIAdapter1* adapter = nullptr;
        if (FAILED(factory->EnumAdapters1(i, &adapter))) break;
        DXGI_ADAPTER_DESC1 desc = {};
        adapter->GetDesc1(&desc);
        if (expected < 0 && desc.VendorId == 0x10DE) expected = (int32_t)i;
        adapter->Release();
    }
    factory->Release();
    CHECK(index == expected);
}

static void test_null_args()
{
    CHECK(gpuenh_session_create(nullptr, nullptr) == GPUENH_ERR_INVALID_ARG);

    gpuenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(gpuenh_query_capabilities(nullptr, &caps) == GPUENH_ERR_INVALID_ARG);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(nullptr, 64, 48, 128, 96, 4, &v) == GPUENH_ERR_INVALID_ARG);
    CHECK(v == nullptr);

    gpuenh_session_destroy(nullptr);
    gpuenh_vsr_destroy(nullptr);
}

static void test_session_and_caps()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create(nullptr, &s) == GPUENH_OK);
    if (!s) return;

    gpuenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);

    std::printf("  info: gpu=\"%s\" driver=%u.%u vsr_available=%d vsr_min_driver=%u.%u\n",
                caps.gpu_name, caps.driver_major, caps.driver_minor, caps.vsr_available,
                caps.vsr_min_driver_major, caps.vsr_min_driver_minor);

    CHECK(caps.vsr_available == 1);
    CHECK(std::strlen(caps.gpu_name) > 0);
    CHECK(caps.driver_major >= 550);
    CHECK(caps.vsr_quality_min == 1);
    CHECK(caps.vsr_quality_max == 4);
    CHECK(caps.vsr_max_scale == 4.0f);
    CHECK(caps.max_dimension == 16384);

    gpuenh_session_destroy(s);
}

static void test_missing_dll()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create(L"C:\\Windows", &s) == GPUENH_ERR_MISSING_DLL);
    CHECK(s == nullptr);
    const char* msg = gpuenh_last_error_message();
    CHECK(msg != nullptr && std::strstr(msg, "nvngx_vsr.dll") != nullptr);
    gpuenh_session_destroy(s);
}

static void test_vsr_bad_args()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, 640, 360, 1280, 720, 0, &v) == GPUENH_ERR_INVALID_ARG);   // quality 0
    CHECK(gpuenh_vsr_create(s, 640, 360, 1280, 720, 5, &v) == GPUENH_ERR_INVALID_ARG);   // quality 5
    CHECK(gpuenh_vsr_create(s, 0, 100, 100, 100, 4, &v) == GPUENH_ERR_INVALID_ARG);      // in width 0
    CHECK(gpuenh_vsr_create(s, 1024, 64, 4097, 64, 4, &v) == GPUENH_ERR_INVALID_ARG);    // > 4x wide
    CHECK(gpuenh_vsr_create(s, 64, 64, 32, 32, 4, &v) == GPUENH_ERR_INVALID_ARG);        // smaller output
    CHECK(gpuenh_vsr_create(s, 8192, 64, 16385, 128, 4, &v) == GPUENH_ERR_INVALID_ARG);  // out width > 16384
    CHECK(v == nullptr);
    gpuenh_vsr_destroy(v);

    gpuenh_session_destroy(s);
}

static void test_vsr_2x()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t iw = 640, ih = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_gradient(iw, ih, iw * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, iw, ih, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_frame(iw, ih, iw * 4, in.data());
        gpuenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);

        bool nonzero = false;
        for (size_t i = 0; i < out.size(); i += 4)
            if (out[i] || out[i + 1] || out[i + 2]) { nonzero = true; break; }
        CHECK(nonzero);

        const double mi = mean_r(in, iw, ih, iw * 4);
        const double mo = mean_r(out, ow, oh, ow * 4);
        std::printf("  info: mean R in=%.2f out=%.2f\n", mi, mo);
        CHECK(std::fabs(mi - mo) <= 3.0);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_vsr_odd_sizes()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    struct Case { uint32_t iw, ih, ow, oh; };
    const Case cases[] = { {101, 57, 333, 211}, {1, 1, 4, 4} };
    for (const Case& c : cases) {
        gpuenh_vsr* v = nullptr;
        CHECK(gpuenh_vsr_create(s, c.iw, c.ih, c.ow, c.oh, 4, &v) == GPUENH_OK);
        if (!v) continue;
        std::vector<uint8_t> in = make_gradient(c.iw, c.ih, c.iw * 4, 0);
        std::vector<uint8_t> out(size_t(c.ow) * c.oh * 4, 0);
        gpuenh_frame fi = make_frame(c.iw, c.ih, c.iw * 4, in.data());
        gpuenh_frame fo = make_frame(c.ow, c.oh, c.ow * 4, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        gpuenh_vsr_destroy(v);
    }

    gpuenh_session_destroy(s);
}

static void test_vsr_1x()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 320, h = 240;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_frame(w, h, w * 4, in.data());
        gpuenh_frame fo = make_frame(w, h, w * 4, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_vsr_stride()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> tight = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> padded = make_gradient(w, h, w * 4 + 64, 0xFF);
    std::vector<uint8_t> out_tight(size_t(ow) * oh * 4, 0);
    std::vector<uint8_t> out_padded(size_t(ow) * oh * 4, 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi1 = make_frame(w, h, w * 4, tight.data());
        gpuenh_frame fo1 = make_frame(ow, oh, ow * 4, out_tight.data());
        CHECK(gpuenh_vsr_process(v, &fi1, &fo1) == GPUENH_OK);

        gpuenh_frame fi2 = make_frame(w, h, w * 4 + 64, padded.data());
        gpuenh_frame fo2 = make_frame(ow, oh, ow * 4, out_padded.data());
        CHECK(gpuenh_vsr_process(v, &fi2, &fo2) == GPUENH_OK);

        CHECK(rgb_equal(out_tight, out_padded, ow, oh));
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_vsr_frame_mismatch()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        const gpuenh_frame fi = make_frame(w, h, w * 4, in.data());
        gpuenh_frame fo = make_frame(ow, oh, ow * 4, out.data());

        gpuenh_frame bad = fi;
        bad.width = 641;                                                    // width differs from creation
        CHECK(gpuenh_vsr_process(v, &bad, &fo) == GPUENH_ERR_INVALID_ARG);

        bad = fi;
        bad.struct_size = 0;
        CHECK(gpuenh_vsr_process(v, &bad, &fo) == GPUENH_ERR_INVALID_ARG);

        bad = fi;
        bad.data = nullptr;
        CHECK(gpuenh_vsr_process(v, &bad, &fo) == GPUENH_ERR_INVALID_ARG);

        bad = fi;
        bad.stride = w * 4 - 4;                                             // stride < width * 4
        CHECK(gpuenh_vsr_process(v, &bad, &fo) == GPUENH_ERR_INVALID_ARG);

        gpuenh_frame badout = fo;
        badout.width = 1281;                                                // output width differs
        CHECK(gpuenh_vsr_process(v, &fi, &badout) == GPUENH_ERR_INVALID_ARG);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_vsr_d3d11_mem()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_frame(w, h, w * 4, nullptr);
        fi.mem = GPUENH_MEM_D3D11;
        gpuenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_ERR_NOT_IMPLEMENTED);

        fi = make_frame(w, h, w * 4, in.data());
        fo.mem = GPUENH_MEM_D3D11;
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_ERR_NOT_IMPLEMENTED);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_error_message()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, 64, 64, 64, 64, 0, &v) == GPUENH_ERR_INVALID_ARG);
    CHECK(std::strlen(gpuenh_last_error_message()) > 0);

    gpuenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);
    CHECK(std::strlen(gpuenh_last_error_message()) == 0);

    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_reuse()
{
    const uint32_t w = 64, h = 48, ow = 128, oh = 96;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    gpuenh_session* s = open_session();
    if (s) {
        gpuenh_vsr* v = nullptr;
        CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
        if (v) {
            gpuenh_frame fi = make_frame(w, h, w * 4, in.data());
            gpuenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
            for (int i = 0; i < 10; ++i)
                CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        }
        gpuenh_vsr_destroy(v);
        gpuenh_session_destroy(s);
    }

    for (int i = 0; i < 3; ++i) {
        gpuenh_session* s2 = nullptr;
        CHECK(gpuenh_session_create(nullptr, &s2) == GPUENH_OK);
        gpuenh_session_destroy(s2);
    }
}

// ---------------------------------------------------------------------------

// ---------------------------------------------------------------------------
// NV12 helpers and tests (M2 task 1). NV12 in CPU memory: Y plane of `height` rows, then the interleaved
// UV plane of `height / 2` rows, both with the same `stride`. UV plane starts at stride * height.

static gpuenh_frame make_nv12_frame(uint32_t w, uint32_t h, uint32_t stride, void* data)
{
    gpuenh_frame f = make_frame(w, h, stride, data);
    f.format = GPUENH_FMT_NV12;
    return f;
}

static size_t nv12_bytes(uint32_t stride, uint32_t h)
{
    return size_t(stride) * h * 3 / 2;
}

// Limited-range YCbCr of an RGB colour (r, g, b in 0..1), BT.709, before rounding to 8 bits.
struct Ycc { double y, cb, cr; };

static Ycc rgb_to_nv12_709_limited(double r, double g, double b)
{
    const double yn = 0.2126 * r + 0.7152 * g + 0.0722 * b;
    Ycc out;
    out.y = 16.0 + 219.0 * yn;
    out.cb = 128.0 + 224.0 * (b - yn) / 1.8556;
    out.cr = 128.0 + 224.0 * (r - yn) / 1.5748;
    return out;
}

static uint8_t to_u8(double v)
{
    double c = v < 0.0 ? 0.0 : (v > 255.0 ? 255.0 : v);
    return static_cast<uint8_t>(std::lround(c));
}

// Solid NV12 colour with the given stride; padding bytes between row pixels and stride are 0.
static std::vector<uint8_t> make_nv12_solid(uint32_t w, uint32_t h, uint32_t stride, uint8_t y, uint8_t cb, uint8_t cr)
{
    std::vector<uint8_t> px(nv12_bytes(stride, h), 0);
    for (uint32_t row = 0; row < h; ++row)
        std::memset(&px[size_t(row) * stride], y, w);
    for (uint32_t row = 0; row < h / 2; ++row) {
        uint8_t* uv = &px[size_t(stride) * h + size_t(row) * stride];
        for (uint32_t x = 0; x < w; x += 2) {
            uv[x] = cb;
            uv[x + 1] = cr;
        }
    }
    return px;
}

// Smooth NV12 gradient. Padding bytes between row pixels and stride are set to `pad`.
static std::vector<uint8_t> make_nv12_gradient(uint32_t w, uint32_t h, uint32_t stride, uint8_t pad)
{
    std::vector<uint8_t> px(nv12_bytes(stride, h), pad);
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            px[size_t(y) * stride + x] = static_cast<uint8_t>(16 + ((x + y) * 219) / (w + h - 2));
    for (uint32_t row = 0; row < h / 2; ++row)
        for (uint32_t x = 0; x < w; x += 2) {
            uint8_t* uv = &px[size_t(stride) * h + size_t(row) * stride + x];
            uv[0] = static_cast<uint8_t>(100 + (x * 40) / w);
            uv[1] = static_cast<uint8_t>(150 - (row * 40) / (h / 2));
        }
    return px;
}

// Solid RGBA8 colour, tight stride.
static std::vector<uint8_t> make_rgba_solid(uint32_t w, uint32_t h, uint8_t r, uint8_t g, uint8_t b)
{
    std::vector<uint8_t> px(size_t(w) * h * 4, 255);
    for (size_t i = 0; i < size_t(w) * h; ++i) {
        px[i * 4 + 0] = r;
        px[i * 4 + 1] = g;
        px[i * 4 + 2] = b;
    }
    return px;
}

static double mean_channel(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride, uint32_t c)
{
    double sum = 0.0;
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            sum += px[size_t(y) * stride + size_t(x) * 4 + c];
    return sum / (double(w) * double(h));
}

// Mean of the Y plane of an NV12 buffer.
static double mean_y(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride)
{
    double sum = 0.0;
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            sum += px[size_t(y) * stride + x];
    return sum / (double(w) * double(h));
}

// Mean of Cb (parity 0) or Cr (parity 1) of an NV12 buffer. One chroma sample per 2x2 luma block.
static double mean_chroma(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride, uint32_t parity)
{
    double sum = 0.0;
    const size_t uv = size_t(stride) * h;
    for (uint32_t row = 0; row < h / 2; ++row)
        for (uint32_t x = 0; x < w; x += 2)
            sum += px[uv + size_t(row) * stride + x + parity];
    return sum / (double(w / 2) * double(h / 2));
}

static double stddev_y(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride)
{
    const double m = mean_y(px, w, h, stride);
    double sum = 0.0;
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x) {
            const double d = px[size_t(y) * stride + x] - m;
            sum += d * d;
        }
    return std::sqrt(sum / (double(w) * double(h)));
}

static void test_nv12_to_rgba_709()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    const Ycc red = rgb_to_nv12_709_limited(1.0, 0.0, 0.0);
    const Ycc green = rgb_to_nv12_709_limited(0.0, 1.0, 0.0);
    const Ycc blue = rgb_to_nv12_709_limited(0.0, 0.0, 1.0);

    struct Case { const char* name; uint8_t y, cb, cr; double r, g, b; };
    const Case cases[] = {
        { "red",   to_u8(red.y),   to_u8(red.cb),   to_u8(red.cr),   255.0, 0.0,   0.0   },
        { "green", to_u8(green.y), to_u8(green.cb), to_u8(green.cr), 0.0,   255.0, 0.0   },
        { "blue",  to_u8(blue.y),  to_u8(blue.cb),  to_u8(blue.cr),  0.0,   0.0,   255.0 },
        { "white", 235, 128, 128, 255.0, 255.0, 255.0 },
        { "black", 16,  128, 128, 0.0,   0.0,   0.0   },
        { "gray",  126, 128, 128, 128.0, 128.0, 128.0 },
    };

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v) == GPUENH_OK);
    if (v) {
        std::vector<uint8_t> out(size_t(w) * h * 4, 0);
        for (const Case& c : cases) {
            std::vector<uint8_t> in = make_nv12_solid(w, h, w, c.y, c.cb, c.cr);
            gpuenh_frame fi = make_nv12_frame(w, h, w, in.data());
            gpuenh_frame fo = make_frame(w, h, w * 4, out.data());
            const gpuenh_status pst = gpuenh_vsr_process(v, &fi, &fo);
            if (pst != GPUENH_OK) std::printf("  info: process status=%d error=\"%s\"\n", (int)pst, gpuenh_last_error_message());
            CHECK(pst == GPUENH_OK);
            const double mr = mean_channel(out, w, h, w * 4, 0);
            const double mg = mean_channel(out, w, h, w * 4, 1);
            const double mb = mean_channel(out, w, h, w * 4, 2);
            std::printf("  info: %s nv12=(%u,%u,%u) mean RGB=(%.2f,%.2f,%.2f)\n", c.name,
                        (unsigned)c.y, (unsigned)c.cb, (unsigned)c.cr, mr, mg, mb);
            CHECK(std::fabs(mr - c.r) <= 6.0);
            CHECK(std::fabs(mg - c.g) <= 6.0);
            CHECK(std::fabs(mb - c.b) <= 6.0);
        }
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_rgba_to_nv12_709()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    struct Case { const char* name; double r, g, b; uint8_t R, G, B; };
    const Case cases[] = {
        { "red",   1.0, 0.0, 0.0, 255, 0,   0   },
        { "green", 0.0, 1.0, 0.0, 0,   255, 0   },
        { "blue",  0.0, 0.0, 1.0, 0,   0,   255 },
        { "white", 1.0, 1.0, 1.0, 255, 255, 255 },
        { "black", 0.0, 0.0, 0.0, 0,   0,   0   },
        { "gray",  128.0 / 255.0, 128.0 / 255.0, 128.0 / 255.0, 128, 128, 128 },
    };

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v) == GPUENH_OK);
    if (v) {
        std::vector<uint8_t> out(nv12_bytes(w, h), 0);
        for (const Case& c : cases) {
            std::vector<uint8_t> in = make_rgba_solid(w, h, c.R, c.G, c.B);
            gpuenh_frame fi = make_frame(w, h, w * 4, in.data());
            gpuenh_frame fo = make_nv12_frame(w, h, w, out.data());
            CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
            const Ycc e = rgb_to_nv12_709_limited(c.r, c.g, c.b);
            const double my = mean_y(out, w, h, w);
            const double mcb = mean_chroma(out, w, h, w, 0);
            const double mcr = mean_chroma(out, w, h, w, 1);
            std::printf("  info: %s mean YCbCr=(%.2f,%.2f,%.2f) expected=(%.2f,%.2f,%.2f)\n", c.name,
                        my, mcb, mcr, e.y, e.cb, e.cr);
            CHECK(std::fabs(my - e.y) <= 6.0);
            CHECK(std::fabs(mcb - e.cb) <= 6.0);
            CHECK(std::fabs(mcr - e.cr) <= 6.0);
        }
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_nv12_roundtrip()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t iw = 640, ih = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_nv12_solid(iw, ih, iw, 63, 102, 240);
    // Output buffer of exactly the NV12 size for ow x oh, pre-filled with 0.
    std::vector<uint8_t> out(nv12_bytes(ow, oh), 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, iw, ih, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_nv12_frame(iw, ih, iw, in.data());
        gpuenh_frame fo = make_nv12_frame(ow, oh, ow, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        CHECK(out.size() == size_t(ow) * oh * 3 / 2);
        CHECK(out.back() != 0);                       // last chroma byte was written
        const double my = mean_y(out, ow, oh, ow);
        const double mcb = mean_chroma(out, ow, oh, ow, 0);
        const double mcr = mean_chroma(out, ow, oh, ow, 1);
        std::printf("  info: roundtrip mean YCbCr=(%.2f,%.2f,%.2f)\n", my, mcb, mcr);
        CHECK(std::fabs(my - 63.0) <= 6.0);
        CHECK(std::fabs(mcb - 102.0) <= 6.0);
        CHECK(std::fabs(mcr - 240.0) <= 6.0);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_nv12_matrix_601()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, 81, 90, 240);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    gpuenh_frame fi = make_nv12_frame(w, h, w, in.data());
    gpuenh_frame fo = make_frame(w, h, w * 4, out.data());

    gpuenh_vsr* v601 = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v601) == GPUENH_OK);
    if (v601) {
        CHECK(gpuenh_vsr_set_colorspace(v601, GPUENH_MATRIX_BT601, 0) == GPUENH_OK);
        CHECK(gpuenh_vsr_process(v601, &fi, &fo) == GPUENH_OK);
        const double mr = mean_channel(out, w, h, w * 4, 0);
        const double mg = mean_channel(out, w, h, w * 4, 1);
        const double mb = mean_channel(out, w, h, w * 4, 2);
        std::printf("  info: BT601 NV12 (81,90,240) mean RGB=(%.2f,%.2f,%.2f)\n", mr, mg, mb);
        CHECK(std::fabs(mr - 255.0) <= 6.0);
        CHECK(std::fabs(mg - 0.0) <= 6.0);
        CHECK(std::fabs(mb - 0.0) <= 6.0);
    }
    gpuenh_vsr_destroy(v601);

    // Same input with the default (BT.709): must not look like pure red.
    gpuenh_vsr* v709 = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v709) == GPUENH_OK);
    if (v709) {
        CHECK(gpuenh_vsr_process(v709, &fi, &fo) == GPUENH_OK);
        const double mg = mean_channel(out, w, h, w * 4, 1);
        const double mb = mean_channel(out, w, h, w * 4, 2);
        std::printf("  info: BT709 NV12 (81,90,240) mean G=%.2f B=%.2f\n", mg, mb);
        CHECK(std::fabs(mg) > 8.0 || std::fabs(mb) > 8.0);
    }
    gpuenh_vsr_destroy(v709);
    gpuenh_session_destroy(s);
}

static void test_nv12_full_range()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, 16, 128, 128);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    gpuenh_frame fi = make_nv12_frame(w, h, w, in.data());
    gpuenh_frame fo = make_frame(w, h, w * 4, out.data());

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v) == GPUENH_OK);
    if (v) {
        CHECK(gpuenh_vsr_set_colorspace(v, GPUENH_MATRIX_BT709, 1) == GPUENH_OK);
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        const double full = mean_channel(out, w, h, w * 4, 0);
        std::printf("  info: full range NV12 (16,128,128) mean R=%.2f G=%.2f B=%.2f\n", full,
                    mean_channel(out, w, h, w * 4, 1), mean_channel(out, w, h, w * 4, 2));
        CHECK(std::fabs(full - 16.0) <= 3.0);
        CHECK(std::fabs(mean_channel(out, w, h, w * 4, 1) - 16.0) <= 3.0);
        CHECK(std::fabs(mean_channel(out, w, h, w * 4, 2) - 16.0) <= 3.0);

        CHECK(gpuenh_vsr_set_colorspace(v, GPUENH_MATRIX_BT709, 0) == GPUENH_OK);
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        const double limited = mean_channel(out, w, h, w * 4, 0);
        std::printf("  info: limited range NV12 (16,128,128) mean R=%.2f\n", limited);
        CHECK(std::fabs(limited - 0.0) <= 3.0);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_nv12_stride()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720, ostride = 1344;
    std::vector<uint8_t> in_tight = make_nv12_gradient(w, h, w, 0);
    std::vector<uint8_t> in_padded = make_nv12_gradient(w, h, 704, 0xFF);
    std::vector<uint8_t> out_tight(nv12_bytes(ow, oh), 0);
    std::vector<uint8_t> out_padded(nv12_bytes(ostride, oh), 0xAA);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi1 = make_nv12_frame(w, h, w, in_tight.data());
        gpuenh_frame fo1 = make_nv12_frame(ow, oh, ow, out_tight.data());
        CHECK(gpuenh_vsr_process(v, &fi1, &fo1) == GPUENH_OK);

        gpuenh_frame fi2 = make_nv12_frame(w, h, 704, in_padded.data());
        gpuenh_frame fo2 = make_nv12_frame(ow, oh, ostride, out_padded.data());
        CHECK(gpuenh_vsr_process(v, &fi2, &fo2) == GPUENH_OK);

        // Visible pixels: identical bytes. Padding of the output (1280..1343 in each row): untouched.
        bool same = true;
        bool pad_ok = true;
        for (uint32_t y = 0; y < oh; ++y) {
            for (uint32_t x = 0; x < ow; ++x)
                if (out_tight[size_t(y) * ow + x] != out_padded[size_t(y) * ostride + x]) same = false;
            for (uint32_t x = ow; x < ostride; ++x)
                if (out_padded[size_t(y) * ostride + x] != 0xAA) pad_ok = false;
        }
        for (uint32_t row = 0; row < oh / 2; ++row) {
            const size_t t = size_t(ow) * oh + size_t(row) * ow;
            const size_t p = size_t(ostride) * oh + size_t(row) * ostride;
            for (uint32_t x = 0; x < ow; ++x)
                if (out_tight[t + x] != out_padded[p + x]) same = false;
            for (uint32_t x = ow; x < ostride; ++x)
                if (out_padded[p + x] != 0xAA) pad_ok = false;
        }
        CHECK(same);
        CHECK(pad_ok);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_nv12_odd_rejected()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, 101, 57, 333, 211, 4, &v) == GPUENH_OK);
    if (v) {
        std::vector<uint8_t> in(101 * 57 * 2, 0);
        std::vector<uint8_t> out_rgba(size_t(333) * 211 * 4, 0);
        std::vector<uint8_t> out_nv12(333 * 211 * 2, 0);
        std::vector<uint8_t> in_rgba(size_t(101) * 57 * 4, 0);

        gpuenh_frame fi = make_nv12_frame(101, 57, 101, in.data());
        gpuenh_frame fo = make_frame(333, 211, 333 * 4, out_rgba.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_ERR_INVALID_ARG);

        gpuenh_frame ri = make_frame(101, 57, 101 * 4, in_rgba.data());
        gpuenh_frame no = make_nv12_frame(333, 211, 333, out_nv12.data());
        CHECK(gpuenh_vsr_process(v, &ri, &no) == GPUENH_ERR_INVALID_ARG);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_nv12_small_stride()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    std::vector<uint8_t> in(size_t(600) * h * 2, 0);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, w, h, 1, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_nv12_frame(w, h, 600, in.data());   // stride 600 < width 640
        gpuenh_frame fo = make_frame(w, h, w * 4, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_ERR_INVALID_ARG);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_colorspace_bad_args()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, 640, 360, 640, 360, 1, &v) == GPUENH_OK);
    if (v) {
        CHECK(gpuenh_vsr_set_colorspace(nullptr, 0, 0) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_vsr_set_colorspace(v, 2, 0) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_vsr_set_colorspace(v, 0, 2) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_vsr_set_colorspace(v, -1, 0) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_vsr_set_colorspace(v, 0, -1) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_vsr_set_colorspace(v, GPUENH_MATRIX_BT601, 1) == GPUENH_OK);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_mixed_formats()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> nv12_in = make_nv12_solid(w, h, w, 63, 102, 240);
    std::vector<uint8_t> rgba_in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> rgba_out(size_t(ow) * oh * 4, 0);
    std::vector<uint8_t> nv12_out(nv12_bytes(ow, oh), 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        for (int i = 0; i < 6; ++i) {
            gpuenh_frame fi = make_nv12_frame(w, h, w, nv12_in.data());
            gpuenh_frame fo = make_frame(ow, oh, ow * 4, rgba_out.data());
            CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);

            gpuenh_frame ri = make_frame(w, h, w * 4, rgba_in.data());
            gpuenh_frame no = make_nv12_frame(ow, oh, ow, nv12_out.data());
            CHECK(gpuenh_vsr_process(v, &ri, &no) == GPUENH_OK);
        }
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_nv12_detail_kept()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, 128, 128, 128);
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            in[size_t(y) * w + x] = ((x / 8 + y / 8) % 2 == 0) ? 40 : 200;
    std::vector<uint8_t> out(nv12_bytes(ow, oh), 0);

    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_nv12_frame(w, h, w, in.data());
        gpuenh_frame fo = make_nv12_frame(ow, oh, ow, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        const double sd = stddev_y(out, ow, oh, ow);
        std::printf("  info: checkerboard output Y stddev=%.2f\n", sd);
        CHECK(sd > 60.0);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

// The RGBA path must still work on a session that has already converted NV12.
static void test_rgba_after_nv12()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> nv12_in = make_nv12_solid(w, h, w, 63, 102, 240);
    std::vector<uint8_t> nv12_out(nv12_bytes(ow, oh), 0);
    gpuenh_vsr* vn = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &vn) == GPUENH_OK);
    if (vn) {
        gpuenh_frame fi = make_nv12_frame(w, h, w, nv12_in.data());
        gpuenh_frame fo = make_nv12_frame(ow, oh, ow, nv12_out.data());
        CHECK(gpuenh_vsr_process(vn, &fi, &fo) == GPUENH_OK);
    }
    gpuenh_vsr_destroy(vn);

    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);
    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, w, h, ow, oh, 4, &v) == GPUENH_OK);
    if (v) {
        gpuenh_frame fi = make_frame(w, h, w * 4, in.data());
        gpuenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
        CHECK(gpuenh_vsr_process(v, &fi, &fo) == GPUENH_OK);
        const double mi = mean_r(in, w, h, w * 4);
        const double mo = mean_r(out, ow, oh, ow * 4);
        std::printf("  info: after nv12 mean R in=%.2f out=%.2f\n", mi, mo);
        CHECK(std::fabs(mi - mo) <= 3.0);
    }
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

// ---------------------------------------------------------------------------
// FRUC tests (M3 task 1). Smooth textured test pattern: pattern_value() below. Hard-edged content makes the
// library repeat frames (measured), so the pattern has no edges. pattern(t) is the exact frame at any instant,
// real or intermediate, and is the ground truth for interpolated frames.

static const uint32_t kPw = 640;
static const uint32_t kPh = 360;
static const double kPFrameMs = 40.0;  // interval between consecutive test frames
static const double kPShiftPx = 6.0;   // horizontal displacement per test frame

// Four 2-D sinusoids (wavelengths 400, 180, 90 and 61 px, amplitudes 40 to 10), phases differ per channel.
// The whole pattern moves kPShiftPx pixels to the right every kPFrameMs.
static double pattern_value(double x, double y, double t_ms, int c)
{
    static const double amp[4] = { 40.0, 25.0, 15.0, 10.0 };
    static const double wavelength[4] = { 400.0, 180.0, 90.0, 61.0 };
    static const double angle[4] = { 0.0, 0.7, 1.9, 2.6 };
    const double kTwoPi = 6.283185307179586;
    const double u = x - kPShiftPx * t_ms / kPFrameMs;
    double v = 128.0;
    for (int k = 0; k < 4; ++k) {
        const double phase = kTwoPi * (u * std::cos(angle[k]) + y * std::sin(angle[k])) / wavelength[k]
                             + 1.3 * k + 0.9 * (k + 1) * c;
        v += amp[k] * std::sin(phase);
    }
    return v;
}

// RGBA8 pattern frame at time t_ms, tight stride.
static std::vector<uint8_t> make_pattern_rgba(double t_ms)
{
    std::vector<uint8_t> px(size_t(kPw) * kPh * 4);
    for (uint32_t y = 0; y < kPh; ++y)
        for (uint32_t x = 0; x < kPw; ++x) {
            uint8_t* p = &px[(size_t(y) * kPw + x) * 4];
            for (int c = 0; c < 3; ++c)
                p[c] = to_u8(pattern_value(x, y, t_ms, c));
            p[3] = 255;
        }
    return px;
}

// NV12 pattern frame at time t_ms (BT.709 limited), stride = width. Chroma from the mean RGB of each 2x2 block.
static std::vector<uint8_t> make_pattern_nv12(double t_ms)
{
    std::vector<uint8_t> px(nv12_bytes(kPw, kPh), 0);
    for (uint32_t y = 0; y < kPh; ++y)
        for (uint32_t x = 0; x < kPw; ++x) {
            const Ycc o = rgb_to_nv12_709_limited(pattern_value(x, y, t_ms, 0) / 255.0,
                                                  pattern_value(x, y, t_ms, 1) / 255.0,
                                                  pattern_value(x, y, t_ms, 2) / 255.0);
            px[size_t(y) * kPw + x] = to_u8(o.y);
        }
    for (uint32_t row = 0; row < kPh / 2; ++row)
        for (uint32_t x = 0; x < kPw; x += 2) {
            double r = 0.0, g = 0.0, b = 0.0;
            for (uint32_t dy = 0; dy < 2; ++dy)
                for (uint32_t dx = 0; dx < 2; ++dx) {
                    const double X = x + dx, Y = 2 * row + dy;
                    r += pattern_value(X, Y, t_ms, 0);
                    g += pattern_value(X, Y, t_ms, 1);
                    b += pattern_value(X, Y, t_ms, 2);
                }
            const Ycc o = rgb_to_nv12_709_limited(r / 1020.0, g / 1020.0, b / 1020.0);
            uint8_t* uv = &px[size_t(kPw) * kPh + size_t(row) * kPw + x];
            uv[0] = to_u8(o.cb);
            uv[1] = to_u8(o.cr);
        }
    return px;
}

// Mean squared error over the R, G and B channels of two RGBA8 pattern-size frames (tight stride).
static double mse_rgba(const std::vector<uint8_t>& a, const std::vector<uint8_t>& b)
{
    const size_t n = size_t(kPw) * kPh;
    double sum = 0.0;
    for (size_t i = 0; i < n; ++i)
        for (size_t c = 0; c < 3; ++c) {
            const double d = double(a[i * 4 + c]) - double(b[i * 4 + c]);
            sum += d * d;
        }
    return sum / (double(n) * 3.0);
}

// Mean squared error of the Y planes of two NV12 pattern-size frames.
static double mse_luma(const std::vector<uint8_t>& a, const std::vector<uint8_t>& b)
{
    const size_t n = size_t(kPw) * kPh;
    double sum = 0.0;
    for (size_t i = 0; i < n; ++i) {
        const double d = double(a[i]) - double(b[i]);
        sum += d * d;
    }
    return sum / double(n);
}

static gpuenh_frame pat_frame(std::vector<uint8_t>& px, double ts, bool nv12 = false)
{
    gpuenh_frame f = make_frame(kPw, kPh, nv12 ? kPw : kPw * 4, px.data());
    if (nv12) f.format = GPUENH_FMT_NV12;
    f.timestamp_ms = ts;
    return f;
}

// Creates an instance, feeds pattern(ta) without output and pattern(tb) asking out_ts. Returns the status of the
// second call; `out` receives the RGBA result and `rep` its repetition flag. The instance is destroyed.
static gpuenh_status fruc_pair_rgba(gpuenh_session* s, double ta, double tb, double out_ts,
                                    std::vector<uint8_t>& out, int32_t& rep)
{
    out.assign(size_t(kPw) * kPh * 4, 0);  // sized first: callers compare it even when the call fails
    gpuenh_fruc* f = nullptr;
    gpuenh_status st = gpuenh_fruc_create(s, kPw, kPh, &f);
    if (st != GPUENH_OK) return st;
    std::vector<uint8_t> a = make_pattern_rgba(ta);
    std::vector<uint8_t> b = make_pattern_rgba(tb);
    gpuenh_frame fa = pat_frame(a, ta);
    gpuenh_frame fb = pat_frame(b, tb);
    gpuenh_frame fo = pat_frame(out, out_ts);
    CHECK(gpuenh_fruc_process(f, &fa, 0.0, nullptr, nullptr) == GPUENH_OK);
    st = gpuenh_fruc_process(f, &fb, out_ts, &fo, &rep);
    gpuenh_fruc_destroy(f);
    return st;
}

static void test_fruc_caps()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);
    CHECK(caps.fruc_available == 1);
    gpuenh_session_destroy(s);
}

static void test_fruc_null_args()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(nullptr, kPw, kPh, &f) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_fruc_create(s, 0, kPh, &f) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_fruc_create(s, kPw, 0, &f) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_fruc_create(s, 16385, kPh, &f) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_fruc_create(s, kPw, kPh, nullptr) == GPUENH_ERR_INVALID_ARG);
    CHECK(f == nullptr);

    std::vector<uint8_t> px(size_t(kPw) * kPh * 4, 0);
    gpuenh_frame fr = pat_frame(px, 0.0);
    CHECK(gpuenh_fruc_process(nullptr, &fr, 0.0, nullptr, nullptr) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_fruc_set_colorspace(nullptr, 0, 0) == GPUENH_ERR_INVALID_ARG);

    gpuenh_fruc_destroy(nullptr);
    gpuenh_session_destroy(s);
}

// A folder with nvngx_vsr.dll but without NvOFFRUC.dll: FRUC is reported unavailable and create names the file.
static void test_fruc_missing_dll()
{
    wchar_t exe[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    const std::filesystem::path src = std::filesystem::path(exe).parent_path() / L"nvngx_vsr.dll";
    const std::filesystem::path dir =
        std::filesystem::temp_directory_path() / (std::wstring(L"gpuenh_nofruc_") + std::to_wstring(GetCurrentProcessId()));
    std::error_code ec;
    std::filesystem::create_directories(dir, ec);
    std::filesystem::copy_file(src, dir / L"nvngx_vsr.dll", std::filesystem::copy_options::overwrite_existing, ec);
    CHECK(!ec);

    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create(dir.c_str(), &s) == GPUENH_OK);
    if (s) {
        gpuenh_capabilities caps = {};
        caps.struct_size = sizeof(caps);
        CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);
        CHECK(caps.fruc_available == 0);

        gpuenh_fruc* f = nullptr;
        CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_ERR_MISSING_DLL);
        CHECK(f == nullptr);
        const char* msg = gpuenh_last_error_message();
        CHECK(msg != nullptr && std::strstr(msg, "NvOFFRUC.dll") != nullptr);
        gpuenh_session_destroy(s);
    }
    std::filesystem::remove_all(dir, ec);
}

static void test_fruc_midpoint()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    std::vector<uint8_t> a = make_pattern_rgba(0.0);
    std::vector<uint8_t> b = make_pattern_rgba(40.0);
    std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        gpuenh_frame fa = pat_frame(a, 0.0);
        gpuenh_frame fb = pat_frame(b, 40.0);
        gpuenh_frame fo = pat_frame(out, 20.0);
        CHECK(gpuenh_fruc_process(f, &fa, 0.0, nullptr, nullptr) == GPUENH_OK);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &fb, 20.0, &fo, &rep) == GPUENH_OK);
        CHECK(rep == 0);

        const std::vector<uint8_t> t20 = make_pattern_rgba(20.0);
        const double m_mid = mse_rgba(out, t20);
        const double m_prev = mse_rgba(out, a);
        const double m_next = mse_rgba(out, b);
        std::printf("  info: fruc_midpoint mse vs pattern(20)=%.3f vs pattern(0)=%.3f vs pattern(40)=%.3f repeated=%d\n",
                    m_mid, m_prev, m_next, (int)rep);
        CHECK(m_mid < m_prev);
        CHECK(m_mid < m_next);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

static void test_fruc_fractions()
{
    gpuenh_session* s = open_session();
    if (!s) return;

    std::vector<uint8_t> out1, out2;
    int32_t rep1 = -1, rep2 = -1;
    CHECK(fruc_pair_rgba(s, 0.0, 40.0, 10.0, out1, rep1) == GPUENH_OK);  // fraction 0.25
    CHECK(fruc_pair_rgba(s, 0.0, 40.0, 30.0, out2, rep2) == GPUENH_OK);  // fraction 0.75
    CHECK(rep1 == 0);
    CHECK(rep2 == 0);

    const std::vector<uint8_t> t10 = make_pattern_rgba(10.0);
    const std::vector<uint8_t> t30 = make_pattern_rgba(30.0);
    const double m1_10 = mse_rgba(out1, t10), m1_30 = mse_rgba(out1, t30);
    const double m2_10 = mse_rgba(out2, t10), m2_30 = mse_rgba(out2, t30);
    std::printf("  info: fruc_fractions 0.25: mse vs p(10)=%.3f vs p(30)=%.3f; 0.75: mse vs p(10)=%.3f vs p(30)=%.3f\n",
                m1_10, m1_30, m2_10, m2_30);
    CHECK(m1_10 < m1_30);
    CHECK(m2_30 < m2_10);

    gpuenh_session_destroy(s);
}

// Nine consecutive midpoints on one instance. Each must succeed, be closer to its own truth than to either
// neighbour, and at least eight must not be repeats.
static void test_fruc_sequence()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::vector<uint8_t> first = make_pattern_rgba(0.0);
        gpuenh_frame ff = pat_frame(first, 0.0);
        CHECK(gpuenh_fruc_process(f, &ff, 0.0, nullptr, nullptr) == GPUENH_OK);

        int not_repeated = 0, good = 0;
        for (int i = 1; i <= 9; ++i) {
            const double ts = kPFrameMs * i;
            const double mid = ts - kPFrameMs / 2.0;
            std::vector<uint8_t> cur = make_pattern_rgba(ts);
            std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
            gpuenh_frame fc = pat_frame(cur, ts);
            gpuenh_frame fo = pat_frame(out, mid);
            int32_t rep = -1;
            CHECK(gpuenh_fruc_process(f, &fc, mid, &fo, &rep) == GPUENH_OK);

            const double m_mid = mse_rgba(out, make_pattern_rgba(mid));
            const double m_prev = mse_rgba(out, make_pattern_rgba(ts - kPFrameMs));
            const double m_next = mse_rgba(out, cur);
            const bool closer = m_mid < m_prev && m_mid < m_next;
            if (rep == 0) ++not_repeated;
            if (rep == 0 && closer) ++good;
        }
        std::printf("  info: fruc_sequence not_repeated=%d of 9, closer_to_own_truth=%d of 9\n", not_repeated, good);
        CHECK(good >= 8);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

// A skipped frame (out_frame == NULL) becomes the previous frame of the next interpolation.
static void test_fruc_skip_advances()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
        std::vector<uint8_t> p40 = make_pattern_rgba(40.0);
        std::vector<uint8_t> p80 = make_pattern_rgba(80.0);
        std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
        gpuenh_frame f0 = pat_frame(p0, 0.0);
        gpuenh_frame f40 = pat_frame(p40, 40.0);
        gpuenh_frame f80 = pat_frame(p80, 80.0);
        gpuenh_frame fo = pat_frame(out, 60.0);
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
        CHECK(gpuenh_fruc_process(f, &f40, 0.0, nullptr, nullptr) == GPUENH_OK);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &f80, 60.0, &fo, &rep) == GPUENH_OK);
        const std::vector<uint8_t> t60 = make_pattern_rgba(60.0);
        const std::vector<uint8_t> t20 = make_pattern_rgba(20.0);
        const double m60 = mse_rgba(out, t60), m20 = mse_rgba(out, t20);
        std::printf("  info: fruc_skip_advances mse vs p(60)=%.3f vs p(20)=%.3f repeated=%d\n", m60, m20, (int)rep);
        CHECK(m60 < m20);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

static void test_fruc_first_must_skip()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
        std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
        gpuenh_frame f0 = pat_frame(p0, 0.0);
        gpuenh_frame fo = pat_frame(out, 20.0);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &f0, 20.0, &fo, &rep) == GPUENH_ERR_INVALID_ARG);
        // The rejected call changed nothing: the first frame can still be fed.
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

static void test_fruc_bad_timestamps()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
        std::vector<uint8_t> p40 = make_pattern_rgba(40.0);
        std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
        gpuenh_frame f0 = pat_frame(p0, 0.0);
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);

        gpuenh_frame same = pat_frame(p40, 0.0);     // same timestamp as the previous frame
        gpuenh_frame smaller = pat_frame(p40, -40.0);  // smaller timestamp
        CHECK(gpuenh_fruc_process(f, &same, 0.0, nullptr, nullptr) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_fruc_process(f, &smaller, 0.0, nullptr, nullptr) == GPUENH_ERR_INVALID_ARG);

        gpuenh_frame f40 = pat_frame(p40, 40.0);
        gpuenh_frame fo = pat_frame(out, 20.0);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &f40, 40.0, &fo, &rep) == GPUENH_ERR_INVALID_ARG);  // equal to the end
        CHECK(gpuenh_fruc_process(f, &f40, 0.0, &fo, &rep) == GPUENH_ERR_INVALID_ARG);   // equal to the start
        CHECK(gpuenh_fruc_process(f, &f40, 50.0, &fo, &rep) == GPUENH_ERR_INVALID_ARG);  // outside the pair
        CHECK(gpuenh_fruc_process(f, &f40, 20.0, &fo, nullptr) == GPUENH_ERR_INVALID_ARG);  // no out_repeated

        // None of the rejected calls changed the state: the valid midpoint still works.
        CHECK(gpuenh_fruc_process(f, &f40, 20.0, &fo, &rep) == GPUENH_OK);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

static void test_fruc_size_mismatch()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
        std::vector<uint8_t> p40 = make_pattern_rgba(40.0);
        std::vector<uint8_t> lowres(size_t(320) * 240 * 4, 128);
        gpuenh_frame f0 = pat_frame(p0, 0.0);
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);

        gpuenh_frame fsmall = make_frame(320, 240, 320 * 4, lowres.data());
        fsmall.timestamp_ms = 40.0;
        CHECK(gpuenh_fruc_process(f, &fsmall, 0.0, nullptr, nullptr) == GPUENH_ERR_INVALID_ARG);

        gpuenh_frame f40 = pat_frame(p40, 40.0);
        gpuenh_frame fo_small = make_frame(320, 240, 320 * 4, lowres.data());
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &f40, 20.0, &fo_small, &rep) == GPUENH_ERR_INVALID_ARG);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

// Only one instance per process: a second create fails; after destroying the first, create works again.
static void test_fruc_single_instance()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f1 = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f1) == GPUENH_OK);
    if (f1) {
        gpuenh_fruc* f2 = nullptr;
        CHECK(gpuenh_fruc_create(s, kPw, kPh, &f2) == GPUENH_ERR_FRUC_UNAVAILABLE);
        CHECK(f2 == nullptr);
        gpuenh_fruc_destroy(f1);
    }
    gpuenh_fruc* f3 = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f3) == GPUENH_OK);
    if (f3) {
        std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
        std::vector<uint8_t> p40 = make_pattern_rgba(40.0);
        std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
        gpuenh_frame f0 = pat_frame(p0, 0.0);
        gpuenh_frame f40 = pat_frame(p40, 40.0);
        gpuenh_frame fo = pat_frame(out, 20.0);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f3, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
        CHECK(gpuenh_fruc_process(f3, &f40, 20.0, &fo, &rep) == GPUENH_OK);
        CHECK(mse_rgba(out, make_pattern_rgba(20.0)) < mse_rgba(out, p0));
    }
    gpuenh_fruc_destroy(f3);
    gpuenh_session_destroy(s);
}

static void test_fruc_nv12()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::vector<uint8_t> n0 = make_pattern_nv12(0.0);
        std::vector<uint8_t> n40 = make_pattern_nv12(40.0);
        std::vector<uint8_t> t20 = make_pattern_nv12(20.0);
        std::vector<uint8_t> out(nv12_bytes(kPw, kPh), 0);
        gpuenh_frame f0 = pat_frame(n0, 0.0, true);
        gpuenh_frame f40 = pat_frame(n40, 40.0, true);
        gpuenh_frame fo = pat_frame(out, 20.0, true);
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &f40, 20.0, &fo, &rep) == GPUENH_OK);
        CHECK(rep == 0);

        const double m_mid = mse_luma(out, t20);
        const double m_prev = mse_luma(out, n0);
        const double m_next = mse_luma(out, n40);
        std::printf("  info: fruc_nv12 luma mse vs p(20)=%.3f vs p(0)=%.3f vs p(40)=%.3f\n", m_mid, m_prev, m_next);
        CHECK(m_mid < m_prev);
        CHECK(m_mid < m_next);
        const double cb = std::fabs(mean_chroma(out, kPw, kPh, kPw, 0) - mean_chroma(t20, kPw, kPh, kPw, 0));
        const double cr = std::fabs(mean_chroma(out, kPw, kPh, kPw, 1) - mean_chroma(t20, kPw, kPh, kPw, 1));
        std::printf("  info: fruc_nv12 chroma mean diff Cb=%.2f Cr=%.2f\n", cb, cr);
        CHECK(cb <= 4.0);
        CHECK(cr <= 4.0);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

// Two unrelated noise frames: the call succeeds and the repetition flag reports what the library did.
static void test_fruc_repeat_reported()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        std::mt19937 rng(1234u);
        std::vector<uint8_t> n0(size_t(kPw) * kPh * 4), n1(size_t(kPw) * kPh * 4);
        for (auto& v : n0) v = static_cast<uint8_t>(rng());
        for (auto& v : n1) v = static_cast<uint8_t>(rng());
        std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
        gpuenh_frame f0 = pat_frame(n0, 0.0);
        gpuenh_frame f1 = pat_frame(n1, 40.0);
        gpuenh_frame fo = pat_frame(out, 20.0);
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &f1, 20.0, &fo, &rep) == GPUENH_OK);
        std::printf("  info: fruc_repeat_reported noise pair repeated=%d\n", (int)rep);
        CHECK(rep == 1);
    }
    gpuenh_fruc_destroy(f);
    gpuenh_session_destroy(s);
}

// VSR and FRUC share one session (and one device) and run alternately.
static void test_fruc_with_vsr()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    const uint32_t ow = 1280, oh = 720;
    gpuenh_vsr* v = nullptr;
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_vsr_create(s, kPw, kPh, ow, oh, 4, &v) == GPUENH_OK);
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (v && f) {
        std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
        gpuenh_frame f0 = pat_frame(p0, 0.0);
        CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
        std::vector<uint8_t> vout(size_t(ow) * oh * 4, 0);
        for (int i = 1; i <= 5; ++i) {
            std::vector<uint8_t> in = make_pattern_rgba(kPFrameMs * i);
            gpuenh_frame vi = make_frame(kPw, kPh, kPw * 4, in.data());
            gpuenh_frame vo = make_frame(ow, oh, ow * 4, vout.data());
            CHECK(gpuenh_vsr_process(v, &vi, &vo) == GPUENH_OK);

            std::vector<uint8_t> fout(size_t(kPw) * kPh * 4, 0);
            gpuenh_frame fi = pat_frame(in, kPFrameMs * i);
            gpuenh_frame fo = pat_frame(fout, kPFrameMs * i - 20.0);
            int32_t rep = -1;
            CHECK(gpuenh_fruc_process(f, &fi, kPFrameMs * i - 20.0, &fo, &rep) == GPUENH_OK);
        }
    }
    gpuenh_fruc_destroy(f);
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

static void test_fruc_reuse()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    for (int round = 0; round < 3; ++round) {
        gpuenh_fruc* f = nullptr;
        CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
        if (f) {
            std::vector<uint8_t> p0 = make_pattern_rgba(0.0);
            std::vector<uint8_t> p40 = make_pattern_rgba(40.0);
            std::vector<uint8_t> p80 = make_pattern_rgba(80.0);
            std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
            gpuenh_frame f0 = pat_frame(p0, 0.0);
            gpuenh_frame f40 = pat_frame(p40, 40.0);
            gpuenh_frame f80 = pat_frame(p80, 80.0);
            gpuenh_frame fo = pat_frame(out, 20.0);
            int32_t rep = -1;
            CHECK(gpuenh_fruc_process(f, &f0, 0.0, nullptr, nullptr) == GPUENH_OK);
            CHECK(gpuenh_fruc_process(f, &f40, 20.0, &fo, &rep) == GPUENH_OK);
            CHECK(gpuenh_fruc_process(f, &f80, 60.0, &fo, &rep) == GPUENH_OK);
        }
        gpuenh_fruc_destroy(f);
    }
    gpuenh_session_destroy(s);
}

// Informational: average time of one gpuenh_fruc_process call with output, 640x360 and 1920x1080.
static void test_fruc_timing()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    const uint32_t sizes[2][2] = { { 640, 360 }, { 1920, 1080 } };
    for (const auto& sz : sizes) {
        const uint32_t w = sz[0], h = sz[1];
        gpuenh_fruc* f = nullptr;
        CHECK(gpuenh_fruc_create(s, w, h, &f) == GPUENH_OK);
        if (!f) continue;
        std::vector<uint8_t> a(size_t(w) * h * 4), b(size_t(w) * h * 4), out(size_t(w) * h * 4);
        for (size_t i = 0; i < a.size(); ++i) {
            a[i] = static_cast<uint8_t>(i * 7u + 13u);
            b[i] = static_cast<uint8_t>(i * 5u + 97u);
        }
        gpuenh_frame fa = make_frame(w, h, w * 4, a.data());
        fa.timestamp_ms = 0.0;
        CHECK(gpuenh_fruc_process(f, &fa, 0.0, nullptr, nullptr) == GPUENH_OK);

        const int calls = 20;
        bool all_ok = true;
        const auto t0 = std::chrono::steady_clock::now();
        for (int i = 1; i <= calls; ++i) {
            gpuenh_frame fb = make_frame(w, h, w * 4, (i % 2) ? b.data() : a.data());
            fb.timestamp_ms = 40.0 * i;
            gpuenh_frame fo = make_frame(w, h, w * 4, out.data());
            int32_t rep = 0;
            if (gpuenh_fruc_process(f, &fb, 40.0 * i - 20.0, &fo, &rep) != GPUENH_OK) all_ok = false;
        }
        const auto t1 = std::chrono::steady_clock::now();
        const double ms = std::chrono::duration<double, std::milli>(t1 - t0).count() / calls;
        std::printf("  info: fruc_process %ux%u avg=%.3f ms per call (%d calls)\n", (unsigned)w, (unsigned)h, ms, calls);
        CHECK(all_ok);
        gpuenh_fruc_destroy(f);
    }
    gpuenh_session_destroy(s);
}

// ---------------------------------------------------------------------------
// Sessions with and without VSR (gpuenh_session_create_ex)

// Interpolated frame at 20 between patterns 0 and 40 is closer to its own truth than to either neighbour.
static void check_fruc_midpoint(gpuenh_session* s)
{
    std::vector<uint8_t> a = make_pattern_rgba(0.0);
    std::vector<uint8_t> b = make_pattern_rgba(40.0);
    std::vector<uint8_t> out(size_t(kPw) * kPh * 4, 0);
    gpuenh_fruc* f = nullptr;
    CHECK(gpuenh_fruc_create(s, kPw, kPh, &f) == GPUENH_OK);
    if (f) {
        gpuenh_frame fa = pat_frame(a, 0.0);
        gpuenh_frame fb = pat_frame(b, 40.0);
        gpuenh_frame fo = pat_frame(out, 20.0);
        CHECK(gpuenh_fruc_process(f, &fa, 0.0, nullptr, nullptr) == GPUENH_OK);
        int32_t rep = -1;
        CHECK(gpuenh_fruc_process(f, &fb, 20.0, &fo, &rep) == GPUENH_OK);
        CHECK(rep == 0);
        const double m_mid = mse_rgba(out, make_pattern_rgba(20.0));
        const double m_prev = mse_rgba(out, a);
        const double m_next = mse_rgba(out, b);
        std::printf("  info: fruc on session mse vs pattern(20)=%.3f vs pattern(0)=%.3f vs pattern(40)=%.3f\n",
                    m_mid, m_prev, m_next);
        CHECK(m_mid < m_prev);
        CHECK(m_mid < m_next);
    }
    gpuenh_fruc_destroy(f);
}

static void test_session_ex_zero_flags()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(nullptr, 0, &s) == GPUENH_OK);
    if (!s) return;
    gpuenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);
    CHECK(caps.vsr_available == 1);
    gpuenh_session_destroy(s);
}

static void test_session_ex_bad_flags()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(nullptr, 0x80u, &s) == GPUENH_ERR_INVALID_ARG);
    CHECK(s == nullptr);
    CHECK(gpuenh_session_create_ex(nullptr, GPUENH_SESSION_NO_VSR | 0x2u, &s) == GPUENH_ERR_INVALID_ARG);
    CHECK(s == nullptr);
    CHECK(gpuenh_session_create_ex(nullptr, 1u, nullptr) == GPUENH_ERR_INVALID_ARG);
    gpuenh_session_destroy(s);
}

static void test_session_no_vsr_caps()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(nullptr, GPUENH_SESSION_NO_VSR, &s) == GPUENH_OK);
    if (!s) return;
    gpuenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);
    CHECK(caps.vsr_available == 0);
    CHECK(caps.fruc_available == 1);
    CHECK(std::strlen(caps.gpu_name) > 0);
    CHECK(caps.driver_major >= 550);
    CHECK(caps.vsr_min_driver_major == 0);
    CHECK(caps.vsr_min_driver_minor == 0);
    CHECK(caps.vsr_quality_min == 1);
    CHECK(caps.vsr_quality_max == 4);
    gpuenh_session_destroy(s);
}

static void test_session_no_vsr_rejects_vsr()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(nullptr, GPUENH_SESSION_NO_VSR, &s) == GPUENH_OK);
    if (!s) return;
    gpuenh_vsr* v = nullptr;
    CHECK(gpuenh_vsr_create(s, 640, 360, 1280, 720, 4, &v) == GPUENH_ERR_VSR_UNAVAILABLE);
    CHECK(v == nullptr);
    const char* msg = gpuenh_last_error_message();
    CHECK(msg != nullptr && std::strlen(msg) > 0);
    CHECK(msg != nullptr && std::strstr(msg, "sin VSR") != nullptr);
    gpuenh_session_destroy(s);
}

static void test_session_no_vsr_fruc_works()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(nullptr, GPUENH_SESSION_NO_VSR, &s) == GPUENH_OK);
    if (!s) return;
    check_fruc_midpoint(s);
    gpuenh_session_destroy(s);
}

// A folder with NvOFFRUC.dll and cudart64_110.dll but without nvngx_vsr.dll: a NO_VSR session is created and
// FRUC works; a normal session in the same folder still reports the missing VSR DLL.
static void test_session_no_vsr_without_vsr_dll()
{
    wchar_t exe[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    const std::filesystem::path bin = std::filesystem::path(exe).parent_path();
    const std::filesystem::path dir =
        std::filesystem::temp_directory_path() / (std::wstring(L"gpuenh_novsr_") + std::to_wstring(GetCurrentProcessId()));
    std::error_code ec;
    std::filesystem::create_directories(dir, ec);
    CHECK(!ec);
    std::filesystem::copy_file(bin / L"NvOFFRUC.dll", dir / L"NvOFFRUC.dll",
                               std::filesystem::copy_options::overwrite_existing, ec);
    CHECK(!ec);
    std::filesystem::copy_file(bin / L"cudart64_110.dll", dir / L"cudart64_110.dll",
                               std::filesystem::copy_options::overwrite_existing, ec);
    CHECK(!ec);

    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(dir.c_str(), GPUENH_SESSION_NO_VSR, &s) == GPUENH_OK);
    if (s) {
        gpuenh_capabilities caps = {};
        caps.struct_size = sizeof(caps);
        CHECK(gpuenh_query_capabilities(s, &caps) == GPUENH_OK);
        CHECK(caps.vsr_available == 0);
        CHECK(caps.fruc_available == 1);
        check_fruc_midpoint(s);
        gpuenh_session_destroy(s);
    }

    gpuenh_session* normal = nullptr;
    CHECK(gpuenh_session_create_ex(dir.c_str(), 0, &normal) == GPUENH_ERR_MISSING_DLL);
    CHECK(normal == nullptr);
    const char* msg = gpuenh_last_error_message();
    CHECK(msg != nullptr && std::strstr(msg, "nvngx_vsr.dll") != nullptr);
    gpuenh_session_destroy(normal);

    std::filesystem::remove_all(dir, ec);
}

static double median_of_three(double a, double b, double c)
{
    if (a > b) std::swap(a, b);
    if (b > c) std::swap(b, c);
    if (a > b) std::swap(a, b);
    return b;
}

// Create time of a NO_VSR session against a normal one. Samples are interleaved; the median of three is compared.
static void test_session_no_vsr_is_fast()
{
    double no_vsr[3] = {}, normal[3] = {};
    for (int i = 0; i < 3; ++i) {
        gpuenh_session* s = nullptr;
        const auto t0 = std::chrono::steady_clock::now();
        CHECK(gpuenh_session_create_ex(nullptr, GPUENH_SESSION_NO_VSR, &s) == GPUENH_OK);
        const auto t1 = std::chrono::steady_clock::now();
        no_vsr[i] = std::chrono::duration<double, std::milli>(t1 - t0).count();
        gpuenh_session_destroy(s);

        gpuenh_session* n = nullptr;
        const auto t2 = std::chrono::steady_clock::now();
        CHECK(gpuenh_session_create(nullptr, &n) == GPUENH_OK);
        const auto t3 = std::chrono::steady_clock::now();
        normal[i] = std::chrono::duration<double, std::milli>(t3 - t2).count();
        gpuenh_session_destroy(n);
    }
    const double m_no = median_of_three(no_vsr[0], no_vsr[1], no_vsr[2]);
    const double m_normal = median_of_three(normal[0], normal[1], normal[2]);
    std::printf("  info: session NO_VSR median %.1f ms (%.1f %.1f %.1f), normal median %.1f ms (%.1f %.1f %.1f)\n",
                m_no, no_vsr[0], no_vsr[1], no_vsr[2], m_normal, normal[0], normal[1], normal[2]);
    CHECK(m_no < 1000.0);
    CHECK(m_no * 2.0 < m_normal);
}

// ---------------------------------------------------------------------------
// HDR (RTX Video TrueHDR): NV12 SDR in, P010 HDR10 out.

static gpuenh_frame make_p010_frame(uint32_t w, uint32_t h, uint32_t stride, void* data)
{
    gpuenh_frame f = make_frame(w, h, stride, data);
    f.format = GPUENH_FMT_P010;
    return f;
}

// One 16-bit little-endian sample of a P010 buffer, as a 10-bit code (the significant bits are the high ones).
static double p010_code(const std::vector<uint8_t>& px, size_t offset)
{
    return double((px[offset] | (px[offset + 1] << 8)) >> 6);
}

// Mean 10-bit luma of a P010 buffer.
static double mean_y10(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride)
{
    double sum = 0.0;
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            sum += p010_code(px, size_t(y) * stride + size_t(x) * 2);
    return sum / (double(w) * double(h));
}

// Mean 10-bit Cb (parity 0) or Cr (parity 1) of a P010 buffer.
static double mean_chroma10(const std::vector<uint8_t>& px, uint32_t w, uint32_t h, uint32_t stride, uint32_t parity)
{
    double sum = 0.0;
    const size_t uv = size_t(stride) * h;
    for (uint32_t row = 0; row < h / 2; ++row)
        for (uint32_t x = 0; x < w / 2; ++x)
            sum += p010_code(px, uv + size_t(row) * stride + (size_t(x) * 2 + parity) * 2);
    return sum / (double(w / 2) * double(h / 2));
}

// Converts one solid NV12 grey of luma `y` and returns the mean 10-bit luma of the result (-1 on failure).
static double hdr_luma_of_grey(gpuenh_hdr* hdr, uint32_t w, uint32_t h, uint8_t y, double* cb = nullptr, double* cr = nullptr)
{
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, y, 128, 128);
    std::vector<uint8_t> out(size_t(w) * 2 * h * 3 / 2, 0);
    gpuenh_frame fi = make_nv12_frame(w, h, w, in.data());
    gpuenh_frame fo = make_p010_frame(w, h, w * 2, out.data());
    // A few frames: the conversion adapts over time, so the settled value is the one compared.
    for (int i = 0; i < 8; ++i) {
        if (gpuenh_hdr_process(hdr, &fi, &fo) != GPUENH_OK) return -1.0;
    }
    if (cb) *cb = mean_chroma10(out, w, h, w * 2, 0);
    if (cr) *cr = mean_chroma10(out, w, h, w * 2, 1);
    return mean_y10(out, w, h, w * 2);
}

static void test_hdr_query()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    int32_t available = -1;
    uint32_t major = 12345, minor = 12345;
    CHECK(gpuenh_hdr_query(s, &available, &major, &minor) == GPUENH_OK);
    CHECK(available == 1);   // this machine has the library and the driver
    std::printf("  info: hdr available=%d min driver %u.%u\n", (int)available, (unsigned)major, (unsigned)minor);
    CHECK(gpuenh_hdr_query(s, nullptr, nullptr, nullptr) == GPUENH_OK);
    CHECK(gpuenh_hdr_query(nullptr, &available, nullptr, nullptr) == GPUENH_ERR_INVALID_ARG);
    gpuenh_session_destroy(s);
}

static void test_hdr_bad_args()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    gpuenh_hdr* h = nullptr;
    CHECK(gpuenh_hdr_create(s, 0, 360, &h) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_hdr_create(s, 641, 360, &h) == GPUENH_ERR_INVALID_ARG);     // odd width
    CHECK(gpuenh_hdr_create(s, 640, 361, &h) == GPUENH_ERR_INVALID_ARG);     // odd height
    CHECK(gpuenh_hdr_create(s, 640, 360, nullptr) == GPUENH_ERR_INVALID_ARG);
    CHECK(gpuenh_hdr_create(nullptr, 640, 360, &h) == GPUENH_ERR_INVALID_ARG);
    CHECK(h == nullptr);

    CHECK(gpuenh_hdr_create(s, 640, 360, &h) == GPUENH_OK);
    if (h) {
        CHECK(gpuenh_hdr_set_settings(h, 201, 100, 50, 1000) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_settings(h, 100, 201, 50, 1000) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_settings(h, 100, 100, 9, 1000) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_settings(h, 100, 100, 101, 1000) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_settings(h, 100, 100, 50, 399) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_settings(h, 100, 100, 50, 2001) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_settings(h, 0, 200, 10, 400) == GPUENH_OK);
        CHECK(gpuenh_hdr_set_settings(h, 200, 0, 100, 2000) == GPUENH_OK);
        CHECK(gpuenh_hdr_set_colorspace(h, 7, 0) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_colorspace(h, GPUENH_MATRIX_BT601, 2) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_set_colorspace(h, GPUENH_MATRIX_BT601, 1) == GPUENH_OK);

        std::vector<uint8_t> in = make_nv12_solid(640, 360, 640, 100, 128, 128);
        std::vector<uint8_t> out(size_t(640) * 2 * 360 * 3 / 2, 0);
        gpuenh_frame fi = make_nv12_frame(640, 360, 640, in.data());
        gpuenh_frame fo = make_p010_frame(640, 360, 1280, out.data());
        CHECK(gpuenh_hdr_process(nullptr, &fi, &fo) == GPUENH_ERR_INVALID_ARG);
        CHECK(gpuenh_hdr_process(h, nullptr, &fo) == GPUENH_ERR_INVALID_ARG);
        gpuenh_frame wrong_out = make_nv12_frame(640, 360, 1280, out.data());   // the output must be P010
        CHECK(gpuenh_hdr_process(h, &fi, &wrong_out) == GPUENH_ERR_INVALID_ARG);
        gpuenh_frame wrong_in = make_frame(640, 360, 640 * 4, in.data());       // the input must be NV12
        CHECK(gpuenh_hdr_process(h, &wrong_in, &fo) == GPUENH_ERR_INVALID_ARG);
        gpuenh_frame small_stride = make_p010_frame(640, 360, 1279, out.data());
        CHECK(gpuenh_hdr_process(h, &fi, &small_stride) == GPUENH_ERR_INVALID_ARG);
        gpuenh_frame wrong_size = make_p010_frame(642, 360, 1284, out.data());
        CHECK(gpuenh_hdr_process(h, &fi, &wrong_size) == GPUENH_ERR_INVALID_ARG);
    }
    gpuenh_hdr_destroy(h);
    gpuenh_hdr_destroy(nullptr);
    gpuenh_session_destroy(s);
}

// Black stays black, greys keep their order, a neutral grey stays neutral, and the codes are in the limited range.
static void test_hdr_grey_levels()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    const uint32_t w = 640, h = 360;
    gpuenh_hdr* hdr = nullptr;
    CHECK(gpuenh_hdr_create(s, w, h, &hdr) == GPUENH_OK);
    if (hdr) {
        double cb = 0, cr = 0;
        const double black = hdr_luma_of_grey(hdr, w, h, 16);
        const double mid = hdr_luma_of_grey(hdr, w, h, 126, &cb, &cr);
        const double white = hdr_luma_of_grey(hdr, w, h, 235);
        std::printf("  info: 10-bit luma black=%.1f mid=%.1f white=%.1f; mid chroma cb=%.1f cr=%.1f\n", black, mid, white, cb, cr);
        CHECK(black >= 60.0 && black <= 80.0);        // limited-range black is code 64
        CHECK(mid > black + 100.0);
        CHECK(white > mid + 50.0);
        CHECK(white < 941.0);                         // 940 is the limited-range peak (10 000 nits in PQ)
        CHECK(std::fabs(cb - 512.0) <= 4.0);
        CHECK(std::fabs(cr - 512.0) <= 4.0);
    }
    gpuenh_hdr_destroy(hdr);
    gpuenh_session_destroy(s);
}

// A brighter target display gives a brighter white.
static void test_hdr_max_luminance()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    const uint32_t w = 640, h = 360;
    double at400 = -1.0, at2000 = -1.0;
    for (uint32_t nits : { 400u, 2000u }) {
        gpuenh_hdr* hdr = nullptr;
        CHECK(gpuenh_hdr_create(s, w, h, &hdr) == GPUENH_OK);
        if (hdr) {
            CHECK(gpuenh_hdr_set_settings(hdr, 100, 100, 50, nits) == GPUENH_OK);
            (nits == 400u ? at400 : at2000) = hdr_luma_of_grey(hdr, w, h, 235);
        }
        gpuenh_hdr_destroy(hdr);
    }
    std::printf("  info: white luma at 400 nits=%.1f, at 2000 nits=%.1f\n", at400, at2000);
    CHECK(at400 > 0.0 && at2000 > at400);
    gpuenh_session_destroy(s);
}

// A wider output stride: the bytes after each row are left alone.
static void test_hdr_stride()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    const uint32_t w = 320, h = 180, in_stride = 352, out_stride = 704;
    gpuenh_hdr* hdr = nullptr;
    CHECK(gpuenh_hdr_create(s, w, h, &hdr) == GPUENH_OK);
    if (hdr) {
        std::vector<uint8_t> in = make_nv12_solid(w, h, in_stride, 180, 128, 128);
        std::vector<uint8_t> out(size_t(out_stride) * h * 3 / 2, 0xAB);
        gpuenh_frame fi = make_nv12_frame(w, h, in_stride, in.data());
        gpuenh_frame fo = make_p010_frame(w, h, out_stride, out.data());
        CHECK(gpuenh_hdr_process(hdr, &fi, &fo) == GPUENH_OK);
        bool padding_kept = true;
        for (uint32_t y = 0; y < h * 3 / 2 && padding_kept; ++y)
            for (uint32_t x = w * 2; x < out_stride; ++x)
                if (out[size_t(y) * out_stride + x] != 0xAB) { padding_kept = false; break; }
        CHECK(padding_kept);
        CHECK(mean_y10(out, w, h, out_stride) > 100.0);
    }
    gpuenh_hdr_destroy(hdr);
    gpuenh_session_destroy(s);
}

// HDR and VSR on the same session, used in turn, as the pipeline does.
static void test_hdr_with_vsr()
{
    gpuenh_session* s = open_session();
    if (!s) return;
    const uint32_t iw = 320, ih = 180, ow = 640, oh = 360;
    gpuenh_vsr* v = nullptr;
    gpuenh_hdr* hdr = nullptr;
    CHECK(gpuenh_vsr_create(s, iw, ih, ow, oh, 4, &v) == GPUENH_OK);
    CHECK(gpuenh_hdr_create(s, ow, oh, &hdr) == GPUENH_OK);
    if (v && hdr) {
        std::vector<uint8_t> in = make_nv12_gradient(iw, ih, iw, 0);
        std::vector<uint8_t> up(nv12_bytes(ow, oh), 0);
        std::vector<uint8_t> out(size_t(ow) * 2 * oh * 3 / 2, 0);
        gpuenh_frame fi = make_nv12_frame(iw, ih, iw, in.data());
        gpuenh_frame fu = make_nv12_frame(ow, oh, ow, up.data());
        gpuenh_frame fo = make_p010_frame(ow, oh, ow * 2, out.data());
        for (int i = 0; i < 3; ++i) {
            CHECK(gpuenh_vsr_process(v, &fi, &fu) == GPUENH_OK);
            CHECK(gpuenh_hdr_process(hdr, &fu, &fo) == GPUENH_OK);
        }
        CHECK(mean_y10(out, ow, oh, ow * 2) > 80.0);
    }
    gpuenh_hdr_destroy(hdr);
    gpuenh_vsr_destroy(v);
    gpuenh_session_destroy(s);
}

// A session made without VSR never touches NGX, so it has no HDR either.
static void test_hdr_no_vsr_session()
{
    gpuenh_session* s = nullptr;
    CHECK(gpuenh_session_create_ex(nullptr, GPUENH_SESSION_NO_VSR, &s) == GPUENH_OK);
    if (!s) return;
    int32_t available = -1;
    CHECK(gpuenh_hdr_query(s, &available, nullptr, nullptr) == GPUENH_OK);
    CHECK(available == 0);
    gpuenh_hdr* hdr = nullptr;
    CHECK(gpuenh_hdr_create(s, 640, 360, &hdr) == GPUENH_ERR_HDR_UNAVAILABLE);
    CHECK(hdr == nullptr);
    gpuenh_session_destroy(s);
}

struct TestCase {
    const char* name;
    void (*fn)();
};

static const TestCase kTests[] = {
    { "abi_version",        test_abi_version },
    { "nvidia_adapter_index", test_nvidia_adapter_index },
    { "null_args",          test_null_args },
    { "session_and_caps",   test_session_and_caps },
    { "missing_dll",        test_missing_dll },
    { "vsr_bad_args",       test_vsr_bad_args },
    { "vsr_2x",             test_vsr_2x },
    { "vsr_odd_sizes",      test_vsr_odd_sizes },
    { "vsr_1x",             test_vsr_1x },
    { "vsr_stride",         test_vsr_stride },
    { "vsr_frame_mismatch", test_vsr_frame_mismatch },
    { "vsr_d3d11_mem",      test_vsr_d3d11_mem },
    { "error_message",      test_error_message },
    { "reuse",              test_reuse },
    { "nv12_to_rgba_709",   test_nv12_to_rgba_709 },
    { "rgba_to_nv12_709",   test_rgba_to_nv12_709 },
    { "nv12_roundtrip",     test_nv12_roundtrip },
    { "nv12_matrix_601",    test_nv12_matrix_601 },
    { "nv12_full_range",    test_nv12_full_range },
    { "nv12_stride",        test_nv12_stride },
    { "nv12_odd_rejected",  test_nv12_odd_rejected },
    { "nv12_small_stride",  test_nv12_small_stride },
    { "colorspace_bad_args", test_colorspace_bad_args },
    { "mixed_formats",      test_mixed_formats },
    { "nv12_detail_kept",   test_nv12_detail_kept },
    { "rgba_after_nv12",    test_rgba_after_nv12 },
    { "fruc_caps",          test_fruc_caps },
    { "fruc_null_args",     test_fruc_null_args },
    { "fruc_missing_dll",   test_fruc_missing_dll },
    { "fruc_midpoint",      test_fruc_midpoint },
    { "fruc_fractions",     test_fruc_fractions },
    { "fruc_sequence",      test_fruc_sequence },
    { "fruc_skip_advances", test_fruc_skip_advances },
    { "fruc_first_must_skip", test_fruc_first_must_skip },
    { "fruc_bad_timestamps", test_fruc_bad_timestamps },
    { "fruc_size_mismatch", test_fruc_size_mismatch },
    { "fruc_single_instance", test_fruc_single_instance },
    { "fruc_nv12",          test_fruc_nv12 },
    { "fruc_repeat_reported", test_fruc_repeat_reported },
    { "fruc_with_vsr",      test_fruc_with_vsr },
    { "fruc_reuse",         test_fruc_reuse },
    { "fruc_timing",        test_fruc_timing },
    { "session_ex_zero_flags", test_session_ex_zero_flags },
    { "session_ex_bad_flags", test_session_ex_bad_flags },
    { "session_no_vsr_caps", test_session_no_vsr_caps },
    { "session_no_vsr_rejects_vsr", test_session_no_vsr_rejects_vsr },
    { "session_no_vsr_fruc_works", test_session_no_vsr_fruc_works },
    { "session_no_vsr_without_vsr_dll", test_session_no_vsr_without_vsr_dll },
    { "session_no_vsr_is_fast", test_session_no_vsr_is_fast },
    { "hdr_query",          test_hdr_query },
    { "hdr_bad_args",       test_hdr_bad_args },
    { "hdr_grey_levels",    test_hdr_grey_levels },
    { "hdr_max_luminance",  test_hdr_max_luminance },
    { "hdr_stride",         test_hdr_stride },
    { "hdr_with_vsr",       test_hdr_with_vsr },
    { "hdr_no_vsr_session", test_hdr_no_vsr_session },
};

int main()
{
    int failed_tests = 0;
    for (const TestCase& t : kTests) {
        const int before = g_failures;
        t.fn();
        if (g_failures == before) {
            std::printf("PASS %s\n", t.name);
        } else {
            std::printf("FAIL %s\n", t.name);
            ++failed_tests;
        }
    }
    std::printf("%d de %d pruebas fallidas\n", failed_tests, (int)(sizeof(kTests) / sizeof(kTests[0])));
    return failed_tests ? 1 : 0;
}
