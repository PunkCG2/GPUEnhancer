using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class CopyGapsTests
{
    private const int W = 64;
    private const int H = 64;
    private const byte Base = 50;

    private static SlowSection Section(double startSeconds, double endSeconds, int factor) =>
        new(TimeSpan.FromSeconds(startSeconds), TimeSpan.FromSeconds(endSeconds), factor);

    private static void AssertPhases(IReadOnlyList<OutputFrame> actual, params double[] expected)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i].Phase) < 1e-12,
                $"fase {i}: {actual[i].Phase} en lugar de {expected[i]}");
    }

    private static byte[] Nv12(byte luma)
    {
        var frame = new byte[W * H * 3 / 2];
        Array.Fill(frame, luma, 0, W * H);
        Array.Fill(frame, (byte)128, W * H, W * H / 2);
        return frame;
    }

    private static byte[] Brighter(byte[] frame)
    {
        // +20 on every luma byte: each 8x8 block changes by 1280, over the high limit.
        byte[] copy = (byte[])frame.Clone();
        for (int i = 0; i < W * H; i++)
            copy[i] = (byte)(copy[i] + 20);
        return copy;
    }

    // Lanes

    [Fact]
    public void Lanes_30_to_60_is_5()
    {
        var gaps = new CopyGaps(FrameSchedule.Create(30, 1, 60));

        Assert.Equal(5, gaps.Lanes);
    }

    [Fact]
    public void Lanes_30_to_120_is_11()
    {
        var gaps = new CopyGaps(FrameSchedule.Create(30, 1, 120));

        Assert.Equal(11, gaps.Lanes);
    }

    [Fact]
    public void Lanes_24_to_60_is_8()
    {
        var gaps = new CopyGaps(FrameSchedule.Create(24, 1, 60));

        Assert.Equal(8, gaps.Lanes);
    }

    [Fact]
    public void Lanes_speed_2x_is_5_and_4x_is_11()
    {
        var x2 = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 2)]);
        var x4 = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 4)]);

        Assert.Equal(5, new CopyGaps(x2).Lanes);
        Assert.Equal(11, new CopyGaps(x4).Lanes);
    }

    // Outputs

    [Fact]
    public void Outputs_of_one_source_frame_equal_ForSource()
    {
        IFrameSchedule schedule = FrameSchedule.Create(30, 1, 120);
        var gaps = new CopyGaps(schedule);

        IReadOnlyList<OutputFrame> actual = gaps.Outputs(10, 11);

        Assert.Equal(schedule.ForSource(10), actual);
    }

    [Fact]
    public void Outputs_two_source_frames_at_30_to_60_remap_phases()
    {
        var gaps = new CopyGaps(FrameSchedule.Create(30, 1, 60));

        IReadOnlyList<OutputFrame> actual = gaps.Outputs(10, 13);

        Assert.Equal(6, actual.Count);
        AssertPhases(actual, 0, 1.0 / 6, 2.0 / 6, 3.0 / 6, 4.0 / 6, 5.0 / 6);
        for (int i = 0; i < actual.Count; i++)
        {
            Assert.Equal(20 + i, actual[i].Index);
            Assert.Equal(10, actual[i].SourceIndex);
        }
    }

    [Fact]
    public void Outputs_across_4x_section_with_two_source_frames_give_eighths()
    {
        var schedule = SpeedSchedule.Create(1, 1, TimeSpan.Zero, [Section(20, 30, 4)]);
        var gaps = new CopyGaps(schedule);

        IReadOnlyList<OutputFrame> actual = gaps.Outputs(22, 24);

        Assert.Equal(8, actual.Count);
        AssertPhases(actual, 0, 1.0 / 8, 2.0 / 8, 3.0 / 8, 4.0 / 8, 5.0 / 8, 6.0 / 8, 7.0 / 8);
        Assert.All(actual, f => Assert.Equal(22, f.SourceIndex));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(6, 5)]
    [InlineData(-1, 2)]
    public void Outputs_rejects_empty_or_negative_ranges(long a, long b)
    {
        var gaps = new CopyGaps(FrameSchedule.Create(30, 1, 60));

        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = gaps.Outputs(a, b); });
    }

    // CanBeCopy

    [Fact]
    public void CanBeCopy_inside_speed_section_only()
    {
        var schedule = SpeedSchedule.Create(1, 1, TimeSpan.Zero, [Section(20, 30, 2)]);
        var gaps = new CopyGaps(schedule);

        Assert.False(gaps.CanBeCopy(20));
        for (long k = 21; k <= 29; k++)
            Assert.True(gaps.CanBeCopy(k), $"k={k}");
        Assert.False(gaps.CanBeCopy(30));
    }

    [Fact]
    public void CanBeCopy_for_frame_schedule_skips_frame_zero()
    {
        var gaps = new CopyGaps(FrameSchedule.Create(30, 1, 60));

        Assert.False(gaps.CanBeCopy(0));
        Assert.True(gaps.CanBeCopy(1));
    }

    // CopyMarker

    [Fact]
    public void Marker_three_equal_then_different_gives_false_true_true_false()
    {
        var marker = new CopyMarker(new CopyGaps(FrameSchedule.Create(30, 1, 60), maxCopies: 2), W, H);
        byte[] same = Nv12(Base);
        byte[] other = Brighter(same);

        bool[] actual =
        [
            marker.Next(same),
            marker.Next(same),
            marker.Next(same),
            marker.Next(other),
        ];

        Assert.Equal([false, true, true, false], actual);
    }

    [Fact]
    public void Marker_four_equal_keeps_third_copy_as_reference()
    {
        var marker = new CopyMarker(new CopyGaps(FrameSchedule.Create(30, 1, 60), maxCopies: 2), W, H);
        byte[] same = Nv12(Base);

        bool[] actual =
        [
            marker.Next(same),
            marker.Next(same),
            marker.Next(same),
            marker.Next(same),
        ];

        // The fourth frame is not a copy (run limit), so it is kept and becomes the reference.
        Assert.Equal([false, true, true, false], actual);
        Assert.False(marker.Next(Brighter(same)));
    }

    [Fact]
    public void Marker_outside_speed_section_never_marks_copies_and_updates_reference()
    {
        var schedule = SpeedSchedule.Create(1, 1, TimeSpan.Zero, [Section(1, 3, 2)]);
        var marker = new CopyMarker(new CopyGaps(schedule), W, H);
        byte[] a = Nv12(Base);
        byte[] b = Brighter(a);

        bool[] actual =
        [
            marker.Next(a),   // k=0, outside the section
            marker.Next(b),   // k=1, outside the section: kept, becomes the reference
            marker.Next(b),   // k=2, inside the section: same as the reference
        ];

        Assert.Equal([false, false, true], actual);
    }

    [Fact]
    public void Marker_equal_frames_outside_any_section_are_all_kept()
    {
        var schedule = SpeedSchedule.Create(1, 1, TimeSpan.Zero, [Section(20, 30, 2)]);
        var marker = new CopyMarker(new CopyGaps(schedule), W, H);
        byte[] same = Nv12(Base);

        bool[] actual = Enumerable.Range(0, 5).Select(_ => marker.Next(same)).ToArray();

        Assert.Equal([false, false, false, false, false], actual);
    }
}
