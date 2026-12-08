using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class SpeedScheduleTests
{
    private static double[] Phases(IFrameSchedule s, long k) =>
        s.ForSource(k).Select(f => f.Phase).ToArray();

    private static long[] Indices(IFrameSchedule s, long k) =>
        s.ForSource(k).Select(f => f.Index).ToArray();

    private static void AssertPhases(double[] actual, params double[] expected)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) < 1e-12, $"fase {i}: {actual[i]} en lugar de {expected[i]}");
    }

    private static SlowSection Section(double startSeconds, double endSeconds, int factor) =>
        new(TimeSpan.FromSeconds(startSeconds), TimeSpan.FromSeconds(endSeconds), factor);

    private static SlowSection CpuSection(double startSeconds, double endSeconds, int factor) =>
        new(TimeSpan.FromSeconds(startSeconds), TimeSpan.FromSeconds(endSeconds), factor, SlowFrames.Ffmpeg);

    [Fact]
    public void ForDecodedFrames_treats_cpu_ranges_as_plain()
    {
        // The only section is a 4x CPU one at frames 30..60: decoded, it is 120 plain frames, so no lane is needed.
        var s = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [CpuSection(1, 2, 4)]);

        var decoded = (SpeedSchedule)s.ForDecodedFrames();

        Assert.Empty(decoded.Ranges);
        Assert.Equal(1, decoded.Lanes);
        Assert.Equal(30, decoded.OutNum);
        Assert.Equal(1, decoded.OutDen);
    }

    [Fact]
    public void ForDecodedFrames_shifts_later_fruc_ranges_by_cpu_expansion()
    {
        // CPU 4x at 30..60 becomes 120 decoded frames (+90). The FRUC 4x at 90..120 moves to 180..210.
        var s = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [CpuSection(1, 2, 4), Section(3, 4, 4)]);

        var decoded = (SpeedSchedule)s.ForDecodedFrames();

        Assert.Equal(new SlowRange(180, 210, 4), Assert.Single(decoded.Ranges));
        Assert.Equal(3, decoded.Lanes);
        AssertPhases(Phases(decoded, 180), 0.0, 0.25, 0.5, 0.75);
        // The source schedule keeps both ranges in source space.
        Assert.Equal(2, s.Ranges.Count);
        Assert.Equal(SlowFrames.Ffmpeg, s.Ranges[0].Frames);
    }

    [Fact]
    public void No_sections_is_one_frame_per_source()
    {
        var s = SpeedSchedule.Create(30, 1, TimeSpan.Zero, []);

        Assert.Equal(100, s.OutputCount(100));
        Assert.Equal(1, s.Lanes);
        Assert.Empty(s.Ranges);
        AssertPhases(Phases(s, 7), 0);
        Assert.Equal([7L], Indices(s, 7));
    }

    [Fact]
    public void Two_x_section_doubles_its_frames()
    {
        var s = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 2)]);

        Assert.Equal(330, s.OutputCount(300));
        Assert.Equal(1, s.Lanes);
        AssertPhases(Phases(s, 30), 0, 0.5);
        Assert.Equal([30L, 31L], Indices(s, 30));
        AssertPhases(Phases(s, 60), 0);
        Assert.Equal([90L], Indices(s, 60));
    }

    [Fact]
    public void Four_x_needs_three_lanes()
    {
        var s = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 4)]);

        Assert.Equal(3, s.Lanes);
        AssertPhases(Phases(s, 30), 0, 0.25, 0.5, 0.75);
        Assert.Equal([30L, 31L, 32L, 33L], Indices(s, 30));
    }

    [Fact]
    public void Sections_are_relative_to_segment_start()
    {
        var s = SpeedSchedule.Create(30, 1, TimeSpan.FromSeconds(10), [Section(11, 12, 2)]);

        Assert.Equal(30, s.Ranges[0].StartFrame);
        Assert.Equal(60, s.Ranges[0].EndFrame);
        Assert.Equal(2, s.Ranges[0].Factor);
    }

    [Fact]
    public void Overlap_more_than_three_and_bad_factor_throw()
    {
        // Overlap: [1 s, 2 s) and [1.5 s, 2.5 s) share frames.
        Assert.Throws<EngineException>(() =>
            SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 2), Section(1.5, 2.5, 2)]));

        // Touching is allowed: [1 s, 2 s) and [2 s, 3 s).
        var touching = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 2), Section(2, 3, 2)]);
        Assert.Equal(2, touching.Ranges.Count);

        // More than three sections.
        Assert.Throws<EngineException>(() => SpeedSchedule.Create(30, 1, TimeSpan.Zero,
            [Section(1, 2, 2), Section(3, 4, 2), Section(5, 6, 2), Section(7, 8, 2)]));

        // Factor must be 2 or 4.
        Assert.Throws<EngineException>(() => SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 3)]));
        Assert.Throws<EngineException>(() => SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 1)]));
    }

    [Fact]
    public void Empty_after_snapping_throws()
    {
        // At 30 fps, 1.001 s and 1.010 s both snap to frame 30.
        var ex = Assert.Throws<EngineException>(() =>
            SpeedSchedule.Create(30, 1, TimeSpan.Zero, [new SlowSection(TimeSpan.FromSeconds(1.001), TimeSpan.FromSeconds(1.010), 2)]));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Fact]
    public void Snapping_29_97()
    {
        var s = SpeedSchedule.Create(30000, 1001, TimeSpan.Zero, [Section(1, 2, 2)]);

        Assert.Equal(30, s.Ranges[0].StartFrame);
        Assert.Equal(60, s.Ranges[0].EndFrame);
        Assert.Equal((30000, 1001), (s.OutNum, s.OutDen));
    }

    [Fact]
    public void Count_and_index_with_two_ranges()
    {
        // Ranges [30, 60) at 2x and [90, 100) at 4x: 30 extra frames each, 60 in total.
        var s = SpeedSchedule.Create(30, 1, TimeSpan.Zero, [Section(1, 2, 2), Section(3, 3.333333333333, 4)]);

        Assert.Equal(180, s.OutputCount(120));
        Assert.Equal(91, s.OutputCount(61));
        Assert.Equal([120L, 121L, 122L, 123L], Indices(s, 90));
        Assert.Equal([160L], Indices(s, 100));
    }
}
