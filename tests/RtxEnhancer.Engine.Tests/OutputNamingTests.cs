using System.Globalization;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class OutputNamingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rtxenh-naming-" + Guid.NewGuid().ToString("N"));

    public OutputNamingTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    [Fact]
    public void Image_factor_jpg()
    {
        Assert.Equal(@"C:\x\foto_2x.jpg",
            OutputNaming.ForImage(@"C:\x\foto.jpg", 3840, 2160, new ScaleRequest.Factor(2), ImageFormat.Jpg));
    }

    [Fact]
    public void Image_factor_one_and_a_half_png()
    {
        Assert.Equal(@"C:\x\foto_1.5x.png",
            OutputNaming.ForImage(@"C:\x\foto.jpeg", 2880, 1620, new ScaleRequest.Factor(1.5), ImageFormat.Png));
    }

    [Fact]
    public void Image_exact_webp()
    {
        Assert.Equal(@"C:\x\foto_3840x2160.webp",
            OutputNaming.ForImage(@"C:\x\foto.png", 3840, 2160, new ScaleRequest.Exact(3840, 3840), ImageFormat.WebP));
    }

    [Fact]
    public void Video_factor_without_rate_is_mp4()
    {
        Assert.Equal(@"C:\x\clip_2x.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, new ScaleRequest.Factor(2), null, null));
    }

    [Fact]
    public void Video_factor_with_integer_rate()
    {
        Assert.Equal(@"C:\x\clip_2x_60fps.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, new ScaleRequest.Factor(2), 60, 1));
    }

    [Fact]
    public void Video_rate_only_without_scale()
    {
        Assert.Equal(@"C:\x\clip_120fps.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, null, 120, 1));
    }

    [Fact]
    public void Video_rate_with_two_decimals_when_fractional()
    {
        Assert.Equal(@"C:\x\clip_2x_59.94fps.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, new ScaleRequest.Factor(2), 60000, 1001));
    }

    [Fact]
    public void Output_name_ends_in_hdr()
    {
        Assert.Equal(@"C:\x\clip_2x_60fps_hdr.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, new ScaleRequest.Factor(2), 60, 1, hdr: true));
        Assert.Equal(@"C:\x\clip_2x_hdr.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, new ScaleRequest.Factor(2), null, null, hdr: true));
    }

    [Fact]
    public void Hdr_alone_is_named_hdr()
    {
        Assert.Equal(@"C:\x\clip_hdr.mp4",
            OutputNaming.ForVideo(@"C:\x\clip.avi", 640, 480, null, null, null, hdr: true));
    }

    [Fact]
    public void Video_output_never_equals_input()
    {
        string input = @"C:\x\clip_2x.mp4";
        string output = OutputNaming.ForVideo(input, 1280, 960, new ScaleRequest.Factor(1), null, null);

        Assert.NotEqual(input, output);
        Assert.Equal(@"C:\x\clip_2x_1x.mp4", output);
    }

    [Fact]
    public void Decimal_separator_is_point_under_spanish_culture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("es-ES");
            Assert.Equal(@"C:\x\clip_1.5x_59.94fps.mp4",
                OutputNaming.ForVideo(@"C:\x\clip.avi", 960, 720, new ScaleRequest.Factor(1.5), 60000, 1001));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void MakeUnique_returns_free_path_as_is()
    {
        string path = Path.Combine(_dir, "a.png");

        Assert.Equal(path, OutputNaming.MakeUnique(path));
    }

    [Fact]
    public void MakeUnique_skips_existing_numbers()
    {
        File.WriteAllText(Path.Combine(_dir, "a.png"), "x");
        File.WriteAllText(Path.Combine(_dir, "a (2).png"), "x");

        Assert.Equal(Path.Combine(_dir, "a (3).png"), OutputNaming.MakeUnique(Path.Combine(_dir, "a.png")));
    }
}
