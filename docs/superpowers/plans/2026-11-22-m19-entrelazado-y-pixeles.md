# M19 — Interlaced sources and non-square pixels: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development. The implementer is Haiku; the main model measures, reviews and commits.

**Goal:** an interlaced video is deinterlaced automatically, and a video with non-square pixels comes out with the shape it is displayed with.

**Architecture:** the probe learns two more facts (interlaced; the pixel aspect ratio) and reports the display size as the video's size. One function builds the source filters (deinterlace, then square pixels) and every path that reads a video through ffmpeg uses it: the pipeline's decoder, the frame extractor, and the "original" half of the preview.

**Tech stack:** C# / .NET 10, xUnit, ffmpeg.

**Spec:** `docs/superpowers/specs/2026-11-22-entrelazado-y-pixeles-design.md`.

## Global constraints

- Deinterlace filter, exactly: `bwdif=mode=send_frame:parity=auto:deint=interlaced`. Added only when ffprobe's `field_order` is `tt`, `bb`, `tb` or `bt`. The frame rate and the frame count do not change.
- Display size from the coded size and `sample_aspect_ratio` `n:d`: when `n > d` the width becomes `width × n / d`; when `n < d` the height becomes `height × d / n`; each changed side is rounded to the **nearest even** number. A missing ratio, `1:1`, `0:1`, or anything unparsable leaves the size as it is. Rotation is applied after, as today.
- Square-pixel filter, exactly: `scale=<W>:<H>:flags=lanczos,setsar=1` with the display size before rotation. Added only when the display size differs from the coded size.
- Filter order in the decoder: deinterlace, the existing `fps=` (variable rate), square pixels, the existing crop to even sides.
- A progressive, square-pixel video gives exactly the argument lists it gives today, in every path.
- Texts of the app in the three catalogues with the same keys. Code comments in English.
- The subagent runs no git commands, downloads nothing, and never writes under `tests\media`, `third_party\` or `dist\`.
- Tests with `--blame-hang-timeout 5m`; one GPU suite at a time. Build: `dotnet build RtxEnhancer.sln -c Release`.

## Review focus

1. A rotated phone video (90°) with square pixels: unchanged.
2. A video whose display size has an odd side after the ratio: rounded to even, never cropped twice.
3. Variable frame rate together with interlacing: both filters, in the order above.
4. `sample_aspect_ratio` values `0:1`, `N/A`, missing: treated as square.
5. The size the app shows, the size the upscaler is created for and the size of the frames the decoder sends are the same number in every path.

---

## Task 1 — Probe, source filters and their three users

**Files:** modify `src/RtxEnhancer.Engine/Video/VideoInfo.cs`, `Video/VideoProbe.cs`, `Video/FfmpegArguments.cs`, `Media/VideoFrameExtractor.cs`, `src/RtxEnhancer.Cli/Program.cs` (the `probe` printout), `src/RtxEnhancer.App/Services/ServiceTypes.cs`, `EnhancerService.cs` (`ProbeAsync` and the preview's original half), `src/RtxEnhancer.App/ViewModels/QueueItemViewModel.Options.cs` (`FileInfoText`), `src/RtxEnhancer.App.Logic/Localization/Strings.{Es,En,PtBr}.cs`; tests in `tests/RtxEnhancer.Engine.Tests` (`VideoProbeTests.cs`, `FfmpegArgumentsTests.cs`, `FfmpegPipePipelineTests.cs`, the frame extractor's tests), `tests/RtxEnhancer.App.Tests` (`EnhancerServiceTests.cs`, `QueueItemViewModelTests.cs`), `tests/RtxEnhancer.App.Logic.Tests/StringsTests.cs`.

**Produces:**
```csharp
// VideoInfo: three new members at the end, with defaults so existing constructions compile.
bool IsInterlaced = false,
int CodedWidth = 0, int CodedHeight = 0    // the stored size, before the pixel aspect ratio and the rotation; 0 = same as displayed

// FfmpegArguments
/// The filters every reader of a source video applies first: deinterlace when the source is interlaced, then the
/// resize to square pixels when its pixels are not square. Empty for a progressive, square-pixel video.
public static IReadOnlyList<string> SourceFilters(VideoInfo info);

// App: MediaInfo gains a last optional member
bool IsInterlaced = false
```
- `VideoProbe.Parse`: read `field_order` and `sample_aspect_ratio`; `Width`/`Height` are the display size (ratio applied to the coded size, then the rotation swap); `CodedWidth`/`CodedHeight` hold the stored size when it differs. The colour matrix guess keeps using the **coded** height.
- `FfmpegArguments.Decoder`: `SourceFilters(info)` first, then `fps=`, then the crop. Note the square-pixel filter sits between `fps=` and the crop: `SourceFilters` returns the two filters separately so the decoder can order them as the constraints say (or give the decoder its own ordering helper — the result must match the constraints).
- `VideoFrameExtractor`: the source filters before its own `scale=` (one `-vf` chain).
- `EnhancerService.PreviewVideo`: the original half gets the deinterlace filter before its `scale=` when the media is interlaced (its `scale=` already goes to the display-based size).
- `FileInfoText`: adds the word from `Option_Interlaced` ("entrelazado" / "interlaced" / "entrelaçado") for an interlaced video, in the style of the other parts of that line.
- Console `probe`: a line `Entrelazado: sí` / `no`, and `Resolución` shows the display size.

**Tests:**
- Probe (JSON in the test): `Sar_8_9_makes_720x480_into_720x540`; `Sar_32_27_makes_720x480_into_854x480`; `Sar_1_1_0_1_missing_and_garbage_leave_the_size`; `Rotation_is_applied_after_the_ratio`; `Field_order_tt_bb_tb_bt_are_interlaced_and_progressive_unknown_missing_are_not`.
- Arguments: `Progressive_square_source_gives_the_same_decoder_arguments_as_before` (literal list); `Interlaced_source_starts_with_bwdif`; `Non_square_source_scales_to_the_display_size_and_sets_sar_1`; `Order_is_deinterlace_fps_scale_crop` (interlaced + variable rate + non-square + odd side).
- With ffmpeg and the GPU (sources made in the test with `lavfi`, as other tests make theirs — interlaced: `testsrc2=s=720x480:r=60000/1001:d=1` through `interlace=scan=tff`, MPEG-2 with `-flags +ildct+ilme`; anamorphic: `setsar=32/27`): `Anamorphic_source_at_2x_is_1708x960_with_square_pixels` (ffprobe of the result); `Interlaced_source_keeps_its_frame_count`; `Deinterlaced_frame_has_less_line_to_line_difference_than_the_raw_frame` (mean absolute difference between each line and the next, on one frame decoded with the decoder arguments, against the same frame decoded without the filter); `Extracted_frame_of_an_anamorphic_source_has_the_display_shape`.
- App: `Probe_reports_interlaced_and_the_display_size`; `File_info_says_interlaced`; `Preview_of_an_interlaced_anamorphic_source_runs_and_both_halves_have_the_same_size`.

Run: the engine, console and app suites, one at a time → all pass.

## Task 2 — Close (main model)

- [ ] Review the diff; the four suites.
- [ ] Measure VSR 2x on a 60 s DVD-like source (interlaced, anamorphic) before and after, and on a progressive source (must not change).
- [ ] Look at one frame of the result of the interlaced source.
- [ ] `tools\publicar.ps1`; `docs/m19-cierre.md`; commit.
