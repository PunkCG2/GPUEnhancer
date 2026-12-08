using GpuEnhancer.App.Logic;
using GpuEnhancer.App.ViewModels;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The reason why H.264 is off: HDR needs 10 bits, and the encoder has a largest side.
public sealed class CodecRulesTests
{
    private static readonly Localizer L = new(AppLanguage.Es);

    [Fact]
    public void Hdr_blocks_h264_with_the_ten_bit_message()
    {
        Assert.Equal(L["Msg_HdrNeedsTenBit"], CodecRules.H264Block(1920, 1080, hdr: true, L));
    }

    [Fact]
    public void Width_above_the_limit_blocks_h264_with_the_size_message()
    {
        Assert.Equal(L["Msg_H264TooBig"], CodecRules.H264Block(CodecRules.H264MaxSide + 1, 1080, hdr: false, L));
    }

    [Fact]
    public void Full_hd_without_hdr_leaves_h264_free()
    {
        Assert.Null(CodecRules.H264Block(1920, 1080, hdr: false, L));
    }
}
