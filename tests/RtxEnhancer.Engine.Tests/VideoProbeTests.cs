using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class VideoProbeTests : IDisposable
{
    private readonly VideoTestMedia _media = new();

    [Fact]
    public void Basic()
    {
        var info = VideoProbe.Probe(_media.Basic);

        Assert.Equal((320, 240), (info.Width, info.Height));
        Assert.Equal((30, 1), (info.FpsNum, info.FpsDen));
        Assert.False(info.IsVariableFrameRate);
        Assert.True(info.HasAudio);
        Assert.Equal("aac", info.AudioCodec);
        Assert.True(Math.Abs(info.Duration.TotalSeconds - 2.0) < 0.1, $"duracion {info.Duration}");
        Assert.True(Math.Abs(info.EstimatedFrames - 60) <= 2, $"fotogramas {info.EstimatedFrames}");
        Assert.Equal(0, info.Rotation);
        Assert.False(info.IsHdr);
    }

    [Theory]
    [InlineData("avi")]
    [InlineData("mkv")]
    [InlineData("flv")]
    public void Containers(string ext)
    {
        string path = ext switch
        {
            "avi" => _media.ClipAvi,
            "mkv" => _media.ClipMkv,
            _ => _media.ClipFlv,
        };
        string expectedAudio = ext switch
        {
            "avi" => "mp3",
            "mkv" => "opus",
            _ => "aac",
        };

        var info = VideoProbe.Probe(path);

        Assert.Equal((320, 240), (info.Width, info.Height));
        Assert.True(info.HasAudio);
        Assert.Equal(expectedAudio, info.AudioCodec);
    }

    [Fact]
    public void Silent()
    {
        var info = VideoProbe.Probe(_media.Silent);

        Assert.False(info.HasAudio);
        Assert.Null(info.AudioCodec);
    }

    [Fact]
    public void Vfr()
    {
        var info = VideoProbe.Probe(_media.Vfr);

        Assert.True(info.IsVariableFrameRate);
    }

    [Fact]
    public void Rotated()
    {
        var info = VideoProbe.Probe(_media.Rotated);

        Assert.Equal(90, info.Rotation);
        Assert.Equal((240, 320), (info.Width, info.Height));
    }

    [Fact]
    public void Matrix_601_tag()
    {
        var info = VideoProbe.Probe(_media.Sd601);

        Assert.Equal(ColorMatrix.Bt601, info.ColorSpace.Matrix);
    }

    [Fact]
    public void Matrix_by_height()
    {
        // Untagged 240-high clip: the matrix follows the height rule.
        var info = VideoProbe.Probe(_media.Basic);

        Assert.Equal(ColorMatrix.Bt601, info.ColorSpace.Matrix);
    }

    [Fact]
    public void Full_range()
    {
        var info = VideoProbe.Probe(_media.Full);

        Assert.True(info.ColorSpace.FullRange);
    }

    [Fact]
    public void Not_a_video()
    {
        Assert.Throws<EngineException>(() => VideoProbe.Probe(_media.NotVideoPng));
        Assert.Throws<EngineException>(() => VideoProbe.Probe(_media.NotVideoText));
    }

    [Fact]
    public void Unicode_path()
    {
        var info = VideoProbe.Probe(_media.Unicode);

        Assert.Equal((320, 240), (info.Width, info.Height));
    }

    public void Dispose() => _media.Dispose();
}
