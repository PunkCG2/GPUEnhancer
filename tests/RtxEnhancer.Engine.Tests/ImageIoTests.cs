using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class ImageIoTests : IDisposable
{
    private readonly TestMedia _media = TestMedia.WithSamples();

    [Fact]
    public void Probe_png()
    {
        var info = ImageIo.Probe(_media.OpaquePng);
        Assert.Equal(64, info.Width);
        Assert.Equal(48, info.Height);
        Assert.Equal(ImageFormat.Png, info.Format);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public void Probe_jpg()
    {
        var info = ImageIo.Probe(_media.PhotoJpg);
        Assert.Equal(64, info.Width);
        Assert.Equal(48, info.Height);
        Assert.Equal(ImageFormat.Jpg, info.Format);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public void Probe_webp()
    {
        var info = ImageIo.Probe(_media.PicWebp);
        Assert.Equal(64, info.Width);
        Assert.Equal(48, info.Height);
        Assert.Equal(ImageFormat.WebP, info.Format);
        Assert.False(info.HasAlpha);
    }

    [Fact]
    public void Probe_alpha()
    {
        Assert.True(ImageIo.Probe(_media.AlphaPng).HasAlpha);
    }

    [Fact]
    public void Probe_by_content()
    {
        string disguised = Path.Combine(_media.Dir, "x.jpg");
        File.Copy(_media.OpaquePng, disguised);

        Assert.Equal(ImageFormat.Png, ImageIo.Probe(disguised).Format);
    }

    [Fact]
    public void Decode_size()
    {
        var img = ImageIo.Decode(_media.OpaquePng);
        Assert.Equal(64, img.Width);
        Assert.Equal(48, img.Height);
        Assert.Equal(64 * 48 * 4, img.Pixels.Length);
    }

    [Fact]
    public void Roundtrip_png()
    {
        var img = ImageIo.Decode(_media.AlphaPng);
        string output = Path.Combine(_media.Dir, "roundtrip.png");

        ImageIo.Encode(output, img, ImageFormat.Png, 92, keepAlpha: true);
        var back = ImageIo.Decode(output);

        Assert.Equal(img.Width, back.Width);
        Assert.Equal(img.Height, back.Height);
        Assert.Equal(img.Pixels, back.Pixels);
    }

    [Fact]
    public void Encode_jpg_webp()
    {
        var img = ImageIo.Decode(_media.OpaquePng);
        string jpg = Path.Combine(_media.Dir, "out.jpg");
        string webp = Path.Combine(_media.Dir, "out.webp");

        ImageIo.Encode(jpg, img, ImageFormat.Jpg, 92, keepAlpha: false);
        ImageIo.Encode(webp, img, ImageFormat.WebP, 80, keepAlpha: false);

        var pj = ImageIo.Probe(jpg);
        Assert.Equal(ImageFormat.Jpg, pj.Format);
        Assert.Equal((64, 48), (pj.Width, pj.Height));

        var pw = ImageIo.Probe(webp);
        Assert.Equal(ImageFormat.WebP, pw.Format);
        Assert.Equal((64, 48), (pw.Width, pw.Height));
    }

    [Fact]
    public void Encode_format_wins()
    {
        var img = ImageIo.Decode(_media.OpaquePng);
        string path = Path.Combine(_media.Dir, "x.png");

        ImageIo.Encode(path, img, ImageFormat.Jpg, 92, keepAlpha: false);

        Assert.Equal(ImageFormat.Jpg, ImageIo.Probe(path).Format);
    }

    [Fact]
    public void Encode_no_temp_left()
    {
        var img = ImageIo.Decode(_media.OpaquePng);
        ImageIo.Encode(Path.Combine(_media.Dir, "clean.png"), img, ImageFormat.Png, 92, keepAlpha: false);

        Assert.Empty(Directory.GetFiles(_media.Dir, "*.tmp-*"));
    }

    [Fact]
    public void Unicode_path()
    {
        Assert.Equal(ImageFormat.Png, ImageIo.Probe(_media.UnicodePng).Format);

        var img = ImageIo.Decode(_media.UnicodePng);
        Assert.Equal(64 * 48 * 4, img.Pixels.Length);

        string output = Path.Combine(_media.Dir, "carpeta ñ", "salida niño año.png");
        ImageIo.Encode(output, img, ImageFormat.Png, 92, keepAlpha: false);
        Assert.True(File.Exists(output));
    }

    [Fact]
    public void Fast_png_has_the_same_pixels_and_alpha()
    {
        var img = ImageIo.Decode(_media.AlphaPng);
        string normal = Path.Combine(_media.Dir, "normal.png");
        string fast = Path.Combine(_media.Dir, "rapido.png");

        ImageIo.Encode(normal, img, ImageFormat.Png, 92, keepAlpha: true);
        ImageIo.Encode(fast, img, ImageFormat.Png, 92, keepAlpha: true, fastPng: true);

        Assert.Equal(ImageIo.Decode(normal).Pixels, ImageIo.Decode(fast).Pixels);
        Assert.True(ImageIo.Probe(fast).HasAlpha);
    }

    [Fact]
    public void Decode_missing()
    {
        Assert.Throws<EngineException>(() => ImageIo.Decode(Path.Combine(_media.Dir, "no-existe.png")));
    }

    public void Dispose() => _media.Dispose();
}
