using System.Collections.Concurrent;
using System.Collections.Specialized;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using GpuEnhancer.App.ViewModels;
using Xunit;

namespace GpuEnhancer.App.Tests;

// The queue: startup, rows, selection, "Aplicar a todos", batch folder and settings, the linear run, disposal.
public sealed class QueueViewModelTests
{
    private const string Batch = @"D:\out";

    // ---------- Startup ----------

    [Fact]
    public async Task Ready()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        Assert.True(queue.IsReady);
        Assert.Null(queue.StartupError);
        Assert.Contains("RTX 5070 Ti", queue.GpuStatusText);
    }

    [Fact]
    public async Task Startup_failure()
    {
        var fake = Samples.NewFake();
        fake.InitializeException = new ServiceException("El driver es demasiado antiguo.");
        await using var queue = Harness.Create(fake);

        await queue.InitializeAsync();

        Assert.Equal("El driver es demasiado antiguo.", queue.StartupError);
        Assert.False(queue.IsReady);
        Assert.False(queue.CanProcess);
    }

    // ---------- Rows ----------

    [Fact]
    public async Task Add_files()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        await queue.AddAsync(new[] { Samples.Photo, Samples.Clip, Samples.Jpeg });

        Assert.Equal(3, queue.Items.Count);
        Assert.Equal("foto.png", queue.Items[0].DisplayName);
        Assert.Equal("clip.mp4", queue.Items[1].DisplayName);
        Assert.Equal("foto.jpg", queue.Items[2].DisplayName);
        Assert.Same(queue.Items[0], queue.Selected);
        Assert.True(queue.HasItems);
        Assert.All(queue.Items, i => Assert.Equal(QueueItemState.Queued, i.State));
    }

    [Fact]
    public async Task Add_folder_expands()
    {
        var fake = Samples.NewFake();
        var shell = new FakeShell();
        shell.Folders[@"C:\x\carpeta"] = new[] { Samples.Photo, Samples.Jpeg };
        await using var queue = Harness.Create(fake, shell: shell);
        await queue.InitializeAsync();

        await queue.AddAsync(new[] { @"C:\x\carpeta" });

        Assert.Equal(2, queue.Items.Count);
        Assert.Equal(Samples.Jpeg, queue.Items[0].InputPath);
        Assert.Equal(Samples.Photo, queue.Items[1].InputPath);
    }

    [Fact]
    public async Task Add_refreshes_commands_after_probe()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        int raised = 0;
        queue.ProcessCommand.CanExecuteChanged += (_, _) => Interlocked.Increment(ref raised);

        await queue.AddAsync(new[] { Samples.Photo });

        // One notification before the probe (row added) and one after it (row Queued, Process enabled).
        Assert.True(Volatile.Read(ref raised) >= 2);
        Assert.True(queue.ProcessCommand.CanExecute(null));
    }

    [Fact]
    public async Task Add_unsupported()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        await queue.AddAsync(new[] { Samples.Text });

        Assert.Single(queue.Items);
        Assert.Equal(QueueItemState.Unsupported, queue.Items[0].State);
        Assert.NotNull(queue.Items[0].ErrorText);
        Assert.Equal(UiText.QueueNoneQueued, queue.CannotProcessReason);
        Assert.False(queue.ProcessCommand.CanExecute(null));
    }

    [Fact]
    public async Task Add_same_twice()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        await queue.AddAsync(new[] { Samples.Photo, Samples.Photo });

        Assert.Equal(2, queue.Items.Count);
        Assert.Equal(Samples.Photo, queue.Items[0].InputPath);
        Assert.Equal(Samples.Photo, queue.Items[1].InputPath);
    }

    [Fact]
    public async Task Select_clears_notice()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedFps = Pick.Fps(source, 60);
        var target = await Harness.AddAsync(queue, Samples.Clip60);
        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);
        Assert.True(target.AdjustedNotice);

        queue.Selected = target;

        Assert.False(target.AdjustedNotice);
    }

    [Fact]
    public async Task Remove_selected_moves()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Portrait });
        var portrait = queue.Items[2];

        queue.Selected = queue.Items[1];
        queue.RemoveSelectedCommand.Execute(null);

        Assert.Equal(2, queue.Items.Count);
        Assert.Same(portrait, queue.Selected);

        queue.RemoveSelectedCommand.Execute(null);

        Assert.Single(queue.Items);
        Assert.Same(queue.Items[0], queue.Selected);
    }

    [Fact]
    public async Task Queue_waits_while_edit_exports()
    {
        var fake = Samples.NewFake();
        var gate = new GpuWorkGate();
        await using var queue = Harness.Create(fake, gate: gate);
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Clip });
        Assert.True(gate.TryBeginEdit());

        queue.ProcessCommand.Execute(null);
        await Task.Delay(150);

        Assert.Empty(fake.ProcessCalls);
        Assert.True(gate.QueueRunning);

        gate.EndEdit();
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.False(gate.QueueRunning);
    }

    [Fact]
    public async Task Remove_processing_refused()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Clip });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        Assert.False(queue.RemoveSelectedCommand.CanExecute(null));
        queue.RemoveSelectedCommand.Execute(null);

        Assert.Single(queue.Items);
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Remove_finished()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso 1");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "proceso 2");
        fake.ProcessCalls[1].Fail(new ServiceException("Disco lleno."));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        await queue.AddAsync(new[] { Samples.Text, Samples.Portrait });

        queue.RemoveFinishedCommand.Execute(null);

        Assert.Single(queue.Items);
        Assert.Equal(Samples.Portrait, queue.Items[0].InputPath);
        Assert.Equal(QueueItemState.Queued, queue.Items[0].State);
    }

    [Fact]
    public async Task Items_go_through_captured_context()
    {
        var context = new QueueContext();
        var fake = Samples.NewFake();
        QueueViewModel queue;
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(), new FakeShell(),
                TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await using (queue)
        {
            var changes = new ConcurrentBag<bool>();
            ((INotifyCollectionChanged)queue.Items).CollectionChanged += (_, _) =>
                changes.Add(ReferenceEquals(SynchronizationContext.Current, context));

            await queue.AddAsync(new[] { Samples.Photo });
            Assert.Empty(changes);

            context.Pump();

            Assert.NotEmpty(changes);
            Assert.All(changes, onContext => Assert.True(onContext));
        }
    }

    [Fact]
    public async Task Command_changes_are_raised_on_the_captured_context()
    {
        var fake = Samples.NewFake();
        var context = new QueueContext();
        QueueViewModel queue;
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            queue = new QueueViewModel(fake, new FakeOutputPlanner(), new FakeSettingsStore(), new FakeShell(),
                TimeSpan.FromMilliseconds(10));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        await using (queue)
        {
            var onCapturedContext = new ConcurrentBag<bool>();
            queue.ProcessCommand.CanExecuteChanged += (_, _) =>
                onCapturedContext.Add(ReferenceEquals(SynchronizationContext.Current, context));

            await queue.InitializeAsync();
            context.Pump();

            Assert.NotEmpty(onCapturedContext);
            Assert.All(onCapturedContext, raisedOnContext => Assert.True(raisedOnContext,
                "CanExecuteChanged se publicó fuera del contexto de la interfaz."));
        }
    }

    // ---------- Aplicar a todos ----------

    [Fact]
    public async Task Apply_to_all_copies()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedScale = Pick.ScaleFactor(clip, 3);
        clip.SelectedQuality = Pick.Quality(clip, 2);
        clip.SelectedFps = Pick.Fps(clip, 60);
        var full = await Harness.AddAsync(queue, Samples.Full);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(3, full.SelectedScale.Value.Factor);
        Assert.Equal(2, full.SelectedQuality.Value);
        Assert.Equal(60, full.SelectedFps.Value);
        Assert.False(full.AdjustedNotice);
        Assert.Equal(2, photo.SelectedScale.Value.Factor);
        Assert.Equal(3, clip.SelectedScale.Value.Factor);
    }

    [Fact]
    public async Task Apply_adapts_fps()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedFps = Pick.Fps(source, 60);
        var target = await Harness.AddAsync(queue, Samples.Clip60);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Null(target.SelectedFps.Value);
        Assert.True(target.AdjustedNotice);
        Assert.True(target.IsValid);
    }

    [Fact]
    public async Task Apply_adapts_scale()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedScale = Pick.ScaleFactor(source, 4);
        var target = await Harness.AddAsync(queue, Samples.Huge);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(3, target.SelectedScale.Value.Factor);
        Assert.True(target.AdjustedNotice);
        Assert.True(target.IsValid);
    }

    [Fact]
    public async Task Apply_copies_generative_and_falls_back_to_vsr_when_too_large()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedMethod = Pick.Method(source, MethodChoice.Generative);
        var fits = await Harness.AddAsync(queue, Samples.Clip60);
        var big = await Harness.AddAsync(queue, Samples.Huge);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(MethodChoice.Generative, fits.SelectedMethod.Value);
        Assert.False(fits.AdjustedNotice);
        Assert.Equal(MethodChoice.Vsr, big.SelectedMethod.Value);
        Assert.True(big.AdjustedNotice);
        Assert.True(big.IsValid);
    }

    [Fact]
    public async Task Failed_job_with_generative_unusable_moves_row_to_vsr_and_disables_it()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var row = await Harness.AddAsync(queue, Samples.Clip);
        row.SelectedMethod = Pick.Method(row, MethodChoice.Generative);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        // The model cannot be opened now: the job fails and the status reports it.
        fake.GenerativeAvailable = false;
        fake.GenerativeReason = "El modelo generativo no se puede abrir: archivo dañado";
        fake.ProcessCalls[0].Fail(new ServiceException("El escalado generativo falló:"));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Equal(QueueItemState.Failed, row.State);
        Assert.Equal(MethodChoice.Vsr, row.SelectedMethod.Value);
        Assert.True(row.AdjustedNotice);
        var generative = Pick.Method(row, MethodChoice.Generative);
        Assert.False(generative.IsEnabled);
        Assert.Contains("archivo dañado", generative.DisabledReason);
        Assert.Equal(queue.Localizer.Format("Msg_GenerativeUnavailable", fake.GenerativeReason), generative.DisabledReason);
    }

    [Fact]
    public async Task Apply_adapts_no_upscale()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedFps = Pick.Fps(source, 60);
        source.SelectedScale = Pick.ScaleFactor(source, 1);
        source.CleanImage = false;
        var target = await Harness.AddAsync(queue, Samples.Clip60);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Null(target.SelectedFps.Value);
        Assert.Equal(ScaleKind.Factor, target.SelectedScale.Value.Kind);
        Assert.Equal(1, target.SelectedScale.Value.Factor);
        Assert.True(target.CleanImage);
        Assert.True(target.AdjustedNotice);
        Assert.True(target.IsValid);
    }

    [Fact]
    public async Task Apply_adapts_codec()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.Export.SelectedCodec = Pick.Codec(source, CodecChoice.H264);
        var target = await Harness.AddAsync(queue, Samples.Huge);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(CodecChoice.Hevc, target.Export.SelectedCodec.Value);
        Assert.True(target.AdjustedNotice);
        Assert.True(target.IsValid);
    }

    [Fact]
    public async Task Apply_keeps_edited_name()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedScale = Pick.ScaleFactor(source, 3);
        var target = await Harness.AddAsync(queue, Samples.Full);
        target.OutputName = "mi peli.mp4";

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal("mi peli.mp4", target.OutputName);
        Assert.True(target.OutputNameEdited);
        Assert.Equal(3, target.SelectedScale.Value.Factor);
    }

    [Fact]
    public async Task Apply_skips_done_items()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var done = await Harness.AddAsync(queue, Samples.Photo);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => done.State == QueueItemState.Done, "fila lista");
        var source = await Harness.AddAsync(queue, Samples.Jpeg);
        source.SelectedScale = Pick.ScaleFactor(source, 3);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(2, done.SelectedScale.Value.Factor);
        Assert.Equal(3, source.SelectedScale.Value.Factor);
    }

    [Fact]
    public async Task Apply_text()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        queue.Selected = clip;
        Assert.Equal(UiText.ApplyToAllVideos, queue.ApplyToAllText);
        queue.Selected = photo;
        Assert.Equal(UiText.ApplyToAllImages, queue.ApplyToAllText);
    }

    [Fact]
    public async Task Apply_refused_without_editable_selection()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        Assert.False(queue.ApplyToAllCommand.CanExecute(null));
        await queue.AddAsync(new[] { Samples.Text });
        queue.Selected = queue.Items[0];

        Assert.False(queue.ApplyToAllCommand.CanExecute(null));
    }

    // ---------- Batch folder and settings ----------

    [Fact]
    public async Task Batch_folder_default()
    {
        var fake = Samples.NewFake();
        var shell = new FakeShell();
        await using var queue = Harness.Create(fake, shell: shell);

        Assert.Equal(shell.DefaultBatchFolder, queue.BatchFolder);
        Assert.True(queue.OpenFolderWhenDone);
        Assert.Null(queue.BatchFolderError);
    }

    [Fact]
    public async Task Batch_folder_saved()
    {
        var fake = Samples.NewFake();
        var settings = new FakeSettingsStore();
        await using var queue = Harness.Create(fake, settings: settings);

        queue.BatchFolder = Batch;
        Assert.Equal(1, settings.SaveCount);
        Assert.Equal(Batch, settings.Current.BatchFolder);

        queue.OpenFolderWhenDone = false;
        Assert.Equal(2, settings.SaveCount);
        Assert.False(settings.Current.OpenFolderWhenDone);
    }

    [Fact]
    public async Task Batch_folder_loaded_from_settings()
    {
        var fake = Samples.NewFake();
        var settings = new FakeSettingsStore(new AppSettings(Batch, false));
        await using var queue = Harness.Create(fake, settings: settings);

        Assert.Equal(Batch, queue.BatchFolder);
        Assert.False(queue.OpenFolderWhenDone);
    }

    [Fact]
    public async Task Batch_folder_invalid()
    {
        var fake = Samples.NewFake();
        var planner = new FakeOutputPlanner("Carpeta no válida.");
        await using var queue = Harness.Create(fake, planner: planner);
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo });

        Assert.Equal("Carpeta no válida.", queue.BatchFolderError);
        Assert.False(queue.CanProcess);
        Assert.Equal("Carpeta no válida.", queue.CannotProcessReason);
    }

    [Fact]
    public async Task Cannot_process_reasons()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        Assert.Equal(UiText.QueueEmpty, queue.CannotProcessReason);
        Assert.False(queue.CanProcess);

        var photo = await Harness.AddAsync(queue, Samples.Photo);
        Assert.Null(queue.CannotProcessReason);
        Assert.True(queue.CanProcess);

        photo.SelectedScale = Pick.ScaleOf(photo, ScaleKind.Exact);
        photo.ExactWidthText = "abc";
        Assert.NotNull(queue.CannotProcessReason);
        Assert.Contains("foto.png", queue.CannotProcessReason);
        Assert.False(queue.CanProcess);

        photo.SelectedScale = Pick.ScaleFactor(photo, 2);
        Assert.Null(queue.CannotProcessReason);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        Assert.Equal(UiText.Busy, queue.CannotProcessReason);
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    // ---------- Run ----------

    [Fact]
    public async Task Process_request()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = @"C:\x\salida";
        var item = await Harness.AddAsync(queue, Samples.Photo);
        item.SelectedScale = Pick.ScaleFactor(item, 3);
        item.SelectedQuality = Pick.Quality(item, 2);
        item.SelectedFormat = Pick.Format(item, ImageFormatChoice.Jpg);
        item.ImageQuality = 80;

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[0].Request;
        Assert.Equal(3, request.Scale.Factor);
        Assert.Equal(2, request.Quality);
        Assert.Equal(ImageFormatChoice.Jpg, request.ImageFormat);
        Assert.Equal(80, request.Compression);
        Assert.Equal(@"C:\x\salida\Img\foto_3x.jpg", request.OutputPath);
        Assert.False(request.Overwrite);
        fake.ProcessCalls[0].Complete(new ProcessResult(request.OutputPath, 5760, 3240, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Process_request_video()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedFps = Pick.Fps(item, 60);
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;
        item.Export.SelectedCodec = Pick.Codec(item, CodecChoice.H264);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[0].Request;
        Assert.Equal(ScaleKind.None, request.Scale.Kind);
        Assert.Equal(60, request.TargetFps);
        Assert.Equal(CodecChoice.H264, request.Codec);
        Assert.StartsWith(@"C:\Usuario\Videos\GPU Enhancer\Video\", request.OutputPath);
        fake.ProcessCalls[0].Complete(new ProcessResult(request.OutputPath, 1280, 720, TimeSpan.Zero, 10, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Process_request_1x_ticked_runs_vsr()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedFps = Pick.Fps(item, 60);
        item.SelectedScale = Pick.ScaleFactor(item, 1);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[0].Request;
        Assert.Equal(ScaleKind.Factor, request.Scale.Kind);
        Assert.Equal(1, request.Scale.Factor);
        fake.ProcessCalls[0].Complete(new ProcessResult(request.OutputPath, 1280, 720, TimeSpan.Zero, 10, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Process_request_1x_unticked_without_fps_is_blocked()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;

        Assert.False(item.IsValid);
        Assert.False(queue.CanProcess);
    }

    [Fact]
    public async Task Process_request_unticked_then_2x_runs_2x()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        item.SelectedFps = Pick.Fps(item, 60);
        item.SelectedScale = Pick.ScaleFactor(item, 1);
        item.CleanImage = false;
        item.SelectedScale = Pick.ScaleFactor(item, 2);

        Assert.True(item.CleanImage);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[0].Request;
        Assert.Equal(ScaleKind.Factor, request.Scale.Kind);
        Assert.Equal(2, request.Scale.Factor);
        fake.ProcessCalls[0].Complete(new ProcessResult(request.OutputPath, 2560, 1440, TimeSpan.Zero, 10, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Apply_copies_clean_image()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var source = await Harness.AddAsync(queue, Samples.Clip);
        source.SelectedFps = Pick.Fps(source, 60);
        source.SelectedScale = Pick.ScaleFactor(source, 1);
        source.CleanImage = false;
        var target = await Harness.AddAsync(queue, Samples.Short);
        target.SelectedScale = Pick.ScaleFactor(target, 1);
        Assert.True(target.CleanImage);

        queue.Selected = source;
        queue.ApplyToAllCommand.Execute(null);

        Assert.False(target.CleanImage);
        Assert.Equal(1, target.SelectedScale.Value.Factor);
        Assert.True(target.IsValid);
    }

    [Fact]
    public async Task Process_progress()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Report(1240, 2880, 87.5);

        Assert.Equal(1240.0 / 2880.0, item.ProgressFraction, 4);
        Assert.Equal("Procesando 43 %", item.StateText);
        Assert.Contains("quedan 00:18", queue.BatchProgressText);
        fake.ProcessCalls[0].Complete(new ProcessResult(item.OutputName, 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Process_done()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Equal(QueueItemState.Done, item.State);
        Assert.Equal("Listo", item.StateText);
        Assert.Equal(@"C:\x\out\Video\clip_2x.mp4", item.ResultPath);
        Assert.Equal("Lote terminado: 1 listos, 0 con error", queue.MessageText);
        Assert.False(queue.MessageIsError);
        Assert.Equal(0, item.ProgressFraction);
        Assert.Equal(0, queue.BatchProgressFraction);
    }

    [Fact]
    public async Task Process_notices()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0,
            ["Audio recodificado a AAC."]));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Contains("Audio recodificado a AAC.", item.Notices);
    }

    [Fact]
    public async Task Process_repeat_warning()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 100, 11, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Contains(item.Notices, n => n.Contains("fluidez", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Process_failure()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        fake.ProcessCalls[0].Fail(new ServiceException("Disco lleno."));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Equal(QueueItemState.Failed, item.State);
        Assert.Equal("Disco lleno.", item.ErrorText);
        Assert.Equal("Error", item.StateText);
        Assert.True(queue.MessageIsError);
        Assert.Equal("Lote terminado: 0 listos, 1 con error", queue.MessageText);
    }

    [Fact]
    public async Task Process_cancel()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var item = await Harness.AddAsync(queue, Samples.Clip);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        queue.CancelCommand.Execute(null);

        Assert.True(fake.ProcessCalls[0].Token.IsCancellationRequested);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal(QueueItemState.Cancelled, item.State);
        Assert.Equal("Lote terminado: 0 listos, 0 con error, 1 cancelados", queue.MessageText);
        Assert.Equal(0, item.ProgressFraction);
    }

    [Fact]
    public async Task Run_order_and_paths()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = Batch;
        await queue.AddAsync(new[] { Samples.Photo, Samples.Clip });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "primer archivo");
        Assert.Equal(@"D:\out\Img\foto_2x.png", fake.ProcessCalls[0].Request.OutputPath);
        fake.ProcessCalls[0].Complete(new ProcessResult(@"D:\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));

        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "segundo archivo");
        Assert.Equal(@"D:\out\Video\clip_2x.mp4", fake.ProcessCalls[1].Request.OutputPath);
        fake.ProcessCalls[1].Complete(new ProcessResult(@"D:\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Run_unique_names()
    {
        var fake = Samples.NewFake();
        fake.Files[@"C:\x\a\foto.jpg"] = Samples.Image(@"C:\x\a\foto.jpg", 1920, 1080, "JPG");
        fake.Files[@"C:\x\b\foto.jpg"] = Samples.Image(@"C:\x\b\foto.jpg", 1920, 1080, "JPG");
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = Batch;
        await queue.AddAsync(new[] { @"C:\x\a\foto.jpg", @"C:\x\b\foto.jpg" });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "primer archivo");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"D:\out\Img\foto_2x.jpg", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "segundo archivo");

        Assert.Equal(@"D:\out\Img\foto_2x.jpg", fake.ProcessCalls[0].Request.OutputPath);
        Assert.Equal(@"D:\out\Img\foto_2x (2).jpg", fake.ProcessCalls[1].Request.OutputPath);
        fake.ProcessCalls[1].Complete(new ProcessResult(fake.ProcessCalls[1].Request.OutputPath, 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Run_existing_on_disk()
    {
        var fake = Samples.NewFake();
        var planner = new FakeOutputPlanner();
        planner.AddExisting(@"D:\out\Video\clip_2x.mp4");
        await using var queue = Harness.Create(fake, planner: planner);
        await queue.InitializeAsync();
        queue.BatchFolder = Batch;
        await queue.AddAsync(new[] { Samples.Clip });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        Assert.Equal(@"D:\out\Video\clip_2x (2).mp4", fake.ProcessCalls[0].Request.OutputPath);
        fake.ProcessCalls[0].Complete(new ProcessResult(fake.ProcessCalls[0].Request.OutputPath, 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Run_never_input()
    {
        var fake = Samples.NewFake();
        string inputInOutput = @"C:\x\out\Img\foto_2x.png";
        fake.Files[inputInOutput] = Samples.Image(inputInOutput, 1920, 1080, "PNG");
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = @"C:\x\out";
        await queue.AddAsync(new[] { Samples.Photo, inputInOutput });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        Assert.Equal(@"C:\x\out\Img\foto_2x (2).png", fake.ProcessCalls[0].Request.OutputPath);
        Assert.NotEqual(inputInOutput, fake.ProcessCalls[0].Request.OutputPath);
        fake.ProcessCalls[0].Complete(new ProcessResult(fake.ProcessCalls[0].Request.OutputPath, 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "segundo archivo");
        fake.ProcessCalls[1].Complete(new ProcessResult(fake.ProcessCalls[1].Request.OutputPath, 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Run_failure_continues()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Clip });
        queue.ProcessCommand.Execute(null);

        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "uno");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\a.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos");
        fake.ProcessCalls[1].Fail(new ServiceException("Disco lleno."));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "tres");
        fake.ProcessCalls[2].Complete(new ProcessResult(@"C:\x\out\Video\c.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Equal(QueueItemState.Done, queue.Items[0].State);
        Assert.Equal(QueueItemState.Failed, queue.Items[1].State);
        Assert.Equal(QueueItemState.Done, queue.Items[2].State);
        Assert.Equal("Lote terminado: 2 listos, 1 con error", queue.MessageText);
        Assert.True(queue.MessageIsError);
    }

    [Fact]
    public async Task Run_batch_progress()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Portrait, Samples.Wide });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "uno");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\a.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos");

        fake.ProcessCalls[1].Report(50, 100, 10);

        Assert.Equal(0.375, queue.BatchProgressFraction, 3);
        Assert.StartsWith("Archivo 2 de 4", queue.BatchProgressText);
        fake.ProcessCalls[1].Fail(new ServiceException("Fallo de prueba."));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "tres");
        fake.ProcessCalls[2].Complete(new ProcessResult(@"C:\x\out\Img\c.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 4, "cuatro");
        fake.ProcessCalls[3].Complete(new ProcessResult(@"C:\x\out\Img\d.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Run_cancel()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg, Samples.Portrait });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "uno");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\a.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos");

        queue.CancelCommand.Execute(null);

        Assert.True(fake.ProcessCalls[1].Token.IsCancellationRequested);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal(QueueItemState.Done, queue.Items[0].State);
        Assert.Equal(QueueItemState.Cancelled, queue.Items[1].State);
        Assert.Equal(QueueItemState.Queued, queue.Items[2].State);
        Assert.Equal("Lote terminado: 1 listos, 0 con error, 1 cancelados", queue.MessageText);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "reanudar con el pendiente");
        Assert.Equal(Samples.Portrait, fake.ProcessCalls[2].Request.Media.Path);
        fake.ProcessCalls[2].Complete(new ProcessResult(@"C:\x\out\Img\e.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del segundo lote");
        Assert.Equal(QueueItemState.Done, queue.Items[2].State);
    }

    [Fact]
    public async Task Run_opens_folder()
    {
        var fake = Samples.NewFake();
        var shell = new FakeShell();
        await using var queue = Harness.Create(fake, shell: shell);
        await queue.InitializeAsync();
        queue.BatchFolder = Batch;
        await queue.AddAsync(new[] { Samples.Photo });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"D:\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Equal(new[] { Batch }, shell.OpenedFolders);
    }

    [Fact]
    public async Task Run_no_open_when_off()
    {
        var fake = Samples.NewFake();
        var shell = new FakeShell();
        await using var queue = Harness.Create(fake, shell: shell);
        await queue.InitializeAsync();
        queue.OpenFolderWhenDone = false;
        await queue.AddAsync(new[] { Samples.Photo });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"D:\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Empty(shell.OpenedFolders);
    }

    [Fact]
    public async Task Run_no_open_when_all_failed()
    {
        var fake = Samples.NewFake();
        var shell = new FakeShell();
        await using var queue = Harness.Create(fake, shell: shell);
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        fake.ProcessCalls[0].Fail(new ServiceException("Disco lleno."));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Empty(shell.OpenedFolders);
    }

    [Fact]
    public async Task Run_no_open_when_cancelled()
    {
        var fake = Samples.NewFake();
        var shell = new FakeShell();
        await using var queue = Harness.Create(fake, shell: shell);
        await queue.InitializeAsync();
        await queue.AddAsync(new[] { Samples.Photo, Samples.Jpeg });

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "uno");
        fake.ProcessCalls[0].Complete(new ProcessResult(@"D:\out\Img\a.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "dos");
        queue.CancelCommand.Execute(null);
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Empty(shell.OpenedFolders);
    }

    [Fact]
    public async Task Run_blocks_edits_and_accepts_additions()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var running = await Harness.AddAsync(queue, Samples.Clip);
        var waiting = await Harness.AddAsync(queue, Samples.Photo);
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        Assert.False(running.IsEditable);
        Assert.True(waiting.IsEditable);
        Assert.False(queue.CanProcess);
        Assert.Equal(UiText.Busy, queue.CannotProcessReason);

        await queue.AddAsync(new[] { Samples.Jpeg });
        Assert.Equal(3, queue.Items.Count);
        Assert.Equal(QueueItemState.Queued, queue.Items[2].State);

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Video\clip_2x.mp4", 2560, 1440, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 2, "segundo");
        fake.ProcessCalls[1].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 3, "tercero, añadido durante el lote");
        fake.ProcessCalls[2].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x (2).jpg", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        Assert.Equal("Lote terminado: 3 listos, 0 con error", queue.MessageText);
    }

    // A file given on the command line is added while the GPU is still being detected: its preview was blocked
    // and nothing started it once the detection ended.
    [Fact]
    public async Task Image_added_before_startup_gets_its_preview_when_startup_ends()
    {
        var fake = Samples.NewFake();
        await using var queue = Harness.Create(fake);
        await queue.AddAsync(new[] { Samples.Photo });
        await Task.Delay(100);
        Assert.Empty(fake.PreviewCalls);

        await queue.InitializeAsync();

        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa tras el arranque");
    }

    [Fact]
    public async Task Run_remembers_its_batch_folder_first_and_saves_it()
    {
        var fake = Samples.NewFake();
        var settings = new FakeSettingsStore(new AppSettings(Batch, false, null, [@"D:\antes", Batch + @"\"]));
        await using var queue = Harness.Create(fake, settings: settings);
        await queue.InitializeAsync();
        Assert.Equal(new[] { @"D:\antes", Batch + @"\" }, queue.RecentBatchFolders);

        await queue.AddAsync(new[] { Samples.Photo });
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        // The folder of the run goes first; its older spelling with a trailing separator is not kept twice.
        Assert.Equal(new[] { Batch, @"D:\antes" }, queue.RecentBatchFolders);
        Assert.Equal(new[] { Batch, @"D:\antes" }, settings.Current.RecentBatchFolders);

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Remove_all_empties_the_queue_but_keeps_the_row_in_progress()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        Assert.False(queue.RemoveAllCommand.CanExecute(null));

        await queue.AddAsync(new[] { Samples.Photo, Samples.Clip, Samples.Photo });
        Assert.True(queue.RemoveAllCommand.CanExecute(null));
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        queue.RemoveAllCommand.Execute(null);

        QueueItemViewModel left = Assert.Single(queue.Items);
        Assert.Equal(QueueItemState.Processing, left.State);
        Assert.False(queue.RemoveAllCommand.CanExecute(null));

        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
        queue.RemoveAllCommand.Execute(null);
        Assert.Empty(queue.Items);
    }

    [Fact]
    public async Task Header_names_the_card_without_the_maker()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);

        Assert.DoesNotContain("NVIDIA", queue.GpuStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VSR", queue.GpuStatusText);
    }

    [Fact]
    public async Task Languages_have_two_letter_names_and_options_explain_themselves()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        Assert.Equal(new[] { "ES", "EN", "PT" }, queue.Languages.Select(l => l.ShortName));

        QueueItemViewModel item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.All(item.QualityOptions, option => Assert.False(string.IsNullOrWhiteSpace(option.Tip)));
        Assert.Equal(4, item.QualityOptions.Select(option => option.Tip).Distinct().Count());
        Assert.All(item.Export.CodecOptions, option => Assert.False(string.IsNullOrWhiteSpace(option.Tip)));
        Assert.Contains("8192", Pick.Codec(item, CodecChoice.Hevc).Tip);
        Assert.Contains("4096", Pick.Codec(item, CodecChoice.H264).Tip);
    }

    [Fact]
    public async Task Group_tooltips_explain_every_choice_not_only_the_selected_one()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        QueueItemViewModel item = await Harness.AddAsync(queue, Samples.Clip);

        Assert.All(item.QualityOptions, option => Assert.Contains(option.Tip!, item.QualityTip));
        Assert.All(item.Export.CodecOptions, option => Assert.Contains(option.Tip!, item.Export.CodecTip));

        // Both methods are explained on either button, whichever is selected.
        Assert.Contains("RTX VSR:", item.MethodTip);
        Assert.Contains("2048", item.MethodTip);
        Assert.All(item.MethodOptions, option => Assert.Equal(item.MethodTip, option.Tip));

        // The tooltip does not depend on the selection.
        string before = item.QualityTip;
        item.SelectedQuality = item.QualityOptions[0];
        Assert.Equal(before, item.QualityTip);
    }

    [Fact]
    public async Task State_icon_follows_the_state()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        QueueItemViewModel item = await Harness.AddAsync(queue, Samples.Photo);
        string queued = item.StateGlyph;

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");
        string processing = item.StateGlyph;
        fake.ProcessCalls[0].Complete(new ProcessResult(@"C:\x\out\Img\foto_2x.png", 3840, 2160, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");

        Assert.Equal(3, new[] { queued, processing, item.StateGlyph }.Distinct().Count());
    }

    [Fact]
    public async Task Dispose_cancels()
    {
        var fake = Samples.NewFake();
        var queue = await Harness.ReadyAsync(fake);
        await queue.AddAsync(new[] { Samples.Photo });
        await Wait.UntilAsync(() => fake.PreviewCalls.Count == 1, "vista previa");
        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var dispose = queue.DisposeAsync().AsTask();
        var finished = await Task.WhenAny(dispose, Task.Delay(Wait.Limit));

        Assert.Same(dispose, finished);
        Assert.True(fake.ProcessCalls[0].Token.IsCancellationRequested);
        Assert.True(fake.PreviewCalls[0].Token.IsCancellationRequested);
        Assert.Equal(1, fake.DisposeCount);
    }

    // ---------- Export options: AV1 flag, request, copy ----------

    [Fact]
    public async Task Av1_is_listed_only_when_the_service_offers_it()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);

        Assert.Equal(new[] { CodecChoice.Hevc, CodecChoice.H264 }, clip.Export.CodecOptions.Select(o => o.Value));

        fake.Av1 = true;
        await queue.InitializeAsync();

        Assert.Contains(clip.Export.CodecOptions, o => o.Value == CodecChoice.Av1);
        var added = await Harness.AddAsync(queue, Samples.Full);
        Assert.Equal(new[] { CodecChoice.Hevc, CodecChoice.H264, CodecChoice.Av1 },
            added.Export.CodecOptions.Select(o => o.Value));
        Assert.Equal(new[] { CodecChoice.Hevc, CodecChoice.H264, CodecChoice.Av1 },
            clip.Export.CodecOptions.Select(o => o.Value));
    }

    [Fact]
    public async Task Row_on_av1_returns_to_hevc_when_av1_goes_away()
    {
        var fake = Samples.NewFake();
        fake.Av1 = true;
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.Export.SelectedCodec = Pick.Codec(clip, CodecChoice.Av1);
        Assert.Equal(CodecChoice.Av1, clip.Export.SelectedCodec.Value);

        fake.Av1 = false;
        await queue.InitializeAsync();

        Assert.Equal(CodecChoice.Hevc, clip.Export.SelectedCodec.Value);
        Assert.DoesNotContain(clip.Export.CodecOptions, o => o.Value == CodecChoice.Av1);
    }

    [Fact]
    public async Task Request_carries_the_export_options()
    {
        var fake = Samples.NewFake();
        fake.Av1 = true;
        await using var queue = await Harness.ReadyAsync(fake);
        queue.BatchFolder = @"C:\x\salida";
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.Export.SelectedCodec = Pick.Codec(clip, CodecChoice.Av1);
        clip.Export.EncodeQuality = 50;
        clip.Export.SelectedAudio = clip.Export.AudioOptions.Single(o => o.Value == AudioChoice.Aac);
        clip.Export.SelectedAudioBitrate = clip.Export.AudioBitrateOptions.Single(o => o.Value == 128);

        queue.ProcessCommand.Execute(null);
        await Wait.UntilAsync(() => fake.ProcessCalls.Count == 1, "proceso");

        var request = fake.ProcessCalls[^1].Request;
        Assert.Equal(CodecChoice.Av1, request.Codec);
        Assert.Equal(50, request.EncodeQuality);
        Assert.Equal(AudioChoice.Aac, request.Audio);
        Assert.Equal(128, request.AudioBitrateKbps);
        Assert.False(request.Lossless);
        fake.ProcessCalls[^1].Complete(new ProcessResult(request.OutputPath, 1280, 720, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !queue.IsBusy, "fin del lote");
    }

    [Fact]
    public async Task Copy_settings_carries_export_options_and_adapts_av1()
    {
        var fake = Samples.NewFake();
        fake.Av1 = true;
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.Export.SelectedCodec = Pick.Codec(clip, CodecChoice.Av1);
        clip.Export.EncodeQuality = 50;
        clip.Export.SelectedAudio = clip.Export.AudioOptions.Single(o => o.Value == AudioChoice.None);
        var target = await Harness.AddAsync(queue, Samples.Clip60);
        var photo = await Harness.AddAsync(queue, Samples.Photo);
        photo.SelectedFormat = Pick.Format(photo, ImageFormatChoice.WebP);
        photo.Lossless = true;
        photo.ImageQuality = 70;
        var jpeg = await Harness.AddAsync(queue, Samples.Jpeg);

        queue.Selected = clip;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(CodecChoice.Av1, target.Export.SelectedCodec.Value);
        Assert.Equal(50, target.Export.EncodeQuality);
        Assert.Equal(AudioChoice.None, target.Export.SelectedAudio.Value);
        Assert.False(target.AdjustedNotice);

        queue.Selected = photo;
        queue.ApplyToAllCommand.Execute(null);

        Assert.True(jpeg.Lossless);
        Assert.Equal(70, jpeg.ImageQuality);
        Assert.Equal(ImageFormatChoice.WebP, jpeg.SelectedFormat.Value);
    }

    [Fact]
    public async Task Copy_settings_carries_mixed_and_adapts_where_it_is_not_allowed()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.SelectedMethod = Pick.Method(clip, MethodChoice.Mixed);
        clip.MixIntensity = 30;
        var allowed = await Harness.AddAsync(queue, Samples.Clip60);
        var huge = await Harness.AddAsync(queue, Samples.Huge); // 5000 x 3000: generative (and so mixed) refused

        queue.Selected = clip;
        queue.ApplyToAllCommand.Execute(null);

        Assert.Equal(MethodChoice.Mixed, allowed.SelectedMethod.Value);
        Assert.Equal(30, allowed.MixIntensity);
        Assert.False(allowed.AdjustedNotice);

        Assert.Equal(MethodChoice.Vsr, huge.SelectedMethod.Value);
        Assert.Equal(30, huge.MixIntensity);
        Assert.True(huge.AdjustedNotice);
    }

    [Fact]
    public async Task Copy_settings_carries_hdr_and_adapts_where_it_is_not_offered()
    {
        var fake = Samples.NewFake();
        await using var queue = await Harness.ReadyAsync(fake);
        var clip = await Harness.AddAsync(queue, Samples.Clip);
        clip.Hdr = true;
        clip.HdrContrast = 120;
        clip.HdrSaturation = 90;
        clip.HdrMiddleGray = 30;
        clip.HdrMaxNits = 1500;
        var target = await Harness.AddAsync(queue, Samples.Clip60);
        var photo = await Harness.AddAsync(queue, Samples.Photo);

        queue.Selected = clip;
        queue.ApplyToAllCommand.Execute(null);

        // Offered: the copy is ticked with its settings, and nothing had to be adapted.
        Assert.True(target.Hdr);
        Assert.Equal(120, target.HdrContrast);
        Assert.Equal(90, target.HdrSaturation);
        Assert.Equal(30, target.HdrMiddleGray);
        Assert.Equal(1500, target.HdrMaxNits);
        Assert.False(target.AdjustedNotice);
        // Pictures have no HDR: "Aplicar a todos" of a video does not reach them.
        Assert.False(photo.Hdr);

        // Not offered any more: the service stops offering HDR, so the rows lose the tick and nothing is copied.
        fake.Startup = fake.Startup with { HdrAvailable = false, HdrReason = "Falta nvngx_truehdr.dll." };
        await queue.InitializeAsync();
        Assert.False(clip.Hdr);
        Assert.False(target.Hdr);

        var late = await Harness.AddAsync(queue, Samples.Short);
        queue.Selected = clip;
        queue.ApplyToAllCommand.Execute(null);
        Assert.False(late.Hdr);
        Assert.False(late.IsHdrEnabled);
    }
}
