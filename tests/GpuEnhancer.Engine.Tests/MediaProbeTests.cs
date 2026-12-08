using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class MediaProbeTests : IDisposable
{
    private readonly TestMedia _images = TestMedia.WithSamples();
    private readonly VideoTestMedia _videos = new();

    public void Dispose()
    {
        _images.Dispose();
        _videos.Dispose();
    }

    [Fact]
    public void Png_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(_images.OpaquePng).Kind);
    }

    [Fact]
    public void Jpg_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(_images.PhotoJpg).Kind);
    }

    [Fact]
    public void WebP_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(_images.PicWebp).Kind);
    }

    [Fact]
    public void Unicode_path_image_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(_images.UnicodePng).Kind);
    }

    [Theory]
    [InlineData("mp4")]
    [InlineData("avi")]
    [InlineData("mkv")]
    [InlineData("flv")]
    public void Containers_are_video(string ext)
    {
        string path = ext switch
        {
            "mp4" => _videos.Basic,
            "avi" => _videos.ClipAvi,
            "mkv" => _videos.ClipMkv,
            _ => _videos.ClipFlv,
        };

        Assert.Equal(MediaKind.Video, MediaProbe.Inspect(path).Kind);
    }

    [Fact]
    public void Inspect_gives_a_picture_the_same_properties_as_its_own_probe()
    {
        foreach (string path in new[] { _images.OpaquePng, _images.PhotoJpg, _images.PicWebp, _images.UnicodePng })
        {
            MediaDescription described = MediaProbe.Inspect(path);

            Assert.Equal(MediaKind.Image, described.Kind);
            Assert.Null(described.Video);
            Assert.Equal(ImageIo.Probe(path), described.Image);
        }
    }

    [Fact]
    public void Inspect_gives_a_video_the_same_properties_as_its_own_probe()
    {
        foreach (string path in new[] { _videos.Basic, _videos.ClipAvi, _videos.ClipMkv, _videos.ClipFlv, _videos.Unicode })
        {
            MediaDescription described = MediaProbe.Inspect(path);

            Assert.Equal(MediaKind.Video, described.Kind);
            Assert.Null(described.Image);
            Assert.Equal(VideoProbe.Probe(path), described.Video);
        }
    }

    [Fact]
    public void Inspect_refuses_what_detect_refuses()
    {
        Assert.Throws<EngineException>(() => MediaProbe.Inspect(_videos.NotVideoText));
        Assert.Throws<EngineException>(() => MediaProbe.Inspect(Path.Combine(_images.Dir, "no_existe.png")));
    }

    [Fact]
    public void Unicode_path_video_is_video()
    {
        Assert.Equal(MediaKind.Video, MediaProbe.Inspect(_videos.Unicode).Kind);
    }

    [Fact]
    public void Png_renamed_to_mp4_is_image()
    {
        string disguised = Path.Combine(_images.Dir, "imagen_disfrazada.mp4");
        File.Copy(_images.OpaquePng, disguised);

        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(disguised).Kind);
    }

    [Fact]
    public void Mp4_renamed_to_png_is_video()
    {
        string disguised = Path.Combine(_videos.Dir, "video_disfrazado.png");
        File.Copy(_videos.Basic, disguised);

        Assert.Equal(MediaKind.Video, MediaProbe.Inspect(disguised).Kind);
    }

    [Fact]
    public void Animated_webp_is_refused()
    {
        string animated = Path.Combine(_videos.Dir, "animado.webp");
        MakeAnimatedWebp(animated);

        Assert.Throws<EngineException>(() => MediaProbe.Inspect(animated).Kind);
    }

    [Fact]
    public void Text_file_is_refused_in_spanish()
    {
        var ex = Assert.Throws<EngineException>(() => MediaProbe.Inspect(_videos.NotVideoText).Kind);

        Assert.Contains("El archivo no es una imagen ni un video admitido", ex.Message);
    }

    [Fact]
    public void Missing_file_throws()
    {
        Assert.Throws<EngineException>(() => MediaProbe.Inspect(Path.Combine(_images.Dir, "no_existe.png")).Kind);
    }

    // Two-second animated WebP made with ffmpeg: more than one frame, so it is not a still image.
    private static void MakeAnimatedWebp(string path)
    {
        FfTools.Run(["-f", "lavfi", "-i", "testsrc=size=64x48:rate=5", "-t", "1",
            "-c:v", "libwebp", "-loop", "0", path]);
    }
}
