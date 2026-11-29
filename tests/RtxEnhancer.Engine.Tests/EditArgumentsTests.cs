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
            "[1:a:0]aresample=async=1:first_pts=0,asplit=3[p0][p1][p2];" +
            "[p0]atrim=start=0.000000:end=1.000000,asetpts=PTS-STARTPTS[a0];" +
            "[p1]atrim=start=1.000000:end=2.000000,asetpts=PTS-STARTPTS,aresample=48000,asetrate=24000,aresample=48000,volume=0,apad=whole_dur=2.000000,atrim=end=2.000000[a1];" +
            "[p2]atrim=start=2.000000,asetpts=PTS-STARTPTS[a2];" +
            "[a0][a1][a2]concat=n=3:v=0:a=1,volume=1[aout]";

        Assert.Equal(expected, EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Silence));

        var args = Enc(Info(), slow: slow);
        AssertSequence(args, "-filter_complex", expected, "-map", "[aout]");
    }

    [Fact]
    public void Two_x_pitch_graph_has_no_volume_step()
    {
        var slow = new[] { new SlowRange(30, 60, 2) };
        const string expected =
            "[1:a:0]aresample=async=1:first_pts=0,asplit=3[p0][p1][p2];" +
            "[p0]atrim=start=0.000000:end=1.000000,asetpts=PTS-STARTPTS[a0];" +
            "[p1]atrim=start=1.000000:end=2.000000,asetpts=PTS-STARTPTS,aresample=48000,asetrate=24000,aresample=48000,apad=whole_dur=2.000000,atrim=end=2.000000[a1];" +
            "[p2]atrim=start=2.000000,asetpts=PTS-STARTPTS[a2];" +
            "[a0][a1][a2]concat=n=3:v=0:a=1,volume=1[aout]";

        Assert.Equal(expected, EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Pitch));
    }

    [Fact]
    public void Four_x_pitch_uses_asetrate_12000()
    {
        var slow = new[] { new SlowRange(0, 30, 4) };
        const string expected =
            "[1:a:0]aresample=async=1:first_pts=0,asplit=2[p0][p1];" +
            "[p0]atrim=start=0.000000:end=1.000000,asetpts=PTS-STARTPTS,aresample=48000,asetrate=12000,aresample=48000,apad=whole_dur=4.000000,atrim=end=4.000000[a0];" +
            "[p1]atrim=start=1.000000,asetpts=PTS-STARTPTS[a1];" +
            "[a0][a1]concat=n=2:v=0:a=1,volume=1[aout]";

        Assert.Equal(expected, EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Pitch));
    }

    [Fact]
    public void Four_x_stretch_uses_rubberband_quarter_tempo()
    {
        var slow = new[] { new SlowRange(0, 30, 4) };
        const string expected =
            "[1:a:0]aresample=async=1:first_pts=0,asplit=2[p0][p1];" +
            "[p0]atrim=start=0.000000:end=1.000000,asetpts=PTS-STARTPTS,rubberband=tempo=0.25:transients=smooth:window=long:formant=preserved,apad=whole_dur=4.000000,atrim=end=4.000000[a0];" +
            "[p1]atrim=start=1.000000,asetpts=PTS-STARTPTS[a1];" +
            "[a0][a1]concat=n=2:v=0:a=1,volume=1[aout]";

        Assert.Equal(expected, EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Stretch));
    }

    [Fact]
    public void Decoder_cpu_range_graph()
    {
        // One 4x section at frames 240..270 of a 30 fps source: 240 + 120 + 90 = 450 decoded frames.
        var cpu = new[] { new SlowRange(240, 270, 4, SlowFrames.Ffmpeg) };
        var args = FfmpegArguments.Decoder("in.mp4", Info(), null, null, cpuSlow: cpu);

        const string graph =
            "[0:v:0]fps=30/1:start_time=0,split=3[v0][v1][v2];" +
            "[v0]trim=start_frame=0:end_frame=240,setpts=PTS-STARTPTS[o0];" +
            "[v1]trim=start_frame=240:end_frame=276,setpts=PTS-STARTPTS,mpdecimate=max=2,minterpolate=fps=120/1:mi_mode=mci:mc_mode=aobmc:me_mode=bidir:vsbmc=1,setpts=4*PTS,fps=30/1,tpad=stop_mode=clone:stop=120,trim=end_frame=120,setpts=PTS-STARTPTS[o1];" +
            "[v2]trim=start_frame=270,setpts=PTS-STARTPTS[o2];" +
            "[o0][o1][o2]concat=n=3:v=1:a=0,format=nv12[vout]";
        AssertSequence(args, "-i", "in.mp4", "-filter_complex", graph, "-map", "[vout]",
            "-fps_mode", "passthrough", "-pix_fmt", "nv12", "-f", "rawvideo", "-");
        Assert.DoesNotContain("-vf", args);
        Assert.DoesNotContain("0:v:0", args);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 4)]
    [InlineData(2, 2)]
    [InlineData(2, 4)]
    public void Decoder_short_cpu_piece_repeats_frames_without_minterpolate(int length, int factor)
    {
        // minterpolate makes no frame from fewer than 3 frames: the piece is expanded by repetition, cut to Factor x length.
        var cpu = new[] { new SlowRange(10, 10 + length, factor, SlowFrames.Ffmpeg) };
        var args = FfmpegArguments.Decoder("in.mp4", Info(), null, null, cpuSlow: cpu);

        string graph = args[args.ToList().IndexOf("-filter_complex") + 1];
        Assert.DoesNotContain("minterpolate", graph, StringComparison.Ordinal);
        Assert.Contains($"tpad=stop_mode=clone:stop={length * factor},trim=end_frame={length * factor}", graph,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(8, false)]
    [InlineData(9, true)]
    [InlineData(30, true)]
    public void Decoder_cpu_piece_drops_copies_from_nine_frames(int length, bool dropsCopies)
    {
        // (MaxCopies + 1) x 3 = 9 frames: from there on the copies are dropped (mpdecimate) before minterpolate.
        var cpu = new[] { new SlowRange(10, 10 + length, 2, SlowFrames.Ffmpeg) };
        var args = FfmpegArguments.Decoder("in.mp4", Info(), null, null, cpuSlow: cpu);

        string graph = args[args.ToList().IndexOf("-filter_complex") + 1];
        if (dropsCopies)
            Assert.Contains($"mpdecimate=max={CopyGaps.MaxCopies},minterpolate=", graph, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("mpdecimate", graph, StringComparison.Ordinal);
    }

    [Fact]
    public void Encoder_maps_the_first_audio_stream_only()
    {
        // Copy or re-encode of the first track only: a later track the MP4 muxer refuses must not reach the encoder.
        var args = Enc(Info());

        AssertSequence(args, "-map", "0:v:0", "-map", "1:a:0?");
        Assert.DoesNotContain("1:a?", args);
    }

    [Fact]
    public void Decoder_without_cpu_ranges_unchanged()
    {
        var info = Info();
        var plain = FfmpegArguments.Decoder("in.mp4", info, null, null);

        Assert.Equal(plain, FfmpegArguments.Decoder("in.mp4", info, null, null, cpuSlow: null));
        Assert.Equal(plain, FfmpegArguments.Decoder("in.mp4", info, null, null, cpuSlow: Array.Empty<SlowRange>()));
        AssertSequence(plain, "-i", "in.mp4", "-map", "0:v:0", "-pix_fmt", "nv12", "-f", "rawvideo", "-");
        Assert.DoesNotContain("-filter_complex", plain);
    }

    [Fact]
    public void Four_x_silence_uses_pitch_chain_and_volume_zero()
    {
        var slow = new[] { new SlowRange(0, 30, 4) };
        string graph = EditAudioGraph.Build(slow, 30, 1, 100, SlowAudio.Silence);

        Assert.Contains("aresample=48000,asetrate=12000,aresample=48000,volume=0,apad=whole_dur=4.000000", graph, StringComparison.Ordinal);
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
