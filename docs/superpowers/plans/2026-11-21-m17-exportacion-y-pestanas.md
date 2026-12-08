# M17 — Export controls and the tab bar: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Implementers are Haiku; the main model measures, reviews and commits.

**Goal:** the Enhance tab gets a video quality slider, AV1, lossless WebP and audio control; the window gets the Enhance / Edit tab bar with an empty Edit tab.

**Architecture:** the engine's two jobs (`VideoJob`, `ImageJob`) take the new export choices and `FfmpegArguments` / `ImageIo` turn them into ffmpeg arguments. One table in the engine maps the 10–100 quality scale to a `-cq` per codec; its numbers come from a measurement (Task 1). The app passes the choices through `JobRequest`; the row view model owns the options and their rules. The tab bar is window layout, done in the code-behind like the three placements.

**Tech stack:** C# / .NET 10, WPF, xUnit, ffmpeg with NVENC.

**Spec:** `docs/superpowers/specs/2026-11-21-exportacion-mejorar-design.md` (approved 2026-11-21, tabs added the same day).

## Global constraints

- **Defaults change nothing in video:** with `EncodeQuality = 80`, `Audio = Original`, codec HEVC or H.264, the encoder's argument list is identical, item by item, to today's.
- Quality scales are 10, 20, …, 100. Video default 80. Image default 90 (was 92).
- AAC bitrates: 96, 128, 160, 192, 256, 320 kbps. Default 192.
- AV1 is offered only when the ffmpeg in use lists `av1_nvenc` **and** a test encode succeeds. A missing `av1_nvenc` never makes ffmpeg unusable and never triggers a download.
- None of the new options changes a preview.
- Texts of the app in the three catalogues (`Strings.Es/En/PtBr.cs`) with the same keys; engine texts in `EngineText.Es/En/PtBr.cs`; XAML holds no literal text. Code comments in English.
- Subagents run no git commands, download nothing, and never write under `tests\media`, `third_party\` or `dist\`.
- Tests with `--blame-hang-timeout 5m`; one GPU suite at a time. Build: `dotnet build GpuEnhancer.sln -c Release`.

## Review focus

1. A row set to AV1 when AV1 stops being offered (ffmpeg changed after a download, probe failed): it must fall back to HEVC, not fail at encode time.
2. Slow-motion-free but still real: a source whose audio cannot be copied into MP4, with `Audio = Original` — must still get AAC 192k as today.
3. "Lossless" ticked, then the format changed away from WebP (or "Same" on a PNG source): the flag must not reach a JPG or PNG encode, and the quality slider must come back.
4. Copying settings from a video row with audio to one without, and from a WebP row to a row whose effective format is JPG.
5. Switching to the Edit tab while a row is processing and while a file is dropped on the window: the queue goes on, the drop is ignored, nothing is lost on return.

---

## Task 1 — Measurement: the quality table (main model, GPU)

**Files:** create `spikes/export/quality_table.py`, `docs/exportacion-calidad-conclusiones.md`.

- [ ] Script: for each of 3 clips (5 s each, different content; sources read from `tests\media`, outputs to the scratchpad), make a lossless NV12 reference, then encode with `h264_nvenc`, `hevc_nvenc`, `av1_nvenc` at `-preset p5 -rc vbr -b:v 0 -pix_fmt nv12` over a sweep of `-cq` values, and measure each against the reference with ffmpeg's `ssim` filter (and `libvmaf` if this ffmpeg has it).
- [ ] Build the table: quality 80 = `-cq 20` for H.264 and HEVC (fixed). For every other step pick the HEVC `-cq` so that quality rises strictly from 10 to 100 over a useful range (10 visibly degraded, 100 short of lossless); for H.264 and AV1 pick the `-cq` whose measured score is nearest HEVC's at the same step.
- [ ] Write the conclusions: the table, the scores, file sizes per step, and encode speed of the three codecs at 1080p and 4K.

**Produces:** thirty integers, used by Task 2 as `EncoderQuality.Table`.

## Task 2 — Engine: video quality, AV1 and audio (after Task 1)

**Files:** create `src/GpuEnhancer.Engine/Video/EncoderQuality.cs`, `src/GpuEnhancer.Engine/Video/EncoderProbe.cs`; modify `Video/VideoInfo.cs`, `Video/VideoJob.cs`, `Video/FfmpegArguments.cs`, `Video/FfmpegPipePipeline.cs`, `Components/FfmpegProvider.cs`, `Text/EngineText.{Es,En,PtBr}.cs`; tests in `tests/GpuEnhancer.Engine.Tests` (`FfmpegArgumentsTests.cs`, new `EncoderQualityTests.cs`, `EncoderProbeTests.cs`, `FfmpegPipePipelineTests.cs`).

**Produces:**
```csharp
public enum VideoCodec { Hevc, H264, Av1 }
public enum AudioMode { Original, Aac, None }

// VideoJob: three new optional members, after ModelDirectory.
int EncodeQuality = 80,          // 10, 20, …, 100
AudioMode Audio = AudioMode.Original,
int AudioBitrateKbps = 192       // used with AudioMode.Aac only

internal static class EncoderQuality
{
    public const int Default = 80;
    public static bool IsValid(int quality);                 // 10..100, multiple of 10
    public static int Cq(VideoCodec codec, int quality);     // from the measured table; throws on an invalid quality
}

public static class EncoderProbe
{
    /// True when this ffmpeg lists av1_nvenc and encodes one small frame with it (exit code 0). Cached per ffmpeg
    /// path for the process. Never throws: any failure or a 10 s timeout is false.
    public static bool Av1Available(FfmpegLocation ffmpeg);
}

public static class AudioBitrates { public static IReadOnlyList<int> Allowed { get; } }   // 96,128,160,192,256,320
```
- `FfmpegArguments.Encoder` gains `int encodeQuality = EncoderQuality.Default, AudioMode audio = AudioMode.Original, int audioBitrateKbps = 192`. Encoder name: `hevc_nvenc` / `h264_nvenc` / `av1_nvenc`; `-cq` from `EncoderQuality.Cq`; `-tag:v hvc1` stays HEVC only. Audio: `Original` = today's `AudioArguments`; `Aac` = `-c:a aac -b:a <n>k` whenever the source has audio; `None` or `includeAudio: false` = `-an`.
- `FfmpegArguments.AudioIsCopied(info)` gains the mode: copied only with `Original`.
- `FfmpegPipePipeline`: `Av1MaxSide = 8192`; `CheckCodecLimit` names "AV1"; job validation throws `EngineException` for an invalid `EncodeQuality` (`Err_EncodeQualityRange`) or a bitrate outside `AudioBitrates.Allowed` (`Err_AudioBitrate`); `VideoResult.AudioReencoded` true with `Aac`, false with `None`.
- `FfmpegProvider.ListsEncoder` becomes `internal` for the probe; `ListsRequiredEncoders` unchanged.
- The probe's test encode: `-f lavfi -i color=black:s=640x360:d=0.1 -frames:v 1 -c:v av1_nvenc -f null -`.

**Tests (names and what they assert):**
- `Default_export_arguments_are_unchanged`: `Encoder(...)` with no new arguments equals a literal list written out in the test (copied from today's output for HEVC and for H.264).
- `Quality_80_is_cq_20_for_h264_and_hevc`; `Cq_falls_as_quality_rises` (strict, each codec, all ten steps); `Invalid_quality_is_rejected` (0, 5, 85, 110).
- `Av1_uses_av1_nvenc_and_no_hvc1_tag`.
- `Audio_original_copies_what_is_copyable_and_encodes_the_rest_at_192k`; `Audio_aac_always_encodes_at_the_given_rate` (source `aac`, 128 → `-c:a aac -b:a 128k`); `Audio_none_writes_an`; `Bitrate_outside_the_list_is_rejected` (100).
- GPU: `Av1_output_is_av1` (ffprobe says `av1`, frame count equal to the HEVC run; skipped when `EncoderProbe.Av1Available` is false); `Audio_none_output_has_no_audio_stream`; `Probe_is_false_for_an_ffmpeg_that_does_not_list_av1` (a fake encoder list via a stub exe is not needed: call the internal overload `Av1Available(string? encoders, Func<bool> testEncode)` with a list lacking `av1_nvenc` and assert `testEncode` is never called).

Run: `dotnet test tests/GpuEnhancer.Engine.Tests -c Release --blame-hang-timeout 5m` → all pass.

## Task 3 — Engine: lossless WebP (parallel with Task 2)

**Files:** modify `src/GpuEnhancer.Engine/Imaging/ImageJob.cs`, `Imaging/ImageIo.cs`, `Imaging/ImageProcessor.cs`; tests in `tests/GpuEnhancer.Engine.Tests` (`ImageIoTests` or the file that tests `EncodeArguments`).

**Produces:** `ImageJob` gains `bool Lossless = false` (last member). `ImageIo.Encode` and its argument builder gain `bool lossless = false`.
- Applies only when the effective output format is WebP: arguments `-c:v libwebp -lossless 1 -pix_fmt <rgba | rgb24>` and no `-quality`. For JPG and PNG the flag is ignored.
- `ImageJob.Compression` default stays 92 (the console's default does not change).

**Tests:**
- `Lossless_webp_arguments`: contains `-lossless`, `1`; does not contain `-quality`.
- `Lossless_is_ignored_for_jpg_and_png`: argument lists equal those without the flag.
- With ffmpeg: `Lossless_webp_round_trips_exactly` — a 64×64 RGBA picture with a gradient and partial alpha, written lossless and read back, equals the input byte for byte; the same without alpha.

## Task 4 — Console: the new options (after Tasks 2 and 3)

**Files:** modify `src/GpuEnhancer.Cli/CliOptions.cs`, `Program.cs` (job construction and the help text); tests in `tests/GpuEnhancer.Cli.Tests`.

- `video` only: `--encode-quality <10..100, multiple of 10>` (default 80), `--audio <original|aac|none>` (default original), `--audio-bitrate <96|128|160|192|256|320>` (default 192; an error without `--audio aac`), `--codec` also takes `av1`.
- `image` only: `--lossless` (an error when `--format` is given and is not `webp`).
- Usage errors in Spanish, in the style of the existing ones, each naming the option and the allowed values.

**Tests:** one parse test per option for the default, a valid value, and each invalid form above; `Program` passes the values into `VideoJob` / `ImageJob` (follow the existing pattern in the console tests). GPU: `Video_with_av1_and_quality_50_writes_av1` (skipped when the probe says no).

## Task 5 — App service: pass-through and the AV1 check (after Tasks 2 and 3)

**Files:** modify `src/GpuEnhancer.App/Services/ServiceTypes.cs`, `IEnhancerService.cs`, `EnhancerService.cs`; `tests/GpuEnhancer.App.Tests/FakeEnhancerService.cs`, `EnhancerServiceTests.cs`.

**Produces:**
```csharp
public enum CodecChoice { Hevc, H264, Av1 }
public enum AudioChoice { Original, Aac, None }

// JobRequest: four new optional members after Method.
int EncodeQuality = 80, bool Lossless = false, AudioChoice Audio = AudioChoice.Original, int AudioBitrateKbps = 192

// IEnhancerService
/// Whether AV1 can be encoded here: asked once after startup and again after an ffmpeg download. Runs off the UI
/// thread; false when ffmpeg is missing. Never throws.
Task<bool> Av1AvailableAsync(CancellationToken cancel);
```
- `ProcessAsync` maps the four members into `VideoJob` / `ImageJob`. `PreviewAsync` ignores them all (previews stay as they are).
- `Av1AvailableAsync` calls `EncoderProbe.Av1Available` on a worker thread, outside `_coreGate` (it uses no core).
- `FakeEnhancerService`: `public bool Av1 { get; set; }` returned by `Av1AvailableAsync`; it records the last `JobRequest` as it already does.

**Tests (GPU, `EnhancerServiceTests`):** `Aac_128_output_has_aac_audio`; `Audio_none_output_has_no_audio`; `Lossless_webp_is_larger_than_quality_90_webp_and_reads_back` ; `Preview_is_the_same_with_any_export_option` (same preview size and codec with quality 10 and 100).

## Task 6 — Row view model: the options and their rules (after Task 5)

**Files:** modify `src/GpuEnhancer.App/ViewModels/QueueItemViewModel.cs`, `.Options.cs`, `.Rules.cs`, `.Queue.cs`, `QueueViewModel.cs` (the AV1 flag on the host), `src/GpuEnhancer.App.Logic/Localization/Strings.{Es,En,PtBr}.cs`; tests in `tests/GpuEnhancer.App.Tests/QueueItemViewModelTests.cs`, `QueueViewModelTests.cs`.

**Produces (bound by Task 7):**
```csharp
public int EncodeQuality { get; set; }                 // videos; 10..100 step 10, default 80
public int ImageQuality { get; set; }                  // replaces Compression; 10..100 step 10, default 90
public bool IsImageQualityVisible { get; }             // replaces IsCompressionVisible: JPG, or WebP without Lossless
public bool Lossless { get; set; }
public bool IsLosslessVisible { get; }                 // effective format is WebP
public IReadOnlyList<OptionViewModel<AudioChoice>> AudioOptions { get; }
public OptionViewModel<AudioChoice> SelectedAudio { get; set; }
public bool IsAudioVisible { get; }                    // video with an audio track
public IReadOnlyList<OptionViewModel<int>> AudioBitrateOptions { get; }
public OptionViewModel<int> SelectedAudioBitrate { get; set; }
public bool IsAudioBitrateVisible { get; }             // IsAudioVisible and AAC selected
```
- Setters round to the nearest multiple of 10 and clamp to 10–100, follow the existing setter pattern (gate, `IsEditable`, `OptionChanged(affectsPreview: false)`).
- `CodecOptions` holds HEVC, H.264 and AV1. AV1 is in the list only when the host's flag is true; `QueueViewModel` sets the flag from `Av1AvailableAsync` after startup and after an ffmpeg download, then refreshes the rows. A row on AV1 when the flag goes false returns to HEVC. AV1 has no size limit below HEVC's.
- `ApplySettingsFrom` copies `EncodeQuality`, `ImageQuality`, `Lossless`, audio mode and bitrate. Adaptations, none of them a notice: AV1 copied where AV1 is not offered → HEVC (this one counts as adapted, like H.264); audio options on a row without audio are kept but not shown.
- The request built in `.Rules.cs` passes `Lossless` only when the effective format is WebP, and the audio members only for videos.
- New strings (three languages): `Settings_Quality` (replaces `Settings_Compression`, removed), `Settings_VideoQuality`, `Settings_Lossless`, `Settings_Audio`, `Settings_AudioBitrate`, `Option_Av1`, `Option_Av1Tip` (smaller files; some older players and TVs do not open it), `Option_AudioOriginal`, `Option_AudioOriginalTip` (kept as it is when the format allows; otherwise AAC 192 kbps), `Option_AudioAac`, `Option_AudioNone`, `Option_Kbps` ("{0} kbps").

**Tests:**
- `New_row_defaults`: video quality 80, image quality 90, lossless false, audio Original, bitrate 192.
- `Quality_setters_snap_to_tens`: 84 → 80, 85 → 90, 3 → 10, 140 → 100.
- `Lossless_shows_only_for_webp_and_hides_the_quality_slider`; `Lossless_does_not_reach_a_jpg_request` (tick on WebP, switch to JPG: request has `Lossless == false`, slider visible).
- `Av1_is_listed_only_when_the_service_offers_it`; `Row_on_av1_returns_to_hevc_when_av1_goes_away`.
- `Audio_controls_hide_for_a_video_without_audio_and_for_pictures`; `Bitrate_shows_only_with_aac`.
- `Request_carries_the_export_options` (quality 50, AV1, AAC 128 → the fake service's last request).
- `Copy_settings_carries_export_options_and_adapts_av1`.
- `Export_options_do_not_restart_the_preview`.

## Task 7 — Settings panel: the controls (after Task 6)

**Files:** modify `src/GpuEnhancer.App/Controls/SettingsPanel.xaml`; tests in `tests/GpuEnhancer.App.Tests` (a new `ExportControlsTests.cs`, window shown off screen like `LayoutPlacementTests`).

- Video block, under the codec: the quality slider (`Minimum=10 Maximum=100 TickFrequency=10 IsSnapToTickEnabled=True SmallChange=10 LargeChange=10`, value at its right as today), then the audio selector (a `ComboBox` like the codec's) and, under it, the bitrate selector.
- Image block: the existing slider bound to `ImageQuality` with the same tick settings and the `Settings_Quality` title; a `CheckBox` `Settings_Lossless` above it, visible with `IsLosslessVisible`.
- Every new control has an `AutomationProperties.Name`.

**Tests:** `Video_row_shows_quality_and_audio_and_no_image_controls`; `Webp_row_shows_lossless_and_ticking_it_hides_the_slider`; `Sliders_move_in_tens` (set the slider's `Value` to 47 → view model reads 50); `No_literal_text_in_the_new_controls` (follow `WindowLanguageTests`).

## Task 8 — The tab bar (parallel with Tasks 2–7: touches only the window)

**Files:** create `src/GpuEnhancer.App/Controls/EditPanel.xaml` (+ `.cs`), `src/GpuEnhancer.App.Logic/AppTab.cs`; modify `src/GpuEnhancer.App/MainWindow.xaml`, `MainWindow.xaml.cs`, `Strings.{Es,En,PtBr}.cs`; tests in `tests/GpuEnhancer.App.Tests/TabsTests.cs`.

**Produces:**
```csharp
public enum AppTab { Enhance, Edit }          // GpuEnhancer.App.Logic

// MainWindow
public AppTab SelectedTab { get; set; }       // default Enhance; setting it re-places the panels
```
- Header: two `RadioButton`s styled as tabs (`Tab_Enhance`, `Tab_Edit`) at the far left, before the queue buttons. The queue buttons are collapsed in Edit. Hardware text, language selector, startup error and the download button stay in both.
- `Place` in Edit: `QueuePanel`, `PreviewPanel`, `SettingsPanel`, `FooterPanel` collapsed; `EditPanel` fills everything under the header. In Enhance: `EditPanel` collapsed, the four panels exactly as today in each of the three modes. Panels are collapsed, never removed or recreated.
- `EditPanel`: one centred secondary text, `Edit_Empty`.
- `Window_DragOver` / `Window_Drop`: in Edit, effect `None` and nothing is added.
- Strings: `Tab_Enhance` (Mejorar / Enhance / Melhorar), `Tab_Edit` (Editar / Edit / Editar), `Edit_Empty` (Aquí irá el editor. / The editor will be here. / O editor ficará aqui.).

**Tests:**
- `Opens_on_enhance_with_the_four_panels_visible_and_the_edit_panel_collapsed`.
- `Edit_collapses_the_four_panels_and_the_queue_buttons_in_each_layout` (landscape, ultrawide, portrait sizes from `LayoutPlacementTests`).
- `Back_to_enhance_places_the_panels_as_before` (rows, columns and widths equal to those read before switching).
- `Queue_keeps_running_in_edit`: with the fake service holding a job, switch to Edit, release it, the row ends `Done`.
- `Drop_is_ignored_in_edit`: the queue has no new row.
- `Selection_and_options_survive_the_switch`.

## Task 9 — Close (main model)

- [ ] Review every task's diff; run the four suites one at a time; run the app and look at both tabs and every new control in the three layouts.
- [ ] Measure: AV1 against HEVC at quality 80, and quality 10 and 100 against 80, in VSR 2x and generative 2x (fps and file size).
- [ ] `tools\publicar.ps1`; process one video with AV1 + AAC and one lossless WebP with the published app.
- [ ] `docs/m17-cierre.md`; commit.
