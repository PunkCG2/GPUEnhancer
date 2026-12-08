namespace GpuEnhancer.App.Logic;

/// A gate with a fixed number of slots. An operation enters with a weight (the slots it takes) and waits until that
/// many are free. An operation that takes every slot runs alone. Entries are admitted one at a time, in the order
/// they asked: an operation waiting for several slots is never overtaken, so it cannot starve, and two operations
/// can never each hold part of what the other needs.
public sealed class WeightedGate : IDisposable
{
    private readonly SemaphoreSlim _admission = new(1, 1);
    private readonly SemaphoreSlim _slots;

    public WeightedGate(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        _slots = new SemaphoreSlim(capacity, capacity);
    }

    public int Capacity { get; }

    /// Slots free right now (for tests and diagnostics).
    public int Free => _slots.CurrentCount;

    /// Waits for weight slots (clamped to 1..Capacity) and takes them. Dispose the result to give them back.
    /// A cancellation while waiting takes nothing.
    public async Task<IDisposable> EnterAsync(int weight, CancellationToken cancel = default)
    {
        int wanted = Math.Clamp(weight, 1, Capacity);
        await _admission.WaitAsync(cancel).ConfigureAwait(false);
        int taken = 0;
        try
        {
            while (taken < wanted)
            {
                await _slots.WaitAsync(cancel).ConfigureAwait(false);
                taken++;
            }
        }
        catch
        {
            if (taken > 0) _slots.Release(taken);
            throw;
        }
        finally
        {
            _admission.Release();
        }
        return new Releaser(_slots, wanted);
    }

    /// Takes every slot: the operation runs alone.
    public Task<IDisposable> EnterAloneAsync(CancellationToken cancel = default) => EnterAsync(Capacity, cancel);

    public void Dispose()
    {
        _admission.Dispose();
        _slots.Dispose();
    }

    private sealed class Releaser(SemaphoreSlim slots, int count) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                slots.Release(count);
        }
    }
}
