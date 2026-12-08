using GpuEnhancer.App.Logic;

namespace GpuEnhancer.App.ViewModels;

// The rules of the video codecs that depend on the media. Used by the queue rows and their options.
public static class CodecRules
{
    // The largest side, in pixels, that H.264 can encode.
    public const int H264MaxSide = 4096;

    // Why H.264 is off for a video of this size and HDR choice, or null when it can encode it.
    // HDR needs 10 bits, which H.264 does not have: with HDR ticked the choice is off, whatever the size.
    public static string? H264Block(int width, int height, bool hdr, Localizer L)
    {
        if (hdr)
        {
            return L["Msg_HdrNeedsTenBit"];
        }
        if (width > H264MaxSide || height > H264MaxSide)
        {
            return L["Msg_H264TooBig"];
        }
        return null;
    }
}
