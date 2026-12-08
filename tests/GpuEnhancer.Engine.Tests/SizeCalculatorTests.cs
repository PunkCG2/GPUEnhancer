using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public sealed class SizeCalculatorTests
{
    private const float MaxScale = 4f;
    private const int MaxDim = 16384;

    [Fact]
    public void Factor_2x()
    {
        var r = SizeCalculator.Compute(1920, 1080, new ScaleRequest.Factor(2), MaxScale, MaxDim, false);
        Assert.Equal((3840, 2160), r);
    }

    [Fact]
    public void Factor_1_5x_rounds()
    {
        var r = SizeCalculator.Compute(101, 57, new ScaleRequest.Factor(1.5), MaxScale, MaxDim, false);
        Assert.Equal((152, 86), r);
    }

    [Fact]
    public void Factor_1x()
    {
        var r = SizeCalculator.Compute(640, 480, new ScaleRequest.Factor(1), MaxScale, MaxDim, false);
        Assert.Equal((640, 480), r);
    }

    [Fact]
    public void Exact_same_aspect()
    {
        var r = SizeCalculator.Compute(1920, 1080, new ScaleRequest.Exact(3840, 2160), MaxScale, MaxDim, false);
        Assert.Equal((3840, 2160), r);
    }

    [Fact]
    public void Exact_fits_in_box()
    {
        var r = SizeCalculator.Compute(1920, 1080, new ScaleRequest.Exact(3840, 3840), MaxScale, MaxDim, false);
        Assert.Equal((3840, 2160), r);
    }

    [Fact]
    public void Exact_fits_in_box_2()
    {
        var r = SizeCalculator.Compute(1080, 1920, new ScaleRequest.Exact(3840, 3840), MaxScale, MaxDim, false);
        Assert.Equal((2160, 3840), r);
    }

    [Fact]
    public void RequireEven()
    {
        Assert.Equal((152, 86), SizeCalculator.Compute(101, 57, new ScaleRequest.Factor(1.5), MaxScale, MaxDim, true));
        Assert.Equal((100, 56), SizeCalculator.Compute(101, 57, new ScaleRequest.Factor(1), MaxScale, MaxDim, true));
    }

    [Fact]
    public void Rejects_over_max()
    {
        Assert.Throws<EngineException>(() =>
            SizeCalculator.Compute(1920, 1080, new ScaleRequest.Factor(5), MaxScale, MaxDim, false));
        Assert.Throws<EngineException>(() =>
            SizeCalculator.Compute(1920, 1080, new ScaleRequest.Exact(7681, 4321), MaxScale, MaxDim, false));
    }

    [Fact]
    public void Rejects_smaller()
    {
        Assert.Throws<EngineException>(() =>
            SizeCalculator.Compute(1920, 1080, new ScaleRequest.Exact(1280, 720), MaxScale, MaxDim, false));
    }

    [Fact]
    public void Rejects_over_dim()
    {
        Assert.Throws<EngineException>(() =>
            SizeCalculator.Compute(8000, 100, new ScaleRequest.Factor(4), MaxScale, MaxDim, false));
    }

    [Fact]
    public void Exact_at_limit()
    {
        var r = SizeCalculator.Compute(101, 57, new ScaleRequest.Exact(404, 228), MaxScale, MaxDim, false);
        Assert.Equal((404, 228), r);
    }
}
