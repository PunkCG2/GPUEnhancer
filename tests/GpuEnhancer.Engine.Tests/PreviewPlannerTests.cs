using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class PreviewPlannerTests
{
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void Long_video_uses_default_five_seconds()
    {
        var (start, length) = PreviewPlanner.Plan(S(100), S(10), 30);

        Assert.Equal(S(10), start);
        Assert.Equal(S(5), length);
    }

    [Fact]
    public void Short_video_is_capped_at_fifteen_percent()
    {
        var (start, length) = PreviewPlanner.Plan(S(20), S(0), 30);

        Assert.Equal(S(0), start);
        Assert.Equal(S(3), length);
    }

    [Fact]
    public void Start_is_clamped_so_segment_ends_inside_video()
    {
        var (start, length) = PreviewPlanner.Plan(S(20), S(19), 30);

        Assert.Equal(S(17), start);
        Assert.Equal(S(3), length);
    }

    [Fact]
    public void Negative_cursor_starts_at_zero()
    {
        var (start, _) = PreviewPlanner.Plan(S(100), S(-4), 30);

        Assert.Equal(TimeSpan.Zero, start);
    }

    [Fact]
    public void Cursor_past_end_is_clamped()
    {
        var (start, length) = PreviewPlanner.Plan(S(100), S(500), 30);

        Assert.Equal(S(95), start);
        Assert.Equal(S(5), length);
    }

    [Fact]
    public void Tiny_video_gives_positive_length_within_cap()
    {
        var (_, length) = PreviewPlanner.Plan(S(0.1), TimeSpan.Zero, 30);

        Assert.True(length > TimeSpan.Zero, $"longitud {length}");
        Assert.True(length <= S(0.1), $"longitud {length}");
    }

    [Fact]
    public void Random_totals_and_cursors_respect_cap_and_end()
    {
        var random = new Random(20261120);
        for (int i = 0; i < 200; i++)
        {
            TimeSpan total = S(0.1 + random.NextDouble() * 600);
            TimeSpan cursor = S(-10 + random.NextDouble() * 710);

            var (start, length) = PreviewPlanner.Plan(total, cursor, 30);

            Assert.True(length.TotalSeconds <= PreviewPlanner.MaxFraction * total.TotalSeconds + 1e-9,
                $"longitud {length} de {total}");
            Assert.True((start + length).TotalSeconds <= total.TotalSeconds + 1e-9,
                $"inicio {start} + longitud {length} de {total}");
            Assert.True(start >= TimeSpan.Zero, $"inicio {start}");
        }
    }

    // The Windows player cannot loop a clip under one second: a short preview is repeated inside its clip.
    [Theory]
    [InlineData(5.0, 0)]
    [InlineData(1.5, 0)]
    [InlineData(1.0, 1)]
    [InlineData(0.75, 1)]
    [InlineData(0.3, 4)]
    [InlineData(0.23, 6)]
    public void Short_previews_are_repeated_up_to_the_playable_minimum(double seconds, int expected)
    {
        int repeats = PreviewPlanner.ExtraRepeats(S(seconds));

        Assert.Equal(expected, repeats);
        Assert.True(seconds * (repeats + 1) >= PreviewPlanner.MinPlayableSeconds);
    }
}
