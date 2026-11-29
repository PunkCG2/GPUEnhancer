using System.Diagnostics;
using System.Globalization;
using RtxEnhancer.Engine;

namespace RtxEnhancer.Engine.Tests;

/// Temporary folder owned by one video test. Clips are generated with ffmpeg on first access, so a test
/// only pays for the clips it uses. The folder is deleted on Dispose.
public sealed class VideoTestMedia : IDisposable
{
    private const string Testsrc = "testsrc2=size=320x240:rate=30";
    private const string Tone = "sine=frequency=440:sample_rate=48000";

    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "rtxenh-video-test-" + Guid.NewGuid().ToString("N"));

    public VideoTestMedia()
    {
        Directory.CreateDirectory(Dir);
    }

    /// 2 s, 320x240, 30 fps, H.264 + AAC.
    public string Basic => Make("basic.mp4",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "128k");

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

    /// 2 s at 24 fps (exact), H.264, no audio.
    public string Film24 => Make("film24.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=24", "-t", "2",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 2 s at 60 fps, H.264, no audio.
    public string Clip60 => Make("clip60.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=60", "-t", "2",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 2 s at 30 fps whose luma rises linearly by 4 per frame (frame n has luma 4n), no audio.
    public string Ramp => Make("ramp.mp4",
        "-f", "lavfi", "-i", "color=c=black:s=320x240:r=30:d=2",
        "-vf", "geq=lum='4*N':cb=128:cr=128",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 720x480 MPEG-2 interlaced (top and bottom fields, from testsrc2 through interlace), 1 s, no audio.
    public string Interlaced => Make("interlaced.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=720x480:rate=60000/1001:duration=1",
        "-vf", "interlace=scan=tff", "-c:v", "mpeg2video", "-flags", "+ildct+ilme", "-b:v", "6M", "-an");

    /// Stored 720x480 with a 32:27 pixel aspect ratio (displayed 854x480), 2 s at 30 fps, H.264, no audio.
    public string Anamorphic => Make("anamorphic.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=720x480:rate=30", "-t", "2", "-vf", "setsar=32/27",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 4 s (or `seconds`) of testsrc2 at 150/7 fps, repeated to 30 fps by fps=30, so many frames are copies of the
    /// previous one, as in ivaaaaaa.mp4. H.264 (crf 18) + sine audio.
    public string CopiesClip(string name, int seconds = 4) => Make(name,
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=150/7", "-f", "lavfi", "-i", Tone,
        "-t", seconds.ToString(CultureInfo.InvariantCulture), "-vf", "fps=30",
        "-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 3 s of one fixed colour frame, then 2 s of moving testsrc2, at 30 fps, H.264, no audio.
    public string StillThenCutClip(string name) => Make(name,
        "-f", "lavfi", "-i", "color=c=0x408040:s=320x240:r=30:d=3",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=2",
        "-filter_complex", "[0:v][1:v]concat=n=2:v=1:a=0[v]", "-map", "[v]",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 2 s, H.264, no audio.
    public string Silent =>Make("silent.mp4",
        "-f", "lavfi", "-i", Testsrc, "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 2 s at 30000/1001 fps, H.264 + AAC.
    public string Ntsc => Make("ntsc.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30000/1001", "-f", "lavfi", "-i", Tone,
        "-t", "2", "-r", "30000/1001", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 1 s at 15 fps followed by 1 s at 30 fps, passthrough timestamps, AAC audio.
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
                FfTools.Run(["-display_rotation:v:0", "-90", "-i", source, "-c", "copy", target]);
            }
            return target;
        }
    }

    /// 321x241, 4:4:4, H.264, no audio.
    public string Odd => Make("odd.mkv",
        "-f", "lavfi", "-i", "testsrc2=size=321x241:rate=30", "-t", "2",
        "-c:v", "libx264", "-pix_fmt", "yuv444p", "-an");

    /// 320x240, H.264 tagged BT.601 (smpte170m), no audio.
    public string Sd601 => Make("sd601.mp4",
        "-f", "lavfi", "-i", Testsrc, "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p",
        "-colorspace", "smpte170m", "-color_primaries", "smpte170m", "-color_trc", "smpte170m",
        "-color_range", "tv", "-an");

    /// 320x240, full range (yuvj420p), no audio.
    public string Full => Make("full.mp4",
        "-f", "lavfi", "-i", Testsrc, "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuvj420p",
        "-color_range", "pc", "-an");

    /// 320x240 pure red, tagged BT.709 limited range, no audio.
    public string Colors => Make("colors.mp4",
        "-f", "lavfi", "-i", "color=c=red:s=320x240:r=30", "-t", "2",
        "-vf", "scale=out_color_matrix=bt709:out_range=tv",
        "-c:v", "libx264", "-pix_fmt", "yuv420p",
        "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709",
        "-color_range", "tv", "-an");

    /// 2 s of pure black (luma 16 in limited range), H.264, no audio. The HDR brightness test.
    public string Black => Make("black.mp4",
        "-f", "lavfi", "-i", "color=c=black:s=320x240:r=30", "-t", "2",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 2 s of pure white (luma 235 in limited range), H.264, no audio. The HDR brightness test.
    public string White => Make("white.mp4",
        "-f", "lavfi", "-i", "color=c=white:s=320x240:r=30", "-t", "2",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-an");

    /// 10 s, 320x240, H.264 + AAC. Used by the memory-growth test.
    public string Long10s => Make("long.mp4",
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
        "-t", "10", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 10 s, 320x240 at 30 fps, H.264 + AAC; the video starts 0.5 s after the audio (300 frames, 315 with the late start).
    public string LateVideo => Make("late_video.mp4",
        "-itsoffset", "0.5", "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=10",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=10",
        "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 5 s video, H.264, with the audio starting 0.5 s late (AAC, to 5 s).
    public string LateAudio => Make("late_audio.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=5",
        "-itsoffset", "0.5", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=4.5",
        "-map", "0:v", "-map", "1:a", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// 1 s of video and 3 s of audio (AAC) in one file: a segment from 2 s is inside the file but has no frame.
    public string VideoShorterThanAudio => Make("video_shorter.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=320x240:rate=30:duration=1",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=3",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// Basic.mp4 inside a folder with non-ASCII characters in its name, file name included.
    public string Unicode => Make(Path.Combine("carpeta ñ", "vídeo año.mp4"),
        "-f", "lavfi", "-i", Testsrc, "-f", "lavfi", "-i", Tone,
        "-t", "2", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac");

    /// A PNG image renamed to .mp4: an image, not a video.
    public string NotVideoPng
    {
        get
        {
            string target = Path.Combine(Dir, "imagen_falsa.mp4");
            if (!File.Exists(target))
            {
                string png = Path.Combine(Dir, "imagen_falsa.png");
                FfTools.Run(["-f", "lavfi", "-i", Testsrc, "-frames:v", "1", "-pix_fmt", "rgb24", png]);
                File.Copy(png, target);
            }
            return target;
        }
    }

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

    private string Make(string relativePath, params string[] args)
    {
        string path = Path.Combine(Dir, relativePath);
        if (File.Exists(path)) return path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FfTools.Run([.. args, path]);
        return path;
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

/// ffmpeg and ffprobe helpers for the video tests. They never write into tests\media.
public static class FfTools
{
    /// Runs ffmpeg with the given arguments (output file or "-" included) and returns its stdout.
    public static byte[] Run(IEnumerable<string> args)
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

    /// Returns "r_frame_rate,avg_frame_rate" of the first video stream, as ffprobe prints them.
    public static string FrameRates(string path)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffprobe.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in new[]
                 {
                     "-v", "error", "-select_streams", "v:0",
                     "-show_entries", "stream=r_frame_rate,avg_frame_rate", "-of", "csv=p=0", path,
                 })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");
        string text = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return text.Trim();
    }

    /// Mean R, G, B of the first decoded frame, converted to RGB by ffmpeg with the tagged colour space.
    public static (double R, double G, double B) MeanRgbOfFirstFrame(string path)
    {
        VideoInfo info = VideoProbe.Probe(path);
        byte[] rgb = Run(["-i", path, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"]);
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

    /// Returns "pix_fmt,color_primaries,color_transfer,color_space" of the first video stream, in that order whatever
    /// order ffprobe prints its entries in.
    public static string ColorTags(string path)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffprobe.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in new[]
                 {
                     "-v", "error", "-select_streams", "v:0",
                     "-show_entries", "stream=pix_fmt,color_primaries,color_transfer,color_space", "-of", "default=nw=1",
                     path,
                 })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");
        string text = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();

        var values = new Dictionary<string, string>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = line.IndexOf('=');
            if (eq > 0) values[line[..eq]] = line[(eq + 1)..];
        }
        return string.Join(',', new[] { "pix_fmt", "color_primaries", "color_transfer", "color_space" }
            .Select(key => values.GetValueOrDefault(key, "?")));
    }

    /// Mean of the 10-bit luma of the first frame, decoded to gray10le (16-bit little-endian samples, 0..1023).
    public static double MeanLuma10(string path)
    {
        byte[] gray = Run(["-i", path, "-frames:v", "1", "-f", "rawvideo", "-pix_fmt", "gray10le", "-"]);
        long n = gray.Length / 2;
        double sum = 0;
        for (long i = 0; i < n; i++)
            sum += gray[i * 2] | (gray[i * 2 + 1] << 8);
        return sum / n;
    }

    /// Runs ffprobe with the given arguments and returns its stdout, trimmed.
    public static string ProbeText(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffprobe.exe"))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffprobe.");
        Task<string> err = p.StandardError.ReadToEndAsync();
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        err.GetAwaiter().GetResult();
        return text.Trim();
    }

    /// Runs ffmpeg at its default log level (no -v error) and returns stderr, where the audio filters print their
    /// measurements. Stdout is discarded.
    public static string Stderr(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(FfmpegLocator.Find("ffmpeg.exe"))
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-hide_banner");
        foreach (string a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar ffmpeg.");
        p.StandardInput.Close();
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        string errText = p.StandardError.ReadToEnd();
        p.WaitForExit();
        stdout.GetAwaiter().GetResult();
        if (p.ExitCode != 0)
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"ffmpeg de prueba falló ({p.ExitCode}): {errText}"));
        return errText;
    }
}
