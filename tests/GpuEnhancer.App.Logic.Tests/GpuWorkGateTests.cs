using GpuEnhancer.App.Logic;
using Xunit;

namespace GpuEnhancer.App.Logic.Tests;

public sealed class GpuWorkGateTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    [Fact]
    public void TryBeginEdit_false_while_queue_runs()
    {
        var gate = new GpuWorkGate();
        gate.SetQueueRunning(true);

        Assert.False(gate.TryBeginEdit());
        Assert.False(gate.EditExporting);

        gate.SetQueueRunning(false);
        Assert.True(gate.TryBeginEdit());
        Assert.True(gate.EditExporting);
    }

    [Fact]
    public void TryBeginEdit_false_while_another_edit_exports()
    {
        var gate = new GpuWorkGate();

        Assert.True(gate.TryBeginEdit());
        Assert.False(gate.TryBeginEdit());
    }

    [Fact]
    public async Task Wait_completes_on_EndEdit()
    {
        var gate = new GpuWorkGate();
        Assert.True(gate.TryBeginEdit());

        Task wait = gate.WaitForEditIdleAsync(CancellationToken.None);
        Assert.False(wait.Wait(Short));

        gate.EndEdit();
        await wait.WaitAsync(Long);
        Assert.False(gate.EditExporting);
    }

    [Fact]
    public async Task Wait_completes_at_once_when_no_edit_exports()
    {
        var gate = new GpuWorkGate();

        await gate.WaitForEditIdleAsync(CancellationToken.None).WaitAsync(Long);
    }

    [Fact]
    public async Task Wait_honours_cancel()
    {
        var gate = new GpuWorkGate();
        Assert.True(gate.TryBeginEdit());
        using var cts = new CancellationTokenSource();

        Task wait = gate.WaitForEditIdleAsync(cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(Long));
        gate.EndEdit();
    }

    [Fact]
    public void Changed_raised_on_each_real_change_only()
    {
        var gate = new GpuWorkGate();
        int raised = 0;
        gate.Changed += (_, _) => raised++;

        gate.SetQueueRunning(true);
        gate.SetQueueRunning(true);
        Assert.Equal(1, raised);

        gate.SetQueueRunning(false);
        Assert.True(gate.TryBeginEdit());
        Assert.Equal(3, raised);

        gate.EndEdit();
        gate.EndEdit();
        Assert.Equal(4, raised);
    }
}
