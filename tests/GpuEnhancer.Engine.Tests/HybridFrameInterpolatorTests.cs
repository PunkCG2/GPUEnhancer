using GpuEnhancer.Engine;
using Xunit;

namespace GpuEnhancer.Engine.Tests;

// Lane 0 is in process (FakeCore records its FRUC calls); the other lanes are fake worker processes. Frames are 4x4
// RGBA8 (64 bytes), so every byte of a frame has one value.
[Collection("ProcessTiming")]
public sealed class HybridFrameInterpolatorTests
{
    private static readonly ColorSpace Bt709 = new(ColorMatrix.Bt709, false);

    private sealed class Rig(HybridFrameInterpolator hybrid, FakeCore core, InProcessFrameInterpolator first,
        FrucLaneInterpolator lanes) : IDisposable
    {
        public HybridFrameInterpolator Hybrid { get; } = hybrid;
        public FakeCore Core { get; } = core;
        public InProcessFrameInterpolator First { get; } = first;
        public FrucLaneInterpolator Lanes { get; } = lanes;

        public void Dispose() => Hybrid.Dispose();
    }

    private static byte[] Solid(byte value) => Enumerable.Repeat(value, 64).ToArray();

    private static double Mean(ReadOnlySpan<byte> pixels)
    {
        double sum = 0;
        foreach (byte b in pixels) sum += b;
        return sum / pixels.Length;
    }

    private static Rig Create(int lanes)
    {
        var core = new FakeCore();
        var first = new InProcessFrameInterpolator(core, 4, 4, PixelFormat.Rgba8, Bt709);
        var rest = FrucLaneInterpolator.Start(FakeWorkerTools.Command(), lanes, 4, 4, PixelFormat.Rgba8, Bt709,
            CancellationToken.None, null);
        return new Rig(new HybridFrameInterpolator(first, rest), core, first, rest);
    }

    [Fact]
    public void First_phase_runs_in_process_and_the_rest_in_lanes()
    {
        using Rig rig = Create(2);
        rig.Hybrid.Push(Solid(0), []);
        byte[] d0 = new byte[64];
        byte[] d1 = new byte[64];
        byte[] d2 = new byte[64];
        IReadOnlyList<InterpolatedFrame> result = rig.Hybrid.Push(Solid(200), [0.25, 0.5, 0.75], [d0, d1, d2]);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { 0.25, 0.5, 0.75 }, result.Select(r => r.Phase));
        Assert.Same(d0, result[0].Pixels);
        Assert.Same(d1, result[1].Pixels);
        Assert.Same(d2, result[2].Pixels);

        // FakeCore: the second FRUC call is f1, at its own instant, with the out instant of phase 0.25.
        Assert.Equal(2, rig.Core.FrucCalls.Count);
        Assert.Equal(250, rig.Core.FrucCalls[1].OutTimestampMs);

        // Each lane got the priming copy of f0 and its request: two per lane, none for the in-process phase.
        Assert.Equal(2, rig.Lanes.RequestCounts.Count);
        Assert.All(rig.Lanes.RequestCounts, count => Assert.Equal(2, count));

        Assert.True(Math.Abs(Mean(d0) - 50) <= 1, $"media {Mean(d0)}");
        Assert.True(Math.Abs(Mean(d1) - 100) <= 1, $"media {Mean(d1)}");
        Assert.True(Math.Abs(Mean(d2) - 150) <= 1, $"media {Mean(d2)}");
    }

    [Fact]
    public void One_phase_sends_nothing_to_the_lanes()
    {
        using Rig rig = Create(2);
        rig.Hybrid.Push(Solid(0), []);
        for (int i = 1; i < 10; i++)
            rig.Hybrid.Push(Solid((byte)(i * 10)), [0.5], [new byte[64]]);

        Assert.Equal(2, rig.Lanes.RequestCounts.Count);
        Assert.All(rig.Lanes.RequestCounts, count => Assert.Equal(0, count));
        Assert.Equal(10, rig.Core.FrucCalls.Count);
    }

    [Fact]
    public void Skips_keep_both_in_step()
    {
        using Rig rig = Create(2);
        rig.Hybrid.Push(Solid(0), []);     // f0
        rig.Hybrid.Skip();                 // f1
        rig.Hybrid.Skip();                 // f2
        byte[] d0 = new byte[64];
        byte[] d1 = new byte[64];
        IReadOnlyList<InterpolatedFrame> result = rig.Hybrid.Push(Solid(200), [0.5, 0.75], [d0, d1]);   // f3

        Assert.Equal(2, result.Count);
        Assert.Equal(1500, rig.Core.FrucCalls[1].OutTimestampMs);

        // The lane request for 0.75 spans f0 to f3: 2250 ms, which blends 0 and 200 to 150.
        Assert.True(Math.Abs(Mean(d0) - 100) <= 1, $"media {Mean(d0)}");
        Assert.True(Math.Abs(Mean(d1) - 150) <= 1, $"media {Mean(d1)}");
    }

    [Fact]
    public void Dispose_disposes_both()
    {
        Rig rig = Create(2);
        rig.Hybrid.Push(Solid(0), []);
        rig.Hybrid.Push(Solid(200), [0.5, 0.75], [new byte[64], new byte[64]]);
        int[] pids = rig.Lanes.ProcessIds.ToArray();

        rig.Hybrid.Dispose();

        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
        Assert.Throws<ObjectDisposedException>(() => rig.First.Push(Solid(0), [], []));
        Assert.Throws<ObjectDisposedException>(() => rig.Lanes.Push(Solid(0), [], []));
    }

    [Fact]
    public void Abort_aborts_the_lanes()
    {
        using Rig rig = Create(2);
        rig.Hybrid.Push(Solid(0), []);
        int[] pids = rig.Lanes.ProcessIds.ToArray();

        rig.Hybrid.Abort();

        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
    }
}
