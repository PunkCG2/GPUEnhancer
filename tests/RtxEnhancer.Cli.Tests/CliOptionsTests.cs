using RtxEnhancer.Cli;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Cli.Tests;

public class CliOptionsTests
{
    public static TheoryData<string[]> BadArgs => new()
    {
        new[] { "image", "a.png", "--scale", "5" },
        new[] { "image", "a.png", "--scale", "abc" },
        new[] { "image", "a.png", "--size", "100" },
        new[] { "image", "a.png", "--quality", "0" },
        new[] { "image", "a.png", "--quality", "5" },
        new[] { "image", "a.png", "--format", "gif" },
        new[] { "image", "a.png", "--compression", "0" },
        new[] { "image", "a.png", "--foo" },
        new[] { "image" },
    };

    [Fact]
    public void Defaults()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png" });

        Assert.Equal("image", o.Command);
        Assert.Equal("a.png", o.Input);
        Assert.Null(o.Output);
        Assert.Equal(new ScaleRequest.Factor(2), o.Scale);
        Assert.Equal(4, o.Quality);
        Assert.Null(o.Format);
        Assert.Equal(92, o.Compression);
        Assert.False(o.Overwrite);
    }

    [Fact]
    public void Scale_values()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--scale", "1.5" });

        Assert.Equal(new ScaleRequest.Factor(1.5), o.Scale);
    }

    [Fact]
    public void Size()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--size", "3840x2160" });

        Assert.Equal(new ScaleRequest.Exact(3840, 2160), o.Scale);
    }

    [Fact]
    public void Scale_and_size_are_exclusive()
    {
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "image", "a.png", "--scale", "2", "--size", "3840x2160" }));
    }

    [Theory]
    [MemberData(nameof(BadArgs))]
    public void Bad_values_are_usage_errors(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Format_same_means_null()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--format", "same" });

        Assert.Null(o.Format);
    }

    [Fact]
    public void Format_jpg()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--format", "jpg" });

        Assert.Equal(ImageFormat.Jpg, o.Format);
    }

    [Fact]
    public void Default_output_factor_jpg()
    {
        string path = CliOptions.DefaultOutputPath(@"C:\x\foto.jpg", 3840, 2160,
            new ScaleRequest.Factor(2), ImageFormat.Jpg);

        Assert.Equal(@"C:\x\foto_2x.jpg", path);
    }

    [Fact]
    public void Default_output_factor_fraction_png()
    {
        string path = CliOptions.DefaultOutputPath(@"C:\x\foto.jpg", 2880, 1620,
            new ScaleRequest.Factor(1.5), ImageFormat.Png);

        Assert.Equal(@"C:\x\foto_1.5x.png", path);
    }

    [Fact]
    public void Default_output_exact_webp()
    {
        string path = CliOptions.DefaultOutputPath(@"C:\x\foto.png", 3840, 2160,
            new ScaleRequest.Exact(3840, 3840), ImageFormat.WebP);

        Assert.Equal(@"C:\x\foto_3840x2160.webp", path);
    }
}
