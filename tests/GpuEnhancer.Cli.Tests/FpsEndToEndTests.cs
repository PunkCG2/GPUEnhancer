using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using GpuEnhancer.Engine;
using Xunit;
using Xunit.Abstractions;

namespace GpuEnhancer.Cli.Tests;

/// Runs the built gpuenh.exe against the real core, the real GPU, the FRUC worker processes and generated clips.
/// The clips are smooth moving content, except the noise clip used on purpose to make FRUC repeat frames.
public class FpsEndToEndTests(ITestOutputHelper output)
{
    private static readonly string ExePath = Path.Combine(AppContext.BaseDirectory, "cli", "gpuenh.exe");
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(5);
    private static readonly Regex InterpolatedLine = new(
        @"Fotogramas interpolados: (\d+) \((\d+) repetidos", RegexOptions.CultureInvariant);
    private static readonly Regex ReplacedCopiesLine = new(
        @"Fotogramas interpolados: \d+ \(\d+ repetidos[^,]*, (\d+) copias del original sustituidas\)", RegexOptions.CultureInvariant);

    // Measured values go to the test log, so they can be reported even when the test passes.
    private readonly ITestOutputHelper _output = output;

    [Fact]
    public void Info_fruc()
    {
        CliResult r = Run("info");

        Assert.Equal(0, r.ExitCode);
        AssertNoOrphans(r);
        string[] lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("FRUC: disponible", lines);
    }

    [Fact]
    public void Worker_probe()
    {
        CliResult r = Run("fruc-worker", "--probe");

        Assert.Equal(0, r.ExitCode);
        AssertNoOrphans(r);
    }

    [Fact]
    public void To_60_only()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "60", "--no-upscale");

        AssertOk(r);
        AssertNoOrphans(r);
        string output = Path.Combine(clips.Dir, "smooth30_60fps.mp4");
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(640, info.Width);
        Assert.Equal(360, info.Height);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(output) - 120) <= 1,
            $"Fotogramas de salida: {CliVideoTestMedia.CountFrames(output)}.");
        Assert.True(Math.Abs(info.Duration.TotalSeconds - VideoProbe.Probe(clips.Smooth30).Duration.TotalSeconds) <= 0.05,
            $"Duración de salida: {info.Duration.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
        Assert.True(info.HasAudio);
        AssertCopiesCounted(clips.Smooth30, r, fps: 60);
    }

    [Fact]
    public void To_120_only()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "120", "--no-upscale");

        AssertOk(r);
        AssertNoOrphans(r);
        string output = Path.Combine(clips.Dir, "smooth30_120fps.mp4");
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(120, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(output) - 240) <= 2,
            $"Fotogramas de salida: {CliVideoTestMedia.CountFrames(output)}.");
        AssertCopiesCounted(clips.Smooth30, r, fps: 120);
    }

    [Fact]
    public void To_60_with_2x()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "60");

        AssertOk(r);
        AssertNoOrphans(r);
        VideoInfo info = VideoProbe.Probe(Path.Combine(clips.Dir, "smooth30_2x_60fps.mp4"));
        Assert.Equal(1280, info.Width);
        Assert.Equal(720, info.Height);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
    }

    [Fact]
    public void Upscale_first()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "60", "--order", "upscale-first");

        AssertOk(r);
        AssertNoOrphans(r);
        VideoInfo info = VideoProbe.Probe(Path.Combine(clips.Dir, "smooth30_2x_60fps.mp4"));
        Assert.Equal(1280, info.Width);
        Assert.Equal(720, info.Height);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(Path.Combine(clips.Dir, "smooth30_2x_60fps.mp4")) - 120) <= 1);
    }

    [Fact]
    public void Ntsc()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Ntsc, "--fps", "60", "--no-upscale");

        AssertOk(r);
        AssertNoOrphans(r);
        VideoInfo info = VideoProbe.Probe(Path.Combine(clips.Dir, "ntsc_59.94fps.mp4"));
        Assert.Equal(60000, info.FpsNum);
        Assert.Equal(1001, info.FpsDen);
    }

    [Fact]
    public void Film()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Film24, "--fps", "60", "--no-upscale");

        AssertOk(r);
        AssertNoOrphans(r);
        string output = Path.Combine(clips.Dir, "film24_60fps.mp4");
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(60, info.FpsNum);
        Assert.Equal(1, info.FpsDen);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(output) - 120) <= 2,
            $"Fotogramas de salida: {CliVideoTestMedia.CountFrames(output)}.");
    }

    [Fact]
    public void Really_interpolated()
    {
        using var clips = new FpsClips();
        CliResult r = Run("video", clips.Smooth30, "--fps", "60", "--no-upscale");
        AssertOk(r);
        AssertNoOrphans(r);
        string output = Path.Combine(clips.Dir, "smooth30_60fps.mp4");
        const int width = 640;
        const int height = 360;
        int frameBytes = width * height;
        byte[] luma = DecodeLuma(output);
        long count = luma.Length / frameBytes;

        var report = new StringBuilder();
        foreach (int k in new[] { 10, 20, 30 })
        {
            if (2 * k + 2 >= count)
                Assert.Fail($"La salida tiene {count} fotogramas; faltan vecinos para k = {k}.");

            ReadOnlySpan<byte> previous = luma.AsSpan(2 * k * frameBytes, frameBytes);
            ReadOnlySpan<byte> middle = luma.AsSpan((2 * k + 1) * frameBytes, frameBytes);
            ReadOnlySpan<byte> next = luma.AsSpan((2 * k + 2) * frameBytes, frameBytes);

            double psnrBefore = Psnr(middle, previous);
            double psnrAfter = Psnr(middle, next);
            double errMiddle = MeanSquaredToAverage(middle, previous, next);
            double errPrevious = MeanSquaredToAverage(previous, previous, next);
            double errNext = MeanSquaredToAverage(next, previous, next);

            string line = string.Create(CultureInfo.InvariantCulture,
                $"k={k}: PSNR(2k+1, 2k)={psnrBefore:0.0} dB, PSNR(2k+1, 2k+2)={psnrAfter:0.0} dB, " +
                $"EQM(2k+1; media)={errMiddle:0.000}, EQM(2k; media)={errPrevious:0.000}, EQM(2k+2; media)={errNext:0.000}");
            _output.WriteLine(line);
            report.AppendLine(line);

            Assert.True(psnrBefore < 60, "Medido: " + report);
            Assert.True(psnrAfter < 60, "Medido: " + report);
            Assert.True(errMiddle < errPrevious && errMiddle < errNext, "Medido: " + report);
        }
    }

    [Fact]
    public void Low_repeats()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "60", "--no-upscale");

        AssertOk(r);
        AssertNoOrphans(r);
        (long interpolated, long repeated) = Interpolated(r);
        string measured = string.Create(CultureInfo.InvariantCulture,
            $"Medido: {repeated} repetidos de {interpolated} interpolados.");
        _output.WriteLine(measured);
        Assert.True(interpolated > 0, measured);
        Assert.True(repeated * 10 < interpolated, measured);
    }

    [Fact]
    public void Many_repeats_warned()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Noise, "--fps", "60", "--no-upscale");

        AssertOk(r);
        AssertNoOrphans(r);
        Assert.Contains("Aviso: FRUC repitió muchos fotogramas", r.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Already_60_rejected()
    {
        using var clips = new FpsClips();
        string output = Path.Combine(clips.Dir, "already60_60fps.mp4");

        CliResult r = Run("video", clips.Already60, "--fps", "60", "--no-upscale");

        Assert.Equal(1, r.ExitCode);
        AssertNoOrphans(r);
        Assert.Contains("ya tiene", r.Stderr, StringComparison.Ordinal);
        Assert.Contains("60", r.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Segment()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "60", "--no-upscale", "--start", "0.5", "--duration", "1");

        AssertOk(r);
        AssertNoOrphans(r);
        string output = Path.Combine(clips.Dir, "smooth30_60fps.mp4");
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(output) - 60) <= 2,
            $"Fotogramas de salida: {CliVideoTestMedia.CountFrames(output)}.");
    }

    [Fact]
    public void M2_video_and_M1_image_still_work()
    {
        using var clips = new FpsClips();
        using CliTestMedia images = CliTestMedia.Create();

        CliResult video = Run("video", clips.Smooth30);
        CliResult image = Run("image", images.OpaquePng);

        AssertOk(video);
        AssertOk(image);
        AssertNoOrphans(video);
        Assert.Equal(640 * 2, VideoProbe.Probe(Path.Combine(clips.Dir, "smooth30_2x.mp4")).Width);
        Assert.Equal(128, ImageIo.Probe(Path.Combine(images.Dir, "opaque_2x.png")).Width);
    }

    [Fact]
    public void Interpolated_line_counts_the_copies_replaced()
    {
        using var clips = new FpsClips();

        CliResult r = Run("video", clips.Smooth30, "--fps", "60", "--no-upscale");

        AssertOk(r);
        Assert.Contains("copias del original sustituidas)", r.Stdout);
    }

    // ---- helpers ----

    // Copies replaced, from the "Fotogramas interpolados" line.
    private static long ReplacedCopies(CliResult r)
    {
        Match m = ReplacedCopiesLine.Match(r.Stdout);
        Assert.True(m.Success, "Falta el recuento de copias en la línea 'Fotogramas interpolados'. stdout: " + r.Stdout);
        return long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // The clip's real frames are the ones mpdecimate keeps (its copy test is the engine's). Every output frame is one of
    // three kinds: the phase-0 output of a real frame, an interpolated frame, or a copy of the last real frame at the
    // end. Real frames have one phase-0 output each, and the open end span is the outputs from the last real frame on,
    // minus its own phase-0 output. So interpolated = outputs before the last real frame + 1 - real frames.
    private static void AssertCopiesCounted(string clip, CliResult r, int fps)
    {
        FrameSchedule schedule = FrameSchedule.Create(30, 1, fps);
        long frames = VideoProbe.Probe(clip).EstimatedFrames;
        List<long> kept = KeptFrames(clip);
        long real = kept.Count;
        long lastReal = kept[^1];

        // Copies after the last real frame form an open hole, which replaces nothing: they are not counted.
        Assert.Equal(lastReal + 1 - real, ReplacedCopies(r));
        Assert.Equal(schedule.OutputCount(lastReal) + 1 - real, Interpolated(r).Interpolated);
    }

    // Indices (30 fps) of the frames mpdecimate=max=2 keeps: the real frames of the clip.
    private static List<long> KeptFrames(string clip)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffmpeg.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in new[] { "-hide_banner", "-i", clip, "-vf", "mpdecimate=max=2,showinfo", "-f", "null", "-" })
            psi.ArgumentList.Add(a);

        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffmpeg.");
        // showinfo writes to stderr; it is drained while stdout is read, or the pipe fills and ffmpeg waits.
        Task<string> err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.ReadToEnd();
        string text = err.GetAwaiter().GetResult();
        p.WaitForExit();

        var kept = new List<long>();
        foreach (Match m in Regex.Matches(text, @"pts_time:(\S+)"))
        {
            double t = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            kept.Add((long)Math.Round(t * 30, MidpointRounding.AwayFromZero));
        }
        Assert.NotEmpty(kept);
        return kept;
    }

    private static (long Interpolated, long Repeated) Interpolated(CliResult r)
    {
        Match m = InterpolatedLine.Match(r.Stdout);
        Assert.True(m.Success, "Falta la línea 'Fotogramas interpolados'. stdout: " + r.Stdout);
        return (long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
            long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    private static double Psnr(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        double mse = MeanSquared(a, b);
        return mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static double MeanSquared(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double d = a[i] - b[i];
            sum += d * d;
        }
        return sum / a.Length;
    }

    // Mean squared error between x and the average of p and n.
    private static double MeanSquaredToAverage(ReadOnlySpan<byte> x, ReadOnlySpan<byte> p, ReadOnlySpan<byte> n)
    {
        double sum = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double d = x[i] - (p[i] + n[i]) / 2.0;
            sum += d * d;
        }
        return sum / x.Length;
    }

    private static byte[] DecodeLuma(string path)
    {
        return FpsClips.FfRun(["-i", path, "-f", "rawvideo", "-pix_fmt", "gray", "-"]);
    }

    private static void AssertOk(CliResult r) =>
        Assert.True(r.ExitCode == 0, $"Código de salida {r.ExitCode}. stderr: {r.Stderr}");

    // Processes whose parent is the gpuenh.exe of this run (ffmpeg, FRUC workers) and that are still alive.
    private static void AssertNoOrphans(CliResult r)
    {
        Assert.True(r.Orphans.Count == 0,
            "Procesos huérfanos tras gpuenh: " + string.Join(", ", r.Orphans.Select(Describe)));
    }

    // Diagnostic: name, start time and command line of a process that is still alive.
    private static string Describe(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return $"{pid} {p.ProcessName} iniciado {p.StartTime:HH:mm:ss.fff}";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return $"{pid} (ya no existe)";
        }
    }

    private static CliResult Run(params string[] args)
    {
        Assert.True(File.Exists(ExePath), $"No se encuentra gpuenh.exe en: {ExePath}");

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

        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar gpuenh.exe.");
        DateTime started = p.StartTime;
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(RunTimeout))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException($"gpuenh.exe no terminó en {RunTimeout.TotalMinutes} minutos.");
        }
        int pid = p.Id;
        int exitCode = p.ExitCode;
        DateTime exited = p.ExitTime;

        // Children are reaped by the engine before gpuenh exits; allow a short grace for the OS to finish teardown.
        List<int> orphans = AliveChildren(pid, started, exited);
        var clock = Stopwatch.StartNew();
        while (orphans.Count > 0 && clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            Thread.Sleep(100);
            orphans = AliveChildren(pid, started, exited);
        }
        return new CliResult(exitCode, stdout.Result, stderr.Result, orphans);
    }

    // Alive processes whose parent id is parentId and which were created while that parent was running
    // (between its start and its exit). The window matters: pids are reused, and a later process that gets the
    // same id must not be mistaken for a child of this run.
    private static List<int> AliveChildren(int parentId, DateTime parentStarted, DateTime parentExited)
    {
        var alive = new List<int>();
        IntPtr snapshot = Toolhelp.CreateToolhelp32Snapshot(Toolhelp.Th32csSnapprocess, 0);
        if (snapshot == new IntPtr(-1)) return alive;
        try
        {
            var entry = new Toolhelp.ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<Toolhelp.ProcessEntry32>() };
            if (!Toolhelp.Process32FirstW(snapshot, ref entry)) return alive;
            do
            {
                if (entry.th32ParentProcessID != parentId || entry.th32ProcessID == (uint)parentId) continue;
                if (StartedWithin((int)entry.th32ProcessID, parentStarted, parentExited))
                    alive.Add((int)entry.th32ProcessID);
            }
            while (Toolhelp.Process32NextW(snapshot, ref entry));
        }
        finally
        {
            Toolhelp.CloseHandle(snapshot);
        }
        return alive;
    }

    private static bool StartedWithin(int pid, DateTime from, DateTime until)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            if (p.HasExited) return false;
            // Only the processes this engine starts: ffmpeg and the FRUC workers (gpuenh). NVIDIA's nvngx_update
            // helper, started by the NGX runtime inside gpuenh, is not ours to reap and is not counted.
            if (p.ProcessName is not ("ffmpeg" or "gpuenh")) return false;
            DateTime start = p.StartTime;
            return start >= from && start <= until;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr, List<int> Orphans);

    private static class Toolhelp
    {
        public const uint Th32csSnapprocess = 0x2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct ProcessEntry32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public nint th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr handle);
    }

    /// Clips for this class, created with ffmpeg in a folder that is deleted on Dispose. Nothing goes into tests\media.
    private sealed class FpsClips : IDisposable
    {
        // Smooth, moving, no hard edges: two sinusoids drifting over time (geq, T = seconds). FRUC must not repeat.
        private const string SmoothLuma = "128+70*sin((X+40*T)/23)*cos((Y-20*T)/31)";
        private const string Tone = "sine=frequency=440:sample_rate=48000";

        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "gpuenh-fps-test-" + Guid.NewGuid().ToString("N"));

        public FpsClips()
        {
            Directory.CreateDirectory(Dir);
        }

        /// 2 s, 640x360, 30 fps, smooth moving content, H.264 + AAC.
        public string Smooth30 => Make("smooth30.mp4",
            "-f", "lavfi", "-i", "color=c=black:s=640x360:r=30:d=2",
            "-f", "lavfi", "-i", Tone + ":duration=2",
            "-vf", $"format=yuv420p,geq=lum='{SmoothLuma}':cb=128:cr=128",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

        /// 2 s, 640x360, 30000/1001 fps, smooth content, AAC.
        public string Ntsc => Make("ntsc.mp4",
            "-f", "lavfi", "-i", "color=c=black:s=640x360:r=30000/1001:d=2",
            "-f", "lavfi", "-i", Tone + ":duration=2",
            "-vf", $"format=yuv420p,geq=lum='{SmoothLuma}':cb=128:cr=128",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

        /// 2 s, 640x360, 24 fps, smooth content, AAC.
        public string Film24 => Make("film24.mp4",
            "-f", "lavfi", "-i", "color=c=black:s=640x360:r=24:d=2",
            "-f", "lavfi", "-i", Tone + ":duration=2",
            "-vf", $"format=yuv420p,geq=lum='{SmoothLuma}':cb=128:cr=128",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

        /// 1 s, 640x360, 60 fps, smooth content, no audio.
        public string Already60 => Make("already60.mp4",
            "-f", "lavfi", "-i", "color=c=black:s=640x360:r=60:d=1",
            "-vf", $"format=yuv420p,geq=lum='{SmoothLuma}':cb=128:cr=128",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

        /// 2 s, 640x360, 30 fps, independent random noise in every frame. FRUC repeats frames on this content.
        public string Noise => Make("noise.mp4",
            "-f", "lavfi", "-i", "color=c=gray:s=640x360:r=30:d=2",
            "-vf", "format=yuv420p,noise=alls=100:allf=t",
            "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

        private string Make(string name, params string[] args)
        {
            string path = Path.Combine(Dir, name);
            if (File.Exists(path)) return path;
            FfRun([.. args, "-shortest", path]);
            return path;
        }

        /// Runs ffmpeg with the given arguments (output file or "-" included) and returns its stdout.
        public static byte[] FfRun(IEnumerable<string> args)
        {
            var psi = new ProcessStartInfo(FfmpegLocator.Find("ffmpeg.exe"))
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-y");
            foreach (string a in args) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffmpeg.");
            p.StandardInput.Close();
            Task<string> err = p.StandardError.ReadToEndAsync();
            using var stdout = new MemoryStream();
            Task copy = p.StandardOutput.BaseStream.CopyToAsync(stdout);
            if (!p.WaitForExit(TimeSpan.FromMinutes(5)))
            {
                p.Kill(entireProcessTree: true);
                throw new TimeoutException("ffmpeg de prueba no terminó en 5 minutos.");
            }
            copy.GetAwaiter().GetResult();
            string errText = err.GetAwaiter().GetResult();
            if (p.ExitCode != 0)
                throw new InvalidOperationException(
                    string.Create(CultureInfo.InvariantCulture, $"ffmpeg de prueba falló ({p.ExitCode}): {errText}"));
            return stdout.ToArray();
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
            catch (UnauthorizedAccessException)
            {
                // Best effort, as in the other helpers.
            }
        }
    }
}
