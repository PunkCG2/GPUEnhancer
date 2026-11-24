using System.Diagnostics;
using System.Globalization;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

/// What ffprobe is asked for by MediaProbe.Inspect: the first call never counts packets, and each file costs
/// the calls it needs. The clips are made with ffmpeg in a folder of this test class and deleted on Dispose.
public sealed class MediaProbeCallsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rtxenh-calls-" + Guid.NewGuid().ToString("N"));
    private string? _mkv, _mp4, _aviMjpeg, _png, _jpg, _pngInMkv, _animWebp;

    public MediaProbeCallsTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Leftover handles are not a test failure.
        }
    }

    // ---- The arguments of each call ----

    [Fact]
    public void Plain_call_does_not_count_packets()
    {
        List<string> args = MediaProbe.ProbeArguments("x.mkv", MediaProbe.ProbeMode.Plain);

        Assert.DoesNotContain("-count_packets", args);
        Assert.DoesNotContain("-show_frames", args);
        Assert.Contains("-show_streams", args);
    }

    [Fact]
    public void Counting_calls_count_packets_and_only_the_last_reads_frames()
    {
        List<string> counted = MediaProbe.ProbeArguments("x.mkv", MediaProbe.ProbeMode.CountPackets);
        List<string> both = MediaProbe.ProbeArguments("x.png", MediaProbe.ProbeMode.CountPacketsAndFrames);

        Assert.Contains("-count_packets", counted);
        Assert.DoesNotContain("-show_frames", counted);
        Assert.Contains("-count_packets", both);
        Assert.Contains("-show_frames", both);
    }

    // ---- Calls per file ----

    [Fact]
    public void Mkv_without_frame_count_is_a_video_with_one_plain_call()
    {
        string path = MkvClip();
        Assert.Null(Frames(path));   // the case this rule is for: no nb_frames in the headers

        (MediaDescription d, List<MediaProbe.ProbeMode> modes, int rotations) = Inspect(path);

        Assert.Equal(MediaKind.Video, d.Kind);
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain }, modes);
        Assert.Equal(0, rotations);
        Assert.Equal(VideoProbe.Probe(path), d.Video);
    }

    [Fact]
    public void Mp4_is_a_video_with_one_plain_call()
    {
        (MediaDescription d, List<MediaProbe.ProbeMode> modes, _) = Inspect(Mp4Clip());

        Assert.Equal(MediaKind.Video, d.Kind);
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain }, modes);
    }

    [Fact]
    public void Mjpeg_avi_is_a_video_with_one_plain_call()
    {
        (MediaDescription d, List<MediaProbe.ProbeMode> modes, _) = Inspect(AviMjpegClip());

        Assert.Equal(MediaKind.Video, d.Kind);
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain }, modes);
    }

    [Fact]
    public void Png_is_a_picture_with_one_plain_call_and_one_rotation_read()
    {
        (MediaDescription d, List<MediaProbe.ProbeMode> modes, int rotations) = Inspect(PngPicture());

        Assert.Equal(MediaKind.Image, d.Kind);
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain }, modes);
        Assert.Equal(1, rotations);
        Assert.Equal(ImageIo.Probe(PngPicture()), d.Image);
    }

    [Fact]
    public void Jpg_is_a_picture_with_one_plain_call_and_one_rotation_read()
    {
        (MediaDescription d, List<MediaProbe.ProbeMode> modes, int rotations) = Inspect(JpgPicture());

        Assert.Equal(MediaKind.Image, d.Kind);
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain }, modes);
        Assert.Equal(1, rotations);
    }

    [Fact]
    public void Still_with_duration_but_no_frame_count_is_counted_once_with_its_rotation()
    {
        // A picture inside a container that gives it a duration: the headers do not say how many frames it has.
        string path = PngInMkv();
        Assert.Null(Frames(path));

        (MediaDescription d, List<MediaProbe.ProbeMode> modes, int rotations) = Inspect(path);

        Assert.Equal(MediaKind.Image, d.Kind);
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain, MediaProbe.ProbeMode.CountPacketsAndFrames }, modes);
        Assert.Equal(0, rotations);   // the counting call already carried the frames for the rotation
        Assert.Equal(ImageIo.Probe(path).Format, d.Image!.Format);
        Assert.Equal((64, 48), (d.Image.Width, d.Image.Height));
    }

    [Fact]
    public void Animated_webp_is_refused_after_counting()
    {
        // Its headers have neither a frame count nor a duration: only the counting call shows it is animated.
        string path = AnimatedWebp();
        Assert.Null(Frames(path));

        var modes = new List<MediaProbe.ProbeMode>();
        Assert.Throws<EngineException>(() => MediaProbe.InspectWith(path,
            m => { modes.Add(m); return MediaProbe.RunFfprobe(path, m, default); },
            () => ""));
        Assert.Equal(new[] { MediaProbe.ProbeMode.Plain, MediaProbe.ProbeMode.CountPacketsAndFrames }, modes);
        Assert.Throws<EngineException>(() => MediaProbe.Inspect(path).Kind);
    }

    [Fact]
    public void Kind_of_every_clip()
    {
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(PngPicture()).Kind);
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(JpgPicture()).Kind);
        Assert.Equal(MediaKind.Image, MediaProbe.Inspect(PngInMkv()).Kind);
        Assert.Equal(MediaKind.Video, MediaProbe.Inspect(MkvClip()).Kind);
        Assert.Equal(MediaKind.Video, MediaProbe.Inspect(Mp4Clip()).Kind);
        Assert.Equal(MediaKind.Video, MediaProbe.Inspect(AviMjpegClip()).Kind);
    }

    // ---- Helpers ----

    private (MediaDescription Description, List<MediaProbe.ProbeMode> Modes, int Rotations) Inspect(string path)
    {
        var modes = new List<MediaProbe.ProbeMode>();
        int rotations = 0;
        MediaDescription d = MediaProbe.InspectWith(path,
            m =>
            {
                modes.Add(m);
                return MediaProbe.RunFfprobe(path, m, default);
            },
            () =>
            {
                rotations++;
                return ImageIo.ProbeRotationJson(path, default);
            });
        return (d, modes, rotations);
    }

    /// nb_frames of the first video stream as the plain headers give it, or null when absent.
    private static string? Frames(string path)
    {
        string json = MediaProbe.RunFfprobe(path, MediaProbe.ProbeMode.Plain, default);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        foreach (var stream in doc.RootElement.GetProperty("streams").EnumerateArray())
        {
            if (stream.TryGetProperty("codec_type", out var type) && type.GetString() == "video")
                return stream.TryGetProperty("nb_frames", out var n) ? n.GetString() : null;
        }
        return null;
    }

    private string MkvClip() => _mkv ??= Make("clip.mkv",
        "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5", "-t", "1", "-c:v", "libx264", "-pix_fmt", "yuv420p");

    private string Mp4Clip() => _mp4 ??= Make("clip.mp4",
        "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=5", "-t", "1", "-c:v", "libx264", "-pix_fmt", "yuv420p");

    private string AviMjpegClip() => _aviMjpeg ??= Make("clip_mjpeg.avi",
        "-f", "lavfi", "-i", "testsrc=size=64x32:rate=5", "-t", "1", "-c:v", "mjpeg", "-q:v", "5");

    private string PngPicture() => _png ??= Make("pic.png",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=1", "-frames:v", "1", "-pix_fmt", "rgb24");

    private string JpgPicture() => _jpg ??= Make("pic.jpg",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=1", "-frames:v", "1", "-q:v", "3");

    private string PngInMkv() => _pngInMkv ??= Make("pic_in.mkv",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=1", "-frames:v", "1", "-c:v", "png");

    private string AnimatedWebp() => _animWebp ??= Make("anim.webp",
        "-f", "lavfi", "-i", "testsrc=size=64x48:rate=5", "-t", "1", "-c:v", "libwebp", "-loop", "0");

    private string Make(string name, params string[] args)
    {
        string path = Path.Combine(_dir, name);
        Ffmpeg([.. args, path]);
        return path;
    }

    private static void Ffmpeg(string[] args)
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
