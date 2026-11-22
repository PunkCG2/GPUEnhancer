using RtxEnhancer.App.Logic;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class CropFrameTests
{
    private static void AssertInside((int X, int Y, int W, int H) rect, int width, int height)
    {
        Assert.True(rect.X >= 0 && rect.Y >= 0);
        Assert.True(rect.X + rect.W <= width);
        Assert.True(rect.Y + rect.H <= height);
    }

    private static void AssertEven((int X, int Y, int W, int H) rect)
    {
        Assert.Equal(0, rect.X % 2);
        Assert.Equal(0, rect.Y % 2);
        Assert.Equal(0, rect.W % 2);
        Assert.Equal(0, rect.H % 2);
    }

    [Fact]
    public void Largest_9_16_in_1920x1080_is_606x1080_centred_even()
    {
        var rect = CropFrame.Largest(CropPreset.R9x16, 1920, 1080);

        Assert.Equal((656, 0, 606, 1080), rect);
        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
    }

    [Fact]
    public void Largest_16_9_in_1920x1080_is_full_picture()
    {
        Assert.Equal((0, 0, 1920, 1080), CropFrame.Largest(CropPreset.R16x9, 1920, 1080));
    }

    [Fact]
    public void Largest_1_1_in_1920x1080_is_centred_square()
    {
        var rect = CropFrame.Largest(CropPreset.R1x1, 1920, 1080);

        Assert.Equal((420, 0, 1080, 1080), rect);
        AssertEven(rect);
    }

    [Fact]
    public void Largest_21_9_is_limited_by_the_picture_side_that_fits()
    {
        // 3440x1440 is 21:9 already, but 21:9 at full height is 3360 wide, centred.
        Assert.Equal((40, 0, 3360, 1440), CropFrame.Largest(CropPreset.R21x9, 3440, 1440));

        // 1920x1080 is 16:9, narrower than 21:9: full width, height 822 (1920 * 9 / 21 = 822.8), centred even.
        var rect = CropFrame.Largest(CropPreset.R21x9, 1920, 1080);
        Assert.Equal((0, 128, 1920, 822), rect);
        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
    }

    [Fact]
    public void Original_is_full_picture()
    {
        Assert.Equal((0, 0, 1920, 1080), CropFrame.Largest(CropPreset.Original, 1920, 1080));
        Assert.Equal((0, 0, 1920, 1080), CropFrame.Clamp((100, 100, 300, 200), CropPreset.Original, 1920, 1080));
    }

    [Fact]
    public void Original_rounds_odd_picture_down_to_even()
    {
        Assert.Equal((0, 0, 640, 480), CropFrame.Largest(CropPreset.Original, 641, 481));
    }

    [Fact]
    public void Free_largest_is_full_picture()
    {
        Assert.Equal((0, 0, 1920, 1080), CropFrame.Largest(CropPreset.Free, 1920, 1080));
    }

    [Fact]
    public void Clamp_keeps_ratio_and_inside()
    {
        var rect = CropFrame.Clamp((1800, 900, 1000, 500), CropPreset.R16x9, 1920, 1080);

        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
        Assert.InRange((double)rect.W / rect.H, 16.0 / 9 - 0.02, 16.0 / 9 + 0.02);
    }

    [Fact]
    public void Clamp_ratio_preset_from_rect_inside_picture()
    {
        var rect = CropFrame.Clamp((0, 0, 1000, 1000), CropPreset.R16x9, 1920, 1080);

        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
        Assert.Equal(1000, rect.W);
        Assert.InRange((double)rect.W / rect.H, 16.0 / 9 - 0.02, 16.0 / 9 + 0.02);
    }

    [Fact]
    public void Clamp_free_keeps_size_inside_and_even()
    {
        var rect = CropFrame.Clamp((101, 51, 500, 300), CropPreset.Free, 1920, 1080);

        Assert.Equal((100, 50, 500, 300), rect);
        AssertEven(rect);
    }

    [Fact]
    public void Clamp_free_pulls_rect_back_inside_picture()
    {
        var rect = CropFrame.Clamp((1800, 1000, 500, 500), CropPreset.Free, 1920, 1080);

        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
    }

    [Fact]
    public void Clamp_minimum_side_is_64_px()
    {
        var free = CropFrame.Clamp((0, 0, 10, 10), CropPreset.Free, 1920, 1080);
        Assert.True(free.W >= 64 && free.H >= 64);
        AssertEven(free);

        var ratio = CropFrame.Clamp((0, 0, 10, 10), CropPreset.R16x9, 1920, 1080);
        Assert.True(Math.Min(ratio.W, ratio.H) >= 64);
        AssertEven(ratio);
        AssertInside(ratio, 1920, 1080);
    }
}
