using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class EncoderProbeTests
{
    private const string WithoutAv1 =
        " V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)\n" +
        " V....D hevc_nvenc           NVIDIA NVENC hevc encoder (codec hevc)\n" +
        " A....D aac                  AAC (Advanced Audio Coding)\n";

    private const string WithAv1 = WithoutAv1 +
        " V....D av1_nvenc            NVIDIA NVENC av1 encoder (codec av1)\n";

    [Fact]
    public void Probe_is_false_for_an_ffmpeg_that_does_not_list_av1()
    {
        bool tested = false;

        bool available = EncoderProbe.Av1Available(WithoutAv1, () =>
        {
            tested = true;
            return true;
        });

        Assert.False(available);
        Assert.False(tested, "The test encode must not run when the encoder is not listed.");
    }

    [Fact]
    public void Probe_is_false_when_the_encoder_list_is_missing()
    {
        bool tested = false;

        Assert.False(EncoderProbe.Av1Available(null, () =>
        {
            tested = true;
            return true;
        }));
        Assert.False(tested);
    }

    [Fact]
    public void Probe_is_true_when_av1_is_listed_and_the_test_encode_succeeds()
    {
        Assert.True(EncoderProbe.Av1Available(WithAv1, () => true));
    }

    [Fact]
    public void Probe_is_false_when_av1_is_listed_but_the_test_encode_fails()
    {
        Assert.False(EncoderProbe.Av1Available(WithAv1, () => false));
    }
}
