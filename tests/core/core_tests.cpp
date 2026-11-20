// core_tests.cpp - native tests for rtxenh.dll (real D3D11 device and NGX VSR on the GPU).
// No test framework: CHECK counts failures and prints file, line and expression.
// Each test is one function; main prints PASS <name> or FAIL <name> and returns 1 if any failed.

#include "rtxenh.h"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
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

static rtxenh_frame make_frame(uint32_t w, uint32_t h, uint32_t stride, void* data)
{
    rtxenh_frame f = {};
    f.struct_size = sizeof(rtxenh_frame);
    f.mem = RTXENH_MEM_CPU;
    f.format = RTXENH_FMT_RGBA8;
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

static rtxenh_session* open_session()
{
    rtxenh_session* s = nullptr;
    rtxenh_status st = rtxenh_session_create(nullptr, &s);
    CHECK(st == RTXENH_OK);
    return st == RTXENH_OK ? s : nullptr;
}

// ---------------------------------------------------------------------------
// Tests

static void test_abi_version()
{
    CHECK(rtxenh_abi_version() == 1);
}

static void test_null_args()
{
    CHECK(rtxenh_session_create(nullptr, nullptr) == RTXENH_ERR_INVALID_ARG);

    rtxenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(rtxenh_query_capabilities(nullptr, &caps) == RTXENH_ERR_INVALID_ARG);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(nullptr, 64, 48, 128, 96, 4, &v) == RTXENH_ERR_INVALID_ARG);
    CHECK(v == nullptr);

    rtxenh_session_destroy(nullptr);
    rtxenh_vsr_destroy(nullptr);
}

static void test_session_and_caps()
{
    rtxenh_session* s = nullptr;
    CHECK(rtxenh_session_create(nullptr, &s) == RTXENH_OK);
    if (!s) return;

    rtxenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(rtxenh_query_capabilities(s, &caps) == RTXENH_OK);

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

    rtxenh_session_destroy(s);
}

static void test_missing_dll()
{
    rtxenh_session* s = nullptr;
    CHECK(rtxenh_session_create(L"C:\\Windows", &s) == RTXENH_ERR_MISSING_DLL);
    CHECK(s == nullptr);
    const char* msg = rtxenh_last_error_message();
    CHECK(msg != nullptr && std::strstr(msg, "nvngx_vsr.dll") != nullptr);
    rtxenh_session_destroy(s);
}

static void test_vsr_bad_args()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, 640, 360, 1280, 720, 0, &v) == RTXENH_ERR_INVALID_ARG);   // quality 0
    CHECK(rtxenh_vsr_create(s, 640, 360, 1280, 720, 5, &v) == RTXENH_ERR_INVALID_ARG);   // quality 5
    CHECK(rtxenh_vsr_create(s, 0, 100, 100, 100, 4, &v) == RTXENH_ERR_INVALID_ARG);      // in width 0
    CHECK(rtxenh_vsr_create(s, 1024, 64, 4097, 64, 4, &v) == RTXENH_ERR_INVALID_ARG);    // > 4x wide
    CHECK(rtxenh_vsr_create(s, 64, 64, 32, 32, 4, &v) == RTXENH_ERR_INVALID_ARG);        // smaller output
    CHECK(rtxenh_vsr_create(s, 8192, 64, 16385, 128, 4, &v) == RTXENH_ERR_INVALID_ARG);  // out width > 16384
    CHECK(v == nullptr);
    rtxenh_vsr_destroy(v);

    rtxenh_session_destroy(s);
}

static void test_vsr_2x()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t iw = 640, ih = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_gradient(iw, ih, iw * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, iw, ih, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_frame(iw, ih, iw * 4, in.data());
        rtxenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);

        bool nonzero = false;
        for (size_t i = 0; i < out.size(); i += 4)
            if (out[i] || out[i + 1] || out[i + 2]) { nonzero = true; break; }
        CHECK(nonzero);

        const double mi = mean_r(in, iw, ih, iw * 4);
        const double mo = mean_r(out, ow, oh, ow * 4);
        std::printf("  info: mean R in=%.2f out=%.2f\n", mi, mo);
        CHECK(std::fabs(mi - mo) <= 3.0);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_vsr_odd_sizes()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    struct Case { uint32_t iw, ih, ow, oh; };
    const Case cases[] = { {101, 57, 333, 211}, {1, 1, 4, 4} };
    for (const Case& c : cases) {
        rtxenh_vsr* v = nullptr;
        CHECK(rtxenh_vsr_create(s, c.iw, c.ih, c.ow, c.oh, 4, &v) == RTXENH_OK);
        if (!v) continue;
        std::vector<uint8_t> in = make_gradient(c.iw, c.ih, c.iw * 4, 0);
        std::vector<uint8_t> out(size_t(c.ow) * c.oh * 4, 0);
        rtxenh_frame fi = make_frame(c.iw, c.ih, c.iw * 4, in.data());
        rtxenh_frame fo = make_frame(c.ow, c.oh, c.ow * 4, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
        rtxenh_vsr_destroy(v);
    }

    rtxenh_session_destroy(s);
}

static void test_vsr_1x()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 320, h = 240;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_frame(w, h, w * 4, in.data());
        rtxenh_frame fo = make_frame(w, h, w * 4, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_vsr_stride()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> tight = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> padded = make_gradient(w, h, w * 4 + 64, 0xFF);
    std::vector<uint8_t> out_tight(size_t(ow) * oh * 4, 0);
    std::vector<uint8_t> out_padded(size_t(ow) * oh * 4, 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi1 = make_frame(w, h, w * 4, tight.data());
        rtxenh_frame fo1 = make_frame(ow, oh, ow * 4, out_tight.data());
        CHECK(rtxenh_vsr_process(v, &fi1, &fo1) == RTXENH_OK);

        rtxenh_frame fi2 = make_frame(w, h, w * 4 + 64, padded.data());
        rtxenh_frame fo2 = make_frame(ow, oh, ow * 4, out_padded.data());
        CHECK(rtxenh_vsr_process(v, &fi2, &fo2) == RTXENH_OK);

        CHECK(rgb_equal(out_tight, out_padded, ow, oh));
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_vsr_frame_mismatch()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        const rtxenh_frame fi = make_frame(w, h, w * 4, in.data());
        rtxenh_frame fo = make_frame(ow, oh, ow * 4, out.data());

        rtxenh_frame bad = fi;
        bad.width = 641;                                                    // width differs from creation
        CHECK(rtxenh_vsr_process(v, &bad, &fo) == RTXENH_ERR_INVALID_ARG);

        bad = fi;
        bad.struct_size = 0;
        CHECK(rtxenh_vsr_process(v, &bad, &fo) == RTXENH_ERR_INVALID_ARG);

        bad = fi;
        bad.data = nullptr;
        CHECK(rtxenh_vsr_process(v, &bad, &fo) == RTXENH_ERR_INVALID_ARG);

        bad = fi;
        bad.stride = w * 4 - 4;                                             // stride < width * 4
        CHECK(rtxenh_vsr_process(v, &bad, &fo) == RTXENH_ERR_INVALID_ARG);

        rtxenh_frame badout = fo;
        badout.width = 1281;                                                // output width differs
        CHECK(rtxenh_vsr_process(v, &fi, &badout) == RTXENH_ERR_INVALID_ARG);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_vsr_d3d11_mem()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_frame(w, h, w * 4, nullptr);
        fi.mem = RTXENH_MEM_D3D11;
        rtxenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_ERR_NOT_IMPLEMENTED);

        fi = make_frame(w, h, w * 4, in.data());
        fo.mem = RTXENH_MEM_D3D11;
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_ERR_NOT_IMPLEMENTED);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_error_message()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, 64, 64, 64, 64, 0, &v) == RTXENH_ERR_INVALID_ARG);
    CHECK(std::strlen(rtxenh_last_error_message()) > 0);

    rtxenh_capabilities caps = {};
    caps.struct_size = sizeof(caps);
    CHECK(rtxenh_query_capabilities(s, &caps) == RTXENH_OK);
    CHECK(std::strlen(rtxenh_last_error_message()) == 0);

    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_reuse()
{
    const uint32_t w = 64, h = 48, ow = 128, oh = 96;
    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);

    rtxenh_session* s = open_session();
    if (s) {
        rtxenh_vsr* v = nullptr;
        CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
        if (v) {
            rtxenh_frame fi = make_frame(w, h, w * 4, in.data());
            rtxenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
            for (int i = 0; i < 10; ++i)
                CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
        }
        rtxenh_vsr_destroy(v);
        rtxenh_session_destroy(s);
    }

    for (int i = 0; i < 3; ++i) {
        rtxenh_session* s2 = nullptr;
        CHECK(rtxenh_session_create(nullptr, &s2) == RTXENH_OK);
        rtxenh_session_destroy(s2);
    }
}

// ---------------------------------------------------------------------------

// ---------------------------------------------------------------------------
// NV12 helpers and tests (M2 task 1). NV12 in CPU memory: Y plane of `height` rows, then the interleaved
// UV plane of `height / 2` rows, both with the same `stride`. UV plane starts at stride * height.

static rtxenh_frame make_nv12_frame(uint32_t w, uint32_t h, uint32_t stride, void* data)
{
    rtxenh_frame f = make_frame(w, h, stride, data);
    f.format = RTXENH_FMT_NV12;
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
    rtxenh_session* s = open_session();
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

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v) == RTXENH_OK);
    if (v) {
        std::vector<uint8_t> out(size_t(w) * h * 4, 0);
        for (const Case& c : cases) {
            std::vector<uint8_t> in = make_nv12_solid(w, h, w, c.y, c.cb, c.cr);
            rtxenh_frame fi = make_nv12_frame(w, h, w, in.data());
            rtxenh_frame fo = make_frame(w, h, w * 4, out.data());
            const rtxenh_status pst = rtxenh_vsr_process(v, &fi, &fo);
            if (pst != RTXENH_OK) std::printf("  info: process status=%d error=\"%s\"\n", (int)pst, rtxenh_last_error_message());
            CHECK(pst == RTXENH_OK);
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
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_rgba_to_nv12_709()
{
    rtxenh_session* s = open_session();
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

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v) == RTXENH_OK);
    if (v) {
        std::vector<uint8_t> out(nv12_bytes(w, h), 0);
        for (const Case& c : cases) {
            std::vector<uint8_t> in = make_rgba_solid(w, h, c.R, c.G, c.B);
            rtxenh_frame fi = make_frame(w, h, w * 4, in.data());
            rtxenh_frame fo = make_nv12_frame(w, h, w, out.data());
            CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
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
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_nv12_roundtrip()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t iw = 640, ih = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_nv12_solid(iw, ih, iw, 63, 102, 240);
    // Output buffer of exactly the NV12 size for ow x oh, pre-filled with 0.
    std::vector<uint8_t> out(nv12_bytes(ow, oh), 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, iw, ih, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_nv12_frame(iw, ih, iw, in.data());
        rtxenh_frame fo = make_nv12_frame(ow, oh, ow, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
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
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_nv12_matrix_601()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, 81, 90, 240);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    rtxenh_frame fi = make_nv12_frame(w, h, w, in.data());
    rtxenh_frame fo = make_frame(w, h, w * 4, out.data());

    rtxenh_vsr* v601 = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v601) == RTXENH_OK);
    if (v601) {
        CHECK(rtxenh_vsr_set_colorspace(v601, RTXENH_MATRIX_BT601, 0) == RTXENH_OK);
        CHECK(rtxenh_vsr_process(v601, &fi, &fo) == RTXENH_OK);
        const double mr = mean_channel(out, w, h, w * 4, 0);
        const double mg = mean_channel(out, w, h, w * 4, 1);
        const double mb = mean_channel(out, w, h, w * 4, 2);
        std::printf("  info: BT601 NV12 (81,90,240) mean RGB=(%.2f,%.2f,%.2f)\n", mr, mg, mb);
        CHECK(std::fabs(mr - 255.0) <= 6.0);
        CHECK(std::fabs(mg - 0.0) <= 6.0);
        CHECK(std::fabs(mb - 0.0) <= 6.0);
    }
    rtxenh_vsr_destroy(v601);

    // Same input with the default (BT.709): must not look like pure red.
    rtxenh_vsr* v709 = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v709) == RTXENH_OK);
    if (v709) {
        CHECK(rtxenh_vsr_process(v709, &fi, &fo) == RTXENH_OK);
        const double mg = mean_channel(out, w, h, w * 4, 1);
        const double mb = mean_channel(out, w, h, w * 4, 2);
        std::printf("  info: BT709 NV12 (81,90,240) mean G=%.2f B=%.2f\n", mg, mb);
        CHECK(std::fabs(mg) > 8.0 || std::fabs(mb) > 8.0);
    }
    rtxenh_vsr_destroy(v709);
    rtxenh_session_destroy(s);
}

static void test_nv12_full_range()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, 16, 128, 128);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    rtxenh_frame fi = make_nv12_frame(w, h, w, in.data());
    rtxenh_frame fo = make_frame(w, h, w * 4, out.data());

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v) == RTXENH_OK);
    if (v) {
        CHECK(rtxenh_vsr_set_colorspace(v, RTXENH_MATRIX_BT709, 1) == RTXENH_OK);
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
        const double full = mean_channel(out, w, h, w * 4, 0);
        std::printf("  info: full range NV12 (16,128,128) mean R=%.2f G=%.2f B=%.2f\n", full,
                    mean_channel(out, w, h, w * 4, 1), mean_channel(out, w, h, w * 4, 2));
        CHECK(std::fabs(full - 16.0) <= 3.0);
        CHECK(std::fabs(mean_channel(out, w, h, w * 4, 1) - 16.0) <= 3.0);
        CHECK(std::fabs(mean_channel(out, w, h, w * 4, 2) - 16.0) <= 3.0);

        CHECK(rtxenh_vsr_set_colorspace(v, RTXENH_MATRIX_BT709, 0) == RTXENH_OK);
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
        const double limited = mean_channel(out, w, h, w * 4, 0);
        std::printf("  info: limited range NV12 (16,128,128) mean R=%.2f\n", limited);
        CHECK(std::fabs(limited - 0.0) <= 3.0);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_nv12_stride()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720, ostride = 1344;
    std::vector<uint8_t> in_tight = make_nv12_gradient(w, h, w, 0);
    std::vector<uint8_t> in_padded = make_nv12_gradient(w, h, 704, 0xFF);
    std::vector<uint8_t> out_tight(nv12_bytes(ow, oh), 0);
    std::vector<uint8_t> out_padded(nv12_bytes(ostride, oh), 0xAA);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi1 = make_nv12_frame(w, h, w, in_tight.data());
        rtxenh_frame fo1 = make_nv12_frame(ow, oh, ow, out_tight.data());
        CHECK(rtxenh_vsr_process(v, &fi1, &fo1) == RTXENH_OK);

        rtxenh_frame fi2 = make_nv12_frame(w, h, 704, in_padded.data());
        rtxenh_frame fo2 = make_nv12_frame(ow, oh, ostride, out_padded.data());
        CHECK(rtxenh_vsr_process(v, &fi2, &fo2) == RTXENH_OK);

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
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_nv12_odd_rejected()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, 101, 57, 333, 211, 4, &v) == RTXENH_OK);
    if (v) {
        std::vector<uint8_t> in(101 * 57 * 2, 0);
        std::vector<uint8_t> out_rgba(size_t(333) * 211 * 4, 0);
        std::vector<uint8_t> out_nv12(333 * 211 * 2, 0);
        std::vector<uint8_t> in_rgba(size_t(101) * 57 * 4, 0);

        rtxenh_frame fi = make_nv12_frame(101, 57, 101, in.data());
        rtxenh_frame fo = make_frame(333, 211, 333 * 4, out_rgba.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_ERR_INVALID_ARG);

        rtxenh_frame ri = make_frame(101, 57, 101 * 4, in_rgba.data());
        rtxenh_frame no = make_nv12_frame(333, 211, 333, out_nv12.data());
        CHECK(rtxenh_vsr_process(v, &ri, &no) == RTXENH_ERR_INVALID_ARG);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_nv12_small_stride()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360;
    std::vector<uint8_t> in(size_t(600) * h * 2, 0);
    std::vector<uint8_t> out(size_t(w) * h * 4, 0);
    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, w, h, 1, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_nv12_frame(w, h, 600, in.data());   // stride 600 < width 640
        rtxenh_frame fo = make_frame(w, h, w * 4, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_ERR_INVALID_ARG);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_colorspace_bad_args()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, 640, 360, 640, 360, 1, &v) == RTXENH_OK);
    if (v) {
        CHECK(rtxenh_vsr_set_colorspace(nullptr, 0, 0) == RTXENH_ERR_INVALID_ARG);
        CHECK(rtxenh_vsr_set_colorspace(v, 2, 0) == RTXENH_ERR_INVALID_ARG);
        CHECK(rtxenh_vsr_set_colorspace(v, 0, 2) == RTXENH_ERR_INVALID_ARG);
        CHECK(rtxenh_vsr_set_colorspace(v, -1, 0) == RTXENH_ERR_INVALID_ARG);
        CHECK(rtxenh_vsr_set_colorspace(v, 0, -1) == RTXENH_ERR_INVALID_ARG);
        CHECK(rtxenh_vsr_set_colorspace(v, RTXENH_MATRIX_BT601, 1) == RTXENH_OK);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_mixed_formats()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> nv12_in = make_nv12_solid(w, h, w, 63, 102, 240);
    std::vector<uint8_t> rgba_in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> rgba_out(size_t(ow) * oh * 4, 0);
    std::vector<uint8_t> nv12_out(nv12_bytes(ow, oh), 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        for (int i = 0; i < 6; ++i) {
            rtxenh_frame fi = make_nv12_frame(w, h, w, nv12_in.data());
            rtxenh_frame fo = make_frame(ow, oh, ow * 4, rgba_out.data());
            CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);

            rtxenh_frame ri = make_frame(w, h, w * 4, rgba_in.data());
            rtxenh_frame no = make_nv12_frame(ow, oh, ow, nv12_out.data());
            CHECK(rtxenh_vsr_process(v, &ri, &no) == RTXENH_OK);
        }
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

static void test_nv12_detail_kept()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> in = make_nv12_solid(w, h, w, 128, 128, 128);
    for (uint32_t y = 0; y < h; ++y)
        for (uint32_t x = 0; x < w; ++x)
            in[size_t(y) * w + x] = ((x / 8 + y / 8) % 2 == 0) ? 40 : 200;
    std::vector<uint8_t> out(nv12_bytes(ow, oh), 0);

    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_nv12_frame(w, h, w, in.data());
        rtxenh_frame fo = make_nv12_frame(ow, oh, ow, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
        const double sd = stddev_y(out, ow, oh, ow);
        std::printf("  info: checkerboard output Y stddev=%.2f\n", sd);
        CHECK(sd > 60.0);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

// The RGBA path must still work on a session that has already converted NV12.
static void test_rgba_after_nv12()
{
    rtxenh_session* s = open_session();
    if (!s) return;

    const uint32_t w = 640, h = 360, ow = 1280, oh = 720;
    std::vector<uint8_t> nv12_in = make_nv12_solid(w, h, w, 63, 102, 240);
    std::vector<uint8_t> nv12_out(nv12_bytes(ow, oh), 0);
    rtxenh_vsr* vn = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &vn) == RTXENH_OK);
    if (vn) {
        rtxenh_frame fi = make_nv12_frame(w, h, w, nv12_in.data());
        rtxenh_frame fo = make_nv12_frame(ow, oh, ow, nv12_out.data());
        CHECK(rtxenh_vsr_process(vn, &fi, &fo) == RTXENH_OK);
    }
    rtxenh_vsr_destroy(vn);

    std::vector<uint8_t> in = make_gradient(w, h, w * 4, 0);
    std::vector<uint8_t> out(size_t(ow) * oh * 4, 0);
    rtxenh_vsr* v = nullptr;
    CHECK(rtxenh_vsr_create(s, w, h, ow, oh, 4, &v) == RTXENH_OK);
    if (v) {
        rtxenh_frame fi = make_frame(w, h, w * 4, in.data());
        rtxenh_frame fo = make_frame(ow, oh, ow * 4, out.data());
        CHECK(rtxenh_vsr_process(v, &fi, &fo) == RTXENH_OK);
        const double mi = mean_r(in, w, h, w * 4);
        const double mo = mean_r(out, ow, oh, ow * 4);
        std::printf("  info: after nv12 mean R in=%.2f out=%.2f\n", mi, mo);
        CHECK(std::fabs(mi - mo) <= 3.0);
    }
    rtxenh_vsr_destroy(v);
    rtxenh_session_destroy(s);
}

struct TestCase {
    const char* name;
    void (*fn)();
};

static const TestCase kTests[] = {
    { "abi_version",        test_abi_version },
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
