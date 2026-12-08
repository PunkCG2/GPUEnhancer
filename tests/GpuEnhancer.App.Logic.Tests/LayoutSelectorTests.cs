using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class LayoutSelectorTests
{
    [Theory]
    [InlineData(0.56, LayoutMode.Portrait)]
    [InlineData(1.0, LayoutMode.Portrait)]
    [InlineData(1.24, LayoutMode.Portrait)]
    [InlineData(1.25, LayoutMode.Landscape)]
    [InlineData(1.78, LayoutMode.Landscape)]
    [InlineData(2.09, LayoutMode.Landscape)]
    [InlineData(2.1, LayoutMode.Ultrawide)]
    [InlineData(2.39, LayoutMode.Ultrawide)]
    public void ForAspect_uses_thresholds(double aspect, LayoutMode expected)
    {
        Assert.Equal(expected, LayoutSelector.ForAspect(aspect));
    }

    [Fact]
    public void Real_screens_map_to_expected_layouts()
    {
        var selector = new LayoutSelector();

        Assert.Equal(LayoutMode.Portrait, selector.Update(1080, 1920));
        Assert.Equal(LayoutMode.Landscape, selector.Update(1920, 1080));
        Assert.Equal(LayoutMode.Ultrawide, selector.Update(3440, 1440));
        Assert.Equal(LayoutMode.Landscape, selector.Update(2560, 1440));
        Assert.Equal(LayoutMode.Landscape, selector.Update(1920, 1200));
    }

    [Fact]
    public void First_update_has_no_hysteresis()
    {
        Assert.Equal(LayoutMode.Landscape, new LayoutSelector().Update(1260, 1000));
        Assert.Equal(LayoutMode.Portrait, new LayoutSelector().Update(1240, 1000));
    }

    [Fact]
    public void Hysteresis_down_from_landscape()
    {
        var selector = new LayoutSelector();
        selector.Update(1920, 1080);

        Assert.Equal(LayoutMode.Landscape, selector.Update(1200, 1000));
        Assert.Equal(LayoutMode.Portrait, selector.Update(1180, 1000));
    }

    [Fact]
    public void Hysteresis_up_from_portrait()
    {
        var selector = new LayoutSelector();
        selector.Update(1080, 1920);

        Assert.Equal(LayoutMode.Portrait, selector.Update(1300, 1000));
        Assert.Equal(LayoutMode.Landscape, selector.Update(1320, 1000));
    }

    [Fact]
    public void Hysteresis_around_ultrawide()
    {
        var up = new LayoutSelector();
        up.Update(1920, 1080);
        Assert.Equal(LayoutMode.Landscape, up.Update(2180, 1000));
        Assert.Equal(LayoutMode.Ultrawide, up.Update(2210, 1000));

        var down = new LayoutSelector();
        down.Update(3440, 1440);
        Assert.Equal(LayoutMode.Ultrawide, down.Update(2000, 1000));
        Assert.Equal(LayoutMode.Landscape, down.Update(1990, 1000));
    }

    [Fact]
    public void Sweeping_width_changes_mode_once_per_direction()
    {
        var selector = new LayoutSelector();

        var up = new List<LayoutMode>();
        for (int width = 1150; width <= 1350; width++)
        {
            up.Add(selector.Update(width, 1000));
        }

        var down = new List<LayoutMode>();
        for (int width = 1350; width >= 1150; width--)
        {
            down.Add(selector.Update(width, 1000));
        }

        Assert.Equal(1, CountChanges(up));
        Assert.Equal(1, CountChanges(down));
        Assert.Equal(LayoutMode.Portrait, down[^1]);
    }

    [Fact]
    public void Jump_from_portrait_to_ultrawide_in_one_step()
    {
        var selector = new LayoutSelector();
        selector.Update(1080, 1920);

        Assert.Equal(LayoutMode.Ultrawide, selector.Update(3440, 1440));
    }

    [Fact]
    public void Bad_sizes_keep_current_mode()
    {
        var selector = new LayoutSelector();
        selector.Update(1080, 1920);

        Assert.Equal(LayoutMode.Portrait, selector.Update(0, 100));
        Assert.Equal(LayoutMode.Portrait, selector.Update(100, 0));
        Assert.Equal(LayoutMode.Portrait, selector.Update(-1, -1));
        Assert.Equal(LayoutMode.Portrait, selector.Update(double.NaN, 100));
        Assert.Equal(LayoutMode.Portrait, selector.Current);
    }

    private static int CountChanges(IReadOnlyList<LayoutMode> modes)
    {
        int changes = 0;
        for (int i = 1; i < modes.Count; i++)
        {
            if (modes[i] != modes[i - 1])
            {
                changes++;
            }
        }

        return changes;
    }
}
