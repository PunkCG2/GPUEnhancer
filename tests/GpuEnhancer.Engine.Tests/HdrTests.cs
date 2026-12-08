using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

// Validation of HDR jobs: each refusal happens before any file or process is touched. The conversion itself is
// tested in FfmpegPipePipelineTests (fake core) and HdrNativeTests (real core).
public sealed class HdrTests : IDisposable
{
    private readonly VideoTestMedia _media = new();
    private readonly FakeCore _core = new();

    public void Dispose() => _media.Dispose();

    private string Out(string name) => Path.Combine(_media.Dir, name);

    [Fact]
    public void Hdr_with_h264_is_rejected()
    {
        string output = Out("h264_hdr.mp4");

        var ex = Assert.Throws<EngineException>(() => new FfmpegPipePipeline(_core).Run(new VideoJob(_media.Basic,
            output, new ScaleRequest.Factor(2), 4, Codec: VideoCodec.H264, Hdr: new HdrSettings())));

        Assert.Equal(EngineText.Get("Err_HdrNeedsTenBit"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Theory]
    [InlineData(201, 100, 50, 1000)]
    [InlineData(-1, 100, 50, 1000)]
    [InlineData(100, 201, 50, 1000)]
    [InlineData(100, 100, 9, 1000)]
    [InlineData(100, 100, 101, 1000)]
    [InlineData(100, 100, 50, 399)]
    [InlineData(100, 100, 50, 2001)]
    public void Hdr_settings_out_of_range_are_rejected(int contrast, int saturation, int middleGray, int maxNits)
    {
        string output = Out("range_hdr.mp4");
        var settings = new HdrSettings(contrast, saturation, middleGray, maxNits);

        var ex = Assert.Throws<EngineException>(() => new FfmpegPipePipeline(_core).Run(new VideoJob(_media.Basic,
            output, new ScaleRequest.Factor(2), 4, Hdr: settings)));

        Assert.Equal(EngineText.Get("Err_HdrSettingsRange"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Hdr_settings_at_the_limits_are_valid()
    {
        Assert.True(new HdrSettings(0, 200, 10, 400).IsValid);
        Assert.True(new HdrSettings(200, 0, 100, 2000).IsValid);
        Assert.True(new HdrSettings().IsValid);
    }

    [Fact]
    public void Hdr_unavailable_is_rejected_with_its_message()
    {
        _core.HdrAvailable = false;
        string output = Out("unavailable_hdr.mp4");

        var ex = Assert.Throws<EngineException>(() => new FfmpegPipePipeline(_core).Run(new VideoJob(_media.Basic,
            output, new ScaleRequest.Factor(2), 4, Hdr: new HdrSettings())));

        Assert.Equal(EngineText.Get("Err_HdrUnavailable"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Hdr_with_encode_max_side_is_rejected()
    {
        string output = Out("maxside_hdr.mp4");

        Assert.Throws<ArgumentException>(() => new FfmpegPipePipeline(_core).Run(new VideoJob(_media.Basic, output,
            new ScaleRequest.Factor(2), 4, EncodeMaxSide: 640, Hdr: new HdrSettings())));
        Assert.False(File.Exists(output));
    }
}
