using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

// Real core and real ffmpeg (GPU). A test returns early when the driver or the GPU does not have RTX Video TrueHDR,
// as the AV1 test does when there is no AV1 encoder. A missing gpuenh.dll fails the test.
public sealed class HdrNativeTests : IDisposable
{
    private const string Hdr10Tags = "yuv420p10le,bt2020,smpte2084,bt2020nc";

    private readonly VideoTestMedia _media = new();

    public void Dispose() => _media.Dispose();

    private string Out(string name) => Path.Combine(_media.Dir, name);

    [Fact]
    public void Hdr_video_is_10_bit_bt2020_pq()
    {
        using var core = new NativeCore(AppContext.BaseDirectory);
        if (!core.Capabilities.HdrAvailable) return;

        var sdr = new FfmpegPipePipeline(core).Run(
            new VideoJob(_media.Basic, Out("sdr_2x.mp4"), new ScaleRequest.Factor(2), 4));
        string output = Out("hdr_2x.mp4");
        var hdr = new FfmpegPipePipeline(core).Run(
            new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, Hdr: new HdrSettings()));

        Assert.Equal(sdr.Frames, hdr.Frames);
        Assert.Equal(Hdr10Tags, FfTools.ColorTags(output));
        Assert.Equal("hevc", VideoProbe.Probe(output).VideoCodec);
        Assert.Equal((640, 480), (VideoProbe.Probe(output).Width, VideoProbe.Probe(output).Height));
    }

    [Fact]
    public void Hdr_video_av1_is_10_bit_bt2020_pq()
    {
        if (!EncoderProbe.Av1Available(Location())) return;
        using var core = new NativeCore(AppContext.BaseDirectory);
        if (!core.Capabilities.HdrAvailable) return;

        string output = Out("hdr_av1_2x.mp4");
        new FfmpegPipePipeline(core).Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4,
            Codec: VideoCodec.Av1, Hdr: new HdrSettings()));

        Assert.Equal("av1", VideoProbe.Probe(output).VideoCodec);
        Assert.Equal(Hdr10Tags, FfTools.ColorTags(output));
    }

    [Fact]
    public void Hdr_alone_without_scale_or_fps_runs()
    {
        using var core = new NativeCore(AppContext.BaseDirectory);
        if (!core.Capabilities.HdrAvailable) return;

        string output = Out("hdr_only.mp4");
        var result = new FfmpegPipePipeline(core).Run(new VideoJob(_media.Basic, output, null, 4, Hdr: new HdrSettings()));

        Assert.True(Math.Abs(result.Frames - 60) <= 1, $"fotogramas {result.Frames}");
        Assert.Equal((320, 240), (VideoProbe.Probe(output).Width, VideoProbe.Probe(output).Height));
        Assert.Equal(Hdr10Tags, FfTools.ColorTags(output));
    }

    [Fact]
    public void Hdr_with_scale_and_60_fps_runs()
    {
        using var core = new NativeCore(AppContext.BaseDirectory);
        if (!core.Capabilities.HdrAvailable) return;

        string output = Out("hdr_2x_60.mp4");
        // A 60 fps job needs a FRUC worker (its lanes are at least three). The Engine test project has no real worker
        // to start; the fake one gives frames of the right size, which is what this test checks.
        var result = new FfmpegPipePipeline(core).Run(new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4,
            TargetFps: 60, Hdr: new HdrSettings(), Worker: FakeWorkerTools.Command()));

        Assert.True(Math.Abs(result.Frames - 120) <= 2, $"fotogramas {result.Frames}");
        var info = VideoProbe.Probe(output);
        Assert.Equal((60, 1), (info.FpsNum, info.FpsDen));
        Assert.Equal(Hdr10Tags, FfTools.ColorTags(output));
    }

    [Fact]
    public void Black_source_stays_black_and_white_source_is_bright()
    {
        using var core = new NativeCore(AppContext.BaseDirectory);
        if (!core.Capabilities.HdrAvailable) return;

        string black = Out("black_hdr.mp4");
        string white = Out("white_hdr.mp4");
        new FfmpegPipePipeline(core).Run(new VideoJob(_media.Black, black, null, 4, Hdr: new HdrSettings()));
        new FfmpegPipePipeline(core).Run(new VideoJob(_media.White, white, null, 4, Hdr: new HdrSettings()));

        double blackLuma = FfTools.MeanLuma10(black);
        double whiteLuma = FfTools.MeanLuma10(white);
        Assert.True(blackLuma <= 80, $"negro: luma {blackLuma:0.#} de 1023");
        Assert.True(whiteLuma >= 500, $"blanco: luma {whiteLuma:0.#} de 1023");
    }

    private static FfmpegLocation Location()
    {
        string ffmpeg = FfmpegLocator.Find("ffmpeg.exe");
        string folder = Path.GetDirectoryName(ffmpeg)!;
        return new FfmpegLocation(folder, ffmpeg, Path.Combine(folder, "ffprobe.exe"));
    }
}
