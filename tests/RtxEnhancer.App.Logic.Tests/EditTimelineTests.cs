using RtxEnhancer.App.Logic;
using Xunit;

namespace RtxEnhancer.App.Logic.Tests;

public sealed class EditTimelineTests
{
    private static EditTimeline Timeline() => new(TimeSpan.FromSeconds(60));

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    private static void AddSection(EditTimeline timeline, double start, double end, int factor = 2)
    {
        timeline.MarkIn = S(start);
        timeline.MarkOut = S(end);
        Assert.True(timeline.AddSlow(factor));
    }

    [Fact]
    public void Starts_with_whole_video_and_no_trim_to_undo()
    {
        var timeline = Timeline();

        Assert.Equal(new TimeRange(S(0), S(60)), timeline.Current);
        Assert.False(timeline.CanUndoTrim);
        Assert.False(timeline.CanTrim);
    }

    [Fact]
    public void Trim_then_undo_restores()
    {
        var timeline = Timeline();
        timeline.MarkIn = S(10);
        timeline.MarkOut = S(30);

        Assert.True(timeline.CanTrim);
        Assert.True(timeline.Trim());
        Assert.Equal(new TimeRange(S(10), S(30)), timeline.Current);
        Assert.Null(timeline.MarkIn);
        Assert.Null(timeline.MarkOut);
        Assert.True(timeline.CanUndoTrim);

        timeline.UndoTrim();

        Assert.Equal(new TimeRange(S(0), S(60)), timeline.Current);
        Assert.False(timeline.CanUndoTrim);
    }

    [Fact]
    public void Trim_refused_without_ordered_marks()
    {
        var timeline = Timeline();
        Assert.False(timeline.Trim());

        timeline.MarkIn = S(30);
        timeline.MarkOut = S(10);
        Assert.False(timeline.CanTrim);
        Assert.False(timeline.Trim());
        Assert.Equal(new TimeRange(S(0), S(60)), timeline.Current);
    }

    [Fact]
    public void Marks_clamped_to_current()
    {
        var timeline = Timeline();
        timeline.MarkIn = S(10);
        timeline.MarkOut = S(30);
        timeline.Trim();

        timeline.MarkIn = S(5);
        timeline.MarkOut = S(40);

        Assert.Equal(S(10), timeline.MarkIn);
        Assert.Equal(S(30), timeline.MarkOut);
    }

    [Fact]
    public void Slow_kept_across_trim_and_clipped_in_visible()
    {
        var timeline = Timeline();
        AddSection(timeline, 5, 15, 2);

        timeline.MarkIn = S(10);
        timeline.MarkOut = S(30);
        timeline.Trim();

        Assert.Single(timeline.Slow);
        Assert.Equal(new TimeRange(S(5), S(15)), timeline.Slow[0].Range);
        Assert.Single(timeline.VisibleSlow);
        Assert.Equal(new TimeRange(S(10), S(15)), timeline.VisibleSlow[0].Range);
        Assert.Equal(2, timeline.VisibleSlow[0].Factor);
        Assert.True(timeline.VisibleSlow[0].CpuFrames);
    }

    [Fact]
    public void Undo_trim_brings_hidden_slow_back()
    {
        var timeline = Timeline();
        AddSection(timeline, 5, 15, 4);

        timeline.MarkIn = S(20);
        timeline.MarkOut = S(40);
        timeline.Trim();

        Assert.Empty(timeline.VisibleSlow);
        Assert.Single(timeline.Slow);

        timeline.UndoTrim();

        Assert.Single(timeline.VisibleSlow);
        Assert.Equal(new TimeRange(S(5), S(15)), timeline.VisibleSlow[0].Range);
        Assert.Equal(4, timeline.VisibleSlow[0].Factor);
    }

    [Fact]
    public void Fourth_slow_refused()
    {
        var timeline = Timeline();
        AddSection(timeline, 0, 1);
        AddSection(timeline, 2, 3);
        AddSection(timeline, 4, 5);

        timeline.MarkIn = S(6);
        timeline.MarkOut = S(7);

        Assert.False(timeline.CanAddSlow);
        Assert.False(timeline.AddSlow(2));
        Assert.Equal(3, timeline.Slow.Count);
    }

    [Fact]
    public void Overlapping_slow_refused()
    {
        var timeline = Timeline();
        AddSection(timeline, 5, 15);

        timeline.MarkIn = S(10);
        timeline.MarkOut = S(20);

        Assert.False(timeline.CanAddSlow);
        Assert.False(timeline.AddSlow(2));
        Assert.Single(timeline.Slow);
    }

    [Fact]
    public void Touching_slow_allowed()
    {
        var timeline = Timeline();
        AddSection(timeline, 5, 15);

        timeline.MarkIn = S(15);
        timeline.MarkOut = S(20);

        Assert.True(timeline.CanAddSlow);
        Assert.True(timeline.AddSlow(2));
        Assert.Equal(2, timeline.Slow.Count);
    }

    [Fact]
    public void Minimum_slow_length_is_0_2_s()
    {
        var timeline = Timeline();
        timeline.MarkIn = S(0);
        timeline.MarkOut = S(0.19);

        Assert.False(timeline.CanAddSlow);
        Assert.False(timeline.AddSlow(2));

        timeline.MarkOut = S(0.2);

        Assert.True(timeline.CanAddSlow);
        Assert.True(timeline.AddSlow(2));
    }

    [Fact]
    public void Added_slow_uses_cpu_frames_by_default_and_can_be_changed()
    {
        var timeline = Timeline();
        AddSection(timeline, 0, 5, 2);

        Assert.True(timeline.Slow[0].CpuFrames);

        timeline.SetCpuFrames(0, false);
        Assert.False(timeline.Slow[0].CpuFrames);
    }

    [Fact]
    public void Set_factor_accepts_only_2_or_4()
    {
        var timeline = Timeline();
        AddSection(timeline, 0, 5, 2);

        timeline.SetFactor(0, 4);
        Assert.Equal(4, timeline.Slow[0].Factor);

        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.SetFactor(0, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.AddSlow(8));
        Assert.Equal(4, timeline.Slow[0].Factor);
    }

    [Fact]
    public void Remove_slow_and_bad_index_throws()
    {
        var timeline = Timeline();
        AddSection(timeline, 0, 1);
        AddSection(timeline, 2, 3);

        timeline.RemoveSlow(0);

        Assert.Single(timeline.Slow);
        Assert.Equal(S(2), timeline.Slow[0].Range.Start);
        Assert.Throws<ArgumentOutOfRangeException>(() => timeline.RemoveSlow(1));
    }

    [Fact]
    public void Slow_is_sorted_by_start()
    {
        var timeline = Timeline();
        AddSection(timeline, 20, 25);
        AddSection(timeline, 2, 4);

        Assert.Equal(S(2), timeline.Slow[0].Range.Start);
        Assert.Equal(S(20), timeline.Slow[1].Range.Start);
    }

    [Fact]
    public void Changed_fires_on_state_change()
    {
        var timeline = Timeline();
        int count = 0;
        timeline.Changed += (_, _) => count++;

        timeline.MarkIn = S(10);
        Assert.Equal(1, count);

        timeline.MarkOut = S(30);
        timeline.Trim();
        Assert.Equal(3, count);

        timeline.UndoTrim();
        Assert.Equal(4, count);
    }

    [Fact]
    public void Visible_slow_leaves_out_a_clipped_section_shorter_than_the_minimum()
    {
        // A 3.0 to 5.0 s section cut by a trim to 0 to 3.01 s keeps only 0.01 s: the export must not get it.
        var timeline = Timeline();
        AddSection(timeline, 3, 5);

        timeline.MarkIn = S(0);
        timeline.MarkOut = S(3.01);
        timeline.Trim();

        Assert.Single(timeline.Slow);
        Assert.Empty(timeline.VisibleSlow);
    }

    [Fact]
    public void Visible_slow_keeps_a_clipped_section_of_exactly_the_minimum()
    {
        var timeline = Timeline();
        AddSection(timeline, 3, 5);

        timeline.MarkIn = S(0);
        timeline.MarkOut = S(3.2);
        timeline.Trim();

        Assert.Single(timeline.VisibleSlow);
        Assert.Equal(new TimeRange(S(3), S(3.2)), timeline.VisibleSlow[0].Range);
    }

    [Fact]
    public void Hidden_sections_still_count_so_undoing_a_trim_never_exceeds_the_max()
    {
        var timeline = Timeline();
        AddSection(timeline, 0, 1);
        AddSection(timeline, 2, 3);
        AddSection(timeline, 4, 5);

        // Trim to 10 to 20 s: all three sections are outside it, and a new section is still refused,
        // because undoing the trim would show all of them to the export.
        timeline.MarkIn = S(10);
        timeline.MarkOut = S(20);
        timeline.Trim();
        Assert.Empty(timeline.VisibleSlow);

        timeline.MarkIn = S(12);
        timeline.MarkOut = S(13);
        Assert.False(timeline.CanAddSlow);

        timeline.UndoTrim();
        Assert.Equal(EditTimeline.MaxSlow, timeline.VisibleSlow.Count);
    }
}
