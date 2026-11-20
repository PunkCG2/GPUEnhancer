using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

public sealed class FrameRateTests
{
    [Fact]
    public void Constant()
    {
        Assert.Equal((30, 1, false), FrameRate.Resolve(30, 1, 30, 1));
    }

    [Fact]
    public void Ntsc()
    {
        Assert.Equal((30000, 1001, false), FrameRate.Resolve(30000, 1001, 30000, 1001));
    }

    [Fact]
    public void Tiny_drift()
    {
        var result = FrameRate.Resolve(30000, 1001, 2997, 100);

        Assert.False(result.IsVariable);
        Assert.Equal((30000, 1001), (result.Num, result.Den));
    }

    [Fact]
    public void Screen_capture()
    {
        // The user's Fortnite.mp4: declares 120 fps, averages about 30.3.
        Assert.Equal((30, 1, true), FrameRate.Resolve(120, 1, 1170000, 38563));
    }

    [Fact]
    public void Snaps_ntsc()
    {
        Assert.Equal((30000, 1001, true), FrameRate.Resolve(60, 1, 2996, 100));
    }

    [Fact]
    public void No_snap()
    {
        Assert.Equal((37, 1, true), FrameRate.Resolve(90, 1, 37, 1));
    }

    [Fact]
    public void Invalid_avg()
    {
        Assert.Equal((25, 1, false), FrameRate.Resolve(25, 1, 0, 0));
    }
}
