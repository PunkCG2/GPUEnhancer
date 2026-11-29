using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

// Frames are 4x4 RGBA8 (64 bytes), so every byte of a frame has one value.
public sealed class InProcessFrameInterpolatorTests
{
    private static readonly ColorSpace Bt709 = new(ColorMatrix.Bt709, false);

    private static byte[] Solid(byte value) => Enumerable.Repeat(value, 64).ToArray();

    private static double Mean(ReadOnlySpan<byte> pixels)
    {
        double sum = 0;
        foreach (byte b in pixels) sum += b;
        return sum / pixels.Length;
    }

    private static InProcessFrameInterpolator Create(ICore core) =>
        new(core, 4, 4, PixelFormat.Rgba8, Bt709);

    [Fact]
    public void Result_is_written_into_the_caller_buffer()
    {
        using var interp = Create(new FakeCore());
        interp.Push(Solid(0), []);
        byte[] destination = new byte[64];
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.5], [destination]);

        Assert.Same(destination, result[0].Pixels);
        Assert.True(destination.Any(b => b != 0), "The caller buffer was not written.");
    }

    [Fact]
    public void Midpoint()
    {
        using var interp = Create(new FakeCore());
        interp.Push(Solid(0), []);
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.5]);

        Assert.Single(result);
        Assert.Equal(0.5, result[0].Phase);
        Assert.False(result[0].Repeated);
        Assert.All(result[0].Pixels, b => Assert.True(Math.Abs(b - 100) <= 1, $"valor {b}"));
    }

    [Fact]
    public void Skip_advances()
    {
        // A is skipped: the interpolation at 0.5 blends B and C, not A and C.
        using var interp = Create(new FakeCore());
        interp.Push(Solid(0), []);          // A
        interp.Push(Solid(200), []);        // B, skip
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(100), [0.5]);   // C

        Assert.Single(result);
        Assert.True(Math.Abs(Mean(result[0].Pixels) - 150) <= 1, $"media {Mean(result[0].Pixels)}");
    }

    [Fact]
    public void Phase_spans_the_skipped_frames()
    {
        var core = new FakeCore();
        using var interp = Create(core);
        interp.Push(Solid(0), []);          // f0
        interp.Skip();                      // f1
        interp.Skip();                      // f2
        interp.Push(Solid(200), [0.5]);     // f3

        FakeCore.FrucCall call = core.FrucCalls[^1];
        Assert.Equal(3000.0, call.TimestampMs);
        Assert.Equal(1500.0, call.OutTimestampMs);
    }

    [Fact]
    public void Two_phases_rejected()
    {
        using var interp = Create(new FakeCore());
        interp.Push(Solid(0), []);

        Assert.Throws<ArgumentException>(() => interp.Push(Solid(200), [0.25, 0.75]));
    }

    [Fact]
    public void First_with_phase_rejected()
    {
        using var interp = Create(new FakeCore());

        Assert.Throws<ArgumentException>(() => interp.Push(Solid(0), [0.5]));
    }

    [Fact]
    public void Core_error()
    {
        var core = new FakeCore { FrucFailOnRequest = 2 };   // zero-based: the third request fails
        using var interp = Create(core);
        interp.Push(Solid(0), []);
        interp.Push(Solid(200), [0.5]);

        var ex = Assert.Throws<EngineException>(() => interp.Push(Solid(100), [0.5]));

        Assert.Contains("fallo programado", ex.Message);
    }

    [Fact]
    public void Repeated_flag()
    {
        using var interp = Create(new FakeCore { FrucRepeatEvery = 1 });
        interp.Push(Solid(0), []);
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.5]);

        Assert.True(result[0].Repeated);
    }

    [Fact]
    public void Dispose_keeps_core()
    {
        var core = new FakeCore();
        var interp = Create(core);
        interp.Dispose();

        using IVsr vsr = core.CreateVsr(4, 4, 8, 8, 1, PixelFormat.Rgba8, Bt709);
        Assert.NotNull(vsr);
    }

    [Fact]
    public void Uses_one_instance()
    {
        var core = new FakeCore();
        using var interp = Create(core);
        interp.Push(Solid(0), []);
        interp.Push(Solid(10), [0.5]);
        interp.Push(Solid(20), [0.5]);

        Assert.Equal(1, core.FrucCreateCount);
    }

    [Fact]
    public void Creation_error_is_reported()
    {
        var core = new FakeCore { FrucCreateError = "FRUC no disponible" };

        var ex = Assert.Throws<EngineException>(() => Create(core));

        Assert.Contains("FRUC no disponible", ex.Message);
    }

    [Fact]
    public void Same_output_as_one_lane()
    {
        // The in-process path and a one-lane worker give the same pixels for the same requests.
        using var inProcess = Create(new FakeCore());
        using var lane = FrucLaneInterpolator.Start(FakeWorkerTools.Command(), 1, 4, 4, PixelFormat.Rgba8, Bt709,
            CancellationToken.None, null);
        byte[][] sources = [Solid(0), Solid(200), Solid(100), Solid(40)];
        double[] phases = [0.0, 0.3, 0.7, 0.5];

        inProcess.Push(sources[0], []);
        lane.Push(sources[0], []);
        for (int k = 1; k < sources.Length; k++)
        {
            var expected = lane.Push(sources[k], [phases[k]]);
            byte[] laneBytes = expected[0].Pixels.ToArray();
            IReadOnlyList<InterpolatedFrame> actual = inProcess.Push(sources[k], [phases[k]]);

            Assert.Equal(laneBytes, actual[0].Pixels);
        }
    }
}
