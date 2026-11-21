using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class AreaResamplerTests
{
    // Resamples one plane: horizontal weights for the width, vertical weights for the height.
    private static float[] Resample(float[] src, int srcW, int srcH, int dstW, int dstH)
    {
        var dst = new float[dstW * dstH];
        var temp = new float[srcH * dstW];
        AreaResampler.Resample(src, srcW, srcH,
            AreaResampler.Create(srcW, dstW), AreaResampler.Create(srcH, dstH), temp, dst);
        return dst;
    }

    [Fact]
    public void Identity_at_same_size()
    {
        var random = new Random(7);
        float[] src = Enumerable.Range(0, 5 * 4).Select(_ => (float)random.NextDouble()).ToArray();

        float[] dst = Resample(src, 5, 4, 5, 4);

        for (int i = 0; i < src.Length; i++)
            Assert.Equal(src[i], dst[i], 6);
    }

    [Fact]
    public void Exact_2_to_1_is_the_mean_of_each_2x2_block()
    {
        float[] src = [0, 1, 2, 3,
                       4, 5, 6, 7];

        float[] dst = Resample(src, 4, 2, 2, 1);

        Assert.Equal(2.5f, dst[0], 5);   // mean of 0, 1, 4, 5
        Assert.Equal(4.5f, dst[1], 5);   // mean of 2, 3, 6, 7
    }

    [Fact]
    public void Exact_4_to_1_is_the_mean_of_four_columns()
    {
        // Every row holds 0..7 across; the four rows are identical.
        var src = new float[8 * 4];
        for (int y = 0; y < 4; y++)
            for (int x = 0; x < 8; x++)
                src[y * 8 + x] = x;

        float[] dst = Resample(src, 8, 4, 2, 1);

        Assert.Equal(1.5f, dst[0], 5);   // mean of 0..3
        Assert.Equal(5.5f, dst[1], 5);   // mean of 4..7
    }

    [Fact]
    public void Constant_stays_constant_at_non_integer_ratio()
    {
        float[] src = Enumerable.Repeat(0.37f, 7 * 5).ToArray();

        float[] dst = Resample(src, 7, 5, 3, 2);

        Assert.Equal(3 * 2, dst.Length);
        foreach (float v in dst)
            Assert.Equal(0.37f, v, 6);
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
