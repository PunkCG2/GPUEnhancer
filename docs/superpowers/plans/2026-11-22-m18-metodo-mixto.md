# M18 — The Mixed method: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Implementers are Haiku; the main model measures, reviews and commits.

**Goal:** a third upscaling method, Mixed, that runs VSR and the generative model on every frame and blends the two results by an Intensity the user sets.

**Architecture:** one new `IVsr` in the engine wraps a VSR upscaler and a generative upscaler, runs them at the same time and blends their outputs on the CPU. `Upscalers.Create` returns it for the new method, so the image and video pipelines keep their shape. The intensity travels in the jobs and in `JobRequest`; the row view model owns the option and its rules.

**Tech stack:** C# / .NET 10, WPF, xUnit.

**Spec:** `docs/superpowers/specs/2026-11-22-metodo-mixto-design.md` (approved 2026-11-22). Measurements behind it: `docs/limpieza-conclusiones.md`.

## Global constraints

- Intensity: 10, 20, …, 90. Default 50. It is the share of the generative result.
- Blend, per byte, with `w = round(intensity × 256 / 100)` (50 → 128, 10 → 26, 90 → 230): `result = (generative × w + vsr × (256 − w) + 128) >> 8`.
- VSR and Generative do not change: same code path, same bytes, same arguments as before.
- Mixed is allowed only where both methods are: VSR available, generative available, input side ≤ 2048, and the scale and size limits of both.
- With added frames (60 / 120 fps) Mixed upscales first, like Generative.
- Texts of the app in the three catalogues with the same keys; XAML holds no literal text. Code comments in English.
- Subagents run no git commands, download nothing, and never write under `tests\media`, `third_party\` or `dist\`.
- Tests with `--blame-hang-timeout 5m`; one GPU suite at a time. Build: `dotnet build RtxEnhancer.sln -c Release`.

## Review focus

1. An error in either upscaler on the helper thread (model fails, VSR fails): it must reach the caller as the same kind of error as today, and leave no thread running.
2. Cancelling a Mixed video mid-frame: no thread, process or file left.
3. Mixed chosen, then the generative model becomes unavailable (reported after a failed job): the row falls back to VSR like a Generative row does.
4. Copying settings from a Mixed row to a row whose input is larger than 2048.
5. Pictures with transparency in Mixed: the alpha of the result is what VSR and Generative give today.

---

## Task 1 — Engine: the mixed upscaler

**Files:** create `src/RtxEnhancer.Engine/Upscaling/MixedUpscaler.cs`; modify `Upscaling/UpscaleMethod.cs`, `Upscaling/Upscalers.cs`, `Imaging/ImageJob.cs`, `Imaging/ImageProcessor.cs`, `Video/VideoJob.cs`, `Video/FfmpegPipePipeline.cs`, `Text/EngineText.{Es,En,PtBr}.cs`; tests in `tests/RtxEnhancer.Engine.Tests` (new `MixedUpscalerTests.cs`; additions to `ImageProcessorTests.cs`, `FfmpegPipePipelineTests.cs`).

**Produces:**
```csharp
public enum UpscaleMethod { Vsr = 0, Generative = 1, Mixed = 2 }

// VideoJob and ImageJob: one new optional member each, last.
int MixIntensity = 50      // Mixed only: 10, 20, …, 90 — the share of the generative result

internal static class MixedUpscaler
{
    public const int DefaultIntensity = 50;
    public static bool IsValidIntensity(int intensity);            // 10..90, multiple of 10
    /// Takes ownership of both upscalers (disposes them). They must have the same sizes and format.
    public static IVsr Create(IVsr vsr, IVsr generative, int outputBytes, int intensity);
    /// result = (generative * w + vsr * (256 - w) + 128) >> 8, w = round(intensity * 256 / 100). Vectorised.
    internal static void Mix(ReadOnlySpan<byte> generative, ReadOnlySpan<byte> vsr, Span<byte> result, int intensity);
}
```
- `Process`: VSR runs on one helper thread owned by the upscaler (started at creation, signalled per frame, joined on `Dispose`) while the generative upscaler runs on the calling thread; then `Mix` into the caller's buffer. An exception on the helper thread is rethrown on the calling thread from `Process`, with its original type.
- `Upscalers.Create` gains `int mixIntensity = MixedUpscaler.DefaultIntensity` and builds the mixed upscaler for `UpscaleMethod.Mixed`; if creating the second upscaler fails, the first is disposed.
- `Upscalers.Limits(Mixed, caps)`: the smaller scale and the smaller dimension of the two methods.
- `UpscaleMethods.DefaultOrder(Mixed)` = `UpscaleFirst`.
- Every place that tests `job.Method == UpscaleMethod.Generative` or `== UpscaleMethod.Vsr` (`ImageProcessor.cs` lines ~30, ~97, ~105; `FfmpegPipePipeline.cs` lines ~60, ~412, ~420) must treat Mixed as needing **both**: the generative input-size check, the generative availability check and the VSR availability check.
- Validation: `Err_MixIntensityRange` when the method is Mixed and the intensity is not valid ("La intensidad debe ser 10, 20, …, 90." — and its English and Brazilian Portuguese).
- RGBA: the alpha byte is blended like the others; whatever the pipeline does with alpha afterwards stays as it is.

**Tests:**
- `Mix_matches_the_formula_byte_by_byte` (random buffers of a length that is not a multiple of the vector size; intensities 10, 50, 90), `Mix_at_50_is_the_mean_within_one`, `Intensity_validity` (0, 5, 10, 55, 90, 100).
- With two fake `IVsr` (one fills its output with 200, the other with 100): `Process_blends_both_results` (intensity 50 → 150 everywhere), `Both_upscalers_run_for_each_frame`, `Error_on_the_helper_thread_reaches_the_caller` (same exception type and message), `Dispose_disposes_both_and_ends_the_thread`.
- `Limits_of_mixed_are_the_smaller_of_both`, `Mixed_upscales_first`.
- GPU: `Mixed_picture_is_the_blend_of_the_two_methods` (process one small picture three times — VSR, Generative, Mixed 50 — and check every colour byte of Mixed against the formula applied to the other two, ±1); `Mixed_video_has_the_same_frame_count_as_vsr`; `Mixed_rejects_input_over_2048`; `Mixed_with_intensity_55_is_rejected`; `Cancel_in_a_mixed_video_leaves_nothing` (follow the existing cancel test of the pipeline).

Run: `dotnet test tests/RtxEnhancer.Engine.Tests -c Release --blame-hang-timeout 5m` → all pass.

## Task 2 — Console and app service (after Task 1)

**Files:** modify `src/RtxEnhancer.Cli/CliOptions.cs`, `Program.cs`; `src/RtxEnhancer.App/Services/ServiceTypes.cs`, `EnhancerService.cs`, `src/RtxEnhancer.App/SelfTest.cs`; tests in `tests/RtxEnhancer.Cli.Tests`, `tests/RtxEnhancer.App.Tests/EnhancerServiceTests.cs`, `SelfTestEndToEndTests.cs`.

**Produces:**
```csharp
public enum MethodChoice { Vsr, Generative, Mixed }
// JobRequest: one new optional member, last.
int MixIntensity = 50
```
- Console: `--method` takes `mixed`; `--intensity <10..90, multiple of 10>` for `image` and `video` (default 50; a usage error without `--method mixed`). Usage errors in Spanish like the existing ones. Help text updated.
- Service: `ToEngineMethod` maps Mixed; `ProcessAsync` **and `PreviewAsync`** (image and video) pass the method and `MixIntensity` to the jobs; `ComputeSize` applies to Mixed the generative input check (`Msg_GenerativeInputTooLarge`) and the limits of both methods; the frame order comes from `UpscaleMethods.DefaultOrder`.
- Self-test: `--method mixed` and `--intensity N` accepted, passed to the rows.

**Tests:** parse tests for `mixed` and `--intensity` (default, valid, 55, 100, without `--method mixed`); GPU: console `Video_mixed_writes_a_video_of_the_expected_size`, service `Mixed_job_and_mixed_preview_run` (a picture and a video; the preview result exists), `ComputeSize_mixed_rejects_input_over_2048`.

## Task 3 — Row options and the settings panel (after Task 2)

**Files:** modify `src/RtxEnhancer.App/ViewModels/QueueItemViewModel.cs`, `.Options.cs`, `.Rules.cs`, `.Queue.cs`, `src/RtxEnhancer.App/Controls/SettingsPanel.xaml`, `src/RtxEnhancer.App.Logic/Localization/Strings.{Es,En,PtBr}.cs`; tests in `tests/RtxEnhancer.App.Tests/QueueItemViewModelTests.cs`, `ExportControlsTests.cs` (or a new `MixedControlsTests.cs`), `tests/RtxEnhancer.App.Logic.Tests/StringsTests.cs`.

**Produces:**
```csharp
public int MixIntensity { get; set; }          // 10..90 step 10, default 50; snaps and clamps; affects the preview
public bool IsMixIntensityVisible { get; }     // the effective method is Mixed
```
- `MethodOptions`: VSR, Generative, Mixed (`_methodMixed`). Mixed is enabled only when Generative is enabled for the row **and** VSR is not blocked; its disabled reason is the generative one when that is what blocks it, else the VSR one.
- Everything a row does today because its method is Generative and that is about cost or limits applies to Mixed too: the input-size rule, the "slower" warning beside the method list, the fallback to VSR when the method stops being allowed (`.Queue.cs` lines ~74 and ~200), the startup block. The one exception: **Quality stays enabled in Mixed** (`IsQualityEnabled`), because it sets the VSR half.
- `SelectedMethod` and `MixIntensity` call `OptionChanged(affectsPreview: true)`.
- `ApplySettingsFrom` copies the intensity; a Mixed source on a row where Mixed is not allowed falls to VSR and counts as adapted.
- The request carries `MixIntensity` (the default when the method is not Mixed).
- Panel: under the method list, a slider like the export quality one (`Minimum=10 Maximum=90 TickFrequency=10 IsSnapToTickEnabled=True SmallChange=10 LargeChange=10`, value at its right, `x:Name="MixIntensitySlider"`, an `AutomationProperties.Name`), titled `Settings_Intensity`, visible with `IsMixIntensityVisible`.
- Strings: `Option_MethodMixed` (Mixto / Mixed / Misto), `Option_MethodMixedTip` (Spanish: "Mixto: mezcla el resultado de RTX VSR con el del generativo. Más intensidad limpia y alisa más; menos intensidad conserva más la imagen original y su ruido. Entrada de hasta 2048 píxeles por lado."), `Settings_Intensity` (Intensidad / Intensity / Intensidade).

**Tests:** `Mixed_is_offered_and_defaults_to_50`; `Intensity_snaps_to_tens_between_10_and_90` (4 → 10, 55 → 60, 97 → 90); `Intensity_shows_only_in_mixed`; `Quality_stays_enabled_in_mixed_and_is_disabled_in_generative`; `Mixed_is_disabled_with_the_generative_reason_when_the_input_is_too_large`; `Changing_the_intensity_restarts_the_preview`; `Request_carries_method_and_intensity`; `Copy_settings_carries_mixed_and_adapts_where_it_is_not_allowed`; window: `Slider_appears_with_mixed_and_moves_in_tens`.

## Task 4 — Close (main model)

- [ ] Review every diff; the four suites, one at a time.
- [ ] Measure by console, Mixed against Generative: 640×360 at 4x and 720×1280 at 2x, with and without 60 fps.
- [ ] Render the window with a Mixed row and look at it.
- [ ] `tools\publicar.ps1`; one Mixed video through the published app's self-test.
- [ ] `docs/m18-cierre.md`; commit.
