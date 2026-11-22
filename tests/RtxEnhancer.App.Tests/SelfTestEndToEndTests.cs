using System.Diagnostics;
using RtxEnhancer.App.Services;
using Engine = RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.App.Tests;

// Runs the built RtxEnhancer.exe --selftest as a separate process, with the real core, GPU and worker processes.
// Every run has a time limit; a run that exceeds it is killed (with its children) and the test fails.
public sealed class SelfTestEndToEndTests
{
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(3);
    private static readonly string Exe = Path.Combine(TestTools.AppDirectory, "RtxEnhancer.exe");

    private sealed record RunResult(int ExitCode, string Stdout, string Stderr);

    private static async Task<RunResult> RunAsync(params string[] args)
    {
        using Process process = Start(args);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(RunLimit))
        {
            KillTree(process);
            throw new TimeoutException($"RtxEnhancer.exe --selftest superó {RunLimit.TotalMinutes} min.");
        }
        return new RunResult(process.ExitCode, await stdout, await stderr);
    }

    private static Process Start(IEnumerable<string> args)
    {
        Assert.True(File.Exists(Exe), $"Falta {Exe}; compile RtxEnhancer.App.");
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--selftest");
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        return Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar RtxEnhancer.exe.");
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
    }

    [Fact]
    public async Task Batch_mixed_image_and_video()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote");

        RunResult r = await RunAsync("--out", batch, media.Photo, media.Basic, "--scale", "2");

        Assert.Equal(0, r.ExitCode);
        string image = Path.Combine(batch, "Img", "foto_2x.png");
        Assert.True(File.Exists(image), r.Stdout + r.Stderr);
        Assert.Equal((1280, 720), await SizeAsync(image));

        string[] videos = Directory.GetFiles(Path.Combine(batch, "Video"));
        Assert.Single(videos);
        Engine.VideoInfo info = Engine.VideoProbe.Probe(videos[0]);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.True(info.HasAudio);
        Assert.Contains("Listo: " + image, r.Stdout);
    }

    // --lang en: the lines and the summary are English; the file name and the paths are the same.
    [Fact]
    public async Task Selftest_english()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote-en");

        RunResult r = await RunAsync("--out", batch, media.Photo, "--scale", "2", "--lang", "en");

        Assert.Equal(0, r.ExitCode);
        string image = Path.Combine(batch, "Img", "foto_2x.png");
        Assert.Contains("Done: " + image, r.Stdout);
        Assert.DoesNotContain("Listo:", r.Stdout);
        Assert.Contains("Batch finished: 1 done, 0 failed", r.Stdout);
    }

    // Without --lang the lines are the Spanish ones, as before.
    [Fact]
    public async Task Selftest_default_spanish()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote-es");

        RunResult r = await RunAsync("--out", batch, media.Photo, "--scale", "2");

        Assert.Equal(0, r.ExitCode);
        Assert.Contains("Listo: " + Path.Combine(batch, "Img", "foto_2x.png"), r.Stdout);
        Assert.Contains("Lote terminado: 1 listos, 0 con error", r.Stdout);
    }

    [Fact]
    public async Task Batch_same_names_from_two_folders()
    {
        using var media = new AppMedia();
        string second = Path.Combine(media.Dir, "b");
        Directory.CreateDirectory(second);
        File.Copy(media.Photo, Path.Combine(second, "foto.png"));
        string batch = Path.Combine(media.Dir, "lote");

        RunResult r = await RunAsync("--out", batch, media.Photo, Path.Combine(second, "foto.png"));

        Assert.Equal(0, r.ExitCode);
        Assert.True(File.Exists(Path.Combine(batch, "Img", "foto_2x.png")), r.Stdout + r.Stderr);
        Assert.True(File.Exists(Path.Combine(batch, "Img", "foto_2x (2).png")), r.Stdout + r.Stderr);
    }

    [Fact]
    public async Task Batch_one_bad_file_does_not_stop_the_rest()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote");

        RunResult r = await RunAsync("--out", batch, media.Photo, media.NotMedia, media.Basic);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("Error: " + Path.GetFileName(media.NotMedia) + ": ", r.Stdout);
        Assert.Equal(2, CountLines(r.Stdout, "Listo: "));
        Assert.True(File.Exists(Path.Combine(batch, "Img", "foto_2x.png")), r.Stdout + r.Stderr);
        Assert.Single(Directory.GetFiles(Path.Combine(batch, "Video")));
    }

    [Fact]
    public async Task Batch_fps_60_without_scale()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote");

        RunResult r = await RunAsync("--out", batch, media.Smooth, "--fps", "60", "--scale", "none");

        Assert.Equal(0, r.ExitCode);
        string[] videos = Directory.GetFiles(Path.Combine(batch, "Video"));
        Assert.Single(videos);
        Engine.VideoInfo info = Engine.VideoProbe.Probe(videos[0]);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
    }

    // The same batch twice into the same folder: the second run never writes over the first.
    [Fact]
    public async Task Batch_existing_outputs_are_kept()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote");
        string first = Path.Combine(batch, "Img", "foto_2x.png");

        RunResult one = await RunAsync("--out", batch, media.Photo);
        Assert.Equal(0, one.ExitCode);
        DateTime written = File.GetLastWriteTimeUtc(first);

        RunResult two = await RunAsync("--out", batch, media.Photo);

        Assert.Equal(0, two.ExitCode);
        Assert.True(File.Exists(Path.Combine(batch, "Img", "foto_2x (2).png")), two.Stdout + two.Stderr);
        Assert.Equal(written, File.GetLastWriteTimeUtc(first));
    }

    [Fact]
    public async Task Bad_usage_exits_with_2()
    {
        using var media = new AppMedia();

        RunResult r = await RunAsync(media.Photo);

        Assert.Equal(2, r.ExitCode);
    }

    // --method mixed with --intensity: the picture is processed by the mixed method (VSR and generative).
    [Fact]
    public async Task Batch_mixed_method_with_intensity()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote-mixto");

        RunResult r = await RunAsync("--out", batch, media.Photo, "--scale", "2", "--method", "mixed", "--intensity", "30");

        Assert.Equal(0, r.ExitCode);
        string image = Path.Combine(batch, "Img", "foto_2x.png");
        Assert.True(File.Exists(image), r.Stdout + r.Stderr);
        Assert.Equal((1280, 720), await SizeAsync(image));
        Assert.Contains("Listo: " + image, r.Stdout);
    }

    // An intensity outside 10..90 in steps of 10 is a usage error, and so is --intensity without --method mixed.
    [Theory]
    [InlineData("--method", "mixed", "--intensity", "55")]
    [InlineData("--method", "mixed", "--intensity", "100")]
    [InlineData("--method", "generative", "--intensity", "50")]
    [InlineData("--intensity", "50")]
    public async Task Bad_intensity_exits_with_2(params string[] options)
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote-intensidad");

        RunResult r = await RunAsync(new[] { "--out", batch, media.Photo, "--scale", "2" }.Concat(options).ToArray());

        Assert.Equal(2, r.ExitCode);
        Assert.False(Directory.Exists(batch));
    }

    // --hdr on a video with 1x not cleaned and no fps: the file is 10-bit. Nothing to do where HDR is not available.
    [Fact]
    public async Task Batch_hdr_video_is_10_bit()
    {
        using var media = new AppMedia();
        var service = await SharedService.GetAsync();
        StartupInfo info = await service.InitializeAsync(CancellationToken.None);
        if (!info.HdrAvailable) return;
        string batch = Path.Combine(media.Dir, "lote-hdr");

        RunResult r = await RunAsync("--out", batch, media.Basic, "--scale", "none", "--hdr");

        Assert.Equal(0, r.ExitCode);
        string[] videos = Directory.GetFiles(Path.Combine(batch, "Video"));
        Assert.Single(videos);
        Assert.Equal("basic_hdr.mp4", Path.GetFileName(videos[0]));
        Assert.Equal("yuv420p10le", Engine.VideoProbe.Probe(videos[0]).PixelFormat);
    }

    // The HDR settings need --hdr and their ranges: a usage error otherwise (exit 2, nothing written).
    [Theory]
    [InlineData("--hdr-contrast", "120")]
    [InlineData("--hdr-max-nits", "1500")]
    [InlineData("--hdr", "--hdr-max-nits", "399")]
    [InlineData("--hdr", "--hdr-contrast", "201")]
    public async Task Bad_hdr_options_exit_with_2(params string[] options)
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote-hdr-mal");

        RunResult r = await RunAsync(new[] { "--out", batch, media.Basic, "--scale", "none" }.Concat(options).ToArray());

        Assert.Equal(2, r.ExitCode);
        Assert.False(Directory.Exists(batch));
    }

    // The self-test never creates a window: the main window handle of the process stays zero while it runs.
    [Fact]
    public async Task Selftest_no_window()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote");

        using Process process = Start(["--out", batch, media.Smooth, "--fps", "60", "--scale", "none"]);
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        var clock = Stopwatch.StartNew();
        bool windowSeen = false;
        while (!process.HasExited)
        {
            if (clock.Elapsed > RunLimit)
            {
                KillTree(process);
                throw new TimeoutException("RtxEnhancer.exe --selftest superó el tiempo máximo.");
            }
            process.Refresh();
            if (process.MainWindowHandle != IntPtr.Zero)
            {
                windowSeen = true;
            }
            await Task.Delay(200);
        }
        process.WaitForExit();
        string err = await stderr;
        _ = await stdout;

        Assert.False(windowSeen, "El modo --selftest creó una ventana.");
        Assert.Equal(0, process.ExitCode);
        Assert.Equal(string.Empty, err.Trim());
    }

    // Disposal: after the run, the preview folder is gone and no worker process is left alive.
    [Fact]
    public async Task Selftest_dispose_cleans()
    {
        using var media = new AppMedia();
        string batch = Path.Combine(media.Dir, "lote");
        string previewRoot = Path.Combine(Path.GetTempPath(), "RtxEnhancer", "preview");

        RunResult r = await RunAsync("--out", batch, media.Smooth, "--fps", "60", "--scale", "none");

        Assert.Equal(0, r.ExitCode);
        Assert.False(Directory.Exists(previewRoot), "Quedó la carpeta de vistas previas.");
        Assert.Equal(0, TestTools.WorkerProcessesAlive());
    }

    private static int CountLines(string text, string start) =>
        text.Split('\n').Count(line => line.StartsWith(start, StringComparison.Ordinal));

    private static async Task<(int Width, int Height)> SizeAsync(string path)
    {
        var service = await SharedService.GetAsync();
        MediaInfo info = await service.ProbeAsync(path, CancellationToken.None);
        return (info.Width, info.Height);
    }
}
