using System.Diagnostics;
using System.Globalization;
using RtxEnhancer.Engine;

namespace RtxEnhancer.Cli.Tests;

/// Temporary folder owned by one CLI video test. Clips are generated with ffmpeg on first access, so a test
/// only pays for the clips it uses. The folder is deleted on Dispose. Nothing is written into tests\media.
public sealed class CliVideoTestMedia : IDisposable
{
    private const string Testsrc = "testsrc2=size=320x240:rate=30";
    private const string Tone = "sine=frequency=440:sample_rate=48000";

    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "rtxenh-cli-video-test-" + Guid.NewGuid().ToString("N"));

    public CliVideoTestMedia()
    {
        Directory.CreateDirectory(Dir);
    }

    /// 2 s, 320x240, 30 fps, H.264 + AAC.
    public string Basic => Make("basic.mp4",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k");

    /// 1 s, 1920x1080, 30 fps, H.264, no audio. Used where the output name depends on the picture size.
    public string Hd => Make("hd.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30", "-t", "1",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 2 s, MPEG-4 + MP3.
    public string ClipAvi => Make("clip.avi",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "mpeg4", "-q:v", "5", "-c:a", "libmp3lame");

    /// 2 s, H.264 + Opus.
    public string ClipMkv => Make("clip.mkv",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "libopus");

    /// 2 s, H.264 + AAC.
    public string ClipFlv => Make("clip.flv",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 2 s, MPEG-4 + pcm_s16le.
    public string PcmAvi => Make("pcm.avi",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "mpeg4", "-q:v", "5", "-c:a", "pcm_s16le");

    /// 2 s, H.264, no audio.
    public string Silent => Make("silent.mp4",
        "-f", "lavfi", "-i", Testsrc, "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 1 s at 15 fps followed by 1 s at 30 fps, AAC audio. The average rate is not a table rate.
    public string Vfr => Make("vfr.mkv",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=15:duration=1",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=1",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
        "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]",
        "-map", "[v]", "-map", "2:a", "-fps_mode", "passthrough",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 320x240 whose display matrix asks for a 90 degree clockwise turn (portrait when displayed).
    /// ffmpeg's display_rotation is counter-clockwise, so the stored value is -90, as iPhones write it.
    public string Rotated
    {
        get
        {
            string target = Path.Combine(Dir, "rotated.mp4");
            if (!File.Exists(target))
            {
                string source = Make("rotated_source.mp4",
                    "-f", "lavfi", "-i", Testsrc, "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");
                FfRun(["-display_rotation:v:0", "-90", "-i", source, "-c", "copy", target]);
            }
            return target;
        }
    }

    /// 2 s, 320x240 pure red, tagged BT.709 limited range, no audio.
    public string Colors => Make("colors.mp4",
        "-f", "lavfi", "-i", "color=c=red:s=320x240:r=30", "-t", "2",
        "-vf", "scale=out_color_matrix=bt709:out_range=tv",
        "-c:v", "libx264", "-pix_fmt", "yuv420p",
        "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
        "-color_range", "tv", "-an");

    /// 2 s, 320x240 pure red, tagged BT.601 (smpte170m) limited range, no audio.
    public string Colors601 => Make("colors601.mp4",
        "-f", "lavfi", "-i", "color=c=red:s=320x240:r=30", "-t", "2",
        "-vf", "scale=out_color_matrix=bt601:out_range=tv",
        "-c:v", "libx264", "-pix_fmt", "yuv420p",
        "-colorspace", "smpte170m", "-color_primaries", "smpte170m", "-color_trc", "smpte170m",
        "-color_range", "tv", "-an");

    /// 1 s, 320x240, lossless H.264, no audio. Luma rises in steps of two levels every five pixels along
    /// (x + y), so one row holds 64 distinct luma values: nearest-neighbour upscaling cannot add any.
    public string Gradient => Make("gradient.mkv",
        "-f", "lavfi", "-i", "color=c=black:s=320x240:r=30", "-t", "1",
        "-vf", "format=gray,geq=lum='16+2*floor((X+Y)/5)',format=yuv420p",
        "-c:v", "libx264", "-qp", "0", "-pix_fmt", "yuv420p", "-an");

    /// 2 s, 320x240, H.264 tagged as HDR (PQ transfer), no audio.
    public string Hdr => Make("hdr.mp4",
        "-f", "lavfi", "-i", Testsrc, "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p",
        "-color_primaries", "bt2020", "-color_trc", "smpte2084", "-colorspace", "bt2020nc",
        "-x264-params", "colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc", "-an");

    /// Basic.mp4 inside a folder with non-ASCII characters in its name, file name included.
    public string Unicode => Make(Path.Combine("carpeta ñ", "vídeo año.mp4"),
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// A text file named .mp4.
    public string NotVideoText
    {
        get
        {
            string path = Path.Combine(Dir, "texto.mp4");
            if (!File.Exists(path)) File.WriteAllText(path, "esto no es un video\n");
            return path;
        }
    }

    /// Number of frames the decoder returns for the first video stream.
    public static long CountFrames(string path)
    {
        string text = FfProbe("-count_frames", "-select_streams", "v:0",
            "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path);
        return long.Parse(text.Trim(), CultureInfo.InvariantCulture);
    }

    /// Mean R, G, B of the first decoded frame, converted to RGB by ffmpeg with the colour space tagged in the file.
    public static (double R, double G, double B) MeanRgbOfFirstFrame(string path)
    {
        VideoInfo info = VideoProbe.Probe(path);
        byte[] rgb = FfRun(["-i", path, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]);
        long n = (long)info.Width * info.Height;
        double r = 0, g = 0, b = 0;
        for (long i = 0; i < n; i++)
        {
            r += rgb[i * 3];
            g += rgb[i * 3 + 1];
            b += rgb[i * 3 + 2];
        }
        return (r / n, g / n, b / n);
    }

    /// Luma plane (Y) of the first decoded frame exactly as stored: no colour conversion. Needs 4:2:0 frames.
    public static byte[] LumaOfFirstFrame(string path, int width, int height)
    {
        byte[] yuv = FfRun(["-i", path, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "yuv420p", "-"]);
        return yuv[..(width * height)];
    }

    /// Number of different values in one row of a luma plane.
    public static int DistinctLumaInRow(byte[] luma, int width, int row)
    {
        var values = new HashSet<byte>();
        for (int x = 0; x < width; x++)
            values.Add(luma[row * width + x]);
        return values.Count;
    }

    private string Make(string relativePath, params string[] args)
    {
        string path = Path.Combine(Dir, relativePath);
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FfRun([.. args, path]);
        return path;
    }

    /// Runs ffmpeg with the given arguments (output file or "-" included) and returns its stdout.
    private static byte[] FfRun(IEnumerable<string> args)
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
        p.StandardOutput.BaseStream.CopyTo(stdout);
        p.WaitForExit();
        string errText = err.GetAwaiter().GetResult();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"ffmpeg de prueba falló ({p.ExitCode}): {errText}"));
        return stdout.ToArray();
    }

    private static string FfProbe(params string[] args)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffprobe.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");
        Task<string> err = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        err.GetAwaiter().GetResult();
        return text;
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
            // Best effort, as above.
        }
    }
}
