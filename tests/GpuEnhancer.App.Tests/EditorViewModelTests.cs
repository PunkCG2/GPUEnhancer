using System.ComponentModel;
using GpuEnhancer.App.Logic;
using GpuEnhancer.App.Services;
using GpuEnhancer.App.ViewModels;
using Xunit;

namespace GpuEnhancer.App.Tests;

// Rules of the Edit tab: opening, trim and slow sections, crop, volume, export and its blocks.
public sealed class EditorViewModelTests
{
    private static readonly Localizer Es = new(AppLanguage.Es);

    private const string Frame = @"C:\x\frame.png";

    private sealed class Harness
    {
        public required FakeEnhancerService Fake { get; init; }
        public EditorViewModel Editor { get; set; } = null!;
        public required List<string> Asked { get; init; }
        public bool Confirm { get; set; } = true;
        public List<(string Path, TimeSpan At)> FrameCalls { get; } = new();
        public List<string> Opened { get; } = new();
        public List<bool> OpenWhenDoneSet { get; } = new();
        public bool OpenWhenDone { get; set; }
        public Exception? OpenError { get; set; }
        public bool Av1 { get; set; }
    }

    // Built without a SynchronizationContext, so the view model captures none.
    private static Harness Create(FakeEnhancerService? fake = null, GpuWorkGate? gate = null,
        bool av1 = false, TimeSpan? frameDebounce = null, Localizer? localizer = null,
        Func<string, TimeSpan, CancellationToken, Task<string>>? frameAt = null)
    {
        fake ??= Samples.NewFake();
        var asked = new List<string>();
        var harness = new Harness { Fake = fake, Asked = asked, Editor = null!, Av1 = av1 };
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            harness.Editor = new EditorViewModel(fake, gate ?? new GpuWorkGate(), localizer ?? Es,
                () => harness.Av1,
                frameAt ?? ((path, at, _) =>
                {
                    harness.FrameCalls.Add((path, at));
                    return Task.FromResult(Frame);
                }),
                message =>
                {
                    asked.Add(message);
                    return harness.Confirm;
                },
                frameDebounce ?? TimeSpan.FromMilliseconds(10),
                folder =>
                {
                    harness.Opened.Add(folder);
                    if (harness.OpenError is { } error)
                    {
                        throw error;
                    }
                },
                () => harness.OpenWhenDone,
                value =>
                {
                    harness.OpenWhenDoneSet.Add(value);
                    harness.OpenWhenDone = value;
                });
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        return harness;
    }

    private static MediaInfo SilentVideo(string path) =>
        new(MediaKind.Video, path, 1280, 720, 10_000_000, "H.264", false, 30, false,
            TimeSpan.FromSeconds(60), 1800, null);

    private static void SeekTo(EditorViewModel editor, double seconds) => editor.CursorSeconds = seconds;

    private static void MarkRange(EditorViewModel editor, double from, double to)
    {
        SeekTo(editor, from);
        editor.MarkInCommand.Execute(null);
        SeekTo(editor, to);
        editor.MarkOutCommand.Execute(null);
    }

    // ---------- Opening ----------

    [Fact]
    public async Task Open_image_refused()
    {
        var h = Create();

        await h.Editor.OpenAsync([Samples.Photo]);

        Assert.Null(h.Editor.Media);
        Assert.Equal(Es["Edit_VideosOnly"], h.Editor.NoticeText);
    }

    [Fact]
    public async Task Open_several_refused()
    {
        var h = Create();

        await h.Editor.OpenAsync([Samples.Clip, Samples.Short]);

        Assert.Null(h.Editor.Media);
        Assert.Equal(Es["Edit_OneVideoOnly"], h.Editor.NoticeText);
    }

    [Fact]
    public async Task Open_probe_failure_sets_error()
    {
        var h = Create();

        await h.Editor.OpenAsync([@"C:\x\nada.mp4"]);

        Assert.Null(h.Editor.Media);
        Assert.NotNull(h.Editor.ErrorText);
    }

    [Fact]
    public async Task Open_second_with_changes_asks()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.Volume = 150;
        Assert.True(h.Editor.HasChanges);

        h.Confirm = false;
        await h.Editor.OpenAsync([Samples.Short]);

        Assert.Single(h.Asked);
        Assert.Equal(Es["Edit_ReplaceConfirm"], h.Asked[0]);
        Assert.Equal(Samples.Clip, h.Editor.Media!.Path);

        h.Confirm = true;
        await h.Editor.OpenAsync([Samples.Short]);

        Assert.Equal(Samples.Short, h.Editor.Media!.Path);
        Assert.False(h.Editor.HasChanges);
    }

    [Fact]
    public async Task Open_without_changes_does_not_ask()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);

        await h.Editor.OpenAsync([Samples.Short]);

        Assert.Empty(h.Asked);
        Assert.Equal(Samples.Short, h.Editor.Media!.Path);
    }

    // ---------- Frame ----------

    [Fact]
    public async Task Frame_is_refreshed_once_after_the_last_seek()
    {
        var h = Create(frameDebounce: TimeSpan.FromMilliseconds(30));
        await h.Editor.OpenAsync([Samples.Clip]);

        SeekTo(h.Editor, 5);
        SeekTo(h.Editor, 7);
        SeekTo(h.Editor, 9);

        await Wait.UntilAsync(() => h.Editor.FramePath is not null, "fotograma");
        Assert.Single(h.FrameCalls);
        Assert.Equal(TimeSpan.FromSeconds(9), h.FrameCalls[0].At);
        Assert.Equal(Frame, h.Editor.FramePath);
    }

    // ---------- Trim, marks and slow sections ----------

    [Fact]
    public async Task Trim_and_undo_restore_the_range()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        MarkRange(h.Editor, 10, 40);

        h.Editor.TrimCommand.Execute(null);
        Assert.Equal(TimeSpan.FromSeconds(10), h.Editor.Timeline!.Current.Start);
        Assert.True(h.Editor.HasChanges);

        h.Editor.UndoTrimCommand.Execute(null);
        Assert.Equal(TimeSpan.Zero, h.Editor.Timeline!.Current.Start);
        Assert.False(h.Editor.HasChanges);
    }

    [Fact]
    public async Task Slow_items_follow_the_timeline()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        MarkRange(h.Editor, 15, 25);

        h.Editor.AddSlowCommand.Execute("2");

        Assert.Single(h.Editor.SlowItems);
        Assert.Equal(2, h.Editor.SlowItems[0].Factor);
        Assert.True(h.Editor.SlowItems[0].CpuFrames);

        h.Editor.ToggleCpuFramesCommand.Execute(0);
        Assert.False(h.Editor.SlowItems[0].CpuFrames);

        h.Editor.RemoveSlowCommand.Execute(0);
        Assert.Empty(h.Editor.SlowItems);
    }

    // ---------- Export ----------

    [Fact]
    public async Task Export_builds_request()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        MarkRange(h.Editor, 15, 25);
        h.Editor.AddSlowCommand.Execute("2");
        MarkRange(h.Editor, 10, 40);
        h.Editor.TrimCommand.Execute(null);
        MarkRange(h.Editor, 35, 50);
        h.Editor.AddSlowCommand.Execute(4);

        h.Editor.CropPreset = CropPreset.R4x3;
        h.Editor.Volume = 50;

        h.Editor.ExportCommand.Execute(null);

        Assert.Single(h.Fake.EditCalls);
        EditRequest request = h.Fake.EditCalls[0].Request;
        Assert.Equal(TimeSpan.FromSeconds(10), request.Start);
        Assert.Equal(TimeSpan.FromSeconds(30), request.Duration);
        Assert.Equal(
            new[]
            {
                (TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(25), 2, true),
                (TimeSpan.FromSeconds(35), TimeSpan.FromSeconds(40), 4, true),
            },
            request.Slow.ToArray());
        Assert.NotNull(request.Crop);
        Assert.Equal((160, 0, 960, 720), request.Crop.Value);
        Assert.Equal(50, request.Volume);
        Assert.Equal(ExpectedEditPath(Samples.Clip), request.OutputPath);
        Assert.False(request.Overwrite);
    }

    // With an output folder, the export goes there under the suggested name.
    [Fact]
    public async Task Export_goes_to_the_output_folder_when_set()
    {
        var h = Create();
        h.Editor.OutputFolder = @"C:\salida";
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);

        Assert.Single(h.Fake.EditCalls);
        Assert.Equal(Path.Combine(@"C:\salida", "clip_edit.mp4"), h.Fake.EditCalls[0].Request.OutputPath);
    }

    [Fact]
    public async Task Export_without_crop_sends_no_crop()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);

        Assert.Null(h.Fake.EditCalls[0].Request.Crop);
        Assert.Equal(100, h.Fake.EditCalls[0].Request.Volume);
    }

    [Fact]
    public async Task Export_disabled_while_queue_runs()
    {
        var gate = new GpuWorkGate();
        var h = Create(gate: gate);
        await h.Editor.OpenAsync([Samples.Clip]);

        gate.SetQueueRunning(true);

        Assert.False(h.Editor.ExportCommand.CanExecute(null));
        Assert.Equal(Es["Edit_QueueRunning"], h.Editor.ExportBlockReason);

        h.Editor.ExportCommand.Execute(null);
        Assert.Empty(h.Fake.EditCalls);

        gate.SetQueueRunning(false);

        Assert.True(h.Editor.ExportCommand.CanExecute(null));
        Assert.Null(h.Editor.ExportBlockReason);
    }

    [Fact]
    public async Task Export_completes_and_reports_the_output()
    {
        var gate = new GpuWorkGate();
        var h = Create(gate: gate);
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);
        Assert.True(h.Editor.IsExporting);
        Assert.True(gate.EditExporting);
        Assert.False(h.Editor.IsEditable);

        h.Fake.EditCalls[0].Complete(new ProcessResult(ExpectedEditPath(Samples.Clip), 1280, 720, TimeSpan.Zero, 0, 0, []));

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");
        Assert.False(gate.EditExporting);
        Assert.Equal(Es.Format("Edit_Done", ExpectedEditPath(Samples.Clip)), h.Editor.ResultText);
        Assert.Equal(ExpectedEditPath(Samples.Clip), h.Editor.OutputPath);
        Assert.True(h.Editor.IsEditable);
    }

    [Fact]
    public async Task Cancel_stops_export()
    {
        var gate = new GpuWorkGate();
        var h = Create(gate: gate);
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.ExportCommand.Execute(null);
        await Wait.UntilAsync(() => h.Fake.EditCalls.Count == 1, "exportación");

        h.Editor.CancelCommand.Execute(null);

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "cancelación");
        Assert.True(h.Fake.EditCalls[0].Token.IsCancellationRequested);
        Assert.Equal(Es["Edit_Cancelled"], h.Editor.ResultText);
        Assert.False(gate.EditExporting);
    }

    // ---------- Open the folder when done ----------

    [Fact]
    public async Task Export_opens_the_output_folder_when_set()
    {
        var h = Create();
        h.OpenWhenDone = true;
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);
        await Wait.UntilAsync(() => h.Fake.EditCalls.Count == 1, "exportación");
        h.Fake.EditCalls[0].Complete(new ProcessResult(ExpectedEditPath(Samples.Clip), 1280, 720, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");

        Assert.Equal(new[] { Path.GetDirectoryName(ExpectedEditPath(Samples.Clip)) }, h.Opened);
        Assert.Null(h.Editor.ErrorText);
    }

    [Fact]
    public async Task Export_does_not_open_the_folder_when_not_set()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);
        await Wait.UntilAsync(() => h.Fake.EditCalls.Count == 1, "exportación");
        h.Fake.EditCalls[0].Complete(new ProcessResult(ExpectedEditPath(Samples.Clip), 1280, 720, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");

        Assert.Empty(h.Opened);
    }

    [Fact]
    public async Task Cancelled_export_does_not_open_the_folder()
    {
        var h = Create();
        h.OpenWhenDone = true;
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.ExportCommand.Execute(null);
        await Wait.UntilAsync(() => h.Fake.EditCalls.Count == 1, "exportación");

        h.Editor.CancelCommand.Execute(null);

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "cancelación");
        Assert.Empty(h.Opened);
        Assert.Equal(Es["Edit_Cancelled"], h.Editor.ResultText);
    }

    [Fact]
    public async Task Failing_open_folder_sets_the_error_and_keeps_the_result()
    {
        var h = Create();
        h.OpenWhenDone = true;
        h.OpenError = new InvalidOperationException("No se pudo abrir la carpeta.");
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.ExportCommand.Execute(null);
        await Wait.UntilAsync(() => h.Fake.EditCalls.Count == 1, "exportación");
        h.Fake.EditCalls[0].Complete(new ProcessResult(ExpectedEditPath(Samples.Clip), 1280, 720, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");

        Assert.Equal("No se pudo abrir la carpeta.", h.Editor.ErrorText);
        Assert.Equal(Es.Format("Edit_Done", ExpectedEditPath(Samples.Clip)), h.Editor.ResultText);
        Assert.Equal(ExpectedEditPath(Samples.Clip), h.Editor.OutputPath);
    }

    [Fact]
    public void Setting_open_folder_when_done_calls_the_setter()
    {
        var h = Create();

        h.Editor.OpenFolderWhenDone = true;

        Assert.Equal(new[] { true }, h.OpenWhenDoneSet);
        Assert.True(h.Editor.OpenFolderWhenDone);
    }

    [Fact]
    public void Queue_setting_change_raises_property_changed()
    {
        var h = Create();
        var changed = new List<string?>();
        h.Editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        h.OpenWhenDone = true;
        h.Editor.RefreshOpenFolderWhenDone();

        Assert.Contains(nameof(EditorViewModel.OpenFolderWhenDone), changed);
        Assert.True(h.Editor.OpenFolderWhenDone);
    }

    // The progress line goes away when the export ends, whatever the end.
    [Fact]
    public async Task Export_success_clears_progress_text()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);
        Assert.NotNull(h.Editor.ProgressText);

        h.Fake.EditCalls[0].Complete(new ProcessResult(ExpectedEditPath(Samples.Clip), 1280, 720, TimeSpan.Zero, 0, 0, []));

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");
        Assert.Null(h.Editor.ProgressText);
        Assert.NotNull(h.Editor.ResultText);
    }

    [Fact]
    public async Task Export_failure_clears_progress_text()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.ExportCommand.Execute(null);

        h.Fake.EditCalls[0].Fail(new ServiceException("Disco lleno."));

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");
        Assert.Null(h.Editor.ProgressText);
        Assert.NotNull(h.Editor.ErrorText);
    }

    [Fact]
    public async Task Export_cancel_clears_progress_text()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.ExportCommand.Execute(null);
        await Wait.UntilAsync(() => h.Fake.EditCalls.Count == 1, "exportación");

        h.Editor.CancelCommand.Execute(null);

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "cancelación");
        Assert.Null(h.Editor.ProgressText);
    }

    // A progress report that arrives after the export ended must not bring the text back.
    [Fact]
    public async Task Late_progress_report_after_the_export_is_ignored()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.ExportCommand.Execute(null);
        var call = h.Fake.EditCalls[0];
        call.Complete(new ProcessResult(ExpectedEditPath(Samples.Clip), 1280, 720, TimeSpan.Zero, 0, 0, []));
        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");

        call.Progress.Report(new ProgressInfo(5, 10, 0, TimeSpan.Zero));
        await Task.Delay(100);

        Assert.Null(h.Editor.ProgressText);
    }

    // ---------- Audio ----------

    [Fact]
    public async Task Original_audio_notice_when_slow()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        Assert.Null(h.Editor.AudioNotice);

        MarkRange(h.Editor, 5, 9);
        h.Editor.AddSlowCommand.Execute(2);

        Assert.Equal(Es["Edit_AudioReencoded"], h.Editor.AudioNotice);
        Assert.NotNull(h.Editor.CpuNotice);

        h.Editor.Export.SelectedAudio = h.Editor.Export.AudioOptions.Single(o => o.Value == AudioChoice.Aac);
        Assert.Null(h.Editor.AudioNotice);
    }

    [Fact]
    public async Task Volume_disabled_without_audio()
    {
        var h = Create();
        h.Fake.Files[Samples.Clip] = SilentVideo(Samples.Clip);
        await h.Editor.OpenAsync([Samples.Clip]);

        Assert.False(h.Editor.IsVolumeEnabled);
        h.Editor.Volume = 150;
        Assert.Equal(100, h.Editor.Volume);
        Assert.Null(h.Editor.AudioNotice);
    }

    [Fact]
    public async Task Volume_is_snapped_and_clamped()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.Volume = 143;
        Assert.Equal(140, h.Editor.Volume);
        h.Editor.Volume = 500;
        Assert.Equal(200, h.Editor.Volume);
        h.Editor.Volume = -20;
        Assert.Equal(0, h.Editor.Volume);
    }

    // ---------- Crop ----------

    [Fact]
    public async Task Crop_preset_sets_the_largest_frame()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.CropPreset = CropPreset.R16x9;

        Assert.Equal((0, 0, 1280, 720), h.Editor.CropRect);
        Assert.True(h.Editor.HasChanges);

        h.Editor.CropPreset = CropPreset.Original;
        Assert.Equal((0, 0, 1280, 720), h.Editor.CropRect);
        Assert.False(h.Editor.HasChanges);
    }

    // ---------- Panel values ----------

    // The marks of the panel are the timeline's marks, in seconds; a trim moves the range the panel shows.
    [Fact]
    public async Task Marks_and_range_of_the_panel_follow_the_timeline()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        Assert.Equal(0, h.Editor.RangeStart);
        Assert.Equal(120, h.Editor.RangeEnd);

        h.Editor.MarkInSeconds = 10;
        h.Editor.MarkOutSeconds = 20;
        Assert.Equal(TimeSpan.FromSeconds(10), h.Editor.Timeline!.MarkIn);
        Assert.Equal(TimeSpan.FromSeconds(20), h.Editor.Timeline.MarkOut);

        h.Editor.TrimCommand.Execute(null);
        Assert.Equal(10, h.Editor.RangeStart);
        Assert.Equal(20, h.Editor.RangeEnd);
        Assert.Null(h.Editor.MarkInSeconds);
    }

    // With a trim the cursor stays in the visible range: past its end it stops at the end, before its start at the start.
    [Fact]
    public async Task Cursor_is_clamped_to_the_trim_range()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        MarkRange(h.Editor, 2, 6);
        h.Editor.TrimCommand.Execute(null);

        h.Editor.CursorSeconds = 10;
        Assert.Equal(h.Editor.RangeEnd, h.Editor.CursorSeconds);
        Assert.Equal(6, h.Editor.CursorSeconds);

        h.Editor.CursorSeconds = 0;
        Assert.Equal(h.Editor.RangeStart, h.Editor.CursorSeconds);
        Assert.Equal(2, h.Editor.CursorSeconds);
    }

    // A trim that leaves the cursor outside the new range moves the cursor into it.
    [Fact]
    public async Task Trim_that_excludes_the_cursor_moves_it_into_the_range()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        MarkRange(h.Editor, 10, 20);
        SeekTo(h.Editor, 50);

        h.Editor.TrimCommand.Execute(null);

        Assert.Equal(10, h.Editor.RangeStart);
        Assert.Equal(20, h.Editor.RangeEnd);
        Assert.Equal(20, h.Editor.CursorSeconds);
        Assert.InRange(h.Editor.CursorSeconds, h.Editor.RangeStart, h.Editor.RangeEnd);
    }

    // Each choice of the crop selector is listed once, in the order of the enum, with the original first.
    [Fact]
    public void Crop_options_list_each_preset_once()
    {
        var h = Create();

        var presets = h.Editor.CropPresetOptions.Select(option => option.Value).ToList();

        Assert.Equal(CropPreset.Original, presets[0]);
        Assert.Equal(Enum.GetValues<CropPreset>().Length, presets.Count);
        Assert.Equal(presets.Count, presets.Distinct().Count());
    }

    // The file line names the video, its picture size and its length; the volume text shows the percent.
    [Fact]
    public async Task File_line_and_volume_text_describe_the_open_video()
    {
        var h = Create();
        Assert.Null(h.Editor.FileInfoText);

        await h.Editor.OpenAsync([Samples.Clip]);

        Assert.Contains("clip.mp4", h.Editor.FileInfoText);
        Assert.Contains("1280x720", h.Editor.FileInfoText);
        Assert.Equal("100 %", h.Editor.VolumeText);
        h.Editor.Volume = 50;
        Assert.Equal("50 %", h.Editor.VolumeText);
    }

    // A slow section shows its range and its factor in the list.
    [Fact]
    public async Task Slow_item_shows_its_range_and_factor()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        MarkRange(h.Editor, 5, 10);

        h.Editor.AddSlowCommand.Execute(2);

        SlowItemViewModel item = Assert.Single(h.Editor.SlowItems);
        Assert.Equal("2x", item.FactorText);
        Assert.Equal($"{item.StartText} – {item.EndText}", item.RangeText);
    }

    // ---------- Language, AV1, errors, open order ----------

    // Each option of the panel tells its bindings that its label changed when the language changes.
    [Fact]
    public void Language_change_relabels_the_option_lists()
    {
        var localizer = new Localizer(AppLanguage.Es);
        var h = Create(localizer: localizer);
        var en = new Localizer(AppLanguage.En);
        var notified = new HashSet<string>();
        static void Watch<T>(OptionViewModel<T> option, string name, HashSet<string> seen) =>
            option.PropertyChanged += (_, _) => seen.Add(name);
        Watch(h.Editor.Export.CodecOptions[0], "codec", notified);
        Watch(h.Editor.Export.AudioOptions[2], "audio", notified);
        Watch(h.Editor.Export.AudioBitrateOptions[0], "bitrate", notified);
        Watch(h.Editor.SlowAudioOptions[0], "slow", notified);
        Watch(h.Editor.CropPresetOptions[1], "crop", notified);

        localizer.Language = AppLanguage.En;

        Assert.Equal(new[] { "audio", "bitrate", "codec", "crop", "slow" }, notified.Order().ToArray());
        Assert.Equal(en["Option_AudioNone"], h.Editor.Export.AudioOptions[2].Label);
        Assert.Equal(en["Edit_CropFree"], h.Editor.CropPresetOptions[1].Label);
        Assert.Equal(en["Edit_SlowAudioSilence"], h.Editor.SlowAudioOptions[0].Label);
    }

    // The codec list follows the AV1 probe once the editor is told about it.
    [Fact]
    public void Refresh_codecs_offers_av1_once_the_probe_found_it()
    {
        var h = Create(av1: false);
        Assert.DoesNotContain(h.Editor.Export.CodecOptions, o => o.Value == CodecChoice.Av1);

        h.Av1 = true;
        h.Editor.RefreshCodecs();

        Assert.Contains(h.Editor.Export.CodecOptions, o => o.Value == CodecChoice.Av1);
    }

    // A failure other than ServiceException ends the export with its message and frees the gate.
    [Fact]
    public async Task Export_io_failure_sets_error_and_frees_the_gate()
    {
        var gate = new GpuWorkGate();
        var h = Create(gate: gate);
        await h.Editor.OpenAsync([Samples.Clip]);

        h.Editor.ExportCommand.Execute(null);
        h.Fake.EditCalls[0].Fail(new System.IO.IOException("disco lleno"));

        await Wait.UntilAsync(() => !h.Editor.IsExporting, "fin de la exportación");
        Assert.Equal("disco lleno", h.Editor.ErrorText);
        Assert.False(gate.EditExporting);
        Assert.True(gate.TryBeginEdit());
        gate.EndEdit();
    }

    // The first open finishes last: its video must not replace the one asked for last.
    [Fact]
    public async Task Second_open_wins_when_the_first_probe_finishes_last()
    {
        var h = Create();
        var held = h.Fake.HoldProbe(Samples.Clip);
        Task first = h.Editor.OpenAsync([Samples.Clip]);

        await h.Editor.OpenAsync([Samples.Short]);
        held.SetResult(h.Fake.Files[Samples.Clip]);
        await first;

        Assert.Equal(Samples.Short, h.Editor.Media!.Path);
    }

    // An open that finishes while an export runs does not replace the video being exported.
    [Fact]
    public async Task Open_that_finishes_during_an_export_is_ignored()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var held = h.Fake.HoldProbe(Samples.Short);
        Task pending = h.Editor.OpenAsync([Samples.Short]);

        h.Editor.ExportCommand.Execute(null);
        held.SetResult(h.Fake.Files[Samples.Short]);
        await pending;

        Assert.Equal(Samples.Clip, h.Editor.Media!.Path);
        Assert.Single(h.Fake.EditCalls);
        Assert.Equal(Samples.Clip, h.Fake.EditCalls[0].Request.Media.Path);
        Assert.True(h.Editor.IsExporting);
    }

    // ---------- Targeted notifications ----------

    // A crop move must not refresh the whole tab: an empty name makes every binding read again (the frame PNG is decoded).
    [Fact]
    public async Task Crop_change_raises_no_empty_name_and_no_frame_path()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.CropPreset = CropPreset.Free;
        var changed = new List<string?>();
        h.Editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        var exportChanged = new List<string?>();
        h.Editor.Export.PropertyChanged += (_, e) => exportChanged.Add(e.PropertyName);

        h.Editor.CropRect = (0, 0, 640, 360);

        Assert.Equal((0, 0, 640, 360), h.Editor.CropRect);
        Assert.Contains(nameof(EditorViewModel.CropRect), changed);
        Assert.DoesNotContain(string.Empty, changed);
        Assert.DoesNotContain(nameof(EditorViewModel.FramePath), changed);
        // The export size stays under the H.264 limit: the codec choices do not change, and the export options
        // raise no empty name either.
        Assert.DoesNotContain(nameof(VideoExportOptions.CodecOptions), exportChanged);
        Assert.DoesNotContain(string.Empty, exportChanged);
    }

    // Crossing the H.264 limit with a crop changes the codec choices, and only then.
    [Fact]
    public async Task Crop_that_crosses_the_h264_limit_raises_the_codec_options()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Huge]);
        h.Editor.CropPreset = CropPreset.Free;
        Assert.False(h.Editor.Export.CodecOptions.Single(o => o.Value == CodecChoice.H264).IsEnabled);
        var changed = new List<string?>();
        h.Editor.Export.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        h.Editor.CropRect = (0, 0, 1000, 1000);

        Assert.Contains(nameof(VideoExportOptions.CodecOptions), changed);
        Assert.True(h.Editor.Export.CodecOptions.Single(o => o.Value == CodecChoice.H264).IsEnabled);
        Assert.DoesNotContain(string.Empty, changed);
    }

    // A mark change moves the marks and the commands of the timeline: no empty name, no frame.
    [Fact]
    public async Task Mark_change_raises_no_empty_name_and_no_frame_path()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var changed = new List<string?>();
        h.Editor.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        h.Editor.MarkInSeconds = 10;

        Assert.Contains(nameof(EditorViewModel.MarkInSeconds), changed);
        Assert.DoesNotContain(string.Empty, changed);
        Assert.DoesNotContain(nameof(EditorViewModel.FramePath), changed);
    }

    // The list of the slow sections is rebuilt only when the slow sections change.
    [Fact]
    public async Task Slow_items_are_rebuilt_only_when_the_slow_list_changes()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var before = h.Editor.SlowItems;

        h.Editor.MarkInSeconds = 10;
        h.Editor.MarkOutSeconds = 20;

        Assert.Same(before, h.Editor.SlowItems);

        h.Editor.AddSlowCommand.Execute(4);

        Assert.NotSame(before, h.Editor.SlowItems);
        Assert.Single(h.Editor.SlowItems);
    }

    // Quality: a move that snaps to the value already set changes nothing.
    [Fact]
    public async Task Quality_that_snaps_to_the_same_value_raises_nothing()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var changed = new List<string?>();
        h.Editor.Export.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        h.Editor.Export.EncodeQuality = 82;
        Assert.Empty(changed);

        h.Editor.Export.EncodeQuality = 90;
        Assert.Equal(90, h.Editor.Export.EncodeQuality);
        Assert.Equal(new[] { nameof(VideoExportOptions.EncodeQuality) }, changed);
    }

    // ---------- Frame requests and frame files ----------

    // The frame provider gets the debounce token: a newer seek cancels the extraction that is running.
    [Fact]
    public async Task Frame_request_gets_the_debounce_token_and_a_newer_seek_cancels_it()
    {
        var tokens = new List<CancellationToken>();
        var h = Create(frameAt: (_, _, token) =>
        {
            lock (tokens)
            {
                tokens.Add(token);
            }
            return Task.FromResult(Frame);
        });
        await h.Editor.OpenAsync([Samples.Clip]);
        await Wait.UntilAsync(() => Count(tokens) >= 1, "la primera petición de imagen");

        SeekTo(h.Editor, 10);
        await Wait.UntilAsync(() => Count(tokens) >= 2, "la petición de la búsqueda");
        SeekTo(h.Editor, 20);

        Assert.True(At(tokens, 1).IsCancellationRequested);
    }

    // The frame PNG of the previous frame is deleted once the new one is shown.
    [Fact]
    public async Task Previous_frame_png_is_deleted_when_a_new_frame_is_published()
    {
        string folder = Path.Combine(Path.GetTempPath(), "GpuEnhancerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        int calls = 0;
        try
        {
            var h = Create(frameAt: (_, _, _) =>
            {
                string file = Path.Combine(folder, $"frame{Interlocked.Increment(ref calls)}.png");
                File.WriteAllBytes(file, [0x89, 0x50, 0x4E, 0x47]);
                return Task.FromResult(file);
            });
            await h.Editor.OpenAsync([Samples.Clip]);
            await Wait.UntilAsync(() => h.Editor.FramePath is not null, "el primer fotograma");
            string first = h.Editor.FramePath!;

            SeekTo(h.Editor, 10);
            await Wait.UntilAsync(() => h.Editor.FramePath is not null && h.Editor.FramePath != first, "el segundo fotograma");

            Assert.False(File.Exists(first));
            Assert.True(File.Exists(h.Editor.FramePath));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // Opening another video drops the picture of the previous one and deletes its frame file.
    [Fact]
    public async Task Open_another_video_deletes_the_previous_frame_png()
    {
        string folder = Path.Combine(Path.GetTempPath(), "GpuEnhancerTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        int calls = 0;
        try
        {
            var h = Create(frameAt: (_, _, _) =>
            {
                string file = Path.Combine(folder, $"frame{Interlocked.Increment(ref calls)}.png");
                File.WriteAllBytes(file, [0x89, 0x50, 0x4E, 0x47]);
                return Task.FromResult(file);
            });
            await h.Editor.OpenAsync([Samples.Clip]);
            await Wait.UntilAsync(() => h.Editor.FramePath is not null, "el primer fotograma");
            string first = h.Editor.FramePath!;

            await h.Editor.OpenAsync([Samples.Short]);

            Assert.False(File.Exists(first));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // ---------- Targeted notifications of the one-click setters ----------

    private static List<string?> TrackNames(INotifyPropertyChanged source)
    {
        var names = new List<string?>();
        source.PropertyChanged += (_, e) => names.Add(e.PropertyName);
        return names;
    }

    // An empty name makes every binding read again, the picture included.
    private static void AssertNoEmptyName(List<string?> names) =>
        Assert.DoesNotContain(names, name => string.IsNullOrEmpty(name));

    [Fact]
    public async Task Crop_preset_raises_its_dependents_and_no_empty_name()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var slowBefore = h.Editor.SlowItems;
        var changed = TrackNames(h.Editor);

        h.Editor.CropPreset = CropPreset.R16x9;

        AssertNoEmptyName(changed);
        Assert.Contains(nameof(EditorViewModel.CropPreset), changed);
        Assert.Contains(nameof(EditorViewModel.CropRect), changed);
        Assert.Contains(nameof(EditorViewModel.HasChanges), changed);
        Assert.DoesNotContain(nameof(EditorViewModel.FramePath), changed);
        Assert.Same(slowBefore, h.Editor.SlowItems);
    }

    [Fact]
    public async Task Volume_raises_its_dependents_and_no_empty_name()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var slowBefore = h.Editor.SlowItems;
        var changed = TrackNames(h.Editor);

        h.Editor.Volume = 150;

        AssertNoEmptyName(changed);
        Assert.Contains(nameof(EditorViewModel.Volume), changed);
        Assert.Contains(nameof(EditorViewModel.VolumeText), changed);
        Assert.Contains(nameof(EditorViewModel.HasChanges), changed);
        Assert.Contains(nameof(EditorViewModel.AudioNotice), changed);
        Assert.DoesNotContain(nameof(EditorViewModel.FramePath), changed);
        Assert.Same(slowBefore, h.Editor.SlowItems);
    }

    [Fact]
    public async Task Slow_audio_raises_its_own_name_and_no_empty_name()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var slowBefore = h.Editor.SlowItems;
        var changed = TrackNames(h.Editor);

        h.Editor.SlowAudio = SlowAudioChoice.Stretch;

        AssertNoEmptyName(changed);
        Assert.Contains(nameof(EditorViewModel.SlowAudio), changed);
        Assert.DoesNotContain(nameof(EditorViewModel.FramePath), changed);
        Assert.Same(slowBefore, h.Editor.SlowItems);
    }

    [Fact]
    public async Task Codec_change_raises_no_empty_name()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        var slowBefore = h.Editor.SlowItems;
        var changed = TrackNames(h.Editor);

        h.Editor.Export.SelectedCodec = h.Editor.Export.CodecOptions.Single(o => o.Value == CodecChoice.H264);

        AssertNoEmptyName(changed);
        Assert.DoesNotContain(nameof(EditorViewModel.FramePath), changed);
        Assert.Same(slowBefore, h.Editor.SlowItems);
    }

    [Fact]
    public async Task Audio_change_raises_the_audio_notice_and_no_empty_name()
    {
        var h = Create();
        await h.Editor.OpenAsync([Samples.Clip]);
        h.Editor.Volume = 150;
        Assert.NotNull(h.Editor.AudioNotice);
        var changed = TrackNames(h.Editor);

        h.Editor.Export.SelectedAudio = h.Editor.Export.AudioOptions.Single(o => o.Value == AudioChoice.Aac);

        AssertNoEmptyName(changed);
        Assert.Contains(nameof(EditorViewModel.AudioNotice), changed);
        Assert.Null(h.Editor.AudioNotice);
    }

    private static int Count(List<CancellationToken> tokens)
    {
        lock (tokens)
        {
            return tokens.Count;
        }
    }

    private static CancellationToken At(List<CancellationToken> tokens, int index)
    {
        lock (tokens)
        {
            return tokens[index];
        }
    }

    // ---------- Helpers ----------

    private static string ExpectedEditPath(string source) =>
        Path.Combine(Path.GetDirectoryName(source) ?? string.Empty,
            Path.GetFileNameWithoutExtension(source) + "_edit.mp4");
}
