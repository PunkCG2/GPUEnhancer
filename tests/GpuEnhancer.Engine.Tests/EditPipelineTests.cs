using System.Globalization;
using System.Text.RegularExpressions;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

/// The edit fields of a job (crop, slow-motion sections, volume) through the real ffmpeg and NVENC. The clips are
/// 10 s at 30 fps unless said otherwise; the frames are the core's FakeCore.
[Trait("Gpu", "true")]
public sealed class EditPipelineTests : IDisposable
{
    private const double FrameSeconds = 1.0 / 30;

    private readonly VideoTestMedia _media = new();
    private readonly FakeCore _core = new();

    private string Out(string name) => Path.Combine(_media.Dir, name);

    private static SlowSection Sec(double from, double to, int factor) =>
        new(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to), factor);

    private static SlowSection CpuSec(double from, double to, int factor) =>
        new(TimeSpan.FromSeconds(from), TimeSpan.FromSeconds(to), factor, SlowFrames.Ffmpeg);

    [Fact]
    public void Cpu_4x_section_frame_count()
    {
        // 300 plain frames + 3 x 30 extra from the 4x section (30 source frames -> 120): 390 frames, 13 s.
        string output = Out("cpu_4x_1s.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4, Slow: [CpuSec(1, 2, 4)]));

        Assert.True(Math.Abs(result.Frames - 390) <= 1, $"fotogramas {result.Frames}");
        double videoSeconds = VideoProbe.Probe(output).Duration.TotalSeconds;
        Assert.True(Math.Abs(videoSeconds - 13) <= FrameSeconds, $"video {videoSeconds:0.###} s");
        double audioSeconds = AudioSeconds(output);
        Assert.True(Math.Abs(audioSeconds - videoSeconds) <= FrameSeconds,
            $"audio {audioSeconds:0.###} s, video {videoSeconds:0.###} s");
    }

    [Fact]
    public void Cpu_2x_section_on_copies_clip_gives_factor_times_length_and_no_copies()
    {
        // 4 s with copies: the 2x section at 1 to 2 s adds 30 frames (120 -> 150, 5 s). No frame of output 30 to 89 is
        // a copy. Video and audio last the same.
        string output = Out("copies_cpu_2x.mp4");

        var result = Run(new VideoJob(_media.CopiesClip("copies_pipeline.mp4"), output, null, 4, Slow: [CpuSec(1, 2, 2)]));

        Assert.Equal(150, result.Frames);
        var video = VideoProbe.Probe(output);
        double videoSeconds = video.Duration.TotalSeconds;
        Assert.True(Math.Abs(videoSeconds - 5) <= FrameSeconds, $"video {videoSeconds:0.###} s");
        double audioSeconds = AudioSeconds(output);
        Assert.True(Math.Abs(audioSeconds - videoSeconds) <= FrameSeconds,
            $"audio {audioSeconds:0.###} s, video {videoSeconds:0.###} s");

        string stderr = FfTools.Stderr(["-i", output, "-vf", "trim=start_frame=30:end_frame=90,mpdecimate,showinfo",
            "-f", "null", "-"]);
        Assert.Equal(60, Regex.Matches(stderr, "pts_time:").Count);
    }

    [Fact]
    public void Cpu_section_on_last_frame()
    {
        // Source frames 297 to 299 at 4x: 12 frames. The last source frame has no successor for minterpolate, and
        // the decoder pads the piece to its exact count: 300 + 9 = 309 frames.
        string output = Out("cpu_last.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4, Slow: [CpuSec(9.9, 10, 4)]));

        Assert.Equal(309, result.Frames);
        double seconds = VideoProbe.Probe(output).Duration.TotalSeconds;
        Assert.True(Math.Abs(seconds - 10.3) <= FrameSeconds, $"duracion {seconds:0.###} s");
    }

    [Fact]
    public void Mixed_fruc_and_cpu_sections()
    {
        // FRUC 2x over 30 source frames (+30) and CPU 4x over 30 source frames (+90): 300 + 120 = 420 frames.
        string output = Out("mixed_fruc_cpu.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4,
            Worker: FakeWorkerTools.Command(),
            Slow: [Sec(0.5, 1.5, 2), CpuSec(3, 4, 4)]));

        Assert.Equal(420, result.Frames);
        Assert.Equal(420, VideoProbe.Probe(output).EstimatedFrames);
    }

    private VideoResult Run(VideoJob job, FfmpegPipePipeline? pipeline = null) =>
        (pipeline ?? new FfmpegPipePipeline(_core)).Run(job);

    // Duration of the first audio stream, from ffprobe.
    private static double AudioSeconds(string path)
    {
        string text = FfTools.ProbeText(["-v", "error", "-select_streams", "a:0",
            "-show_entries", "stream=duration", "-of", "csv=p=0", path]);
        return double.Parse(text, CultureInfo.InvariantCulture);
    }

    // The loudest sample of the audio in dB, from volumedetect. -inf when there is no sound at all.
    private static double MaxVolumeDb(string path)
    {
        string log = FfTools.Stderr(["-i", path, "-vn", "-af", "volumedetect", "-f", "null", "-"]);
        const string marker = "max_volume: ";
        int at = log.LastIndexOf(marker, StringComparison.Ordinal);
        Assert.True(at >= 0, "volumedetect no informó max_volume");
        string value = log[(at + marker.Length)..].Split(' ')[0];
        return double.Parse(value, CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Two_x_two_seconds_gives_twelve_seconds()
    {
        string output = Out("slow_2x_2s.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4,
            Worker: FakeWorkerTools.Command(), Slow: [Sec(2, 4, 2)]));

        var video = VideoProbe.Probe(output);
        double videoSeconds = video.Duration.TotalSeconds;
        Assert.True(Math.Abs(videoSeconds - 12) <= FrameSeconds, $"video {videoSeconds:0.###} s");
        Assert.True(Math.Abs(result.Frames - 360) <= 1, $"fotogramas {result.Frames}");

        double audioSeconds = AudioSeconds(output);
        Assert.True(Math.Abs(audioSeconds - videoSeconds) <= FrameSeconds,
            $"audio {audioSeconds:0.###} s, video {videoSeconds:0.###} s");
        Assert.True(result.AudioReencoded);
    }

    [Fact]
    public void Three_sections_mixed_factors()
    {
        // Source frames: 30 at 2x, 30 at 4x, 15 at 2x; 225 plain. Output: 225 + 2 x 45 + 4 x 30 = 435.
        string output = Out("slow_mixed.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4,
            Worker: FakeWorkerTools.Command(),
            Slow: [Sec(0.5, 1.5, 2), Sec(3, 4, 4), Sec(6, 6.5, 2)]));

        Assert.Equal(435, result.Frames);
        Assert.Equal(435, VideoProbe.Probe(output).EstimatedFrames);
    }

    [Fact]
    public void Slow_section_on_last_frame()
    {
        // The section covers source frames 297 to 299; the last one has no successor, so its extra frames are copies.
        string output = Out("slow_last.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4,
            Worker: FakeWorkerTools.Command(), Slow: [Sec(9.9, 10, 2)]));

        Assert.Equal(303, result.Frames);
        double seconds = VideoProbe.Probe(output).Duration.TotalSeconds;
        Assert.True(Math.Abs(seconds - 10.1) <= FrameSeconds, $"duracion {seconds:0.###} s");
    }

    [Fact]
    public void Crop_9_16_output_size()
    {
        // 136x240 taken from the middle of the 320x240 picture: a 9:16 portrait.
        string output = Out("crop_9_16.mp4");

        Run(new VideoJob(_media.Long10s, output, null, 4, Crop: new CropRect(92, 0, 136, 240)));

        var info = VideoProbe.Probe(output);
        Assert.Equal((136, 240), (info.Width, info.Height));
    }

    [Fact]
    public void Crop_on_anamorphic_source()
    {
        // Stored 720x480 at 32:27 is displayed 854x480; the crop is taken from the displayed picture.
        string output = Out("crop_anamorphic.mp4");

        Run(new VideoJob(_media.Anamorphic, output, null, 4, Crop: new CropRect(106, 0, 640, 480)));

        var info = VideoProbe.Probe(output);
        Assert.Equal((640, 480), (info.Width, info.Height));
    }

    [Fact]
    public void Volume_zero_is_silent()
    {
        string output = Out("volume_zero.mp4");

        var result = Run(new VideoJob(_media.Long10s, output, null, 4, Volume: 0));

        Assert.True(VideoProbe.Probe(output).HasAudio);
        Assert.True(result.AudioReencoded);
        double peak = MaxVolumeDb(output);
        Assert.True(peak < -80, $"pico {peak:0.#} dB");
    }

    [Fact]
    public void Start_at_the_end_of_the_video_is_rejected()
    {
        string output = Out("start_at_end.mp4");
        TimeSpan end = VideoProbe.Probe(_media.Basic).Duration;

        var ex = Assert.Throws<EngineException>(() => Run(new VideoJob(_media.Basic, output, null, 4, Start: end)));

        Assert.Equal(EngineText.Get("Err_SegmentStartPastEnd"), ex.Message);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void Segment_with_no_video_frames_is_an_error()
    {
        // The file lasts 3 s but its video only 1 s: a segment from 2 s is inside the file and decodes no frame.
        // The encoder would still write the audio alone; the export must fail instead.
        string output = Out("no_frames.mp4");

        var ex = Assert.Throws<EngineException>(() => Run(new VideoJob(_media.VideoShorterThanAudio, output, null, 4,
            Start: TimeSpan.FromSeconds(2))));

        Assert.Equal(EngineText.Get("Err_NoFrames"), ex.Message);
        Assert.False(File.Exists(output));
    }

    public void Dispose() => _media.Dispose();
}
