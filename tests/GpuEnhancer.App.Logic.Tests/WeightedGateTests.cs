using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class WeightedGateTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(150);

    [Fact]
    public async Task Entries_share_the_slots_up_to_the_capacity()
    {
        using var gate = new WeightedGate(3);

        IDisposable a = await gate.EnterAsync(1);
        IDisposable b = await gate.EnterAsync(2);

        Assert.Equal(0, gate.Free);
        Task<IDisposable> c = gate.EnterAsync(1);
        Assert.False(c.Wait(Short));

        a.Dispose();
        (await c).Dispose();
        b.Dispose();
        Assert.Equal(3, gate.Free);
    }

    [Fact]
    public async Task Alone_waits_for_every_slot_and_blocks_the_rest()
    {
        using var gate = new WeightedGate(4);
        IDisposable a = await gate.EnterAsync(1);
        IDisposable b = await gate.EnterAsync(1);

        Task<IDisposable> alone = gate.EnterAloneAsync();
        Assert.False(alone.Wait(Short));
        a.Dispose();
        Assert.False(alone.Wait(Short));
        b.Dispose();
        IDisposable held = await alone;

        Task<IDisposable> later = gate.EnterAsync(1);
        Assert.False(later.Wait(Short));
        held.Dispose();
        (await later).Dispose();
    }

    [Fact]
    public async Task A_waiting_heavy_entry_is_not_overtaken()
    {
        using var gate = new WeightedGate(2);
        IDisposable a = await gate.EnterAsync(1);

        // Wants both slots: one is taken. A light entry that arrives later must not slip in front of it.
        Task<IDisposable> heavy = gate.EnterAsync(2);
        Task<IDisposable> light = gate.EnterAsync(1);
        Assert.False(heavy.Wait(Short));
        Assert.False(light.IsCompleted);

        a.Dispose();
        IDisposable held = await heavy;
        Assert.False(light.Wait(Short));
        held.Dispose();
        (await light).Dispose();
    }

    [Fact]
    public async Task A_cancelled_wait_takes_nothing()
    {
        using var gate = new WeightedGate(3);
        IDisposable a = await gate.EnterAsync(2);
        using var cancel = new CancellationTokenSource();

        // Takes the free slot, then waits for two more.
        Task<IDisposable> waiting = gate.EnterAsync(3, cancel.Token);
        Assert.False(waiting.Wait(Short));
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(1, gate.Free);
        // The gate still works: the next entry is admitted.
        (await gate.EnterAsync(1)).Dispose();
        a.Dispose();
        Assert.Equal(3, gate.Free);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(99, 4)]
    public async Task Weight_is_clamped_to_the_capacity(int weight, int taken)
    {
        using var gate = new WeightedGate(4);

        IDisposable held = await gate.EnterAsync(weight);

        Assert.Equal(4 - taken, gate.Free);
        held.Dispose();
    }

    [Fact]
    public async Task Disposing_twice_gives_the_slots_back_once()
    {
        using var gate = new WeightedGate(2);
        IDisposable held = await gate.EnterAsync(1);

        held.Dispose();
        held.Dispose();

        Assert.Equal(2, gate.Free);
    }

    [Fact]
    public async Task Many_mixed_entries_never_exceed_the_capacity_and_all_finish()
    {
        using var gate = new WeightedGate(4);
        int inside = 0, worst = 0;
        var random = new Random(5);
        int[] weights = Enumerable.Range(0, 200).Select(_ => random.Next(1, 5)).ToArray();

        await Task.WhenAll(weights.Select(weight => Task.Run(async () =>
        {
            using IDisposable held = await gate.EnterAsync(weight);
            int now = Interlocked.Add(ref inside, weight);
            int seen;
            while (now > (seen = Volatile.Read(ref worst)) && Interlocked.CompareExchange(ref worst, now, seen) != seen) { }
            await Task.Yield();
            Interlocked.Add(ref inside, -weight);
        })));

        Assert.True(worst <= 4, $"slots in use at once: {worst}");
        Assert.Equal(4, gate.Free);
    }
}
