using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class EditArgumentsTests
{
    private static VideoInfo Info(int width = 320, int height = 240, int fpsNum = 30, int fpsDen = 1,
        string? audioCodec = "aac", int codedWidth = 0, int codedHeight = 0) =>
        new(Width: width, Height: height, FpsNum: fpsNum, FpsDen: fpsDen, IsVariableFrameRate: false,
            Duration: TimeSpan.FromSeconds(2), EstimatedFrames: 60, VideoCodec: "h264", PixelFormat: "yuv420p",
            ColorSpace: new ColorSpace(ColorMatrix.Bt709, false), IsHdr: false, Rotation: 0,
            HasAudio: audioCodec is not null, AudioCodec: audioCodec,
            IsInterlaced: false, CodedWidth: codedWidth, CodedHeight: codedHeight);

    private static IReadOnlyList<string> Enc(VideoInfo info, IReadOnlyList<SlowRange>? slow = null,
        int volume = 100, AudioMode audio = AudioMode.Original, int bitrate = 192,
        SlowAudio mode = SlowAudio.Silence, bool includeAudio = true) =>
        FfmpegArguments.Encoder("in.mp4", info, 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
            includeAudio: includeAudio, audio: audio, audioBitrateKbps: bitrate,
            slow: slow, volume: volume, slowAudio: mode);

    // Asserts that the arguments contain the given values one after another.
    private static void AssertSequence(IReadOnlyList<string> args, params string[] sequence)
    {
        for (int i = 0; i + sequence.Length <= args.Count; i++)
        {
            bool match = true;
            for (int j = 0; j < sequence.Length && match; j++)
                match = args[i + j] == sequence[j];
            if (match) return;
        }
        Assert.Fail($"Secuencia no encontrada: {string.Join(' ', sequence)}\nArgumentos: {string.Join(' ', args)}");
    }

    [Fact]
    public void Plain_job_arguments_unchanged()
    {
        var job = new VideoJob("in.mp4", "out.mp4", null, 80);
        Assert.Null(job.Crop);
        Assert.Null(job.Slow);
        Assert.Equal(100, job.Volume);
        Assert.Equal(SlowAudio.Silence, job.SlowAudio);

        var info = Info();
        Assert.Equal(FfmpegArguments.Decoder("in.mp4", info, null, null),
            FfmpegArguments.Decoder("in.mp4", info, null, null, crop: null));
        Assert.Equal(
            FfmpegArguments.Encoder("in.mp4", info, 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null),
            FfmpegArguments.Encoder("in.mp4", info, 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
                slow: null, volume: 100, slowAudio: SlowAudio.Silence));
    }

    [Fact]
    public void Crop_goes_after_square_pixels()
    {
        // Anamorphic: stored 720x1280, displayed 1024x1280 -> scale and setsar come first.
        var info = Info(width: 1024, height: 1280, codedWidth: 720, codedHeight: 1280);
        var args = FfmpegArguments.Decoder("in.mp4", info, null, null, crop: new CropRect(100, 0, 720, 1280));

        int vf = args.ToList().IndexOf("-vf");
        Assert.True(vf >= 0);
        Assert.EndsWith("setsar=1,crop=720:1280:100:0", args[vf + 1]);
    }

    [Fact]
    public void Volume_only_graph()
    {
        var args = Enc(Info(), volume: 50, audio: AudioMode.Original);

        AssertSequence(args, "-map", "0:v:0", "-filter_complex", "[1:a:0]volume=0.5[aout]", "-map", "[aout]");
        AssertSequence(args, "-c:a", "aac", "-b:a", "192k");
        Assert.DoesNotContain("1:a?", args);
    }

    [Fact]
    public void Two_x_silence_graph()
    {
        var slow = new[] { new SlowRange(30, 60, 2) };
        const string expected =
            "[1:a:0]asplit=3[p0][p1][p2];" +
            "[p0]atrim=start=0.000000:end=1.000000,asetpts=PTS-STARTPTS[a0];" +
            "[p1]atrim=start=1.000000:end=2.000000,asetpts=PTS-STARTPTS,atempo=0.5,apad=whole_dur=2.000000,atrim=end=2.000000,volume=0[a1];" +
            "[p2]atrim=start=2.000000,asetpts=PTS-STARTPTS[a2];" +
            "[a0][a1][a2]concat=n=3:v=0:a=1,volume=1[aout]";

        Assert.Equal(expected, EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Silence));

        var args = Enc(Info(), slow: slow);
        AssertSequence(args, "-filter_complex", expected, "-map", "[aout]");
    }

    [Fact]
    public void Four_x_stretch_uses_two_atempo()
    {
        var slow = new[] { new SlowRange(0, 30, 4) };
        const string expected =
            "[1:a:0]asplit=2[p0][p1];" +
            "[p0]atrim=start=0.000000:end=1.000000,asetpts=PTS-STARTPTS,atempo=0.5,atempo=0.5,apad=whole_dur=4.000000,atrim=end=4.000000[a0];" +
            "[p1]atrim=start=1.000000,asetpts=PTS-STARTPTS[a1];" +
            "[a0][a1]concat=n=2:v=0:a=1,volume=1[aout]";

        Assert.Equal(expected, EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Stretch));
    }

    [Fact]
    public void No_audio_source_no_graph()
    {
        var slow = new[] { new SlowRange(30, 60, 2) };
        var args = Enc(Info(audioCodec: null), slow: slow, volume: 50);

        Assert.DoesNotContain("-filter_complex", args);
    }

    [Fact]
    public void AudioMode_None_no_graph()
    {
        var slow = new[] { new SlowRange(30, 60, 2) };
        var args = Enc(Info(), slow: slow, volume: 50, audio: AudioMode.None);

        Assert.DoesNotContain("-filter_complex", args);
        Assert.Contains("-an", args);
    }
}
