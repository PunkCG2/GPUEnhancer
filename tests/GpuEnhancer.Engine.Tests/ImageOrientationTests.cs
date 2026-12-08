using System.Diagnostics;
using System.Globalization;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// JPEGs with an EXIF orientation tag: the pixels are stored sideways and viewers show them turned.
public sealed class ImageOrientationTests : IDisposable
{
    private readonly TestMedia _media = new();

    public void Dispose() => _media.Dispose();

    [Theory]
    [InlineData(1, 64, 32)]
    [InlineData(3, 64, 32)]
    [InlineData(5, 32, 64)]
    [InlineData(6, 32, 64)]
    [InlineData(7, 32, 64)]
    [InlineData(8, 32, 64)]
    public void Probe_reports_the_displayed_size(int orientation, int width, int height)
    {
        string jpg = OrientedJpeg(orientation);

        var info = ImageIo.Probe(jpg);

        Assert.Equal((width, height), (info.Width, info.Height));
        Assert.Equal(ImageFormat.Jpg, info.Format);
    }

    [Fact]
    public void Decode_of_orientation_6_is_upright()
    {
        string jpg = OrientedJpeg(6);

        var img = ImageIo.Decode(jpg);

        Assert.Equal((32, 64), (img.Width, img.Height));
        Assert.Equal(32 * 64 * 4, img.Pixels.Length);

        // Stored top-left red block turns to the top-right; stored bottom-right blue block to the bottom-left.
        AssertColour(img, 24, 8, 255, 0, 0);
        AssertColour(img, 8, 56, 0, 0, 255);
        AssertColour(img, 8, 8, 0, 0, 0);
    }

    [Fact]
    public void Inspect_gives_the_displayed_size_like_probe()
    {
        string jpg = OrientedJpeg(6);

        MediaDescription described = MediaProbe.Inspect(jpg);

        Assert.Equal(MediaKind.Image, described.Kind);
        Assert.Equal(ImageIo.Probe(jpg), described.Image);
        Assert.Equal((32, 64), (described.Image!.Width, described.Image.Height));
    }

    [Theory]
    [InlineData(0, 64, 32)]
    [InlineData(-90, 32, 64)]
    [InlineData(90, 32, 64)]
    [InlineData(-270, 32, 64)]
    [InlineData(270, 32, 64)]
    [InlineData(180, 64, 32)]
    [InlineData(-180, 64, 32)]
    public void Parse_swaps_the_sides_only_for_a_quarter_turn(int rotation, int width, int height)
    {
        string json = "{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"mjpeg\",\"width\":64,\"height\":32," +
            "\"pix_fmt\":\"yuvj420p\"}],\"frames\":[{\"side_data_list\":[{\"rotation\":" + rotation + "}]}]}";

        ImageInfo info = ImageIo.ParseProbe(json, "picture.jpg");

        Assert.Equal((width, height), (info.Width, info.Height));
    }

    // Makes a 64x32 JPEG (red 16x16 at the top-left, blue 16x16 at the bottom-right, black elsewhere) and gives it
    // an EXIF orientation tag. Orientation 1 means no rotation. Returns the path of the file in the test folder.
    private string OrientedJpeg(int orientation)
    {
        string plain = Path.Combine(_media.Dir, "plain-" + orientation + ".jpg");
        Ffmpeg("-f", "lavfi", "-i", "color=c=black:s=64x32:r=1",
            "-vf", "drawbox=x=0:y=0:w=16:h=16:color=red:t=fill,drawbox=x=48:y=16:w=16:h=16:color=blue:t=fill",
            "-frames:v", "1", "-q:v", "2", plain);

        byte[] bytes = WithOrientation(File.ReadAllBytes(plain), orientation);
        string path = Path.Combine(_media.Dir, "oriented-" + orientation + ".jpg");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // Inserts an APP1 segment with an Exif block right after the start-of-image marker.
    private static byte[] WithOrientation(byte[] jpeg, int orientation)
    {
        byte[] tiff =
        {
            0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, // little-endian "II", 42, offset of the first IFD
            0x01, 0x00,                                     // one entry
            0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, // tag 0x0112 (Orientation), type SHORT, count 1
            (byte)orientation, 0x00, 0x00, 0x00,            // the value, left-justified
            0x00, 0x00, 0x00, 0x00,                         // no next IFD
        };
        byte[] exifHeader = { 0x45, 0x78, 0x69, 0x66, 0x00, 0x00 }; // "Exif", two zero bytes
        int segmentLength = 2 + exifHeader.Length + tiff.Length;

        var output = new List<byte> { jpeg[0], jpeg[1], 0xFF, 0xE1, (byte)(segmentLength >> 8), (byte)segmentLength };
        output.AddRange(exifHeader);
        output.AddRange(tiff);
        output.AddRange(jpeg.AsSpan(2).ToArray());
        return output.ToArray();
    }

    // Colours are compared with a tolerance: JPEG and the RGBA conversion are not exact.
    private static void AssertColour(RgbaImage img, int x, int y, byte r, byte g, byte b)
    {
        int i = (y * img.Width + x) * 4;
        bool close = Math.Abs(img.Pixels[i] - r) < 60 && Math.Abs(img.Pixels[i + 1] - g) < 60
            && Math.Abs(img.Pixels[i + 2] - b) < 60;
        Assert.True(close, $"pixel ({x},{y}) is ({img.Pixels[i]},{img.Pixels[i + 1]},{img.Pixels[i + 2]}), " +
            $"expected about ({r},{g},{b})");
    }

    private static void Ffmpeg(params string[] args)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffmpeg.exe"))
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-y");
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffmpeg.");
        p.StandardInput.Close();
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"ffmpeg de prueba fallo ({p.ExitCode}): {err}"));
    }
}
