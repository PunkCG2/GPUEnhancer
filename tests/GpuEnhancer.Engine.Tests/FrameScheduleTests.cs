using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class FrameScheduleTests
{
    private static double[] Phases(FrameSchedule s, long k) =>
        s.ForSource(k).Select(f => f.Phase).ToArray();

    private static void AssertPhases(double[] actual, params double[] expected)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) < 1e-12, $"fase {i}: {actual[i]} en lugar de {expected[i]}");
    }

    [Fact]
    public void Rate_30_to_60()
    {
        var s = FrameSchedule.Create(30, 1, 60);
        Assert.Equal((60, 1), (s.OutNum, s.OutDen));
        Assert.Equal(1, s.Lanes);
        AssertPhases(Phases(s, 0), 0, 0.5);
    }

    [Fact]
    public void Rate_30_to_120()
    {
        var s = FrameSchedule.Create(30, 1, 120);
        Assert.Equal((120, 1), (s.OutNum, s.OutDen));
        Assert.Equal(3, s.Lanes);
        AssertPhases(Phases(s, 5), 0, 0.25, 0.5, 0.75);
    }

    [Fact]
    public void Rate_ntsc_to_60()
    {
        var s = FrameSchedule.Create(30000, 1001, 60);
        Assert.Equal((60000, 1001), (s.OutNum, s.OutDen));
        Assert.Equal(1, s.Lanes);
        AssertPhases(Phases(s, 0), 0, 0.5);
    }

    [Fact]
    public void Rate_ntsc_to_120()
    {
        var s = FrameSchedule.Create(30000, 1001, 120);
        Assert.Equal((120000, 1001), (s.OutNum, s.OutDen));
        Assert.Equal(3, s.Lanes);
    }

    [Fact]
    public void Rate_film_to_120()
    {
        var s = FrameSchedule.Create(24000, 1001, 120);
        Assert.Equal((120000, 1001), (s.OutNum, s.OutDen));
        Assert.Equal(4, s.Lanes);
    }

    [Fact]
    public void Rate_24_to_60()
    {
        var s = FrameSchedule.Create(24, 1, 60);
        Assert.Equal((60, 1), (s.OutNum, s.OutDen));
        Assert.Equal(2, s.Lanes);
        AssertPhases(Phases(s, 0), 0, 0.4, 0.8);
        AssertPhases(Phases(s, 1), 0.2, 0.6);
        AssertPhases(Phases(s, 2), 0, 0.4, 0.8);
    }

    [Fact]
    public void Rate_25_to_60()
    {
        var s = FrameSchedule.Create(25, 1, 60);
        Assert.Equal((60, 1), (s.OutNum, s.OutDen));
        Assert.Equal(3, s.Lanes);
        for (long k = 0; k < 5; k++)
            AssertPhases(Phases(s, k + 5), Phases(s, k));
    }

    [Fact]
    public void Rate_50_to_60()
    {
        var s = FrameSchedule.Create(50, 1, 60);
        Assert.Equal((60, 1), (s.OutNum, s.OutDen));
        Assert.True(s.Lanes <= 2, $"carriles {s.Lanes}");
    }

    [Fact]
    public void Rate_60_to_120()
    {
        var s = FrameSchedule.Create(60, 1, 120);
        Assert.Equal((120, 1), (s.OutNum, s.OutDen));
        Assert.Equal(1, s.Lanes);
    }

    [Fact]
    public void Rejects_at_or_above()
    {
        Assert.Throws<EngineException>(() => FrameSchedule.Create(60, 1, 60));
        Assert.Throws<EngineException>(() => FrameSchedule.Create(60000, 1001, 60));
        Assert.Throws<EngineException>(() => FrameSchedule.Create(120, 1, 60));
        Assert.Throws<EngineException>(() => FrameSchedule.Create(144, 1, 120));
    }

    [Fact]
    public void Rejects_bad_target()
    {
        Assert.Throws<EngineException>(() => FrameSchedule.Create(30, 1, 90));
    }

    [Theory]
    [InlineData(30, 1, 60)]
    [InlineData(30, 1, 120)]
    [InlineData(30000, 1001, 60)]
    [InlineData(30000, 1001, 120)]
    [InlineData(24000, 1001, 120)]
    [InlineData(24, 1, 60)]
    [InlineData(25, 1, 60)]
    [InlineData(50, 1, 60)]
    [InlineData(60, 1, 120)]
    public void No_gaps_no_dups(int srcNum, int srcDen, int target)
    {
        var s = FrameSchedule.Create(srcNum, srcDen, target);
        long expectedIndex = 0;
        long lastSource = 0;
        for (long k = 0; k < 1000; k++)
        {
            foreach (OutputFrame f in s.ForSource(k))
            {
                Assert.Equal(expectedIndex, f.Index);
                Assert.Equal(k, f.SourceIndex);
                Assert.True(f.Phase >= 0 && f.Phase < 1, $"fase {f.Phase}");
                Assert.True(f.SourceIndex >= lastSource);
                lastSource = f.SourceIndex;
                expectedIndex++;
            }
        }
    }

    [Fact]
    public void Count()
    {
        Assert.Equal(600, FrameSchedule.Create(30, 1, 60).OutputCount(300));
        Assert.Equal(750, FrameSchedule.Create(24, 1, 60).OutputCount(300));
        Assert.Equal(1200, FrameSchedule.Create(30, 1, 120).OutputCount(300));
    }

    [Theory]
    [InlineData(30, 1, 60)]
    [InlineData(30, 1, 120)]
    [InlineData(24, 1, 60)]
    [InlineData(25, 1, 60)]
    public void Count_matches_list(int srcNum, int srcDen, int target)
    {
        var s = FrameSchedule.Create(srcNum, srcDen, target);
        long total = 0;
        for (long k = 0; k < 300; k++)
            total += s.ForSource(k).Count;
        Assert.Equal(s.OutputCount(300), total);
    }

    [Fact]
    public void Count_is_frames_inside_duration()
    {
        // 25 -> 60, one source frame (40 ms): output instants 0, 16.7 and 33.3 ms all fall inside it.
        var s = FrameSchedule.Create(25, 1, 60);
        Assert.Equal(3, s.OutputCount(1));
        Assert.Equal(3, s.ForSource(0).Count);
    }

    [Fact]
    public void Exact_arithmetic()
    {
        var s = FrameSchedule.Create(30000, 1001, 60);
        AssertPhases(Phases(s, 10_000_000), 0, 0.5);
    }

    [Fact]
    public void Lanes_is_max()
    {
        foreach (var (num, den, target, expected) in new[]
                 {
                     (30, 1, 60, 1), (30, 1, 120, 3), (24, 1, 60, 2), (25, 1, 60, 3), (24000, 1001, 120, 4),
                 })
        {
            var s = FrameSchedule.Create(num, den, target);
            int max = 0;
            for (long k = 0; k < 1000; k++)
                max = Math.Max(max, s.ForSource(k).Count(f => f.Phase != 0));
            Assert.Equal(expected, s.Lanes);
            Assert.Equal(max, s.Lanes);
        }
    }
}
