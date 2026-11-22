using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class EncoderQualityTests
{
    private static readonly int[] Steps = [100, 90, 80, 70, 60, 50, 40, 30, 20, 10];

    [Fact]
    public void Quality_80_is_cq_20_for_h264_and_hevc()
    {
        Assert.Equal(20, EncoderQuality.Cq(VideoCodec.H264, 80));
        Assert.Equal(20, EncoderQuality.Cq(VideoCodec.Hevc, 80));
        Assert.Equal(80, EncoderQuality.Default);
    }

    [Theory]
    [InlineData(VideoCodec.Hevc)]
    [InlineData(VideoCodec.H264)]
    [InlineData(VideoCodec.Av1)]
    public void Cq_falls_as_quality_rises(VideoCodec codec)
    {
        // Steps runs from the highest quality down, so the values must rise strictly along it.
        int[] cq = Steps.Select(q => EncoderQuality.Cq(codec, q)).ToArray();

        for (int i = 1; i < cq.Length; i++)
            Assert.True(cq[i] > cq[i - 1], $"{codec}: {cq[i - 1]} then {cq[i]} at quality {Steps[i]}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(85)]
    [InlineData(110)]
    public void Invalid_quality_is_rejected(int quality)
    {
        Assert.False(EncoderQuality.IsValid(quality));
        Assert.Throws<ArgumentOutOfRangeException>(() => EncoderQuality.Cq(VideoCodec.Hevc, quality));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(100)]
    public void Valid_quality_is_accepted(int quality)
    {
        Assert.True(EncoderQuality.IsValid(quality));
    }
}
