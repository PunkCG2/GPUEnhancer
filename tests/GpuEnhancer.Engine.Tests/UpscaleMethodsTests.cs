using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

public class UpscaleMethodsTests
{
    [Fact]
    public void Vsr_interpolates_first_and_the_generative_model_upscales_first()
    {
        Assert.Equal(FrameOrder.InterpolateFirst, UpscaleMethods.DefaultOrder(UpscaleMethod.Vsr));
        // The model must only see the source frames: it costs far more per frame than the interpolation.
        Assert.Equal(FrameOrder.UpscaleFirst, UpscaleMethods.DefaultOrder(UpscaleMethod.Generative));
    }
}
