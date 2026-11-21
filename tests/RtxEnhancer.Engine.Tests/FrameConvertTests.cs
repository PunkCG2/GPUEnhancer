using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class FrameConvertTests
{
    private const int W = 16;
    private const int H = 8;

    public static TheoryData<ColorMatrix, bool> ColorSpaces => new()
    {
        { ColorMatrix.Bt709, false },
        { ColorMatrix.Bt709, true },
        { ColorMatrix.Bt601, false },
        { ColorMatrix.Bt601, true },
    };

    // A smooth NV12 frame whose chroma is constant over each 2x2 block, so the chroma round trip is exact.
    private static byte[] SmoothNv12()
    {
        var nv12 = new byte[FrameLayout.ByteCount(PixelFormat.Nv12, W, H)];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                nv12[y * W + x] = (byte)(60 + (x * 3 + y * 5) % 100);

        int uv = W * H;
        for (int cy = 0; cy < H / 2; cy++)
            for (int cx = 0; cx < W / 2; cx++)
            {
                nv12[uv + (cy * (W / 2) + cx) * 2] = (byte)(100 + cx % 16);
                nv12[uv + (cy * (W / 2) + cx) * 2 + 1] = (byte)(130 - cy % 16);
            }
        return nv12;
    }

    [Theory]
    [MemberData(nameof(ColorSpaces))]
    public void Nv12_round_trip_is_within_2(ColorMatrix matrix, bool fullRange)
    {
        var colorSpace = new ColorSpace(matrix, fullRange);
        byte[] original = SmoothNv12();
        var rgb = new float[3 * W * H];
        var back = new byte[original.Length];

        FrameConvert.Nv12ToRgbPlanar(original, W, H, colorSpace, rgb);
        FrameConvert.RgbPlanarToNv12(ToBytes(rgb), W, H, colorSpace, back);

        for (int i = 0; i < original.Length; i++)
            Assert.True(Math.Abs(original[i] - back[i]) <= 2, $"byte {i}: {original[i]} -> {back[i]}");
    }

    [Theory]
    [InlineData(ColorMatrix.Bt709, false)]
    [InlineData(ColorMatrix.Bt601, false)]
    [InlineData(ColorMatrix.Bt709, true)]
    [InlineData(ColorMatrix.Bt601, true)]
    public void White_and_black_use_the_range_of_each_colour_space(ColorMatrix matrix, bool fullRange)
    {
        var colorSpace = new ColorSpace(matrix, fullRange);
        byte whiteY = fullRange ? (byte)255 : (byte)235;
        byte blackY = fullRange ? (byte)0 : (byte)16;

        Assert.All(ReadBack(whiteY, colorSpace), v => Assert.Equal(1f, v, 3));
        Assert.All(ReadBack(blackY, colorSpace), v => Assert.Equal(0f, v, 3));
    }

    // What the model files do on the GPU: clip to 0..1, scale to 0..255, round to nearest.
    private static byte[] ToBytes(float[] planar) =>
        planar.Select(v => (byte)(Math.Clamp(v, 0f, 1f) * 255f + 0.5f)).ToArray();

    [Theory]
    [InlineData(ColorMatrix.Bt709, false)]
    [InlineData(ColorMatrix.Bt601, false)]
    [InlineData(ColorMatrix.Bt709, true)]
    [InlineData(ColorMatrix.Bt601, true)]
    public void White_and_black_bytes_give_the_range_of_each_colour_space(ColorMatrix matrix, bool fullRange)
    {
        var colorSpace = new ColorSpace(matrix, fullRange);
        var nv12 = new byte[FrameLayout.ByteCount(PixelFormat.Nv12, 2, 2)];

        FrameConvert.RgbPlanarToNv12(Enumerable.Repeat((byte)255, 12).ToArray(), 2, 2, colorSpace, nv12);
        Assert.Equal(fullRange ? [255, 255, 255, 255, 128, 128] : new byte[] { 235, 235, 235, 235, 128, 128 }, nv12);

        FrameConvert.RgbPlanarToNv12(new byte[12], 2, 2, colorSpace, nv12);
        Assert.Equal(fullRange ? [0, 0, 0, 0, 128, 128] : new byte[] { 16, 16, 16, 16, 128, 128 }, nv12);
    }

    [Fact]
    public void Chroma_is_the_mean_of_its_2x2_block()
    {
        // Full range BT.709. One block: two red pixels and two black ones. Cr of red is 0.5 (code 255.5 -> 255),
        // of black 0 (code 128); the mean of the four is 128 + 127.5 / 2 = 191.75 -> 192.
        byte[] rgb = [255, 255, 0, 0,   0, 0, 0, 0,   0, 0, 0, 0];
        var nv12 = new byte[6];

        FrameConvert.RgbPlanarToNv12(rgb, 2, 2, new ColorSpace(ColorMatrix.Bt709, FullRange: true), nv12);

        Assert.Equal(192, nv12[5]);
    }

    [Theory]
    [MemberData(nameof(ColorSpaces))]
    public void Yuv_coefficients_give_the_codes_of_the_byte_conversion(ColorMatrix matrix, bool fullRange)
    {
        var colorSpace = new ColorSpace(matrix, fullRange);
        (float[] weight, float[] bias) = FrameConvert.YuvCoefficients(colorSpace);
        var random = new Random(11);
        var nv12 = new byte[6];

        for (int n = 0; n < 300; n++)
        {
            // One colour over a 2x2 block: the chroma mean is the chroma of that colour.
            byte r = (byte)random.Next(256), g = (byte)random.Next(256), b = (byte)random.Next(256);
            byte[] rgb = [r, r, r, r, g, g, g, g, b, b, b, b];
            FrameConvert.RgbPlanarToNv12(rgb, 2, 2, colorSpace, nv12);

            for (int c = 0; c < 3; c++)
            {
                double code = Math.Floor(weight[3 * c] * (r / 255.0) + weight[3 * c + 1] * (g / 255.0)
                    + weight[3 * c + 2] * (b / 255.0) + bias[c]);
                int expected = nv12[c == 0 ? 0 : 3 + c];   // Y, then U at 4 and V at 5
                // Single and double precision can fall on different sides of a rounding boundary: 1 apart at most.
                Assert.True(Math.Abs(code - expected) <= 1, $"colour {r},{g},{b} channel {c}: {code} vs {expected}");
            }
        }
    }

    // A 2x2 NV12 frame with neutral chroma and the given luma; returns its RGB planes.
    private static float[] ReadBack(byte y, ColorSpace colorSpace)
    {
        var nv12 = new byte[FrameLayout.ByteCount(PixelFormat.Nv12, 2, 2)];
        nv12[0] = nv12[1] = nv12[2] = nv12[3] = y;
        nv12[4] = nv12[5] = 128;
        var rgb = new float[3 * 2 * 2];
        FrameConvert.Nv12ToRgbPlanar(nv12, 2, 2, colorSpace, rgb);
        return rgb;
    }

    [Fact]
    public void Rgba_round_trip_keeps_colour_and_sets_alpha_to_255()
    {
        var random = new Random(3);
        var rgba = new byte[W * H * 4];
        random.NextBytes(rgba);
        var rgb = new float[3 * W * H];
        var back = new byte[rgba.Length];

        FrameConvert.RgbaToRgbPlanar(rgba, W, H, rgb);
        FrameConvert.RgbPlanarToRgba(ToBytes(rgb), W, H, back);

        for (int i = 0; i < W * H; i++)
        {
            Assert.Equal(rgba[i * 4], back[i * 4]);
            Assert.Equal(rgba[i * 4 + 1], back[i * 4 + 1]);
            Assert.Equal(rgba[i * 4 + 2], back[i * 4 + 2]);
            Assert.Equal(255, back[i * 4 + 3]);
        }
    }
}
