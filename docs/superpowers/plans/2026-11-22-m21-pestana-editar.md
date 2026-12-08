# M21 — Edit tab: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development. Implementers are Haiku; the main model reviews every task, measures, runs the GPU tests and commits. Tasks marked **parallel** touch disjoint files and run at the same time, each in its own git worktree (`isolation: "worktree"`), so their builds do not share `obj\`; the main model merges them.

**Goal:** the Edit tab opens one video, trims it (with undo), turns up to 3 sections into 2x/4x slow motion with FRUC frames, crops the frame to a preset aspect, sets the overall volume and exports it with the same export controls as Enhance.

**Architecture:** one pass through the existing pipeline. A new variable-speed schedule, a sibling of `FrameSchedule` behind a shared interface, tells the pipeline how many frames to emit per source frame. The crop is a decoder filter. Slow sections and the volume are an audio filter graph in the encoder. The app side gets a single-file `EditorViewModel`, two custom controls (timeline, crop overlay), a shared video export control, and a gate so that Edit and the Enhance queue never use the GPU at the same time.

**Tech stack:** C# / .NET 10, WPF, xUnit, ffmpeg (NVENC, `atrim`/`atempo`/`concat`/`volume`).

**Spec:** `docs/superpowers/specs/2026-11-22-pestana-editar-design.md` (approved 2026-11-22).

## Global constraints

- A job without edit fields (no `Crop`, no `Slow`, `Volume` 100) gives exactly the argument lists of today. Every existing test passes unchanged.
- Slow sections: at most 3, factor 2 or 4, no overlap, inside the job's segment, in source-file time. They snap to the nearest source frame. Output rate = source rate.
- Slow sections and `TargetFps` together are refused.
- Lanes: 1 when every section is 2x, 3 when any section is 4x. More than 1 lane needs `Worker`, as today.
- Slow-section audio, one choice per job (amended after the checkpoint, Task 4b): `Silence` (default), `Pitch` (tape-style, the pitch drops) or `Stretch` (`rubberband` in its quality settings, the pitch is kept). `atempo` is removed. Every slow piece ends with `apad=whole_dur=D,atrim=end=D`, so its length is exact.
- Slow-section frames, one choice per section (Task 4b): `Fruc` (GPU, default) or `Ffmpeg` (CPU `minterpolate` mci, better with text, slow).
- Volume: 0..200 %, step 10, default 100.
- With slow sections or a volume other than 100, the audio is always AAC. `AudioMode.Original` uses 192 kbps, `Aac` uses the job's bitrate. Only the first audio track is used (`1:a:0`).
- Crop: in displayed pixels (after square pixels), with even x, y, width and height, inside the picture. Applied after the square-pixel filter and before the round-down-to-even crop.
- Crop presets: Original (no crop, default), Free, 16:9, 9:16, 1:1, 4:3, 4:5, 21:9. When a preset is chosen, the rectangle is the largest one that fits, centred.
- A job with only a segment (`Start`/`Duration`) and nothing else is a valid trim job. Today it is refused with `Err_NothingToDo`.
- Edit output name: `<stem>_edit.mp4` next to the source, made unique with `OutputNaming.MakeUnique`.
- While the Enhance queue runs, Edit's Export is disabled with its reason. While Edit exports, the queue starts no new item.
- Edit accepts videos only. Its open dialog filter lists only the video extensions of `Queue_MediaFileFilter`: `*.mp4;*.mkv;*.mov;*.avi;*.webm;*.m4v;*.wmv;*.flv`.
- The texts of the app and of the engine go in their three catalogues, with the same keys. XAML holds no literal text. Code comments are in English.
- Subagents run no git commands, download nothing, and never write under `tests\media`, `third_party\` or `dist\`.
- Tests run with `--blame-hang-timeout 5m`, one GPU suite at a time. Build: `dotnet build GpuEnhancer.sln -c Release`.

## Review focus

1. A slow section that ends on the last frame of the segment: the copies of the last frame keep the video and audio lengths equal. Test in Task 3.
2. Trimming after a slow section is placed: the section is clipped or hidden, and undoing the trim brings it back. Test in Task 6.
3. A source with no audio track and slow sections: no filter graph and no error. Test in Task 2.
4. A crop on an anamorphic or interlaced source: the rectangle is in displayed pixels. Test in Task 3 with `asign.mp4`-style media from `VideoTestMedia`.
5. Cancelling during a 4x section: no lane process and no temporary file left. Test in Task 3.

---

## Task 1 — Engine: edit types and the variable-speed schedule

**Files:** create `src/GpuEnhancer.Engine/Video/EditTypes.cs` and `src/GpuEnhancer.Engine/Interpolation/SpeedSchedule.cs`. Create `src/GpuEnhancer.Engine/Interpolation/IFrameSchedule.cs`. Modify `FrameSchedule.cs` so that it implements the interface (no behaviour change). Test: `tests/GpuEnhancer.Engine.Tests/SpeedScheduleTests.cs`.

**Produces:**
```csharp
public sealed record CropRect(int X, int Y, int Width, int Height);          // displayed pixels, all even
public sealed record SlowSection(TimeSpan Start, TimeSpan End, int Factor);  // source-file time, Factor 2 or 4
public enum SlowAudio { Silence, Stretch }

public interface IFrameSchedule
{
    int OutNum { get; } int OutDen { get; } int Lanes { get; }
    long OutputCount(long sourceFrames);
    IReadOnlyList<OutputFrame> ForSource(long k);
}

/// Source frames [StartFrame, EndFrame) relative to the segment start, played Factor times slower.
public readonly record struct SlowRange(long StartFrame, long EndFrame, int Factor);

public sealed class SpeedSchedule : IFrameSchedule
{
    public IReadOnlyList<SlowRange> Ranges { get; }      // sorted, after snapping
    /// segmentStart = job.Start ?? 0. Snaps each section to round(t * num / den) frames, relative to segmentStart.
    /// Throws EngineException on more than 3 sections, a bad factor, overlap or an empty section after snapping.
    public static SpeedSchedule Create(int srcNum, int srcDen, TimeSpan segmentStart, IReadOnlyList<SlowSection> sections);
}
```
Out rate = `srcNum/srcDen`. For source frame k inside a range of factor f, `ForSource(k)` returns f frames with phases 0, 1/f, …, (f-1)/f. Otherwise it returns one frame with phase 0. The output `Index` is cumulative: k plus (f-1) times the slow frames before k. Keep a prefix sum over `Ranges`; no per-frame list.

- [ ] Write the tests:
  - `No_sections_is_one_frame_per_source`: `OutputCount(100) == 100`, `Lanes == 1`.
  - `Two_x_section_doubles_its_frames`: 30/1 fps, section 1 s–2 s at 2x → `OutputCount(300) == 330`. `ForSource(30)` gives phases `[0, 0.5]` with indices `[30, 31]`, and `ForSource(60)` gives index `90`.
  - `Four_x_needs_three_lanes`: `Lanes == 3`, and the phases are `[0, .25, .5, .75]`.
  - `Sections_are_relative_to_segment_start`: segmentStart 10 s, section 11 s–12 s → `Ranges[0].StartFrame == 30`.
  - `Overlap_more_than_three_and_bad_factor_throw`.
  - `Snapping_29_97`: 30000/1001, section 1 s–2 s → frames 30..60.
- [ ] Run `dotnet test tests/GpuEnhancer.Engine.Tests --filter SpeedSchedule`: the new tests fail.
- [ ] Implement. `EngineText` keys `Err_SlowTooMany`, `Err_SlowFactor`, `Err_SlowOverlap` and `Err_SlowEmpty`, in all three languages.
- [ ] The tests pass, and so does `FrameScheduleTests`.

## Task 2 — Engine: edit fields on the job and the ffmpeg arguments

**Consumes:** Task 1 types.

**Files:** modify `Video/VideoJob.cs` and `Video/FfmpegArguments.cs`. Create `Video/EditAudioGraph.cs`. Test: `tests/GpuEnhancer.Engine.Tests/EditArgumentsTests.cs`.

**Produces:**
- New `VideoJob` members, added at the end: `CropRect? Crop = null`, `IReadOnlyList<SlowSection>? Slow = null`, `int Volume = 100`, `SlowAudio SlowAudio = SlowAudio.Silence`.
- `FfmpegArguments.Decoder(..., CropRect? crop = null)`: adds `crop=W:H:X:Y` after the square-pixel filter and before the even crop.
- `FfmpegArguments.Encoder(..., IReadOnlyList<SlowRange>? slow = null, int volume = 100, SlowAudio slowAudio = SlowAudio.Silence)`. When `slow` is non-empty or `volume != 100` and the source has audio, it uses `-filter_complex <graph> -map 0:v:0 -map [aout]` and AAC instead of `-map 1:a?` plus `AudioArguments`.
- `internal static string EditAudioGraph.Build(IReadOnlyList<SlowRange> slow, int fpsNum, int fpsDen, int volume, SlowAudio mode)`. It builds pieces from `[1:a:0]` with `asplit=N`, then for each piece `atrim=start=a:end=b,asetpts=PTS-STARTPTS[,atempo…][,volume=0]`. The last normal piece has no `end`. Then `concat=n=N:v=0:a=1` and `volume=V/100`, giving `[aout]`. Times are `frame * den / num` with 6 decimals, invariant culture.

- [ ] Write the tests:
  - `Plain_job_arguments_unchanged`: decoder and encoder lists for a job with no edit fields equal those built with the old signatures.
  - `Crop_goes_after_square_pixels`: on an anamorphic `VideoInfo` the `-vf` value ends `setsar=1,crop=720:1280:100:0`.
  - `Volume_only_graph`: `volume=0.5`, a single piece, `-c:a aac -b:a 192k` for `AudioMode.Original`.
  - `Two_x_silence_graph`: the exact expected string for one 2x range 30..60 at 30/1 fps, `-map [aout]`.
  - `Four_x_stretch_uses_two_atempo`.
  - `No_audio_source_no_graph`: `HasAudio=false` with slow ranges → no `-filter_complex`.
  - `AudioMode_None_no_graph`.
- [ ] They fail. Implement. They pass, and `FfmpegArgumentsTests` passes unchanged.

## Task 3 — Engine: the pipeline runs edit jobs (main model runs the GPU tests)

**Consumes:** Tasks 1–2.

**Files:** modify `Video/FfmpegPipePipeline.cs` and `Text/EngineText.{Es,En,PtBr}.cs`. Tests: `FfmpegPipePipelineTests.cs` (FakeCore and fake worker) and a new `EditPipelineTests.cs` (real ffmpeg, GPU).

- The local `schedule` becomes `IFrameSchedule?`. When `job.Slow` is non-empty it is `SpeedSchedule.Create(info.FpsNum, info.FpsDen, job.Start ?? 0, job.Slow)`. `EmitSource` and `PhasesOf` take `IFrameSchedule`.
- `Sizes()`: with `Crop`, the input size is the crop size.
- `ValidateJob` refuses:
  - `Slow` with `TargetFps` (`Err_SlowWithFps`).
  - A crop with odd values, outside the displayed picture, or below 64 px per side (`Err_CropRange`). Checked after the probe.
  - A volume outside 0..200 or not a multiple of 10 (`Err_VolumeRange`).
  - A section outside the segment (`Err_SlowOutsideSegment`).
- "Nothing to do" also passes with any edit field set or a segment set.
- The encoder gets `SpeedSchedule.Ranges`, `job.Volume` and `job.SlowAudio`. `VideoResult.AudioReencoded` is true whenever the graph is used.

- [ ] Fake tests: `Slow_job_without_worker_and_4x_fails_before_any_process`, `Slow_with_target_fps_refused`, `Trim_only_job_is_valid`, `Crop_odd_refused`, `Cancel_during_4x_leaves_no_process_or_file` (FakeWorker lanes).
- [ ] GPU tests (`[Trait("Gpu","true")]`, on a 10 s clip from `VideoTestMedia`):
  - `Two_x_two_seconds_gives_twelve_seconds`: ffprobe video duration 12 s ± 1 frame, and audio duration within one frame of the video.
  - `Three_sections_mixed_factors`: frame count = normal + 2×(2x frames) + 4×(4x frames).
  - `Slow_section_on_last_frame`.
  - `Crop_9_16_output_size`.
  - `Crop_on_anamorphic_source`.
  - `Volume_zero_is_silent`: max volume below -80 dB with `volumedetect`.
- [ ] They fail, implement, they pass, and the whole Engine suite passes.

## Task 4 — Console flags and the two listening clips

**Consumes:** Task 3.

**Files:** modify `src/GpuEnhancer.Cli/CliOptions.cs` (and the help text and the place where it builds `VideoJob`). Test: `tests/GpuEnhancer.Cli.Tests/CliOptionsTests.cs`.

- Flags:
  - `--crop x,y,w,h`
  - `--slow start-end:factor`, repeatable up to 3 times. Times are seconds with a dot, for example `--slow 3.5-5:4`.
  - `--slow-audio silence|stretch`
  - `--volume N`
- [ ] Parse tests: `Slow_parses_three`, `Slow_fourth_is_error`, `Crop_needs_four_ints`, `Slow_audio_values`, `Volume_parses`. They fail, implement, they pass.
- [ ] The main model makes two clips from a real file in `tests\media`, one with `--slow-audio silence` and one with `stretch`. Each has a 2x and a 4x section. The output goes to `tests\media\out\m21\`. **Checkpoint: the user listens to the joins before Task 5 starts.**

## Task 4b — Engine: CPU frames per section and the new audio modes (added after the checkpoint)

**Why:** the user heard and watched the checkpoint clips. FRUC deforms text, and ffmpeg's `minterpolate` (mci) handles it better. `atempo` sounds bad. The tape-style mode (`Pitch`) and `rubberband` were the ones the user picked. Spec section "Cambios tras escuchar y ver los clips de prueba".

**Files:** `Video/EditTypes.cs`, `Interpolation/SpeedSchedule.cs`, `Video/EditAudioGraph.cs`, `Video/FfmpegArguments.cs`, `Video/FfmpegPipePipeline.cs`, `src/GpuEnhancer.Cli/CliOptions.cs` (+ help in `Program.cs`). Tests: `SpeedScheduleTests.cs`, `EditArgumentsTests.cs`, `EditPipelineTests.cs`, `CliOptionsTests.cs`.

**Produces:**
```csharp
public enum SlowFrames { Fruc, Ffmpeg }
public sealed record SlowSection(TimeSpan Start, TimeSpan End, int Factor, SlowFrames Frames = SlowFrames.Fruc);
public enum SlowAudio { Silence, Pitch, Stretch }
public readonly record struct SlowRange(long StartFrame, long EndFrame, int Factor, SlowFrames Frames = SlowFrames.Fruc);
// SpeedSchedule
/// The schedule the pipeline drives, in decoded-frame space: Ffmpeg ranges arrive already expanded by the decoder,
/// so they count as plain frames, and the later ranges move by (Factor-1)*length. Lanes come from Fruc ranges only.
public IFrameSchedule ForDecodedFrames();
```
- Audio pieces, slow piece chain after `atrim…,asetpts=PTS-STARTPTS`:
  - `Stretch`: `rubberband=tempo=0.5:transients=smooth:window=long:formant=preserved` (factor 4: `tempo=0.25`).
  - `Pitch`: `aresample=48000,asetrate=24000,aresample=48000` (factor 4: `asetrate=12000`).
  - `Silence`: the `Pitch` chain followed by `volume=0`.
  - Then always `apad=whole_dur=D,atrim=end=D`.
- `FfmpegArguments.Decoder(..., IReadOnlyList<SlowRange>? cpuSlow = null)`: with Ffmpeg ranges, the video filters are followed by a `split=N`, `trim=start_frame=a:end_frame=b,setpts=PTS-STARTPTS` per piece, and `concat=n=N:v=1:a=0`. Each Ffmpeg piece gets `minterpolate=fps=F*num/den:mi_mode=mci:mc_mode=aobmc:me_mode=bidir:vsbmc=1,setpts=F*PTS,fps=num/den`. The graph goes in `-filter_complex` with `-fps_mode passthrough`, then `-pix_fmt nv12 -f rawvideo -`. Without Ffmpeg ranges the argument list is the same as today. Never use `setpts=N/(…)` after `minterpolate`: tested by hand, it made ffmpeg hang.
- Pipeline: the interpolator and `EmitSource` use `ForDecodedFrames()`. The encoder audio graph uses `Ranges`, in source space. `totalFrames` = `OutputCount` in source space.
- An Ffmpeg range that ends on the last frame of the segment may give fewer than F×length frames, because `minterpolate` has no next frame. The decoder pads with `tpad=stop_mode=clone` up to the exact count, or the pipeline copies the last frame. The implementer chooses one, and the test checks the count.
- CLI: `--slow start-end:factor[:cpu]` (for example `3.5-5:4:cpu`), `--slow-audio silence|pitch|stretch`.
- [ ] Tests:
  - `ForDecodedFrames_treats_cpu_ranges_as_plain` (indices shift, lanes 1 when the only 4x range is CPU).
  - The exact graph strings for `Pitch`, `Stretch` and `Silence`.
  - `Decoder_cpu_range_graph`: the exact string.
  - `Decoder_without_cpu_ranges_unchanged`.
  - GPU: `Cpu_4x_section_frame_count` (normal + 4×section, audio = video ± 1 frame).
  - GPU: `Cpu_section_on_last_frame`.
  - GPU: `Mixed_fruc_and_cpu_sections`.
  - CLI: parse `:cpu` and `pitch`.
- [ ] Fail, implement, pass. The main model regenerates the listening clips and the user checks them.

## Task 5 — App: shared video export control (**parallel** with 6 and 7)

**Files:** create `src/GpuEnhancer.App/Controls/VideoExportControls.xaml(.cs)` and `src/GpuEnhancer.App/ViewModels/CodecRules.cs`. Modify `SettingsPanel.xaml` (its video codec, quality and audio block is replaced by `<controls:VideoExportControls/>`, which inherits the row's DataContext) and `QueueItemViewModel.Rules.cs` (`RefreshCodecOptions` calls `CodecRules`).

- `VideoExportControls` binds to these property names: `CodecOptions`, `SelectedCodec`, `CodecTip`, `EncodeQuality`, `AudioOptions`, `SelectedAudio`, `IsAudioVisible`, `AudioBitrateOptions`, `SelectedAudioBitrate`, `IsAudioBitrateVisible`, `IsEditable`. It keeps the element names `VideoQualitySlider`, `AudioCombo` and the rest that tests look up.
- `public static string? CodecRules.H264Block(int width, int height, bool hdr, ILocalizer L)`: the reason why H.264 is off, or null.
- [ ] Run `ExportControlsTests`, `QueueItemViewModelTests` and `LayoutPlacementTests` before the change: they pass. After the change they still pass, with no edits to the tests.

## Task 6 — App.Logic: edit timeline and crop frame (**parallel** with 5 and 7)

**Files:** create `src/GpuEnhancer.App.Logic/EditTimeline.cs` and `src/GpuEnhancer.App.Logic/CropFrame.cs`. Tests: `tests/GpuEnhancer.App.Logic.Tests/EditTimelineTests.cs` and `CropFrameTests.cs`.

**Produces:**
```csharp
public sealed record TimeRange(TimeSpan Start, TimeSpan End);
public sealed record SlowMark(TimeRange Range, int Factor, bool CpuFrames = true);   // default CPU: the user judged it best (2026-11-22)   // CpuFrames: ffmpeg mci, better with text
public sealed class EditTimeline
{
    public EditTimeline(TimeSpan duration);
    public TimeRange Current { get; }                  // the active trim; the whole video at first
    public TimeSpan? MarkIn { get; set; } public TimeSpan? MarkOut { get; set; }  // clamped to Current
    public bool CanTrim { get; }  public bool Trim(); public bool CanUndoTrim { get; } public void UndoTrim();
    public IReadOnlyList<SlowMark> Slow { get; }       // stored in file time
    public IReadOnlyList<SlowMark> VisibleSlow { get; }// clipped to Current; sections fully outside are left out
    public bool CanAddSlow { get; }                    // < 3, marks set, no overlap with an existing one
    public bool AddSlow(int factor);  public void SetCpuFrames(int index, bool cpu);  public void RemoveSlow(int index);  public void SetFactor(int index, int factor);
    public event EventHandler? Changed;
}
public enum CropPreset { Original, Free, R16x9, R9x16, R1x1, R4x3, R4x5, R21x9 }
public static class CropFrame
{
    public static (int X, int Y, int W, int H) Largest(CropPreset preset, int width, int height); // centred, even
    public static (int X, int Y, int W, int H) Clamp((int X, int Y, int W, int H) rect, CropPreset preset, int width, int height);
}
```
- [ ] Tests:
  - `Trim_then_undo_restores`.
  - `Marks_clamped_to_current`.
  - `Slow_kept_across_trim_and_clipped_in_visible`.
  - `Undo_trim_brings_hidden_slow_back`.
  - `Fourth_slow_refused`.
  - `Overlapping_slow_refused`.
  - `Minimum_slow_length_is_0_2_s`.
  - `Largest_9_16_in_1920x1080_is_606x1080_centred_even`.
  - `Clamp_keeps_ratio_and_inside`.
  - `Original_is_full_picture`.
- [ ] They fail, implement, they pass.

## Task 7 — App service: edit request and GPU gate (**parallel** with 5 and 6)

**Files:**
- Modify `Services/ServiceTypes.cs`, `IEnhancerService.cs`, `EnhancerService.cs`, `tests/GpuEnhancer.App.Tests/FakeEnhancerService.cs` and `ViewModels/QueueViewModel.cs` (`RunAsync` only).
- Create `src/GpuEnhancer.App.Logic/GpuWorkGate.cs`.
- Tests: `tests/GpuEnhancer.App.Logic.Tests/GpuWorkGateTests.cs`, plus a case in `EnhancerServiceTests.cs` and one in `QueueViewModelTests.cs`.

**Produces:**
```csharp
public sealed record EditRequest(MediaInfo Media, string OutputPath, TimeSpan Start, TimeSpan Duration,
    IReadOnlyList<(TimeSpan Start, TimeSpan End, int Factor, bool CpuFrames)> Slow, SlowAudioChoice SlowAudio,   // enum SlowAudioChoice { Silence, Pitch, Stretch } in ServiceTypes.cs
    (int X, int Y, int W, int H)? Crop, int Volume, CodecChoice Codec, int EncodeQuality,
    AudioChoice Audio, int AudioBitrateKbps, bool Overwrite);
// IEnhancerService
Task<ProcessResult> EditAsync(EditRequest request, IProgress<ProgressInfo> progress, CancellationToken cancel);
string SuggestEditPath(string sourcePath);   // <stem>_edit.mp4 next to it, made unique
public sealed class GpuWorkGate                 // shared by the queue and the editor; raises Changed
{
    public bool QueueRunning { get; }  public bool EditExporting { get; }
    public void SetQueueRunning(bool running);
    public bool TryBeginEdit();        // false while QueueRunning
    public void EndEdit();
    public Task WaitForEditIdleAsync(CancellationToken cancel);
    public event EventHandler? Changed;
}
```
`EditAsync` builds a `VideoJob` with the worker whenever there is a 4x section. The queue calls `SetQueueRunning` at the start and end of `RunAsync`, and awaits `WaitForEditIdleAsync` before it plans each item.
- [ ] Tests:
  - `TryBeginEdit_false_while_queue_runs`.
  - `Wait_completes_on_EndEdit`.
  - `Wait_honours_cancel`.
  - Service `Edit_request_maps_to_job`: slow sections, crop, volume and the worker present for 4x.
  - Queue `Queue_waits_while_edit_exports`.
- [ ] They fail, implement, they pass, and the App suites pass.

## Task 8 — Timeline and crop overlay controls (**parallel** with 9)

**Consumes:** Task 6 types.

**Files:** create `src/GpuEnhancer.App/Controls/EditTimelineBar.xaml(.cs)` and `CropOverlay.xaml(.cs)`. Test: `tests/GpuEnhancer.App.Tests/EditControlsTests.cs`.

- `EditTimelineBar` dependency properties:
  - `RangeStart`, `RangeEnd`, `Cursor` (two-way) and `MarkIn`/`MarkOut` (two-way, nullable), all in seconds.
  - `Sections` (`IEnumerable<SlowMark>`).

  It draws the bands with their factor ("2x"/"4x"). The marks and the cursor can be dragged.
- `CropOverlay` dependency properties:
  - `PictureWidth`, `PictureHeight`.
  - `Preset`, and `Rect` (two-way, in picture pixels).

  It draws a dimmed outside and a rectangle that can be moved and has corner handles. Every drag goes through `CropFrame.Clamp`.
- [ ] STA tests, as in `CompareViewTests`: `Cursor_maps_to_pixels`, `Mark_drag_updates_binding`, `Overlay_drag_clamped`.

## Task 9 — EditorViewModel (**parallel** with 8)

**Consumes:** Tasks 5–7.

**Files:** create `src/GpuEnhancer.App/ViewModels/EditorViewModel.cs`. Test: `tests/GpuEnhancer.App.Tests/EditorViewModelTests.cs`, with `FakeEnhancerService`.

- Constructor: `EditorViewModel(IEnhancerService service, GpuWorkGate gate, Func<string, TimeSpan, Task<string>> frameAt, Func<string, bool> confirm)`. `frameAt` is `EnhancerService.ExtractFrameAsync` (it returns the path of a PNG), as `MainWindow` already receives it. `confirm` shows a yes/no message box in the app and is a fake in the tests.
- Members:
  - Opening: `OpenAsync(string path)`, which refuses images and several files with a notice. If the current edit has changes it asks `confirm` before it replaces it.
  - State: `Media`, `Timeline` (`EditTimeline`), `CursorSeconds`, `FramePath`. The frame is refreshed with a 150 ms debounce.
  - Encuadre: `CropPreset`, `CropRect`.
  - Volume and slow audio: `Volume` (snapped to 10, 0..200) and `SlowAudio` (three choices: Silencio, Grave, Estirado). Each slow section has its frames choice, CPU (default; mejor calidad, más lento) or GPU (FRUC, rápido), with the slowness notice beside the CPU choice. Both are disabled with `AudioChoice.None`.
  - Export: the members named in Task 5. Their notice says that "Original" becomes AAC when there are slow sections or the volume is not 100.
  - Commands: `MarkInCommand`, `MarkOutCommand`, `TrimCommand`, `UndoTrimCommand`, `AddSlowCommand(factor)`, `RemoveSlowCommand`, `ExportCommand`, `CancelCommand`.
  - Export status: `ExportBlockReason` (the queue is running, or no video), `Progress`, `IsExporting`, `ResultText`, `ErrorText`.
  - `HasChanges`.
- [ ] Tests:
  - `Open_image_refused`.
  - `Open_second_with_changes_asks`.
  - `Export_builds_request`: trim → Start/Duration, slow in file time clipped to the trim, crop, volume, output `_edit`.
  - `Export_disabled_while_queue_runs`.
  - `Cancel_stops_export`.
  - `Original_audio_notice_when_slow`.
  - `Volume_disabled_without_audio`.

## Task 10 — Edit panel, window wiring, texts

**Consumes:** Tasks 8–9.

**Files:**
- Rewrite `Controls/EditPanel.xaml(.cs)` with the layout of the spec sketch.
- Modify `MainWindow.xaml.cs`:
  - `AcceptsFiles` and `DropFiles`: in Edit, one video goes to `EditorViewModel.OpenAsync`. An image or several files show the notice.
  - A new constructor argument, `EditorViewModel`.
- Modify `App.xaml.cs` (one `GpuWorkGate` shared by the queue and the editor), `SelfTest.cs` and `Strings.{Es,En,PtBr}.cs`. The `Edit_*` keys include `Edit_VideoFileFilter`. Remove `Edit_Empty`.
- Tests: `TabsTests.cs` (the drop cases) and `LayoutPlacementTests.cs` (Edit fits in the three layouts at their minimum sizes).
- Playback: ▶ uses a `MediaPlayer` on the source, with `Volume = Volume/100` (clamped to 1). On `MediaFailed` it is disabled with `Edit_PlayUnavailable`.
- [ ] Tests:
  - `Drop_video_in_edit_opens_it`.
  - `Drop_image_in_edit_refused`.
  - `Drop_two_in_edit_refused`.
  - `Enhance_drop_unchanged`.
  - The layouts fit.
  - The App suites pass.

## Task 11 — Self-test case and closing report (main model)

- `SelfTest.cs`: on a short clip, trim 2–6 s, one 2x section 3–4 s, crop 9:16 and volume 50. Check the duration (5 s ± 1 frame), the size and the audio.
- Speed: a 1080p 4x section against today's 30→120 conversion.
- `docs\m21-cierre.md`: what was checked, what was not (the look of 4x and the sound of `atempo` at 4x, as the user judges them), and the commits.
