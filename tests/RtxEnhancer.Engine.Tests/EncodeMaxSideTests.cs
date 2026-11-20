using System.Linq;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class EncodeMaxSideTests : IDisposable
{
    private readonly VideoTestMedia _media = new();

    public void Dispose()
    {
        _media.Dispose();
    }

    [Fact]
    public void Downscales_encoded_frames_to_max_side()
    {
        string output = Path.Combine(_media.Dir, "capped.mp4");
        var core = new FakeCore();

        var result = new FfmpegPipePipeline(core).Run(
            new VideoJob(_media.Basic, output, new ScaleRequest.Factor(4), 4, EncodeMaxSide: 640));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.Equal((640, 480), (result.Width, result.Height));
    }

    [Fact]
    public void Keeps_size_when_it_already_fits()
    {
        string output = Path.Combine(_media.Dir, "fits.mp4");

        var result = new FfmpegPipePipeline(new FakeCore()).Run(
            new VideoJob(_media.Basic, output, new ScaleRequest.Factor(4), 4, EncodeMaxSide: 4000));

        var info = VideoProbe.Probe(output);
        Assert.Equal((1280, 960), (info.Width, info.Height));
        Assert.Equal((1280, 960), (result.Width, result.Height));
    }

    [Fact]
    public void Encoder_adds_scale_filter_only_when_needed()
    {
        var info = Info();

        var capped = FfmpegArguments.Encoder("in.mp4", info, 1280, 960, VideoCodec.Hevc, "out.tmp.mp4",
            null, null, null, 640);
        var fits = FfmpegArguments.Encoder("in.mp4", info, 1280, 960, VideoCodec.Hevc, "out.tmp.mp4",
            null, null, null, 4000);
        var none = FfmpegArguments.Encoder("in.mp4", info, 1280, 960, VideoCodec.Hevc, "out.tmp.mp4",
            null, null, null, null);

        int vf = capped.ToList().IndexOf("-vf");
        Assert.True(vf >= 0);
        Assert.Equal("scale=640:480:flags=lanczos", capped[vf + 1]);
        Assert.DoesNotContain("-vf", fits);
        Assert.DoesNotContain("-vf", none);
        // The input size is unchanged: the filter only changes what is encoded.
        Assert.Equal("1280x960", capped[capped.ToList().IndexOf("-s") + 1]);
    }

    [Fact]
    public void H264_checks_the_encoded_size_not_the_processed_one()
    {
        string output = Path.Combine(_media.Dir, "h264_capped.mp4");
        // 320x240 x 13 = 4160x3120: above the 4096 H.264 limit before encoding, fine after the cap.
        var core = new FakeCore(maxScale: 16f);

        Assert.Throws<EngineException>(() => new FfmpegPipePipeline(core).Run(
            new VideoJob(_media.Basic, output, new ScaleRequest.Factor(13), 4, VideoCodec.H264)));

        var result = new FfmpegPipePipeline(core).Run(
            new VideoJob(_media.Basic, output, new ScaleRequest.Factor(13), 4, VideoCodec.H264,
                EncodeMaxSide: 2048));

        var info = VideoProbe.Probe(output);
        Assert.Equal("h264", info.VideoCodec);
        Assert.Equal((2048, 1536), (info.Width, info.Height));
        Assert.Equal((2048, 1536), (result.Width, result.Height));
    }

    [Fact]
    public void Encode_max_side_below_two_is_refused()
    {
        string output = Path.Combine(_media.Dir, "bad.mp4");

        Assert.Throws<EngineException>(() => new FfmpegPipePipeline(new FakeCore()).Run(
            new VideoJob(_media.Basic, output, new ScaleRequest.Factor(2), 4, EncodeMaxSide: 1)));
    }

    private static VideoInfo Info() =>
        new(Width: 320, Height: 240, FpsNum: 30, FpsDen: 1, IsVariableFrameRate: false,
            Duration: TimeSpan.FromSeconds(2), EstimatedFrames: 60, VideoCodec: "h264", PixelFormat: "yuv420p",
            ColorSpace: new ColorSpace(ColorMatrix.Bt709, false), IsHdr: false, Rotation: 0,
            HasAudio: true, AudioCodec: "aac");
}
