using System.Diagnostics;
using RtxEnhancer.Engine;
using Xunit;

namespace RtxEnhancer.Engine.Tests;

// These tests time the start of processes (limits of about a second). Run beside the rest of the suite, which
// drives the GPU and many ffmpeg processes, two of them failed now and then on a busy machine. Their collection
// does not run in parallel with any other.
[CollectionDefinition("ProcessTiming", DisableParallelization = true)]
public sealed class ProcessTimingCollection
{
}

// Lanes are fake worker processes. Frames are 4x4 RGBA8 (64 bytes), so every byte of a frame has one value.
[Collection("ProcessTiming")]
public sealed class FrucLaneInterpolatorTests
{
    private static readonly ColorSpace Bt709 = new(ColorMatrix.Bt709, false);

    private static byte[] Solid(byte value) => Enumerable.Repeat(value, 64).ToArray();

    private static FrucLaneInterpolator Create(int lanes, params string[] workerArgs) =>
        FrucLaneInterpolator.Start(FakeWorkerTools.Command(workerArgs), lanes, 4, 4, PixelFormat.Rgba8, Bt709,
            CancellationToken.None, null);

    private static double Mean(ReadOnlySpan<byte> pixels)
    {
        double sum = 0;
        foreach (byte b in pixels) sum += b;
        return sum / pixels.Length;
    }

    [Fact]
    public void Lane_results_are_written_into_the_caller_buffers()
    {
        using var interp = Create(2);
        interp.Push(Solid(0), []);
        byte[] first = new byte[64];
        byte[] second = new byte[64];
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.25, 0.75], [first, second]);

        Assert.Same(first, result[0].Pixels);
        Assert.Same(second, result[1].Pixels);
        Assert.True(first.Any(b => b != 0) && second.Any(b => b != 0), "A caller buffer was not written.");
    }

    [Fact]
    public void One_lane_midpoint()
    {
        using var interp = Create(1);
        interp.Push(Solid(0), []);
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.5]);

        Assert.Single(result);
        Assert.Equal(0.5, result[0].Phase);
        Assert.False(result[0].Repeated);
        Assert.All(result[0].Pixels, b => Assert.True(Math.Abs(b - 100) <= 1, $"valor {b}"));
    }

    [Fact]
    public void Three_lanes()
    {
        using var interp = Create(3);
        interp.Push(Solid(0), []);
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.25, 0.5, 0.75]);

        Assert.Equal(3, result.Count);
        Assert.Equal(new[] { 0.25, 0.5, 0.75 }, result.Select(r => r.Phase));
        Assert.True(Math.Abs(Mean(result[0].Pixels) - 50) <= 1);
        Assert.True(Math.Abs(Mean(result[1].Pixels) - 100) <= 1);
        Assert.True(Math.Abs(Mean(result[2].Pixels) - 150) <= 1);
    }

    [Fact]
    public void Fewer_phases()
    {
        // Idle lanes still receive every frame, so lane 1 blends B and C, not A and C.
        using var interp = Create(3);
        interp.Push(Solid(0), []);          // A
        interp.Push(Solid(200), [0.5]);     // B: only lane 0 is asked
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(100), [0.25, 0.75]);   // C

        Assert.Equal(2, result.Count);
        Assert.True(Math.Abs(Mean(result[0].Pixels) - 175) <= 1, $"media {Mean(result[0].Pixels)}");
        Assert.True(Math.Abs(Mean(result[1].Pixels) - 125) <= 1, $"media {Mean(result[1].Pixels)}");
    }

    [Fact]
    public void Phase_spans_the_skipped_frames()
    {
        // The phase counts from the last pushed frame, f0. The fake worker blends f0 (0) and f3 (200) at 1500 ms,
        // the midpoint: 100. At 2500 ms, as before, it would give about 167.
        using var interp = Create(1);
        interp.Push(Solid(0), []);          // f0
        interp.Skip();                      // f1
        interp.Skip();                      // f2
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.5]);   // f3

        Assert.True(Math.Abs(Mean(result[0].Pixels) - 100) <= 1, $"media {Mean(result[0].Pixels)}");
    }

    [Fact]
    public void Phase_without_skips_is_unchanged()
    {
        using var interp = Create(1);
        interp.Push(Solid(0), []);
        IReadOnlyList<InterpolatedFrame> result = interp.Push(Solid(200), [0.5]);

        Assert.True(Math.Abs(Mean(result[0].Pixels) - 100) <= 1, $"media {Mean(result[0].Pixels)}");
    }

    [Fact]
    public void Only_lanes_with_a_phase_get_the_frame()
    {
        using var interp = Create(5);
        interp.Push(Solid(0), []);          // f0
        interp.Push(Solid(50), [0.5]);      // f1
        interp.Push(Solid(100), [0.5]);     // f2

        Assert.Equal(new[] { 3, 0, 0, 0, 0 }, interp.RequestCounts);
    }

    [Fact]
    public void Idle_lane_is_primed_with_the_previous_frame()
    {
        // f0 = 0, f1 = 50, f2 = 100, f3 = 200. Lanes 1 and 2 were idle for f1 and f2. Before f3 each gets f2 (no
        // output, timestamp 2000 ms) and then f3. Their midpoint at 2500 ms is 150, blended from f2; from f0 it
        // would be about 167.
        using var interp = Create(5);
        interp.Push(Solid(0), []);          // f0
        interp.Push(Solid(50), [0.5]);      // f1
        byte[] reused = Solid(100);
        interp.Push(reused, [0.5]);         // f2: the caller reuses this buffer for f3
        Array.Fill(reused, (byte)200);

        IReadOnlyList<InterpolatedFrame> result = interp.Push(reused, [0.25, 0.5, 0.75]);   // f3

        Assert.Equal(new[] { 4, 2, 2, 0, 0 }, interp.RequestCounts);
        Assert.True(Math.Abs(Mean(result[0].Pixels) - 125) <= 1, $"media {Mean(result[0].Pixels)}");
        Assert.True(Math.Abs(Mean(result[1].Pixels) - 150) <= 1, $"media {Mean(result[1].Pixels)}");
        Assert.True(Math.Abs(Mean(result[2].Pixels) - 175) <= 1, $"media {Mean(result[2].Pixels)}");
    }

    [Fact]
    public void Too_many_phases()
    {
        using var interp = Create(2);
        interp.Push(Solid(0), []);

        Assert.Throws<ArgumentException>(() => interp.Push(Solid(200), [0.2, 0.4, 0.6]));
    }

    [Fact]
    public void Worker_error()
    {
        // Requests 0..3 reach the worker; request 3 fails.
        var interp = Create(1, "--fail-at", "3");
        var ex = Assert.Throws<EngineException>(() =>
        {
            interp.Push(Solid(0), []);
            interp.Push(Solid(10), [0.5]);
            interp.Push(Solid(20), [0.5]);
            interp.Push(Solid(30), [0.5]);
        });
        Assert.Contains("fallo programado", ex.Message);

        int[] pids = interp.ProcessIds.ToArray();
        interp.Dispose();
        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
    }

    [Fact]
    public void Worker_hang()
    {
        // Request 3 is never answered. Abort is the cancellation: it kills the lanes, which ends the blocked Push.
        var interp = Create(1, "--hang-at", "3");
        var timer = Task.Delay(TimeSpan.FromSeconds(1)).ContinueWith(_ => interp.Abort());
        var clock = Stopwatch.StartNew();

        Assert.Throws<EngineException>(() =>
        {
            interp.Push(Solid(0), []);
            interp.Push(Solid(10), [0.5]);
            interp.Push(Solid(20), [0.5]);
            interp.Push(Solid(30), [0.5]);   // hangs here
        });

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"tardó {clock.Elapsed}");
        timer.Wait();
        int[] pids = interp.ProcessIds.ToArray();
        interp.Dispose();
        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
    }

    [Fact]
    public void Dispose_kills()
    {
        var interp = Create(2);
        int[] pids = interp.ProcessIds.ToArray();
        Assert.Equal(2, pids.Length);

        interp.Dispose();

        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
    }

    [Fact]
    public void IsAvailable_fake_worker()
    {
        Assert.True(FrucLaneInterpolator.IsAvailable(FakeWorkerTools.Command(), out string reason));
        Assert.Equal("", reason);
    }

    [Fact]
    public void IsAvailable_probe_fails()
    {
        Assert.False(FrucLaneInterpolator.IsAvailable(FakeWorkerTools.Command("--probe-fail"), out string reason));
        Assert.Contains("no está disponible", reason);
    }

    [Fact]
    public void IsAvailable_missing_exe()
    {
        var missing = new WorkerCommand(Path.Combine(AppContext.BaseDirectory, "no-existe.exe"), []);

        Assert.False(FrucLaneInterpolator.IsAvailable(missing, out string reason));
        Assert.Contains("no-existe.exe", reason);
    }

    [Fact]
    public void Lanes_start_in_parallel()
    {
        // Each lane takes 400 ms to answer its startup. Started one after another, three lanes take over 1.2 s.
        var clock = Stopwatch.StartNew();
        using var interp = Create(3, "--startup-delay-ms", "400");

        // In parallel it takes a little over 400 ms; the limit leaves room for a loaded machine and stays under 1.2 s.
        Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(1100), $"tardó {clock.Elapsed}");
        Assert.Equal(3, interp.ProcessIds.Count);
    }

    [Fact]
    public void Lane_fails_to_start()
    {
        // Every lane refuses to start, so the first error is reported and all three processes must exit.
        var pids = new List<int>();
        var ex = Assert.Throws<EngineException>(() =>
            FrucLaneInterpolator.Start(FakeWorkerTools.Command("--startup-fail"), 3, 4, 4, PixelFormat.Rgba8,
                Bt709, CancellationToken.None, pids.Add));

        Assert.Contains("no está disponible al arrancar", ex.Message);
        Assert.Equal(3, pids.Count);
        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
    }

    [Fact]
    public void Cancel_during_startup()
    {
        // Lanes answer after 10 s; the cancellation at 300 ms must end the start long before that. The margins are
        // wide on purpose: under a loaded machine launching a process can take hundreds of milliseconds.
        var pids = new List<int>();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();

        Assert.Throws<EngineException>(() =>
            FrucLaneInterpolator.Start(FakeWorkerTools.Command("--startup-delay-ms", "10000"), 3, 4, 4,
                PixelFormat.Rgba8, Bt709, cts.Token, pids.Add));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"tardó {clock.Elapsed}");
        // Start stops launching lanes once cancelled, so fewer than three may have been started.
        Assert.InRange(pids.Count, 1, 3);
        foreach (int pid in pids) FakeWorkerTools.AssertExited(pid);
    }
}
