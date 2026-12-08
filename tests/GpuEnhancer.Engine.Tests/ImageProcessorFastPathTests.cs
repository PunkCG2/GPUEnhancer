using System.Diagnostics;
using System.Globalization;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// ImageProcessor without a second probe (ImageJob.Info) and with opaque RGBA sources (no alpha plane).
public sealed class ImageProcessorFastPathTests : IDisposable
{
    private readonly TestMedia _media = TestMedia.WithSamples();
    private readonly FakeCore _core = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gpuenh-fast-" + Guid.NewGuid().ToString("N"));

    public ImageProcessorFastPathTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        _media.Dispose();
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    private ImageProcessor Processor => new(_core);

    private string Out(string name) => Path.Combine(_dir, name);

    // ---- ImageJob.Info ----

    [Fact]
    public void Given_info_is_used_instead_of_probing_the_file()
    {
        // The file is a PNG, but the info says JPG: the output format is JPG only when the info is used.
        // With the info, the file is not probed at all (no ffprobe call reads it).
        var info = new ImageInfo(64, 48, HasAlpha: false, ImageFormat.Jpg);
        string output = Out("given.bin");

        ImageResult result = Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4,
            Info: info));

        Assert.Equal((128, 96), (result.Width, result.Height));
        Assert.Equal(ImageFormat.Jpg, ImageIo.Probe(output).Format);
    }

    [Fact]
    public void Without_info_the_file_is_probed_as_before()
    {
        string output = Out("probed.bin");

        Processor.Process(new ImageJob(_media.OpaquePng, output, new ScaleRequest.Factor(2), 4));

        Assert.Equal(ImageFormat.Png, ImageIo.Probe(output).Format);
    }

    [Fact]
    public void Info_from_the_probe_gives_the_same_output_as_probing_again()
    {
        string probed = Out("a_probed.png");
        string given = Out("a_given.png");
        ImageInfo info = ImageIo.Probe(_media.AlphaPng);

        Processor.Process(new ImageJob(_media.AlphaPng, probed, new ScaleRequest.Factor(2), 4));
        Processor.Process(new ImageJob(_media.AlphaPng, given, new ScaleRequest.Factor(2), 4, Info: info));

        Assert.Equal(File.ReadAllBytes(probed), File.ReadAllBytes(given));
    }

    // ---- Opaque RGBA ----

    [Fact]
    public void Opaque_rgba_png_comes_out_without_alpha()
    {
        string source = MakeRgbaPng("opaque_rgba.png", alpha: 255);
        Assert.True(ImageIo.Probe(source).HasAlpha, "the source must be an RGBA picture");
        string output = Out("opaque_rgba_out.png");

        Processor.Process(new ImageJob(source, output, new ScaleRequest.Factor(2), 4));

        Assert.False(ImageIo.Probe(output).HasAlpha);
        Assert.Equal("rgb24", PixFmt(output));
    }

    [Fact]
    public void Picture_with_nearly_opaque_alpha_keeps_alpha()
    {
        string source = MakeRgbaPng("near_opaque.png", alpha: 254);
        string output = Out("near_opaque_out.png");

        Processor.Process(new ImageJob(source, output, new ScaleRequest.Factor(2), 4));

        Assert.True(ImageIo.Probe(output).HasAlpha);
        var img = ImageIo.Decode(output);
        Assert.All(Enumerable.Range(0, img.Pixels.Length / 4), p => Assert.Equal(254, img.Pixels[p * 4 + 3]));
    }

    [Fact]
    public void Picture_with_real_transparency_keeps_alpha()
    {
        string output = Out("real_alpha_out.png");

        Processor.Process(new ImageJob(_media.AlphaPng, output, new ScaleRequest.Factor(2), 4));

        Assert.True(ImageIo.Probe(output).HasAlpha);
        var img = ImageIo.Decode(output);
        Assert.Equal(0, img.Pixels[(10 * img.Width + 10) * 4 + 3]);
        Assert.Equal(255, img.Pixels[(10 * img.Width + 118) * 4 + 3]);
    }

    // The pixel format ffprobe reports for a file, e.g. "rgb24".
    private static string PixFmt(string path)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffprobe.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=pix_fmt",
                     "-of", "csv=p=0", path })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");
        string text = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return text.Trim();
    }

    // A 64x48 RGBA PNG (testsrc colours) with every alpha byte set to alpha.
    private string MakeRgbaPng(string name, int alpha)
    {
        string path = Out(name);
        Ffmpeg("-f", "lavfi", "-i", "testsrc=size=64x48:rate=1",
            "-vf", string.Create(CultureInfo.InvariantCulture, $"format=rgba,geq=r='r(X,Y)':g='g(X,Y)':b='b(X,Y)':a='{alpha}'"),
            "-frames:v", "1", "-pix_fmt", "rgba", path);
        return path;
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
