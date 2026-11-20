using System.Diagnostics;
using System.Globalization;
using RtxEnhancer.Engine;

namespace RtxEnhancer.Engine.Tests;

/// Temporary folder owned by one test. Sample media is generated with ffmpeg and the folder is deleted on Dispose.
public sealed class TestMedia : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "rtxenh-test-" + Guid.NewGuid().ToString("N"));

    public string OpaquePng => Path.Combine(Dir, "opaque.png");     // 64x48, testsrc, no alpha
    public string AlphaPng => Path.Combine(Dir, "alpha.png");       // 64x48, left half alpha 0, right half alpha 255
    public string PhotoJpg => Path.Combine(Dir, "photo.jpg");       // 64x48, no alpha
    public string PicWebp => Path.Combine(Dir, "pic.webp");         // 64x48, no alpha
    public string OddPng => Path.Combine(Dir, "odd.png");           // 101x57, no alpha
    public string UnicodePng => Path.Combine(Dir, "carpeta ñ", "niño año.png"); // 64x48, no alpha

    /// Creates the folder only. Use WithSamples() to also generate the sample images.
    public TestMedia()
    {
        Directory.CreateDirectory(Dir);
    }

    /// Creates the folder and every sample image listed above.
    public static TestMedia WithSamples()
    {
        var media = new TestMedia();
        try
        {
            media.GenerateSamples();
        }
        catch
        {
            media.Dispose();
            throw;
        }
        return media;
    }

    private void GenerateSamples()
    {
        Ffmpeg("-f", "lavfi", "-i", "testsrc=size=64x48:rate=1",
            "-frames:v", "1", "-pix_fmt", "rgb24", OpaquePng);

        Ffmpeg("-f", "lavfi", "-i", "color=c=0x3080ff:s=64x48:r=1",
            "-vf", "format=rgba,geq=r='r(X,Y)':g='g(X,Y)':b='b(X,Y)':a='255*gte(X,32)'",
            "-frames:v", "1", "-pix_fmt", "rgba", AlphaPng);

        Ffmpeg("-i", OpaquePng, "-frames:v", "1", "-q:v", "3", PhotoJpg);
        Ffmpeg("-i", OpaquePng, "-frames:v", "1", "-c:v", "libwebp", "-quality", "80", PicWebp);

        Ffmpeg("-f", "lavfi", "-i", "testsrc=size=101x57:rate=1",
            "-frames:v", "1", "-pix_fmt", "rgb24", OddPng);

        Directory.CreateDirectory(Path.GetDirectoryName(UnicodePng)!);
        Ffmpeg("-i", OpaquePng, "-frames:v", "1", UnicodePng);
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

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Dir)) Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }
}
