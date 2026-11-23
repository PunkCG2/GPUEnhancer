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

    [Fact]
    public void Clamp_minimum_goes_on_the_shorter_side_of_the_ratio()
    {
        // 16:9 is wider than tall, so the height is the side that gets 64 px: 112 x 64, not 64 x 36.
        var rect = CropFrame.Clamp((500, 500, 0, 0), CropPreset.R16x9, 1920, 1080);

        Assert.Equal(64, rect.H);
        Assert.Equal(112, rect.W);
        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
    }

    [Fact]
    public void Resize_from_bottom_right_corner_keeps_top_left_and_shrinks_at_the_edge()
    {
        // Anchor top left (0,0), pointer (1900,300): the ratio is fitted in the box, the anchor does not move.
        var rect = CropFrame.Resize((0, 0), (1900, 300), CropPreset.R16x9, 1920, 1080);

        Assert.Equal((0, 0, 532, 300), rect);
        AssertEven(rect);
        AssertInside(rect, 1920, 1080);
    }

    [Fact]
    public void Resize_from_top_left_corner_keeps_bottom_right()
    {
        // Anchor bottom right (1920,1080), pointer (100,800): the frame runs from the anchor to the pointer.
        var rect = CropFrame.Resize((1920, 1080), (100, 800), CropPreset.R16x9, 1920, 1080);

        Assert.Equal((1424, 800, 496, 280), rect);
        Assert.Equal(1920, rect.X + rect.W);
        Assert.Equal(1080, rect.Y + rect.H);
        AssertEven(rect);
    }

    [Fact]
    public void Resize_free_keeps_anchor_and_follows_pointer()
    {
        var rect = CropFrame.Resize((100, 100), (500, 400), CropPreset.Free, 1920, 1080);

        Assert.Equal((100, 100, 400, 300), rect);
    }

    [Fact]
    public void Resize_free_within_minimum_grows_away_from_anchor_never_past_it()
    {
        // Pointer 10 px away from the anchor, towards the bottom right: the frame is 64 px and starts at the anchor.
        var towardsEnd = CropFrame.Resize((1000, 500), (1010, 510), CropPreset.Free, 1920, 1080);
        Assert.Equal((1000, 500, 64, 64), towardsEnd);

        // Pointer 10 px away towards the top left: the frame is 64 px and ends at the anchor.
        var towardsStart = CropFrame.Resize((1000, 500), (990, 490), CropPreset.Free, 1920, 1080);
        Assert.Equal((936, 436, 64, 64), towardsStart);
        Assert.Equal(1000, towardsStart.X + towardsStart.W);
        Assert.Equal(500, towardsStart.Y + towardsStart.H);
    }

    [Fact]
    public void Resize_at_the_picture_edge_flips_to_the_side_with_room()
    {
        // Pointer beyond the right and bottom edges: no room that way, so the frame runs back from the anchor.
        var rect = CropFrame.Resize((1920, 1080), (1930, 1090), CropPreset.Free, 1920, 1080);

        Assert.Equal(1920, rect.X + rect.W);
        Assert.Equal(1080, rect.Y + rect.H);
        AssertInside(rect, 1920, 1080);
        AssertEven(rect);
    }

    [Fact]
    public void Move_keeps_size_over_many_steps()
    {
        var rect = (X: 28, Y: 0, W: 1244, H: 700);

        for (int step = 0; step < 8; step++)
        {
            rect = CropFrame.Clamp((rect.X + 10, rect.Y, rect.W, rect.H), CropPreset.R16x9, 1920, 1080);
            Assert.Equal(1244, rect.W);
            Assert.Equal(700, rect.H);
        }

        Assert.Equal(108, rect.X);
    }

    [Theory]
    [InlineData(500, 500, 0, 0, CropPreset.R16x9)]
    [InlineData(101, 51, 500, 300, CropPreset.R4x3)]
    [InlineData(1800, 900, 1000, 500, CropPreset.R16x9)]
    [InlineData(0, 0, 1000, 1000, CropPreset.R16x9)]
    [InlineData(1800, 1000, 500, 500, CropPreset.Free)]
    [InlineData(37, 21, 333, 444, CropPreset.R9x16)]
    [InlineData(10, 10, 5, 5, CropPreset.R21x9)]
    public void Clamp_is_idempotent(int x, int y, int w, int h, CropPreset preset)
    {
        var once = CropFrame.Clamp((x, y, w, h), preset, 1920, 1080);
        var twice = CropFrame.Clamp(once, preset, 1920, 1080);

        Assert.Equal(once, twice);
    }
}
