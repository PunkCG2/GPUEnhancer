using System.Diagnostics;
using System.Text;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Cli.Tests;

/// Runs the built rtxenh.exe (copied by the test project to <test output>\cli) against the real core and GPU.
public class EndToEndTests
{
    private static readonly string ExePath = Path.Combine(AppContext.BaseDirectory, "cli", "rtxenh.exe");

    [Fact]
    public void Info()
    {
        CliResult r = Run("info");

        Assert.Equal(0, r.ExitCode);
        string[] lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains(lines, l => l.StartsWith("GPU:", StringComparison.Ordinal));
        Assert.Contains("VSR: disponible", lines);
    }

    // The help is printed on stdout with exit code 0, for the first argument only.
    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Help_is_printed_on_stdout(string argument)
    {
        CliResult r = Run(argument);

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Uso:", r.Stdout, StringComparison.Ordinal);
        Assert.Equal("", r.Stderr);
    }

    // A number of seconds beyond the TimeSpan range: the usage message and exit code 2, not a crash trace.
    [Fact]
    public void Huge_duration_is_a_usage_error()
    {
        CliResult r = Run("video", "no-existe.mp4", "--duration", "1e13");

        Assert.Equal(2, r.ExitCode);
        Assert.StartsWith("Error: La duración", r.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Overflow", r.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Png_2x()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.OpaquePng);

        Assert.Equal(0, r.ExitCode);
        string output = Path.Combine(media.Dir, "opaque_2x.png");
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        ImageInfo info = ImageIo.Probe(output);
        Assert.Equal(128, info.Width);
        Assert.Equal(96, info.Height);
        Assert.Equal(ImageFormat.Png, info.Format);
    }

    [Fact]
    public void Jpg_and_webp_keep_their_format()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult jpg = Run("image", media.PhotoJpg);
        CliResult webp = Run("image", media.PicWebp);

        Assert.Equal(0, jpg.ExitCode);
        Assert.Equal(0, webp.ExitCode);
        ImageInfo jpgInfo = ImageIo.Probe(Path.Combine(media.Dir, "photo_2x.jpg"));
        ImageInfo webpInfo = ImageIo.Probe(Path.Combine(media.Dir, "pic_2x.webp"));
        Assert.Equal(ImageFormat.Jpg, jpgInfo.Format);
        Assert.Equal(128, jpgInfo.Width);
        Assert.Equal(96, jpgInfo.Height);
        Assert.Equal(ImageFormat.WebP, webpInfo.Format);
        Assert.Equal(128, webpInfo.Width);
        Assert.Equal(96, webpInfo.Height);
    }

    [Fact]
    public void Exact_size()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.OpaquePng, "--size", "200x200");

        Assert.Equal(0, r.ExitCode);
        ImageInfo info = ImageIo.Probe(Path.Combine(media.Dir, "opaque_200x150.png"));
        Assert.Equal(200, info.Width);
        Assert.Equal(150, info.Height);
    }

    [Fact]
    public void Format_and_output()
    {
        using CliTestMedia media = CliTestMedia.Create();
        string output = Path.Combine(media.Dir, "out.webp");

        CliResult r = Run("image", media.OpaquePng, "-o", output, "--format", "webp");

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(ImageFormat.WebP, ImageIo.Probe(output).Format);
    }

    [Fact]
    public void Lossless_webp_writes_webp()
    {
        using CliTestMedia media = CliTestMedia.Create();
        string output = Path.Combine(media.Dir, "lossless.webp");

        CliResult r = Run("image", media.OpaquePng, "-o", output, "--format", "webp", "--lossless");

        Assert.Equal(0, r.ExitCode);
        Assert.Equal(ImageFormat.WebP, ImageIo.Probe(output).Format);
    }

    [Fact]
    public void Alpha_kept()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.AlphaPng);

        Assert.Equal(0, r.ExitCode);
        ImageInfo info = ImageIo.Probe(Path.Combine(media.Dir, "alpha_2x.png"));
        Assert.True(info.HasAlpha);
    }

    [Fact]
    public void Real_not_nearest()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.GradientPng, "--scale", "4");

        Assert.Equal(0, r.ExitCode);
        RgbaImage output = ImageIo.Decode(Path.Combine(media.Dir, "gradient_4x.png"));
        Assert.Equal(256, output.Width);
        Assert.Equal(192, output.Height);

        // Nearest-neighbour from a 64-level ramp gives at most 64 distinct red values per row.
        int row = 96;
        var reds = new HashSet<byte>();
        for (int x = 0; x < output.Width; x++)
            reds.Add(output.Pixels[(row * output.Width + x) * 4]);
        Assert.True(reds.Count > 64, $"Solo {reds.Count} valores distintos de rojo en la fila {row}.");
    }

    [Fact]
    public void Unicode_path()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.UnicodePng);

        Assert.Equal(0, r.ExitCode);
        Assert.True(File.Exists(Path.Combine(media.Dir, "carpeta ñ", "niño año_2x.png")), r.Stderr);
    }

    [Fact]
    public void Refuses_overwrite()
    {
        using CliTestMedia media = CliTestMedia.Create();
        string output = Path.Combine(media.Dir, "opaque_2x.png");

        CliResult first = Run("image", media.OpaquePng);
        Assert.Equal(0, first.ExitCode);
        byte[] before = File.ReadAllBytes(output);

        CliResult second = Run("image", media.OpaquePng);

        Assert.Equal(1, second.ExitCode);
        Assert.StartsWith("Error:", second.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(output));
    }

    [Fact]
    public void Overwrite_flag()
    {
        using CliTestMedia media = CliTestMedia.Create();

        Assert.Equal(0, Run("image", media.OpaquePng).ExitCode);
        CliResult second = Run("image", media.OpaquePng, "--overwrite");

        Assert.Equal(0, second.ExitCode);
    }

    [Fact]
    public void Same_path()
    {
        using CliTestMedia media = CliTestMedia.Create();
        byte[] before = File.ReadAllBytes(media.OpaquePng);

        CliResult r = Run("image", media.OpaquePng, "-o", media.OpaquePng);

        Assert.Equal(1, r.ExitCode);
        Assert.StartsWith("Error:", r.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(media.OpaquePng));
    }

    [Fact]
    public void Usage_error()
    {
        CliResult r = Run();

        Assert.Equal(2, r.ExitCode);
    }

    [Fact]
    public void Missing_input()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", Path.Combine(media.Dir, "no-existe.png"));

        Assert.Equal(1, r.ExitCode);
        Assert.StartsWith("Error:", r.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Generative_2x()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.OpaquePng, "--scale", "2", "--method", "generative");

        Assert.Equal(0, r.ExitCode);
        ImageInfo info = ImageIo.Probe(Path.Combine(media.Dir, "opaque_2x.png"));
        Assert.Equal(128, info.Width);
        Assert.Equal(96, info.Height);
    }

    [Fact]
    public void Method_unknown_is_usage_error()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.OpaquePng, "--method", "nope");

        Assert.Equal(2, r.ExitCode);
        Assert.StartsWith("Error:", r.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Info_shows_generative_line()
    {
        CliResult r = Run("info");

        Assert.Equal(0, r.ExitCode);
        string[] lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains(lines, l => l.StartsWith("Generativo: ", StringComparison.Ordinal));
    }

    private static CliResult Run(params string[] args)
    {
        Assert.True(File.Exists(ExePath), $"No se encuentra rtxenh.exe en: {ExePath}");

        var psi = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar rtxenh.exe.");
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException("rtxenh.exe no terminó en 5 minutos.");
        }
        return new CliResult(p.ExitCode, stdout.Result, stderr.Result);
    }

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);
}
