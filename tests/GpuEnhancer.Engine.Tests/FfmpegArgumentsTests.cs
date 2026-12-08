using System.Globalization;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class FfmpegArgumentsTests
{
    private static VideoInfo Info(int width = 320, int height = 240, int fpsNum = 30, int fpsDen = 1,
        bool variable = false, string? audioCodec = "aac", ColorSpace? colorSpace = null,
        bool interlaced = false, int codedWidth = 0, int codedHeight = 0, int rotation = 0) =>
        new(Width: width, Height: height, FpsNum: fpsNum, FpsDen: fpsDen, IsVariableFrameRate: variable,
            Duration: TimeSpan.FromSeconds(2), EstimatedFrames: 60, VideoCodec: "h264", PixelFormat: "yuv420p",
            ColorSpace: colorSpace ?? new ColorSpace(ColorMatrix.Bt709, false), IsHdr: false, Rotation: rotation,
            HasAudio: audioCodec is not null, AudioCodec: audioCodec,
            IsInterlaced: interlaced, CodedWidth: codedWidth, CodedHeight: codedHeight);

    private static IReadOnlyList<string> Encoder(VideoInfo info, VideoCodec codec = VideoCodec.Hevc,
        int width = 640, int height = 480, TimeSpan? start = null, TimeSpan? duration = null) =>
        FfmpegArguments.Encoder("in.mp4", info, width, height, codec, "out.tmp.mp4", start, duration);

    // The predicate that the pipeline result uses must agree with the encoder: the edit graph is in the arguments
    // exactly when AudioIsEdited says so.
    [Theory]
    [InlineData(true, true, AudioMode.Original, 100, false, false)]   // copy: nothing to edit
    [InlineData(true, true, AudioMode.Original, 50, false, true)]     // volume change
    [InlineData(true, true, AudioMode.Original, 100, true, true)]     // slow section
    [InlineData(true, true, AudioMode.Aac, 100, false, false)]        // re-encode only, no edit graph
    [InlineData(false, true, AudioMode.Original, 50, true, false)]    // source without audio
    [InlineData(true, false, AudioMode.Original, 50, true, false)]    // audio left out
    [InlineData(true, true, AudioMode.None, 50, true, false)]         // audio mode None
    public void Audio_is_edited_agrees_with_the_encoder(bool hasAudio, bool includeAudio, AudioMode audio,
        int volume, bool slow, bool expected)
    {
        VideoInfo info = Info(audioCodec: hasAudio ? "aac" : null);
        IReadOnlyList<SlowRange>? ranges = slow ? new[] { new SlowRange(30, 60, 2) } : null;

        bool predicate = FfmpegArguments.AudioIsEdited(info, includeAudio, audio, ranges, volume);
        var args = FfmpegArguments.Encoder("in.mp4", info, 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
            includeAudio: includeAudio, audio: audio, volume: volume, slow: ranges);

        Assert.Equal(expected, predicate);
        Assert.Equal(predicate, args.Contains("-filter_complex"));
    }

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

    // Captured from the decoder before the source filters (deinterlace, square pixels) existed: a progressive,
    // square-pixel source must keep these exact argument lists.
    [Fact]
    public void Progressive_square_source_gives_the_same_decoder_arguments_as_before()
    {
        string[] plain =
        [
            "-v", "error", "-i", "in.mp4", "-map", "0:v:0", "-pix_fmt", "nv12", "-f", "rawvideo", "-",
        ];
        string[] variable =
        [
            "-v", "error", "-i", "in.mp4", "-map", "0:v:0", "-vf", "fps=30/1", "-pix_fmt", "nv12", "-f", "rawvideo", "-",
        ];
        string[] odd =
        [
            "-v", "error", "-i", "in.mkv", "-map", "0:v:0", "-vf", "crop=trunc(iw/2)*2:trunc(ih/2)*2",
            "-pix_fmt", "nv12", "-f", "rawvideo", "-",
        ];
        string[] segment =
        [
            "-v", "error", "-ss", "1.500", "-t", "2.000", "-i", "in.mp4", "-map", "0:v:0",
            "-pix_fmt", "nv12", "-f", "rawvideo", "-",
        ];

        Assert.Equal(plain, FfmpegArguments.Decoder("in.mp4", Info(), null, null));
        Assert.Equal(variable, FfmpegArguments.Decoder("in.mp4", Info(variable: true), null, null));
        Assert.Equal(odd, FfmpegArguments.Decoder("in.mkv", Info(width: 321, height: 241), null, null));
        Assert.Equal(segment, FfmpegArguments.Decoder("in.mp4", Info(), TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Interlaced_source_starts_with_bwdif()
    {
        var args = FfmpegArguments.Decoder("in.mp4", Info(interlaced: true), null, null);

        AssertSequence(args, "-vf", "bwdif=mode=send_frame:parity=auto:deint=interlaced");
    }

    [Fact]
    public void Interlaced_variable_rate_deinterlaces_before_the_fps_filter()
    {
        var args = FfmpegArguments.Decoder("in.mp4", Info(interlaced: true, variable: true), null, null);

        AssertSequence(args, "-vf", "bwdif=mode=send_frame:parity=auto:deint=interlaced,fps=30/1");
    }

    [Fact]
    public void Non_square_source_scales_to_the_display_size_and_sets_sar_1()
    {
        // Stored 720x480 at 32:27: displayed 854x480.
        var args = FfmpegArguments.Decoder("in.mp4", Info(width: 854, height: 480, codedWidth: 720, codedHeight: 480),
            null, null);

        AssertSequence(args, "-vf", "scale=854:480:flags=lanczos,setsar=1");
    }

    [Fact]
    public void Rotated_non_square_source_scales_to_the_rotated_display_size()
    {
        // Stored 720x480 at 32:27 (displayed 854x480) and turned: ffmpeg hands the filters a 480x720 frame.
        var args = FfmpegArguments.Decoder("in.mp4", Info(width: 480, height: 854, codedWidth: 720, codedHeight: 480,
            rotation: 90), null, null);

        AssertSequence(args, "-vf", "scale=480:854:flags=lanczos,setsar=1");
    }

    [Fact]
    public void Rotated_square_source_gets_no_square_pixel_filter()
    {
        // Stored 720x480 turned, square pixels: the frame the filters see is already the display size.
        var args = FfmpegArguments.Decoder("in.mp4", Info(width: 480, height: 720, codedWidth: 720, codedHeight: 480,
            rotation: 90), null, null);

        Assert.DoesNotContain("-vf", args);
    }

    [Fact]
    public void Order_is_deinterlace_fps_scale_crop()
    {
        // Stored 320x241 at 4:3: displayed 426x241, an odd height, interlaced, variable rate.
        var args = FfmpegArguments.Decoder("in.mp4", Info(width: 426, height: 241, codedWidth: 320, codedHeight: 241,
            interlaced: true, variable: true), null, null);

        AssertSequence(args, "-vf",
            "bwdif=mode=send_frame:parity=auto:deint=interlaced,fps=30/1,scale=426:241:flags=lanczos,setsar=1,"
            + "crop=trunc(iw/2)*2:trunc(ih/2)*2");
    }

    [Fact]
    public void Source_filters_are_deinterlace_then_square_pixels()
    {
        var both = FfmpegArguments.SourceFilters(Info(width: 854, height: 480, codedWidth: 720, codedHeight: 480,
            interlaced: true));
        var none = FfmpegArguments.SourceFilters(Info());

        Assert.Equal(["bwdif=mode=send_frame:parity=auto:deint=interlaced", "scale=854:480:flags=lanczos,setsar=1"], both);
        Assert.Empty(none);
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
    public void Default_encoder_arguments_are_unchanged_without_hdr()
    {
        var plain = FfmpegArguments.Encoder("in.mp4", Info(), 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null);
        var explicitOff = FfmpegArguments.Encoder("in.mp4", Info(), 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
            hdr: false);

        Assert.Equal(plain, explicitOff);
        Assert.DoesNotContain("p010le", plain);
        Assert.DoesNotContain("main10", plain);
        Assert.DoesNotContain("bt2020nc", plain);
    }

    [Fact]
    public void Hdr_encoder_takes_p010_and_tags_the_stream()
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(), 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
            hdr: true);

        // The raw frames on stdin: P010 with the BT.2020 PQ declarations, before the input "-".
        AssertSequence(args, "-f", "rawvideo", "-pix_fmt", "p010le", "-s", "640x480");
        AssertSequence(args, "-colorspace", "bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084",
            "-color_range", "tv", "-i", "-");
        // The encoder and the stream: the same format and the same four tags.
        AssertSequence(args, "-c:v", "hevc_nvenc");
        AssertSequence(args, "-pix_fmt", "p010le", "-colorspace", "bt2020nc", "-color_primaries", "bt2020",
            "-color_trc", "smpte2084", "-color_range", "tv");
        Assert.DoesNotContain("nv12", args);
    }

    [Fact]
    public void Hdr_hevc_uses_main10()
    {
        var args = FfmpegArguments.Encoder("in.mp4", Info(), 640, 480, VideoCodec.Hevc, "out.tmp.mp4", null, null,
            hdr: true);

        AssertSequence(args, "-profile:v", "main10");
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
            "-i", "in.mp4", "-map", "0:v:0", "-map", "1:a:0?",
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
            "-i", "in.mp4", "-map", "0:v:0", "-map", "1:a:0?",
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
