using GpuEnhancer.Cli;
using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Cli.Tests;

public class CliOptionsTests
{
    public static TheoryData<string[]> BadArgs => new()
    {
        new[] { "image", "a.png", "--scale", "5" },
        new[] { "image", "a.png", "--scale", "abc" },
        new[] { "image", "a.png", "--size", "100" },
        new[] { "image", "a.png", "--quality", "0" },
        new[] { "image", "a.png", "--quality", "5" },
        new[] { "image", "a.png", "--format", "gif" },
        new[] { "image", "a.png", "--compression", "0" },
        new[] { "image", "a.png", "--foo" },
        new[] { "image" },
        new[] { "image", "a.png", "--method", "nope" },
        new[] { "video", "a.mp4", "--method", "nope" },
    };

    [Fact]
    public void Defaults()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png" });

        Assert.Equal("image", o.Command);
        Assert.Equal("a.png", o.Input);
        Assert.Null(o.Output);
        Assert.Equal(new ScaleRequest.Factor(2), o.Scale);
        Assert.Equal(4, o.Quality);
        Assert.Null(o.Format);
        Assert.Equal(92, o.Compression);
        Assert.False(o.Overwrite);
    }

    [Fact]
    public void Scale_values()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--scale", "1.5" });

        Assert.Equal(new ScaleRequest.Factor(1.5), o.Scale);
    }

    [Fact]
    public void Size()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--size", "3840x2160" });

        Assert.Equal(new ScaleRequest.Exact(3840, 2160), o.Scale);
    }

    [Fact]
    public void Scale_and_size_are_exclusive()
    {
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "image", "a.png", "--scale", "2", "--size", "3840x2160" }));
    }

    [Theory]
    [MemberData(nameof(BadArgs))]
    public void Bad_values_are_usage_errors(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Format_same_means_null()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--format", "same" });

        Assert.Null(o.Format);
    }

    [Fact]
    public void Format_jpg()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--format", "jpg" });

        Assert.Equal(ImageFormat.Jpg, o.Format);
    }

    [Fact]
    public void Default_output_factor_jpg()
    {
        string path = CliOptions.DefaultOutputPath(@"C:\x\foto.jpg", 3840, 2160,
            new ScaleRequest.Factor(2), ImageFormat.Jpg);

        Assert.Equal(@"C:\x\foto_2x.jpg", path);
    }

    [Fact]
    public void Default_output_factor_fraction_png()
    {
        string path = CliOptions.DefaultOutputPath(@"C:\x\foto.jpg", 2880, 1620,
            new ScaleRequest.Factor(1.5), ImageFormat.Png);

        Assert.Equal(@"C:\x\foto_1.5x.png", path);
    }

    [Fact]
    public void Default_output_exact_webp()
    {
        string path = CliOptions.DefaultOutputPath(@"C:\x\foto.png", 3840, 2160,
            new ScaleRequest.Exact(3840, 3840), ImageFormat.WebP);

        Assert.Equal(@"C:\x\foto_3840x2160.webp", path);
    }

    [Fact]
    public void Video_defaults()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4" });

        Assert.Equal("video", o.Command);
        Assert.Equal("a.mp4", o.Input);
        Assert.Equal(new ScaleRequest.Factor(2), o.Scale);
        Assert.Equal(4, o.Quality);
        Assert.Equal(VideoCodec.Hevc, o.Codec);
        Assert.Null(o.Start);
        Assert.Null(o.Duration);
    }

    [Fact]
    public void Video_codec()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--codec", "h264" });

        Assert.Equal(VideoCodec.H264, o.Codec);
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "video", "a.mp4", "--codec", "vp9" }));
    }

    [Fact]
    public void Video_segment()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--start", "1.5", "--duration", "2" });

        Assert.Equal(TimeSpan.FromSeconds(1.5), o.Start);
        Assert.Equal(TimeSpan.FromSeconds(2), o.Duration);
    }

    public static TheoryData<string[]> BadVideoSegmentArgs => new()
    {
        new[] { "video", "a.mp4", "--start", "-1" },
        new[] { "video", "a.mp4", "--duration", "0" },
        new[] { "video", "a.mp4", "--duration", "abc" },
        new[] { "video", "a.mp4", "--duration", "1e13" },
        new[] { "video", "a.mp4", "--start", "1e13" },
        new[] { "video", "a.mp4", "--start", "NaN" },
        new[] { "video", "a.mp4", "--duration", "1e300" },
    };

    [Theory]
    [MemberData(nameof(BadVideoSegmentArgs))]
    public void Video_bad_segment(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    // A slow section end beyond the TimeSpan range is a usage error too, not an overflow.
    [Fact]
    public void Slow_end_beyond_the_timespan_range_is_a_usage_error()
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(["video", "a.mp4", "--slow", "0-1e13:2"]));
    }

    // The largest value a TimeSpan holds is still accepted.
    [Fact]
    public void Seconds_at_the_timespan_limit_are_accepted()
    {
        string limit = TimeSpan.MaxValue.TotalSeconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        CliOptions o = CliOptions.Parse(["video", "a.mp4", "--start", "0", "--duration", limit]);

        Assert.True(o.Duration > TimeSpan.Zero);
    }

    [Fact]
    public void Video_no_format()
    {
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "video", "a.mp4", "--format", "png" }));
    }

    [Fact]
    public void Image_no_codec()
    {
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "image", "a.png", "--codec", "hevc" }));
    }

    [Fact]
    public void Video_default_out()
    {
        string path = CliOptions.DefaultVideoOutputPath(@"C:\x\clip.avi", 640, 480, new ScaleRequest.Factor(2));

        Assert.Equal(@"C:\x\clip_2x.mp4", path);
    }

    [Theory]
    [InlineData("60", 60)]
    [InlineData("120", 120)]
    public void Fps_values(string value, int expected)
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", value });

        Assert.Equal(expected, o.Fps);
    }

    public static TheoryData<string[]> BadFpsArgs => new()
    {
        new[] { "video", "a.mp4", "--fps", "90" },
        new[] { "video", "a.mp4", "--fps", "abc" },
        new[] { "video", "a.mp4", "--fps", "0" },
        new[] { "video", "a.mp4", "--fps", "59.94" },
    };

    [Theory]
    [MemberData(nameof(BadFpsArgs))]
    public void Fps_bad_values(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Order_values()
    {
        CliOptions upscale = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--order", "upscale-first" });
        CliOptions interp = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60" });

        Assert.Equal(FrameOrder.UpscaleFirst, upscale.Order);
        Assert.Equal(FrameOrder.InterpolateFirst, interp.Order);
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--order", "bad" }));
    }

    [Fact]
    public void Order_default_follows_the_method_and_an_explicit_order_wins()
    {
        CliOptions generative = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--method", "generative" });
        CliOptions forced = CliOptions.Parse(
            new[] { "video", "a.mp4", "--fps", "60", "--method", "generative", "--order", "interp-first" });

        Assert.Equal(FrameOrder.UpscaleFirst, generative.Order);
        Assert.Equal(FrameOrder.InterpolateFirst, forced.Order);
    }

    [Fact]
    public void Order_needs_fps()
    {
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "video", "a.mp4", "--order", "interp-first" }));
    }

    [Fact]
    public void No_upscale_means_null_scale()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--no-upscale" });

        Assert.Null(o.Scale);
        Assert.True(o.NoUpscale);
        Assert.Equal(60, o.Fps);
    }

    public static TheoryData<string[]> BadNoUpscaleArgs => new()
    {
        new[] { "video", "a.mp4", "--fps", "60", "--no-upscale", "--scale", "2" },
        new[] { "video", "a.mp4", "--fps", "60", "--no-upscale", "--size", "100x100" },
        new[] { "video", "a.mp4", "--fps", "60", "--no-upscale", "--quality", "3" },
        new[] { "video", "a.mp4", "--no-upscale" },
    };

    [Theory]
    [MemberData(nameof(BadNoUpscaleArgs))]
    public void No_upscale_conflicts(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Fps_is_video_only()
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "image", "a.png", "--fps", "60" }));
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "image", "a.png", "--no-upscale" }));
    }

    [Fact]
    public void Default_names_with_fps()
    {
        Assert.Equal(@"C:\x\clip_2x_60fps.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 1280, 720, new ScaleRequest.Factor(2), (60, 1)));
        Assert.Equal(@"C:\x\clip_120fps.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 640, 360, null, (120, 1)));
        Assert.Equal(@"C:\x\clip_2x_59.94fps.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 1280, 720, new ScaleRequest.Factor(2), (60000, 1001)));
    }

    [Fact]
    public void Encode_quality_defaults_to_80()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4" });

        Assert.Equal(80, o.EncodeQuality);
    }

    [Theory]
    [InlineData("10", 10)]
    [InlineData("50", 50)]
    [InlineData("100", 100)]
    public void Encode_quality_values(string value, int expected)
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--encode-quality", value });

        Assert.Equal(expected, o.EncodeQuality);
    }

    public static TheoryData<string[]> BadEncodeQualityArgs => new()
    {
        new[] { "video", "a.mp4", "--encode-quality", "0" },
        new[] { "video", "a.mp4", "--encode-quality", "5" },
        new[] { "video", "a.mp4", "--encode-quality", "15" },
        new[] { "video", "a.mp4", "--encode-quality", "110" },
        new[] { "video", "a.mp4", "--encode-quality", "-10" },
        new[] { "video", "a.mp4", "--encode-quality", "abc" },
    };

    [Theory]
    [MemberData(nameof(BadEncodeQualityArgs))]
    public void Encode_quality_bad_values(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Audio_defaults_to_original_and_bitrate_to_192()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4" });

        Assert.Equal(AudioMode.Original, o.Audio);
        Assert.Equal(192, o.AudioBitrateKbps);
    }

    [Theory]
    [InlineData("original", AudioMode.Original)]
    [InlineData("aac", AudioMode.Aac)]
    [InlineData("none", AudioMode.None)]
    public void Audio_values(string value, AudioMode expected)
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--audio", value });

        Assert.Equal(expected, o.Audio);
    }

    [Fact]
    public void Audio_bad_value()
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "video", "a.mp4", "--audio", "mp3" }));
    }

    [Theory]
    [InlineData("96", 96)]
    [InlineData("320", 320)]
    public void Audio_bitrate_with_aac(string value, int expected)
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--audio", "aac", "--audio-bitrate", value });

        Assert.Equal(expected, o.AudioBitrateKbps);
    }

    [Fact]
    public void Audio_bitrate_may_come_before_audio()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--audio-bitrate", "128", "--audio", "aac" });

        Assert.Equal(AudioMode.Aac, o.Audio);
        Assert.Equal(128, o.AudioBitrateKbps);
    }

    public static TheoryData<string[]> BadAudioBitrateArgs => new()
    {
        new[] { "video", "a.mp4", "--audio", "aac", "--audio-bitrate", "100" },
        new[] { "video", "a.mp4", "--audio", "aac", "--audio-bitrate", "abc" },
        new[] { "video", "a.mp4", "--audio", "aac", "--audio-bitrate", "64" },
        new[] { "video", "a.mp4", "--audio-bitrate", "128" },
        new[] { "video", "a.mp4", "--audio", "none", "--audio-bitrate", "128" },
        new[] { "video", "a.mp4", "--audio", "original", "--audio-bitrate", "128" },
    };

    [Theory]
    [MemberData(nameof(BadAudioBitrateArgs))]
    public void Audio_bitrate_bad_values(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Video_codec_av1()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--codec", "av1" });

        Assert.Equal(VideoCodec.Av1, o.Codec);
    }

    [Fact]
    public void Lossless_defaults_to_false()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png" });

        Assert.False(o.Lossless);
    }

    [Fact]
    public void Lossless_with_webp_format()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--lossless", "--format", "webp" });

        Assert.True(o.Lossless);
        Assert.Equal(ImageFormat.WebP, o.Format);
    }

    [Fact]
    public void Lossless_without_format()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--lossless" });

        Assert.True(o.Lossless);
    }

    public static TheoryData<string[]> BadLosslessArgs => new()
    {
        new[] { "image", "a.png", "--lossless", "--format", "png" },
        new[] { "image", "a.png", "--format", "jpg", "--lossless" },
        new[] { "image", "a.png", "--lossless", "--format", "same" },
        new[] { "video", "a.mp4", "--lossless" },
    };

    [Theory]
    [MemberData(nameof(BadLosslessArgs))]
    public void Lossless_bad_combinations(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    public static TheoryData<string[]> VideoOptionsInImage => new()
    {
        new[] { "image", "a.png", "--encode-quality", "50" },
        new[] { "image", "a.png", "--audio", "aac" },
        new[] { "image", "a.png", "--audio-bitrate", "128" },
    };

    [Theory]
    [MemberData(nameof(VideoOptionsInImage))]
    public void Encode_and_audio_options_are_video_only(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Method_mixed_is_accepted_for_image_and_video()
    {
        CliOptions image = CliOptions.Parse(new[] { "image", "a.png", "--method", "mixed" });
        CliOptions video = CliOptions.Parse(new[] { "video", "a.mp4", "--method", "MIXED" });

        Assert.Equal(UpscaleMethod.Mixed, image.Method);
        Assert.Equal(UpscaleMethod.Mixed, video.Method);
    }

    [Fact]
    public void Mixed_takes_upscale_first_order_by_default()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--method", "mixed" });

        Assert.Equal(FrameOrder.UpscaleFirst, o.Order);
    }

    [Fact]
    public void Intensity_defaults_to_50()
    {
        CliOptions image = CliOptions.Parse(new[] { "image", "a.png", "--method", "mixed" });
        CliOptions video = CliOptions.Parse(new[] { "video", "a.mp4", "--method", "mixed" });

        Assert.Equal(50, image.MixIntensity);
        Assert.Equal(50, video.MixIntensity);
    }

    [Theory]
    [InlineData("10", 10)]
    [InlineData("30", 30)]
    [InlineData("90", 90)]
    public void Intensity_values(string value, int expected)
    {
        CliOptions image = CliOptions.Parse(new[] { "image", "a.png", "--method", "mixed", "--intensity", value });
        CliOptions video = CliOptions.Parse(new[] { "video", "a.mp4", "--intensity", value, "--method", "mixed" });

        Assert.Equal(expected, image.MixIntensity);
        Assert.Equal(expected, video.MixIntensity);
    }

    public static TheoryData<string[]> BadIntensityArgs => new()
    {
        new[] { "image", "a.png", "--method", "mixed", "--intensity", "55" },
        new[] { "image", "a.png", "--method", "mixed", "--intensity", "100" },
        new[] { "video", "a.mp4", "--method", "mixed", "--intensity", "100" },
        new[] { "video", "a.mp4", "--method", "mixed", "--intensity", "0" },
        new[] { "video", "a.mp4", "--method", "mixed", "--intensity", "abc" },
        new[] { "image", "a.png", "--intensity", "50" },
        new[] { "video", "a.mp4", "--method", "generative", "--intensity", "50" },
        new[] { "video", "a.mp4", "--intensity", "50" },
    };

    [Theory]
    [MemberData(nameof(BadIntensityArgs))]
    public void Intensity_bad_values_and_intensity_without_mixed_are_usage_errors(string[] args)
    {
        UsageException ex = Assert.Throws<UsageException>(() => CliOptions.Parse(args));
        Assert.Contains("--intensity", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Hdr_is_off_by_default()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4" });

        Assert.Null(o.Hdr);
    }

    [Fact]
    public void Hdr_flag_takes_the_engine_defaults()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--hdr" });

        Assert.Equal(new HdrSettings(), o.Hdr);
    }

    [Fact]
    public void Hdr_values_are_read_in_any_order()
    {
        CliOptions o = CliOptions.Parse(new[]
        {
            "video", "a.mp4", "--hdr-max-nits", "1500", "--hdr", "--hdr-contrast", "120",
            "--hdr-middle-gray", "40", "--hdr-saturation", "80",
        });

        Assert.Equal(new HdrSettings(120, 80, 40, 1500), o.Hdr);
    }

    public static TheoryData<string[]> BadHdrValueArgs => new()
    {
        new[] { "video", "a.mp4", "--hdr", "--hdr-contrast", "201" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-contrast", "-1" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-saturation", "201" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-middle-gray", "9" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-middle-gray", "101" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-max-nits", "399" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-max-nits", "2001" },
        new[] { "video", "a.mp4", "--hdr", "--hdr-max-nits", "abc" },
    };

    [Theory]
    [MemberData(nameof(BadHdrValueArgs))]
    public void Hdr_values_out_of_range_are_usage_errors(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    public static TheoryData<string[]> HdrSettingWithoutHdrArgs => new()
    {
        new[] { "video", "a.mp4", "--hdr-contrast", "120" },
        new[] { "video", "a.mp4", "--hdr-saturation", "80" },
        new[] { "video", "a.mp4", "--hdr-middle-gray", "40" },
        new[] { "video", "a.mp4", "--hdr-max-nits", "1500" },
    };

    [Theory]
    [MemberData(nameof(HdrSettingWithoutHdrArgs))]
    public void Hdr_settings_need_hdr(string[] args)
    {
        UsageException ex = Assert.Throws<UsageException>(() => CliOptions.Parse(args));
        Assert.Contains("'--hdr'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Hdr_is_video_only()
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "image", "a.png", "--hdr" }));
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "image", "a.png", "--hdr-contrast", "120" }));
    }

    // Without scale and without fps, HDR alone is a job: --no-upscale is accepted with it.
    [Fact]
    public void Hdr_with_no_upscale_and_no_fps_is_accepted()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--no-upscale", "--hdr" });

        Assert.Null(o.Scale);
        Assert.True(o.NoUpscale);
        Assert.Null(o.Fps);
        Assert.Equal(new HdrSettings(), o.Hdr);
    }

    [Fact]
    public void Hdr_with_no_upscale_still_refuses_scale_and_quality()
    {
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "video", "a.mp4", "--no-upscale", "--hdr", "--scale", "2" }));
        Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "video", "a.mp4", "--no-upscale", "--hdr", "--quality", "3" }));
    }

    [Fact]
    public void Default_names_end_in_hdr_after_the_other_labels()
    {
        Assert.Equal(@"C:\x\clip_2x_60fps_hdr.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 1280, 720, new ScaleRequest.Factor(2), (60, 1), hdr: true));
        Assert.Equal(@"C:\x\clip_2x_hdr.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 1280, 720, new ScaleRequest.Factor(2), hdr: true));
        Assert.Equal(@"C:\x\clip_hdr.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 1280, 720, null, hdr: true));
    }

    [Fact]
    public void Crop_needs_four_ints()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--crop", "10,20,640,360" });

        Assert.Equal(new CropRect(10, 20, 640, 360), o.Crop);
    }

    public static TheoryData<string[]> BadCropArgs => new()
    {
        new[] { "video", "a.mp4", "--crop", "10,20,640" },
        new[] { "video", "a.mp4", "--crop", "10,20,640,360,1" },
        new[] { "video", "a.mp4", "--crop", "10,20,abc,360" },
        new[] { "video", "a.mp4", "--crop", "10.5,20,640,360" },
        new[] { "video", "a.mp4", "--crop", "" },
    };

    [Theory]
    [MemberData(nameof(BadCropArgs))]
    public void Crop_bad_values_are_usage_errors(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Fact]
    public void Slow_parses_three()
    {
        CliOptions o = CliOptions.Parse(new[]
        {
            "video", "a.mp4", "--slow", "3.5-5:4", "--slow", "10-12:2", "--slow", "20-21.5:2",
        });

        Assert.NotNull(o.Slow);
        Assert.Equal(3, o.Slow.Count);
        Assert.Equal(new SlowSection(TimeSpan.FromSeconds(3.5), TimeSpan.FromSeconds(5), 4), o.Slow[0]);
        Assert.Equal(new SlowSection(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12), 2), o.Slow[1]);
        Assert.Equal(new SlowSection(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(21.5), 2), o.Slow[2]);
    }

    [Fact]
    public void Slow_cpu_suffix_selects_ffmpeg_frames()
    {
        CliOptions o = CliOptions.Parse(new[]
        {
            "video", "a.mp4", "--slow", "3.5-5:4:cpu", "--slow", "10-12:2",
        });

        Assert.NotNull(o.Slow);
        Assert.Equal(new SlowSection(TimeSpan.FromSeconds(3.5), TimeSpan.FromSeconds(5), 4, SlowFrames.Ffmpeg), o.Slow[0]);
        Assert.Equal(SlowFrames.Fruc, o.Slow[1].Frames);
    }

    [Fact]
    public void Slow_fourth_is_error()
    {
        UsageException ex = Assert.Throws<UsageException>(() => CliOptions.Parse(new[]
        {
            "video", "a.mp4", "--slow", "1-2:2", "--slow", "3-4:2", "--slow", "5-6:2", "--slow", "7-8:2",
        }));
        Assert.Contains("'--slow'", ex.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string[]> BadSlowArgs => new()
    {
        new[] { "video", "a.mp4", "--slow", "3.5-5:3" },
        new[] { "video", "a.mp4", "--slow", "3.5-5:1" },
        new[] { "video", "a.mp4", "--slow", "3.5-5" },
        new[] { "video", "a.mp4", "--slow", "5-3.5:2" },
        new[] { "video", "a.mp4", "--slow", "5-5:2" },
        new[] { "video", "a.mp4", "--slow", "-1-5:2" },
        new[] { "video", "a.mp4", "--slow", "3.5-5:abc" },
        new[] { "video", "a.mp4", "--slow", "3.5-5:4:gpu" },
        new[] { "video", "a.mp4", "--slow", "3.5-5:4:cpu:x" },
    };

    [Theory]
    [MemberData(nameof(BadSlowArgs))]
    public void Slow_bad_values_are_usage_errors(string[] args)
    {
        Assert.Throws<UsageException>(() => CliOptions.Parse(args));
    }

    [Theory]
    [InlineData("silence", SlowAudio.Silence)]
    [InlineData("stretch", SlowAudio.Stretch)]
    [InlineData("pitch", SlowAudio.Pitch)]
    public void Slow_audio_values(string value, SlowAudio expected)
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--slow-audio", value });

        Assert.Equal(expected, o.SlowAudio);
    }

    [Fact]
    public void Slow_audio_defaults_to_silence_and_rejects_other_values()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4" });

        Assert.Equal(SlowAudio.Silence, o.SlowAudio);
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "video", "a.mp4", "--slow-audio", "mute" }));
    }

    [Fact]
    public void Volume_parses()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--volume", "150" });
        CliOptions none = CliOptions.Parse(new[] { "video", "a.mp4" });

        Assert.Equal(150, o.Volume);
        Assert.Equal(100, none.Volume);
        Assert.Throws<UsageException>(() => CliOptions.Parse(new[] { "video", "a.mp4", "--volume", "loud" }));
    }

    public static TheoryData<string[]> EditOptionsInImage => new()
    {
        new[] { "image", "a.png", "--crop", "0,0,10,10" },
        new[] { "image", "a.png", "--slow", "1-2:2" },
        new[] { "image", "a.png", "--slow-audio", "stretch" },
        new[] { "image", "a.png", "--volume", "50" },
    };

    [Theory]
    [MemberData(nameof(EditOptionsInImage))]
    public void Edit_options_are_video_only(string[] args)
    {
        UsageException ex = Assert.Throws<UsageException>(() => CliOptions.Parse(args));
        Assert.Contains("'video'", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--crop", "0,0,640,360")]
    [InlineData("--volume", "50")]
    [InlineData("--start", "1")]
    public void No_upscale_with_an_edit_needs_no_fps(string flag, string value)
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--no-upscale", flag, value });

        Assert.Null(o.Scale);
        Assert.True(o.NoUpscale);
        Assert.Null(o.Fps);
    }

    [Fact]
    public void Edit_only_default_name_uses_edit_label()
    {
        Assert.Equal(@"C:\x\clip_edit.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 640, 360, null, edited: true));
        Assert.Equal(@"C:\x\clip_2x.mp4",
            CliOptions.DefaultVideoOutputPath(@"C:\x\clip.mp4", 1280, 720, new ScaleRequest.Factor(2), edited: true));
    }

    [Theory]
    [InlineData("fast", UpscaleMethod.Vsr, 4, 50)]
    [InlineData("balanced", UpscaleMethod.Mixed, 4, 50)]
    [InlineData("quality", UpscaleMethod.Generative, 4, 50)]
    public void Preset_sets_method_quality_and_intensity(string preset, UpscaleMethod method, int quality, int intensity)
    {
        CliOptions video = CliOptions.Parse(new[] { "video", "a.mp4", "--preset", preset });
        CliOptions image = CliOptions.Parse(new[] { "image", "a.png", "--preset", preset });

        Assert.Equal(method, video.Method);
        Assert.Equal(quality, video.Quality);
        Assert.Equal(intensity, video.MixIntensity);
        Assert.Equal(method, image.Method);
        Assert.Equal(quality, image.Quality);
        Assert.Equal(intensity, image.MixIntensity);
    }

    [Fact]
    public void Preset_name_ignores_case()
    {
        CliOptions o = CliOptions.Parse(new[] { "image", "a.png", "--preset", "FAST" });

        Assert.Equal(UpscaleMethod.Vsr, o.Method);
    }

    [Theory]
    [InlineData("turbo")]
    [InlineData("")]
    public void Preset_unknown_name_is_refused(string name)
    {
        UsageException ex = Assert.Throws<UsageException>(() =>
            CliOptions.Parse(new[] { "video", "a.mp4", "--preset", name }));
        Assert.Contains("'--preset'", ex.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string[]> BadPresetCombinationArgs => new()
    {
        new[] { "video", "a.mp4", "--preset", "fast", "--method", "vsr" },
        new[] { "image", "a.png", "--preset", "quality", "--method", "generative" },
        new[] { "video", "a.mp4", "--method", "mixed", "--preset", "balanced" },
        new[] { "video", "a.mp4", "--preset", "fast", "--quality", "3" },
        new[] { "image", "a.png", "--quality", "2", "--preset", "balanced" },
        new[] { "video", "a.mp4", "--preset", "balanced", "--intensity", "50" },
        new[] { "image", "a.png", "--intensity", "30", "--preset", "quality" },
        new[] { "video", "a.mp4", "--fps", "60", "--preset", "fast", "--no-upscale" },
        new[] { "video", "a.mp4", "--preset", "fast", "--preset", "quality" },
    };

    [Theory]
    [MemberData(nameof(BadPresetCombinationArgs))]
    public void Preset_conflicts_are_usage_errors(string[] args)
    {
        UsageException ex = Assert.Throws<UsageException>(() => CliOptions.Parse(args));
        Assert.Contains("'--preset'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Preset_quality_takes_upscale_first_order_with_fps()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--preset", "quality" });

        Assert.Equal(FrameOrder.UpscaleFirst, o.Order);
    }

    [Fact]
    public void Preset_fast_takes_interpolate_first_order_with_fps()
    {
        CliOptions o = CliOptions.Parse(new[] { "video", "a.mp4", "--fps", "60", "--preset", "fast" });

        Assert.Equal(FrameOrder.InterpolateFirst, o.Order);
    }
}
