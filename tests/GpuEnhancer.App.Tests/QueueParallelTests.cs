using GpuEnhancer.App.Services;
using GpuEnhancer.App.ViewModels;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The run with several pictures at once (IEnhancerService.MaxParallelImages above 1). A video always runs alone.
public sealed class QueueParallelTests
{
    private static readonly ProcessResult Done = new(@"C:\x\out\salida", 3840, 2160, TimeSpan.Zero, 0, 0, []);

    private static async Task<(FakeEnhancerService Fake, QueueViewModel Queue)> ReadyAsync(int room)
    {
        FakeEnhancerService fake = Samples.NewFake();
        fake.MaxParallelImages = room;
        return (fake, await Harness.ReadyAsync(fake));
    }

    // Leaves time for a call that must not happen to happen, then checks the count.
    private static async Task AssertStaysAtAsync(FakeEnhancerService fake, int calls)
    {
        await Task.Delay(150);
        Assert.Equal(calls, fake.ProcessCalls.Count);
    }

    [Fact]
    public async Task Pictures_start_together_up_to_the_room_and_the_next_one_takes_a_freed_place()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 3);
        await using var _ = queue;
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.AlphaPhoto, Samples.Portrait });

        queue.ProcessCommand.Execute(null);

        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "tres a la vez");
        await AssertStaysAtAsync(fake, 3);
        Assert.Equal(3, queue.Items.Count(i => i.State == QueueItemState.Processing));
        Assert.Equal(QueueItemState.Queued, queue.Items[3].State);
        // Started in row order.
        Assert.Equal(new[] { Samples.Photo, Samples.Jpeg, Samples.AlphaPhoto },
            fake.ProcessCalls.Take(3).Select(c => c.Request.Media.Path));

        fake.ProcessCalls[1].Complete(Done);

        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 4, "la cuarta ocupa el hueco");
        Assert.Equal(Samples.Portrait, fake.ProcessCalls[3].Request.Media.Path);
        Assert.Equal(QueueItemState.Done, queue.Items[1].State);

        foreach (FakeEnhancerService.ProcessCall call in fake.ProcessCalls) call.Complete(Done);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.All(queue.Items, i => Assert.Equal(QueueItemState.Done, i.State));
        Assert.Equal("Lote terminado: 4 listos, 0 con error", queue.MessageText);
    }

    [Fact]
    public async Task A_video_waits_for_the_pictures_and_runs_alone()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 4);
        await using var _ = queue;
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Clip, Samples.Portrait });

        queue.ProcessCommand.Execute(null);

        // The two pictures before the video; neither the video nor the picture after it.
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos imágenes");
        await AssertStaysAtAsync(fake, 2);

        fake.ProcessCalls[0].Complete(Done);
        await AssertStaysAtAsync(fake, 2);   // one picture still runs: the video keeps waiting

        fake.ProcessCalls[1].Complete(Done);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "el video");
        Assert.Equal(Samples.Clip, fake.ProcessCalls[2].Request.Media.Path);
        await AssertStaysAtAsync(fake, 3);   // the last picture waits for the video

        fake.ProcessCalls[2].Complete(Done);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 4, "la última imagen");
        Assert.Equal(Samples.Portrait, fake.ProcessCalls[3].Request.Media.Path);

        fake.ProcessCalls[3].Complete(Done);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal("Lote terminado: 4 listos, 0 con error", queue.MessageText);
    }

    [Fact]
    public async Task Cancel_stops_every_picture_in_progress_and_starts_no_other()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 2);
        await using var _ = queue;
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Portrait });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos a la vez");

        queue.CancelCommand.Execute(null);

        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal(2, fake.ProcessCalls.Count);
        Assert.All(fake.ProcessCalls, c => Assert.True(c.Token.IsCancellationRequested));
        Assert.Equal(QueueItemState.Cancelled, queue.Items[0].State);
        Assert.Equal(QueueItemState.Cancelled, queue.Items[1].State);
        Assert.Equal(QueueItemState.Queued, queue.Items[2].State);
        Assert.Equal("Lote terminado: 0 listos, 0 con error, 2 cancelados", queue.MessageText);
    }

    [Fact]
    public async Task A_failing_picture_does_not_stop_the_others()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 3);
        await using var _ = queue;
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Portrait });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "tres a la vez");

        fake.ProcessCalls[1].Fail(new ServiceException("Disco lleno."));
        fake.ProcessCalls[2].Complete(Done);
        fake.ProcessCalls[0].Complete(Done);

        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal(QueueItemState.Done, queue.Items[0].State);
        Assert.Equal(QueueItemState.Failed, queue.Items[1].State);
        Assert.Equal("Disco lleno.", queue.Items[1].ErrorText);
        Assert.Equal(QueueItemState.Done, queue.Items[2].State);
        Assert.Equal("Lote terminado: 2 listos, 1 con error", queue.MessageText);
    }

    [Fact]
    public async Task Output_names_follow_row_order_and_never_collide()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 3);
        await using var _ = queue;
        queue.BatchFolder = @"D:\out";
        await queue.AddAsync(new[] { Samples.Photo, Samples.AlphaPhoto, Samples.Portrait });
        // Two rows ask for the same name: the second one gets another.
        queue.Items[1].OutputName = queue.Items[0].OutputName;

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "tres a la vez");

        string[] outputs = fake.ProcessCalls.Select(c => c.Request.OutputPath).ToArray();
        Assert.Equal(@"D:\out\Img\foto_2x.png", outputs[0]);
        Assert.Equal(3, outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        foreach (FakeEnhancerService.ProcessCall call in fake.ProcessCalls) call.Complete(Done);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Batch_progress_counts_the_pictures_in_progress()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 2);
        await using var _ = queue;
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Portrait, Samples.AlphaPhoto });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos a la vez");

        // Two in progress, none finished, four in the run.
        Assert.StartsWith("Archivo 2 de 4", queue.BatchProgressText);
        Assert.Equal(0, queue.BatchProgressFraction);

        fake.ProcessCalls[0].Complete(Done);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "la tercera");

        Assert.StartsWith("Archivo 3 de 4", queue.BatchProgressText);
        Assert.Equal(0.25, queue.BatchProgressFraction, 3);

        foreach (FakeEnhancerService.ProcessCall call in fake.ProcessCalls) call.Complete(Done);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 4, "la cuarta");
        fake.ProcessCalls[3].Complete(Done);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task A_picture_added_during_the_run_is_processed_too()
    {
        (FakeEnhancerService fake, QueueViewModel queue) = await ReadyAsync(room: 2);
        await using var _ = queue;
        await queue.AddAsync(new[] { Samples.Photo });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "la primera");

        await queue.AddAsync(new[] { Samples.Portrait });

        // There is room: it starts while the first one still runs.
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "la añadida");
        foreach (FakeEnhancerService.ProcessCall call in fake.ProcessCalls) call.Complete(Done);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal("Lote terminado: 2 listos, 0 con error", queue.MessageText);
    }
}
