using System.Diagnostics;
using System.Globalization;
using System.Text;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Cli.Tests;

/// Runs the built gpuenh.exe against the real core, the real GPU and generated clips (see CliVideoTestMedia).
public class VideoEndToEndTests
{
    private static readonly string ExePath = Path.Combine(AppContext.BaseDirectory, "cli", "gpuenh.exe");

    [Fact]
    public void Mp4_2x()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Basic);

        AssertOk(r);
        Assert.StartsWith("Listo:", r.Stdout, StringComparison.Ordinal);
        VideoInfo info = VideoProbe.Probe(Path.Combine(media.Dir, "basic_2x.mp4"));
        Assert.Equal(640, info.Width);
        Assert.Equal(480, info.Height);
        Assert.Equal("hevc", info.VideoCodec);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(Path.Combine(media.Dir, "basic_2x.mp4"))
                             - CliVideoTestMedia.CountFrames(media.Basic)) <= 1, "Fotogramas distintos.");
        Assert.True(Math.Abs(info.Duration.TotalSeconds - VideoProbe.Probe(media.Basic).Duration.TotalSeconds) <= 0.05,
            $"Duración de salida: {info.Duration.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
        Assert.True(info.HasAudio);
        Assert.Equal("aac", info.AudioCodec);
    }

    [Fact]
    public void Containers()
    {
        using var media = new CliVideoTestMedia();
        var inputs = new[]
        {
            (Input: media.ClipAvi, Output: "de_avi.mp4"),
            (Input: media.ClipMkv, Output: "de_mkv.mp4"),
            (Input: media.ClipFlv, Output: "de_flv.mp4"),
        };

        foreach ((string input, string name) in inputs)
        {
            string output = Path.Combine(media.Dir, name);
            CliResult r = Run("video", input, "-o", output);

            AssertOk(r);
            VideoInfo info = VideoProbe.Probe(output);
            Assert.Equal(640, info.Width);
            Assert.Equal(480, info.Height);
            Assert.True(info.HasAudio, $"Sin audio en {name}.");
        }
    }

    [Fact]
    public void H264()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Basic, "--codec", "h264");

        AssertOk(r);
        Assert.Equal("h264", VideoProbe.Probe(Path.Combine(media.Dir, "basic_2x.mp4")).VideoCodec);
    }

    [Fact]
    public void Exact_size()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Basic, "--size", "500x500");

        AssertOk(r);
        VideoInfo info = VideoProbe.Probe(Path.Combine(media.Dir, "basic_500x374.mp4"));
        Assert.Equal(500, info.Width);
        Assert.Equal(374, info.Height);
    }

    [Fact]
    public void Vfr()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Vfr);

        AssertOk(r);
        Assert.Contains("Aviso: fotogramas por segundo variables", r.Stdout, StringComparison.Ordinal);
        VideoInfo output = VideoProbe.Probe(Path.Combine(media.Dir, "vfr_2x.mp4"));
        Assert.True(Math.Abs(output.Duration.TotalSeconds - VideoProbe.Probe(media.Vfr).Duration.TotalSeconds) <= 0.1,
            $"Duración de salida: {output.Duration.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
    }

    [Fact]
    public void Rotated()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Rotated);

        AssertOk(r);
        VideoInfo info = VideoProbe.Probe(Path.Combine(media.Dir, "rotated_2x.mp4"));
        Assert.Equal(480, info.Width);
        Assert.Equal(640, info.Height);
        Assert.Equal(0, info.Rotation);
    }

    [Fact]
    public void Pcm_audio()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.PcmAvi);

        AssertOk(r);
        Assert.Contains("Aviso: el audio se recodificó a AAC.", r.Stdout, StringComparison.Ordinal);
        Assert.Equal("aac", VideoProbe.Probe(Path.Combine(media.Dir, "pcm_2x.mp4")).AudioCodec);
    }

    [Fact]
    public void Silent()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Silent);

        AssertOk(r);
        Assert.False(VideoProbe.Probe(Path.Combine(media.Dir, "silent_2x.mp4")).HasAudio);
    }

    [Fact]
    public void Segment()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Basic, "--start", "0.5", "--duration", "1");

        AssertOk(r);
        VideoInfo info = VideoProbe.Probe(Path.Combine(media.Dir, "basic_2x.mp4"));
        Assert.True(Math.Abs(info.Duration.TotalSeconds - 1.0) <= 0.1,
            $"Duración de salida: {info.Duration.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
    }

    [Fact]
    public void Real_colors()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Colors);

        AssertOk(r);
        (double R, double G, double B) = CliVideoTestMedia.MeanRgbOfFirstFrame(Path.Combine(media.Dir, "colors_2x.mp4"));
        string measured = Measured(R, G, B);
        Assert.True(R > 200, measured);
        Assert.True(G < 40, measured);
        Assert.True(B < 40, measured);
    }

    [Fact]
    public void Real_colors_601()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Colors601);

        AssertOk(r);
        (double R, double G, double B) = CliVideoTestMedia.MeanRgbOfFirstFrame(Path.Combine(media.Dir, "colors601_2x.mp4"));
        string measured = Measured(R, G, B);
        Assert.True(R > 200, measured);
        Assert.True(G < 40, measured);
        Assert.True(B < 40, measured);
    }

    [Fact]
    public void Real_not_nearest()
    {
        using var media = new CliVideoTestMedia();
        const int row = 120;   // source row; the output row is 4 * row

        CliResult r = Run("video", media.Gradient, "--scale", "4");

        AssertOk(r);
        string output = Path.Combine(media.Dir, "gradient_4x.mp4");
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(1280, info.Width);
        Assert.Equal(960, info.Height);

        // Nearest-neighbour cannot create a value the source row does not have, so the source row's
        // distinct count is the ceiling for it. A real upscaler must go above that ceiling.
        int sourceDistinct = CliVideoTestMedia.DistinctLumaInRow(
            CliVideoTestMedia.LumaOfFirstFrame(media.Gradient, 320, 240), 320, row);
        int outputDistinct = CliVideoTestMedia.DistinctLumaInRow(
            CliVideoTestMedia.LumaOfFirstFrame(output, 1280, 960), 1280, row * 4);
        Assert.True(outputDistinct > sourceDistinct,
            $"Fila {row * 4}: {outputDistinct} valores distintos; el origen tiene {sourceDistinct}.");
    }

    [Fact]
    public void Unicode_path()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Unicode);

        AssertOk(r);
        Assert.True(File.Exists(Path.Combine(media.Dir, "carpeta ñ", "vídeo año_2x.mp4")), r.Stderr);
    }

    // The default name uses the crop as the input size. 1920x1080 cropped to 640x360 and sized to 960x540 is 1.5x;
    // the full picture would give 0.5x, which the core refuses, so the name step used to fail with no -o.
    [Fact]
    public void Default_name_uses_the_crop_size_when_it_is_below_the_full_size()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Hd, "--crop", "0,0,640,360", "--size", "960x540");

        AssertOk(r);
        string output = Path.Combine(media.Dir, "hd_960x540.mp4");
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(960, info.Width);
        Assert.Equal(540, info.Height);
    }

    // The name is taken from the crop, not from the full picture: 1080x1080 cropped, sized to 2160x2160.
    // The old name was "..._2160x1214.mp4" for a file of 2160x2160.
    [Fact]
    public void Default_name_matches_the_size_of_a_cropped_upscale()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Hd, "--crop", "0,0,1080,1080", "--size", "2160x2160");

        AssertOk(r);
        string output = Path.Combine(media.Dir, "hd_2160x2160.mp4");
        Assert.True(File.Exists(output), r.Stdout + r.Stderr);
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(2160, info.Width);
        Assert.Equal(2160, info.Height);
    }

    [Fact]
    public void Refuses_overwrite()
    {
        using var media = new CliVideoTestMedia();
        string output = Path.Combine(media.Dir, "basic_2x.mp4");

        AssertOk(Run("video", media.Basic));
        byte[] before = File.ReadAllBytes(output);

        CliResult second = Run("video", media.Basic);

        Assert.Equal(1, second.ExitCode);
        Assert.StartsWith("Error:", second.Stderr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(output));
    }

    [Fact]
    public void Hdr_rejected()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Hdr);

        Assert.Equal(1, r.ExitCode);
        Assert.Contains("HDR", r.Stderr, StringComparison.Ordinal);
    }

    // HDR needs the converter of the driver: the GPU tests do nothing where the core reports it as not available.
    [Fact]
    public void Video_with_hdr_writes_a_10_bit_hdr_file()
    {
        using var media = new CliVideoTestMedia();
        if (!HdrAvailable()) return;
        string output = Path.Combine(media.Dir, "basic_2x_hdr.mp4");

        CliResult r = Run("video", media.Basic, "--hdr");

        AssertOk(r);
        Assert.Equal("yuv420p10le", VideoProbe.Probe(output).PixelFormat);
    }

    [Fact]
    public void Video_hdr_without_scale_or_fps_writes_the_hdr_name()
    {
        using var media = new CliVideoTestMedia();
        if (!HdrAvailable()) return;
        string output = Path.Combine(media.Dir, "basic_hdr.mp4");

        CliResult r = Run("video", media.Basic, "--no-upscale", "--hdr");

        AssertOk(r);
        Assert.Equal("yuv420p10le", VideoProbe.Probe(output).PixelFormat);
    }

    [Fact]
    public void Info_says_whether_hdr_is_available()
    {
        CliResult r = Run("info");

        AssertOk(r);
        Assert.True(r.Stdout.Contains("Conversión a HDR: disponible", StringComparison.Ordinal)
                    || r.Stdout.Contains("Conversión a HDR: no disponible", StringComparison.Ordinal), r.Stdout);
    }

    private static bool HdrAvailable() =>
        Run("info").Stdout.Contains("Conversión a HDR: disponible", StringComparison.Ordinal);

    [Fact]
    public void Not_a_video()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.NotVideoText);

        Assert.Equal(1, r.ExitCode);
        Assert.StartsWith("Error:", r.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(media.Dir, "texto_2x.mp4")));
    }

    [Fact]
    public void Probe()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("probe", media.Basic);

        Assert.Equal(0, r.ExitCode);
        string[] lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("Resolución: 320x240", lines);
        Assert.Contains(lines, l => l.StartsWith("FPS: 30", StringComparison.Ordinal));
    }

    [Fact]
    public void Image_still_works()
    {
        using CliTestMedia media = CliTestMedia.Create();

        CliResult r = Run("image", media.OpaquePng, "--scale", "2");

        AssertOk(r);
        Assert.Equal(128, ImageIo.Probe(Path.Combine(media.Dir, "opaque_2x.png")).Width);
    }

    [Fact]
    public void Generative_2x_one_second()
    {
        using var media = new CliVideoTestMedia();
        string output = Path.Combine(media.Dir, "gen_2x.mp4");

        CliResult r = Run("video", media.Basic, "-o", output, "--scale", "2", "--method", "generative",
            "--start", "0", "--duration", "1");

        AssertOk(r);
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(640, info.Width);
        Assert.Equal(480, info.Height);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(output) - 30) <= 1, "Fotogramas distintos de 30.");
    }

    // The first GPU test of the mixed method: VSR and the generative model run on the helper thread of each frame.
    [Fact]
    public void Video_mixed_writes_a_video_of_the_expected_size()
    {
        using var media = new CliVideoTestMedia();
        string output = Path.Combine(media.Dir, "mixed_2x.mp4");

        CliResult r = Run("video", media.Basic, "-o", output, "--scale", "2", "--method", "mixed",
            "--intensity", "50", "--start", "0", "--duration", "1");

        AssertOk(r);
        VideoInfo info = VideoProbe.Probe(output);
        Assert.Equal(640, info.Width);
        Assert.Equal(480, info.Height);
        Assert.True(Math.Abs(CliVideoTestMedia.CountFrames(output) - 30) <= 1, "Fotogramas distintos de 30.");
    }

    [Fact]
    public void Video_with_av1_and_quality_50_writes_av1()
    {
        if (!Av1Available()) return;   // no AV1 encoder here: the test does not apply
        using var media = new CliVideoTestMedia();
        string output = Path.Combine(media.Dir, "av1_2x.mp4");

        CliResult r = Run("video", media.Basic, "-o", output, "--codec", "av1", "--encode-quality", "50");

        AssertOk(r);
        Assert.Equal("av1", VideoProbe.Probe(output).VideoCodec);
    }

    [Fact]
    public void Audio_none_writes_no_audio()
    {
        using var media = new CliVideoTestMedia();

        CliResult r = Run("video", media.Basic, "--audio", "none");

        AssertOk(r);
        Assert.False(VideoProbe.Probe(Path.Combine(media.Dir, "basic_2x.mp4")).HasAudio);
    }

    // Same probe the service uses: the ffmpeg found from the test's PATH and the CLI folder, then its AV1 encoder.
    private static bool Av1Available()
    {
        FfmpegLocation? location = FfmpegProvider.FindUsable(Path.Combine(AppContext.BaseDirectory, "cli"),
            Environment.GetEnvironmentVariable("PATH"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        return location is not null && EncoderProbe.Av1Available(location);
    }

    private static string Measured(double r, double g, double b) =>
        string.Create(CultureInfo.InvariantCulture, $"Media medida R={r:0.0} G={g:0.0} B={b:0.0}.");

    private static void AssertOk(CliResult r) =>
        Assert.True(r.ExitCode == 0, $"Código de salida {r.ExitCode}. stderr: {r.Stderr}");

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
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            p.Kill(entireProcessTree: true);
            throw new TimeoutException("gpuenh.exe no terminó en 10 minutos.");
        }
        return new CliResult(p.ExitCode, stdout.Result, stderr.Result);
    }

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);
}
