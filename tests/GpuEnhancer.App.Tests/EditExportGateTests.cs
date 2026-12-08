using GpuEnhancer.App.Logic;
using GpuEnhancer.App.ViewModels;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The Enhance tab and the GPU gate of the Edit tab: while an edit export runs, the previews wait for it with a reason,
// the run of the queue says it is waiting, and a picture preview that waited is asked for again when the export ends.
public sealed class EditExportGateTests
{
    [Fact]
    public async Task Video_preview_is_blocked_with_a_reason_while_an_edit_export_runs()
    {
        var gate = new GpuWorkGate();
        var fake = Samples.NewFake();
        await using var queue = Harness.Create(fake, gate: gate);
        await queue.InitializeAsync();
        QueueItemViewModel clip = await Harness.AddAsync(queue, Samples.Clip);
        Assert.True(clip.GeneratePreviewCommand.CanExecute(null));

        Assert.True(gate.TryBeginEdit());

        Assert.False(clip.GeneratePreviewCommand.CanExecute(null));
        Assert.Equal(Localizer.GetFor(AppLanguage.Es, "Queue_EditExporting"), clip.PreviewBlockReason);

        gate.EndEdit();

        Assert.True(clip.GeneratePreviewCommand.CanExecute(null));
        Assert.Null(clip.PreviewBlockReason);
    }

    [Fact]
    public async Task Picture_preview_waits_for_the_export_and_starts_when_it_ends()
    {
        var gate = new GpuWorkGate();
        var fake = Samples.NewFake();
        await using var queue = Harness.Create(fake, gate: gate);
        await queue.InitializeAsync();
        Assert.True(gate.TryBeginEdit());

        // The picture is selected when it is added: its automatic preview is asked for, and it is blocked.
        await Harness.AddAsync(queue, Samples.Photo);
        await Task.Delay(100);
        Assert.Empty(fake.PreviewCalls);

        gate.EndEdit();

        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "la vista previa de la imagen tras la exportación");
    }

    [Fact]
    public async Task The_batch_text_says_it_waits_for_the_export_and_the_run_goes_on_after_it()
    {
        var gate = new GpuWorkGate();
        var fake = Samples.NewFake();
        await using var queue = Harness.Create(fake, gate: gate);
        await queue.InitializeAsync();
        await Harness.AddAsync(queue, Samples.Photo);
        Assert.True(gate.TryBeginEdit());

        queue.ProcessCommand.Execute(null);

        string waiting = Localizer.GetFor(AppLanguage.Es, "Queue_WaitingForEdit");
        await Wait.UntilAsync(() => queue.BatchProgressText == waiting, "el texto de espera");
        Assert.Empty(fake.ProcessCalls);

        gate.EndEdit();

        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "el proceso tras la exportación");
        Assert.NotEqual(waiting, queue.BatchProgressText);
    }
}
