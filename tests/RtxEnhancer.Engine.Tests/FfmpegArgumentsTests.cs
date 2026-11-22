using System.Globalization;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class FfmpegArgumentsTests
{
    private static VideoInfo Info(int width = 320, int height = 240, int fpsNum = 30, int fpsDen = 1,
        bool variable = false, string? audioCodec = "aac", ColorSpace? colorSpace = null) =>
        new(Width: width, Height: height, FpsNum: fpsNum, FpsDen: fpsDen, IsVariableFrameRate: variable,
            Duration: TimeSpan.FromSeconds(2), EstimatedFrames: 60, VideoCodec: "h264", PixelFormat: "yuv420p",
            ColorSpace: colorSpace ?? new ColorSpace(ColorMatrix.Bt709, false), IsHdr: false, Rotation: 0,
            HasAudio: audioCodec is not null, AudioCodec: audioCodec);

    private static IReadOnlyList<string> Encoder(VideoInfo info, VideoCodec codec = VideoCodec.Hevc,
        int width = 640, int height = 480, TimeSpan? start = null, TimeSpan? duration = null) =>
        FfmpegArguments.Encoder("in.mp4", info, width, height, codec, "out.tmp.mp4", start, duration);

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
    public void Decoder_basic()
    {
        var args = FfmpegArguments.Decoder("in.mp4", Info(), null, null);

        AssertSequence(args, "-i", "in.mp4", "-map", "0:v:0", "-pix_fmt", "nv12", "-f", "rawvideo", "-");
        Assert.DoesNotContain("-vf", args);
    }

    [Fact]
    public void Decoder_vfr()
    {
        var args = FfmpegArguments.Decoder("in.mp4", Info(variable: true), null, null);

        AssertSequence(args, "-vf", "fps=30/1");
    }

    [Fact]
    public void Decoder_segment()
    {
        var args = FfmpegArguments.Decoder("in.mp4", Info(), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2));

        int input = args.ToList().IndexOf("-i");
        int ss = args.ToList().IndexOf("-ss");
        int t = args.ToList().IndexOf("-t");
        Assert.True(ss >= 0 && ss < input);
        Assert.True(t >= 0 && t < input);
        Assert.Equal("1.500", args[ss + 1]);
        Assert.Equal("2.000", args[t + 1]);
    }

    [Fact]
    public void Decoder_odd()
    {
        var args = FfmpegArguments.Decoder("in.mkv", Info(width: 321, height: 241), null, null);

        int vf = args.ToList().IndexOf("-vf");
        Assert.True(vf >= 0);
        Assert.Contains("crop=trunc(iw/2)*2:trunc(ih/2)*2", args[vf + 1]);
    }

    [Fact]
    public void Encoder_hevc()
    {
        var args = Encoder(Info(), VideoCodec.Hevc);

        Assert.Contains("hevc_nvenc", args);
        AssertSequence(args, "-tag:v", "hvc1");
        AssertSequence(args, "-s", "640x480");
        AssertSequence(args, "-r", "30/1");
    }

    [Theory]
    [InlineData(VideoCodec.Hevc)]
    [InlineData(VideoCodec.H264)]
    public void Encoder_hands_nv12_to_nvenc_without_a_conversion(VideoCodec codec)
    {
        var args = Encoder(Info(), codec);

        // Twice: the raw frames on stdin, and the format given to the encoder. Never yuv420p, which ffmpeg would
        // reach by converting every frame on the CPU.
        Assert.Equal(2, args.Count(a => a == "nv12"));
        Assert.DoesNotContain("yuv420p", args);
    }

    [Fact]
    public void Encoder_h264()
    {
        var args = Encoder(Info(), VideoCodec.H264);

        Assert.Contains("h264_nvenc", args);
        Assert.DoesNotContain("hvc1", args);
    }

    [Theory]
    [InlineData("aac")]
    [InlineData("mp3")]
    [InlineData("ac3")]
    [InlineData("eac3")]
    [InlineData("opus")]
    public void Encoder_audio_copy(string codec)
    {
        var args = Encoder(Info(audioCodec: codec));

        AssertSequence(args, "-c:a", "copy");
    }

    [Fact]
    public void Encoder_audio_aac()
    {
        var args = Encoder(Info(audioCodec: "pcm_s16le"));

        AssertSequence(args, "-c:a", "aac", "-b:a", "192k");
    }

    [Fact]
    public void Encoder_audio_left_out_on_request()
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(audioCodec: "aac"), 320, 240, VideoCodec.H264, "out.tmp.mp4",
            null, null, includeAudio: false);

        Assert.DoesNotContain("1:a?", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.Contains("-an", args);
        // The source stays as second input: its metadata is still copied.
        AssertSequence(args, "-map_metadata", "1");
    }

    [Fact]
    public void Encoder_no_audio()
    {
        var args = Encoder(Info(audioCodec: null));

        Assert.DoesNotContain("-c:a", args);
    }

    [Fact]
    public void Encoder_color_709()
    {
        var args = Encoder(Info(colorSpace: new ColorSpace(ColorMatrix.Bt709, false)));

        AssertSequence(args, "-colorspace", "bt709");
        AssertSequence(args, "-color_range", "tv");
    }

    [Fact]
    public void Encoder_color_601()
    {
        var args = Encoder(Info(colorSpace: new ColorSpace(ColorMatrix.Bt601, false)));
        var full = Encoder(Info(colorSpace: new ColorSpace(ColorMatrix.Bt601, true)));

        AssertSequence(args, "-colorspace", "smpte170m");
        AssertSequence(full, "-color_range", "pc");
    }

    [Fact]
    public void Encoder_no_subs()
    {
        var args = Encoder(Info());

        Assert.Contains("-sn", args);
    }

    [Fact]
    public void Av1_uses_av1_nvenc_and_no_hvc1_tag()
    {
        var args = Encoder(Info(), VideoCodec.Av1);

        Assert.Contains("av1_nvenc", args);
        Assert.DoesNotContain("hvc1", args);
        Assert.DoesNotContain("-tag:v", args);
        AssertSequence(args, "-cq", "25");   // AV1 at the default quality 80
    }

    [Fact]
    public void Encode_quality_sets_cq_for_the_codec()
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(), 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
            encodeQuality: 40);

        AssertSequence(args, "-cq", "32");
    }

    [Theory]
    [InlineData("aac")]
    [InlineData("mp3")]
    [InlineData("ac3")]
    [InlineData("eac3")]
    [InlineData("opus")]
    public void Audio_original_copies_what_is_copyable(string codec)
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(audioCodec: codec), 640, 480, VideoCodec.Hevc, "out.tmp.mp4",
            null, null, audio: AudioMode.Original);

        AssertSequence(args, "-c:a", "copy");
    }

    [Fact]
    public void Audio_original_copies_what_is_copyable_and_encodes_the_rest_at_192k()
    {
        var copied = FfmpegArguments.Encoder("in.mp4", Info(audioCodec: "aac"), 640, 480, VideoCodec.Hevc,
            "out.tmp.mp4", null, null, audio: AudioMode.Original);
        var encoded = FfmpegArguments.Encoder("in.mp4", Info(audioCodec: "pcm_s16le"), 640, 480, VideoCodec.Hevc,
            "out.tmp.mp4", null, null, audio: AudioMode.Original);

        AssertSequence(copied, "-c:a", "copy");
        AssertSequence(encoded, "-c:a", "aac", "-b:a", "192k");
        Assert.False(FfmpegArguments.AudioIsCopied(Info(audioCodec: "pcm_s16le"), AudioMode.Original));
        Assert.True(FfmpegArguments.AudioIsCopied(Info(audioCodec: "aac"), AudioMode.Original));
    }

    [Fact]
    public void Audio_aac_always_encodes_at_the_given_rate()
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(audioCodec: "aac"), 640, 480, VideoCodec.Hevc, "out.tmp.mp4",
            null, null, audio: AudioMode.Aac, audioBitrateKbps: 128);

        AssertSequence(args, "-c:a", "aac", "-b:a", "128k");
        Assert.DoesNotContain("copy", args);
        Assert.False(FfmpegArguments.AudioIsCopied(Info(audioCodec: "aac"), AudioMode.Aac));
    }

    [Fact]
    public void Audio_none_writes_an()
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(audioCodec: "aac"), 640, 480, VideoCodec.Hevc, "out.tmp.mp4",
            null, null, audio: AudioMode.None);

        Assert.Contains("-an", args);
        Assert.DoesNotContain("-c:a", args);
        Assert.DoesNotContain("1:a?", args);
    }

    // Written before the quality, AV1 and audio options existed: the default call must keep producing exactly these.
    [Fact]
    public void Default_export_arguments_are_unchanged()
    {
        string[] hevc =
        [
            "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "nv12", "-s", "640x480", "-r", "30/1",
            "-colorspace", "bt709", "-color_range", "tv", "-i", "-",
            "-i", "in.mp4", "-map", "0:v:0", "-map", "1:a?",
            "-c:v", "hevc_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", "20", "-b:v", "0", "-pix_fmt", "nv12",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv",
            "-tag:v", "hvc1",
            "-c:a", "copy",
            "-sn", "-map_metadata", "1", "-movflags", "+faststart", "-f", "mp4", "out.tmp.mp4",
        ];
        string[] h264 =
        [
            "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "nv12", "-s", "640x480", "-r", "30/1",
            "-colorspace", "bt709", "-color_range", "tv", "-i", "-",
            "-i", "in.mp4", "-map", "0:v:0", "-map", "1:a?",
            "-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", "20", "-b:v", "0", "-pix_fmt", "nv12",
            "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", "-color_range", "tv",
            "-c:a", "copy",
            "-sn", "-map_metadata", "1", "-movflags", "+faststart", "-f", "mp4", "out.tmp.mp4",
        ];

        Assert.Equal(hevc, Encoder(Info(), VideoCodec.Hevc));
        Assert.Equal(h264, Encoder(Info(), VideoCodec.H264));
    }

    [Fact]
    public void Invariant_culture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("es-ES");
            var args = FfmpegArguments.Decoder("in.mp4", Info(), TimeSpan.FromSeconds(1.5), null);

            AssertSequence(args, "-ss", "1.500");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
