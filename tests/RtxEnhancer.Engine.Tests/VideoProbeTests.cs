using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class VideoProbeTests : IDisposable
{
    private readonly VideoTestMedia _media = new();

    [Fact]
    public void Basic()
    {
        var info = VideoProbe.Probe(_media.Basic);

        Assert.Equal((320, 240), (info.Width, info.Height));
        Assert.Equal((30, 1), (info.FpsNum, info.FpsDen));
        Assert.False(info.IsVariableFrameRate);
        Assert.True(info.HasAudio);
        Assert.Equal("aac", info.AudioCodec);
        Assert.True(Math.Abs(info.Duration.TotalSeconds - 2.0) < 0.1, $"duracion {info.Duration}");
        Assert.True(Math.Abs(info.EstimatedFrames - 60) <= 2, $"fotogramas {info.EstimatedFrames}");
        Assert.Equal(0, info.Rotation);
        Assert.False(info.IsHdr);
    }

    [Theory]
    [InlineData("avi")]
    [InlineData("mkv")]
    [InlineData("flv")]
    public void Containers(string ext)
    {
        string path = ext switch
        {
            "avi" => _media.ClipAvi,
            "mkv" => _media.ClipMkv,
            _ => _media.ClipFlv,
        };
        string expectedAudio = ext switch
        {
            "avi" => "mp3",
            "mkv" => "opus",
            _ => "aac",
        };

        var info = VideoProbe.Probe(path);

        Assert.Equal((320, 240), (info.Width, info.Height));
        Assert.True(info.HasAudio);
        Assert.Equal(expectedAudio, info.AudioCodec);
    }

    [Fact]
    public void Silent()
    {
        var info = VideoProbe.Probe(_media.Silent);

        Assert.False(info.HasAudio);
        Assert.Null(info.AudioCodec);
    }

    [Fact]
    public void Vfr()
    {
        var info = VideoProbe.Probe(_media.Vfr);

        Assert.True(info.IsVariableFrameRate);
    }

    [Fact]
    public void Rotated()
    {
        var info = VideoProbe.Probe(_media.Rotated);

        Assert.Equal(90, info.Rotation);
        Assert.Equal((240, 320), (info.Width, info.Height));
    }

    [Fact]
    public void Matrix_601_tag()
    {
        var info = VideoProbe.Probe(_media.Sd601);

        Assert.Equal(ColorMatrix.Bt601, info.ColorSpace.Matrix);
    }

    [Fact]
    public void Matrix_by_height()
    {
        // Untagged 240-high clip: the matrix follows the height rule.
        var info = VideoProbe.Probe(_media.Basic);

        Assert.Equal(ColorMatrix.Bt601, info.ColorSpace.Matrix);
    }

    [Fact]
    public void Full_range()
    {
        var info = VideoProbe.Probe(_media.Full);

        Assert.True(info.ColorSpace.FullRange);
    }

    [Fact]
    public void Not_a_video()
    {
        Assert.Throws<EngineException>(() => VideoProbe.Probe(_media.NotVideoPng));
        Assert.Throws<EngineException>(() => VideoProbe.Probe(_media.NotVideoText));
    }

    [Fact]
    public void Unicode_path()
    {
        var info = VideoProbe.Probe(_media.Unicode);

        Assert.Equal((320, 240), (info.Width, info.Height));
    }

    // ---- Pixel aspect ratio, field order: read from ffprobe's JSON, no file needed ----

    // One video stream as ffprobe prints it: the fields given (null = absent) on top of a fixed frame rate and duration.
    private static VideoInfo Stream(int width, int height, string? sar = null, string? fieldOrder = null,
        bool turned = false)
    {
        var fields = new List<string> { $"\"width\":{width}", $"\"height\":{height}" };
        if (sar is not null) fields.Add($"\"sample_aspect_ratio\":\"{sar}\"");
        if (fieldOrder is not null) fields.Add($"\"field_order\":\"{fieldOrder}\"");
        if (turned) fields.Add("\"side_data_list\":[{\"rotation\":-90}]");
        string json = "{\"streams\":[{\"codec_type\":\"video\",\"codec_name\":\"mpeg2video\",\"pix_fmt\":\"yuv420p\","
            + "\"r_frame_rate\":\"30/1\",\"avg_frame_rate\":\"30/1\",\"nb_frames\":\"60\","
            + string.Join(',', fields)
            + "}],\"format\":{\"format_name\":\"mpeg\",\"duration\":\"2.0\"}}";
        return VideoProbe.Parse(json, "clip.mpg");
    }

    [Fact]
    public void Sar_8_9_makes_720x480_into_720x540()
    {
        var info = Stream(720, 480, sar: "8:9");

        Assert.Equal((720, 540), (info.Width, info.Height));
        Assert.Equal((720, 480), (info.CodedWidth, info.CodedHeight));
    }

    [Fact]
    public void Sar_32_27_makes_720x480_into_854x480()
    {
        var info = Stream(720, 480, sar: "32:27");

        Assert.Equal((854, 480), (info.Width, info.Height));
    }

    [Theory]
    [InlineData("1:1")]
    [InlineData("0:1")]
    [InlineData("4:")]
    [InlineData("x:y")]
    [InlineData("")]
    [InlineData(null)]
    public void Sar_1_1_0_1_missing_and_garbage_leave_the_size(string? sar)
    {
        var info = Stream(720, 480, sar: sar);

        Assert.Equal((720, 480), (info.Width, info.Height));
    }

    [Fact]
    public void Rotation_is_applied_after_the_ratio()
    {
        // 720x480 at 8:9 is 720x540 as displayed; turned, it is 540x720.
        var info = Stream(720, 480, sar: "8:9", turned: true);

        Assert.Equal(90, info.Rotation);
        Assert.Equal((540, 720), (info.Width, info.Height));
        Assert.Equal((720, 480), (info.CodedWidth, info.CodedHeight));
    }

    [Theory]
    [InlineData("tt")]
    [InlineData("bb")]
    [InlineData("tb")]
    [InlineData("bt")]
    public void Field_order_of_two_fields_is_interlaced(string order)
    {
        Assert.True(Stream(720, 480, fieldOrder: order).IsInterlaced);
    }

    [Theory]
    [InlineData("progressive")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void Field_order_progressive_unknown_or_missing_is_not_interlaced(string? order)
    {
        Assert.False(Stream(720, 480, fieldOrder: order).IsInterlaced);
    }

    public void Dispose() => _media.Dispose();
}
