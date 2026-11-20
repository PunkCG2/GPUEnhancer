using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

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
        Assert.Equal(MediaKind.Image, MediaProbe.Detect(_images.OpaquePng));
    }

    [Fact]
    public void Jpg_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Detect(_images.PhotoJpg));
    }

    [Fact]
    public void WebP_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Detect(_images.PicWebp));
    }

    [Fact]
    public void Unicode_path_image_is_image()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Detect(_images.UnicodePng));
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

        Assert.Equal(MediaKind.Video, MediaProbe.Detect(path));
    }

    [Fact]
    public void Unicode_path_video_is_video()
    {
        Assert.Equal(MediaKind.Video, MediaProbe.Detect(_videos.Unicode));
    }

    [Fact]
    public void Png_renamed_to_mp4_is_image()
    {
        string disguised = Path.Combine(_images.Dir, "imagen_disfrazada.mp4");
        File.Copy(_images.OpaquePng, disguised);

        Assert.Equal(MediaKind.Image, MediaProbe.Detect(disguised));
    }

    [Fact]
    public void Mp4_renamed_to_png_is_video()
    {
        string disguised = Path.Combine(_videos.Dir, "video_disfrazado.png");
        File.Copy(_videos.Basic, disguised);

        Assert.Equal(MediaKind.Video, MediaProbe.Detect(disguised));
    }

    [Fact]
    public void Animated_webp_is_refused()
    {
        string animated = Path.Combine(_videos.Dir, "animado.webp");
        MakeAnimatedWebp(animated);

        Assert.Throws<EngineException>(() => MediaProbe.Detect(animated));
    }

    [Fact]
    public void Text_file_is_refused_in_spanish()
    {
        var ex = Assert.Throws<EngineException>(() => MediaProbe.Detect(_videos.NotVideoText));

        Assert.Contains("El archivo no es una imagen ni un video admitido", ex.Message);
    }

    [Fact]
    public void Missing_file_throws()
    {
        Assert.Throws<EngineException>(() => MediaProbe.Detect(Path.Combine(_images.Dir, "no_existe.png")));
    }

    // Two-second animated WebP made with ffmpeg: more than one frame, so it is not a still image.
    private static void MakeAnimatedWebp(string path)
    {
        FfTools.Run(["-f", "lavfi", "-i", "testsrc=size=64x48:rate=5", "-t", "1",
            "-c:v", "libwebp", "-loop", "0", path]);
    }
}
