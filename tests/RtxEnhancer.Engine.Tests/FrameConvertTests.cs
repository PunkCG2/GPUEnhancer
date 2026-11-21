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
        FrameConvert.RgbPlanarToNv12(rgb, W, H, colorSpace, back);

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
        FrameConvert.RgbPlanarToRgba(rgb, W, H, back);

        for (int i = 0; i < W * H; i++)
        {
            Assert.Equal(rgba[i * 4], back[i * 4]);
            Assert.Equal(rgba[i * 4 + 1], back[i * 4 + 1]);
            Assert.Equal(rgba[i * 4 + 2], back[i * 4 + 2]);
            Assert.Equal(255, back[i * 4 + 3]);
        }
    }

    [Fact]
    public void Rgb_output_is_clamped_to_bytes()
    {
        // Planes: R = 1.7 (above range), G = -0.3 (below range), B = 0.5.
        var rgb = new float[3 * 2 * 2];
        Array.Fill(rgb, 1.7f, 0, 4);
        Array.Fill(rgb, -0.3f, 4, 4);
        Array.Fill(rgb, 0.5f, 8, 4);
        var rgba = new byte[2 * 2 * 4];

        FrameConvert.RgbPlanarToRgba(rgb, 2, 2, rgba);

        Assert.Equal(255, rgba[0]);
        Assert.Equal(0, rgba[1]);
        Assert.Equal(128, rgba[2]);
    }
}
