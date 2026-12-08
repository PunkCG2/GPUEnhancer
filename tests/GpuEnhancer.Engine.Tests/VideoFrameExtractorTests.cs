using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class VideoFrameExtractorTests : IDisposable
{
    private readonly VideoTestMedia _media = new();

    public void Dispose()
    {
        _media.Dispose();
    }

    [Fact]
    public void Extracts_png_at_native_size_when_it_fits()
    {
        string png = Path.Combine(_media.Dir, "native.png");

        VideoFrameExtractor.ExtractPng(_media.Basic, TimeSpan.FromSeconds(1), png, 1000);

        ImageInfo info = ImageIo.Probe(png);
        Assert.Equal((320, 240), (info.Width, info.Height));
        Assert.Equal(ImageFormat.Png, info.Format);
    }

    [Fact]
    public void Scales_down_to_max_side()
    {
        string png = Path.Combine(_media.Dir, "small.png");

        VideoFrameExtractor.ExtractPng(_media.Basic, TimeSpan.FromSeconds(1), png, 160);

        ImageInfo info = ImageIo.Probe(png);
        Assert.Equal((160, 120), (info.Width, info.Height));
    }

    [Fact]
    public void Rotated_clip_is_turned()
    {
        string png = Path.Combine(_media.Dir, "rotated.png");

        VideoFrameExtractor.ExtractPng(_media.Rotated, TimeSpan.FromSeconds(0.5), png, 1000);

        ImageInfo info = ImageIo.Probe(png);
        Assert.Equal((240, 320), (info.Width, info.Height));
    }

    [Fact]
    public void Time_past_the_end_gives_last_frame()
    {
        string png = Path.Combine(_media.Dir, "end.png");

        VideoFrameExtractor.ExtractPng(_media.Basic, TimeSpan.FromSeconds(999), png, 1000);

        Assert.Equal((320, 240), (ImageIo.Probe(png).Width, ImageIo.Probe(png).Height));
    }

    // Captured from the extractor before the source filters existed: a progressive, square-pixel source must keep
    // these exact argument lists, with and without the scale to fit.
    [Fact]
    public void Progressive_square_frame_arguments_are_unchanged()
    {
        var info = new VideoInfo(320, 240, 30, 1, false, TimeSpan.FromSeconds(2), 60, "h264", "yuv420p",
            new ColorSpace(ColorMatrix.Bt709, false), false, 0, false, null);
        string[] scaled =
        [
            "-v", "error", "-y", "-ss", "1.000000", "-i", "in.mp4", "-map", "0:v:0", "-frames:v", "1",
            "-vf", "scale=160:120:flags=lanczos", "-pix_fmt", "rgb24", "-c:v", "png", "-f", "image2", "-update", "1",
            "out.tmp.png",
        ];
        string[] native =
        [
            "-v", "error", "-y", "-ss", "1.000000", "-i", "in.mp4", "-map", "0:v:0", "-frames:v", "1",
            "-pix_fmt", "rgb24", "-c:v", "png", "-f", "image2", "-update", "1", "out.tmp.png",
        ];

        Assert.Equal(scaled, VideoFrameExtractor.Arguments("in.mp4", info, TimeSpan.FromSeconds(1), 160, 120, "out.tmp.png"));
        Assert.Equal(native, VideoFrameExtractor.Arguments("in.mp4", info, TimeSpan.FromSeconds(1), 320, 240, "out.tmp.png"));
    }

    [Fact]
    public void Extracted_frame_of_an_anamorphic_source_has_the_display_shape()
    {
        string png = Path.Combine(_media.Dir, "anamorphic.png");

        VideoFrameExtractor.ExtractPng(_media.Anamorphic, TimeSpan.FromSeconds(1), png, 1000);

        ImageInfo info = ImageIo.Probe(png);
        Assert.Equal((854, 480), (info.Width, info.Height));
    }

    [Fact]
    public void Missing_video_throws()
    {
        string png = Path.Combine(_media.Dir, "missing.png");

        Assert.Throws<EngineException>(() => VideoFrameExtractor.ExtractPng(
            Path.Combine(_media.Dir, "no_existe.mp4"), TimeSpan.Zero, png, 1000));
        Assert.False(File.Exists(png));
    }

    [Fact]
    public void Failure_leaves_no_png()
    {
        string png = Path.Combine(_media.Dir, "carpeta_inexistente", "frame.png");

        Assert.Throws<EngineException>(() => VideoFrameExtractor.ExtractPng(
            _media.Basic, TimeSpan.FromSeconds(1), png, 1000));
        Assert.False(File.Exists(png));
    }
}
