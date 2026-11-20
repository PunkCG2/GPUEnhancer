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
    public async Task Selftest_image()
    {
        using var media = new AppMedia();
        string output = Path.Combine(media.Dir, "salida.png");

        RunResult r = await RunAsync(media.Photo, output);

        Assert.Equal(0, r.ExitCode);
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        MediaInfo written = await ProbeAsync(output);
        Assert.Equal((1280, 720), (written.Width, written.Height));
    }

    [Fact]
    public async Task Selftest_video_2x()
    {
        using var media = new AppMedia();
        string output = Path.Combine(media.Dir, "salida.mp4");

        RunResult r = await RunAsync(media.Basic, output, "--scale", "2");

        Assert.Equal(0, r.ExitCode);
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        Engine.VideoInfo info = Engine.VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
        Assert.True(info.HasAudio);
    }

    [Fact]
    public async Task Selftest_video_fps()
    {
        using var media = new AppMedia();
        string output = Path.Combine(media.Dir, "salida60.mp4");

        RunResult r = await RunAsync(media.Smooth, output, "--fps", "60", "--scale", "none");

        Assert.Equal(0, r.ExitCode);
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        Engine.VideoInfo info = Engine.VideoProbe.Probe(output);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
    }

    [Fact]
    public async Task Selftest_bad_file()
    {
        using var media = new AppMedia();
        string output = Path.Combine(media.Dir, "no.png");

        RunResult r = await RunAsync(media.NotMedia, output);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("no es una imagen ni un video", r.Stderr);
        Assert.False(File.Exists(output));
    }

    // The self-test never creates a window: the main window handle of the process stays zero while it runs.
    [Fact]
    public async Task Selftest_no_window()
    {
        using var media = new AppMedia();
        string output = Path.Combine(media.Dir, "salida60.mp4");

        using Process process = Start([media.Smooth, output, "--fps", "60", "--scale", "none"]);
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
        string output = Path.Combine(media.Dir, "salida60.mp4");
        string previewRoot = Path.Combine(Path.GetTempPath(), "RtxEnhancer", "preview");

        RunResult r = await RunAsync(media.Smooth, output, "--fps", "60", "--scale", "none");

        Assert.Equal(0, r.ExitCode);
        Assert.False(Directory.Exists(previewRoot), "Quedó la carpeta de vistas previas.");
        Assert.Equal(0, TestTools.WorkerProcessesAlive());
    }

    private static async Task<MediaInfo> ProbeAsync(string path)
    {
        var service = await SharedService.GetAsync();
        return await service.ProbeAsync(path, CancellationToken.None);
    }
}
