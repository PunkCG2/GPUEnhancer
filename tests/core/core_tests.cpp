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
