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
    public void Lossless_webp_arguments()
    {
        var args = ImageIo.EncoderArguments(64, 64, ImageFormat.WebP, 92, keepAlpha: true, "out.webp", lossless: true);

        int flag = args.IndexOf("-lossless");
        Assert.True(flag >= 0);
        Assert.Equal("1", args[flag + 1]);
        Assert.DoesNotContain("-quality", args);
        Assert.Equal("rgba", args[args.IndexOf("-pix_fmt", args.IndexOf("libwebp")) + 1]);

        var opaque = ImageIo.EncoderArguments(64, 64, ImageFormat.WebP, 92, keepAlpha: false, "out.webp", lossless: true);
        Assert.Equal("rgb24", opaque[opaque.IndexOf("-pix_fmt", opaque.IndexOf("libwebp")) + 1]);
    }

    [Fact]
    public void Lossless_is_ignored_for_jpg_and_png()
    {
        foreach (ImageFormat format in new[] { ImageFormat.Jpg, ImageFormat.Png })
        {
            var plain = ImageIo.EncoderArguments(64, 64, format, 92, keepAlpha: true, "out", lossless: false);
            var lossless = ImageIo.EncoderArguments(64, 64, format, 92, keepAlpha: true, "out", lossless: true);

            Assert.Equal(plain, lossless);
        }
    }

    [Fact]
    public void Lossless_webp_round_trips_exactly()
    {
        foreach (bool withAlpha in new[] { true, false })
        {
            var img = GradientPicture(withAlpha);
            string output = Path.Combine(_media.Dir, withAlpha ? "lossless-alpha.webp" : "lossless-opaque.webp");

            ImageIo.Encode(output, img, ImageFormat.WebP, 92, keepAlpha: withAlpha, lossless: true);
            var back = ImageIo.Decode(output);

            Assert.Equal(img.Width, back.Width);
            Assert.Equal(img.Height, back.Height);
            Assert.Equal(img.Pixels, back.Pixels);
        }
    }

    // A 64x64 picture with a colour gradient. Alpha runs from 1 to 255 (never 0, where the encoder may change the colour under it).
    private static RgbaImage GradientPicture(bool withAlpha)
    {
        const int size = 64;
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = (y * size + x) * 4;
                pixels[i] = (byte)(x * 4);
                pixels[i + 1] = (byte)(y * 4);
                pixels[i + 2] = (byte)((x + y) * 2);
                pixels[i + 3] = withAlpha ? (byte)(1 + (x * 4 + y * 3) % 255) : (byte)255;
            }
        }
        return new RgbaImage(size, size, pixels);
    }

    [Fact]
    public void Decode_missing()
    {
        Assert.Throws<EngineException>(() => ImageIo.Decode(Path.Combine(_media.Dir, "no-existe.png")));
    }

    public void Dispose() => _media.Dispose();
}
