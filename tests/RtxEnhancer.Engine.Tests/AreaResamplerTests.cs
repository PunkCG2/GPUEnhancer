using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class AreaResamplerTests
{
    // Resamples one plane: horizontal weights for the width, vertical weights for the height.
    private static byte[] Resample(byte[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new byte[dstW * dstH];
        var temp = new float[srcH * dstW];
        AreaResampler.Resample(src, srcW, srcH,
            AreaResampler.Create(srcW, dstW), AreaResampler.Create(srcH, dstH), temp, dst);
        return dst;
    }

    [Fact]
    public void Identity_at_same_size()
    {
        var src = new byte[5 * 4];
        new Random(7).NextBytes(src);

        byte[] dst = Resample(src, 5, 4, 5, 4);

        Assert.Equal(src, dst);
    }

    [Fact]
    public void Exact_2_to_1_is_the_mean_of_each_2x2_block()
    {
        byte[] src = [0, 10, 20, 30,
                      40, 50, 60, 70];

        byte[] dst = Resample(src, 4, 2, 2, 1);

        Assert.Equal(25, dst[0]);   // mean of 0, 10, 40, 50
        Assert.Equal(45, dst[1]);   // mean of 20, 30, 60, 70
    }

    [Fact]
    public void Exact_4_to_1_is_the_mean_of_four_columns()
    {
        // Every row holds 0, 10, .. 70 across; the four rows are identical.
        var src = new byte[8 * 4];
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 8; x++)
                src[y * 8 + x] = (byte)(x * 10);

        byte[] dst = Resample(src, 8, 4, 2, 1);

        Assert.Equal(15, dst[0]);   // mean of 0..30
        Assert.Equal(55, dst[1]);   // mean of 40..70
    }

    [Fact]
    public void A_mean_is_rounded_to_the_nearest_byte()
    {
        byte[] src = [0, 1, 1, 1,     // mean 0.75 -> 1
                      0, 0, 0, 1];    // mean 0.25 -> 0

        byte[] dst = Resample(src, 4, 2, 1, 2);

        Assert.Equal(1, dst[0]);
        Assert.Equal(0, dst[1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(94)]
    [InlineData(255)]
    public void Constant_stays_constant_at_non_integer_ratio(byte value)
    {
        byte[] src = Enumerable.Repeat(value, 7 * 5).ToArray();

        byte[] dst = Resample(src, 7, 5, 3, 2);

        Assert.Equal(3 * 2, dst.Length);
        Assert.All(dst, v => Assert.Equal(value, v));
    }

    [Fact]
    public void Weights_sum_to_one_per_output_pixel()
    {
        AreaResampler.Weights weights = AreaResampler.Create(11, 4);

        Assert.Equal(4, weights.Count);
        for (int i = 0; i < weights.Count; i++)
            Assert.Equal(1f, weights.SumOf(i), 5);
    }
}
