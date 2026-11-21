# M11 — Generative upscaling: implementation plan

**Goal:** offer `realesr-general-x4v3` as an optional upscaling method for images and video, next to VSR.

**Architecture:** a second implementation of the engine interface `IVsr` (`GenerativeUpscaler`, ONNX Runtime + DirectML). Jobs carry `Method`. A small factory picks the implementation; pipelines, FRUC, preview and queue stay as they are.

**Spec:** `docs/superpowers/specs/2026-11-21-escalado-generativo-design.md`. Evidence: `docs/sr-generativo-conclusiones.md`. Working reference code: `spikes/sr_onnx/Program.cs`.

## Global constraints

- Model files, already prepared and outside git: `third_party\realesrgan_model\prepared\real_esrgan_general_x4v3.onnx` and `real_esrgan_general_x4v3.data`. The `.onnx` names the `.data` file inside it: the two file names must never change and must sit in one folder.
- Model: input `[1,3,H,W]` float32 RGB 0..1, output `[1,3,4H,4W]`. Always 4x.
- Package: `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4. Session options for DirectML: `EnableMemoryPattern = false`, `ExecutionMode = ORT_SEQUENTIAL`, `AppendExecutionProvider_DML(0)`.
- Limits: input side at most 2048; intermediate 4x side at most 8192; requested scale at most 4.
- Texts in three catalogues with the same keys. XAML holds no literal text. Icons through `Glyphs`.
- Default method is VSR everywhere. Nothing changes for a job that does not ask for the generative method.
- Tests always with `--blame-hang-timeout 5m`. One test run at a time (one GPU). No git commands by subagents.

## Review focus

1. Model files missing: the option is unavailable with a clear reason; no exception reaches the user.
2. Input larger than 2048 per side: rejected before any process starts, with a clear message.
3. A VSR job and a generative job in the same process, in both orders (NGX and DirectML together).
4. Odd sizes and non-integer scales (1.5x, 3x, exact): output has exactly the requested size.
5. Alpha of images is kept; NV12 colour (BT.601/709, limited/full range) round-trips without a colour shift.

## Task 1 — Engine

**Files:** create `src/RtxEnhancer.Engine/Upscaling/UpscaleMethod.cs`, `GenerativeUpscaler.cs`, `FrameConvert.cs`, `AreaResampler.cs`, `Upscalers.cs`; modify `RtxEnhancer.Engine.csproj`, `Imaging/ImageJob.cs`, `Imaging/ImageProcessor.cs`, `Video/VideoJob.cs`, `Video/FfmpegPipePipeline.cs`, `Text/EngineText.{Es,En,PtBr}.cs`; tests in `tests/RtxEnhancer.Engine.Tests`.

**Produces:**
```csharp
public enum UpscaleMethod { Vsr, Generative }

public static class GenerativeUpscaler
{
    public const int Factor = 4;
    public const int MaxInputSide = 2048;
    public const string ModelFolderName = "models";
    public const string ModelFileName = "real_esrgan_general_x4v3.onnx";
    public const string ModelDataFileName = "real_esrgan_general_x4v3.data";
    public static string DefaultModelDirectory { get; }            // <AppContext.BaseDirectory>\models
    public static bool IsAvailable(string modelDirectory, out string reason);   // both files exist
    public static IVsr Create(string modelDirectory, int inWidth, int inHeight, int outWidth, int outHeight,
        PixelFormat format, ColorSpace colorSpace);                 // throws EngineException
}
// ImageJob and VideoJob: two new LAST optional parameters
//   UpscaleMethod Method = UpscaleMethod.Vsr, string? ModelDirectory = null   (null = DefaultModelDirectory)
```
- `Upscalers.Create(core, job fields…)` (internal): returns `core.CreateVsr(...)` for `Vsr`, `GenerativeUpscaler.Create(...)` for `Generative`. `ImageProcessor` and `FfmpegPipePipeline` call it where they call `core.CreateVsr` today.
- Validation: the checks `caps.VsrAvailable` and the quality range apply only to `Vsr`. For `Generative`: model available, input sides ≤ `MaxInputSide`; size computed with max scale 4 and max dimension 8192.
- One ONNX session per model path, shared and reused across jobs (opening costs about 0.4 s); `Run` is thread-safe.
- Per frame: bytes → float RGB planar (NV12 through the job's `ColorSpace`; RGBA directly) → `session.Run` → area downscale to the output size when it is not exactly 4x → bytes. Alpha of RGBA output is set to 255 (the caller replaces it, as with VSR).
- Errors from ONNX Runtime become `EngineException` with new keys `Err_GenerativeModelMissing` ({0} = folder), `Err_GenerativeInputTooLarge` ({0}x{1}, {2} = limit), `Err_GenerativeFailed` (detail = the runtime message).

**Tests (write first):** `AreaResampler` (identity at same size; exact 2:1 and 4:1 means; constant stays constant at a non-integer ratio); `FrameConvert` (NV12 → RGB → NV12 round trip within ±2 for the four colour spaces; RGBA round trip exact); `GenerativeUpscaler.IsAvailable` false with reason on an empty folder; with the real model: image 64×48 RGBA at 4x, 2x, 1.5x, 1x and exact 100×70 gives the exact size and a non-constant picture; NV12 64×48 → 128×96; input 2049 wide rejected; `ImageProcessor` and `FfmpegPipePipeline` with `Method = Generative` produce files of the right size; a missing model folder gives `EngineException` with the folder in the message.

## Task 2 — Console

**Files:** `src/RtxEnhancer.Cli/CliOptions.cs`, `Program.cs`, the usage text; tests in `tests/RtxEnhancer.Cli.Tests`.

- `--method vsr|generative` for `image` and `video`; default `vsr`; invalid value is a usage error.
- With `generative`, the core is created without VSR (`enableVsr: false`) and `--quality` is ignored.
- `rtxenh info` prints one more line: whether the generative method is available and, if not, why.
- The console copies the model folder and the ONNX Runtime libraries to its output (it is also the app's FRUC worker: the app must leave them out of `worker\`).

**Tests:** end to end with the real GPU: `image --method generative --scale 2` and `video --method generative --scale 2 --start 0 --duration 1` give outputs of the right size; unknown method fails with the usage message; `info` shows the line.

## Task 3 — App

**Files:** `Services/ServiceTypes.cs` (`JobRequest` gets `MethodChoice Method`), `Services/EnhancerService.cs`, `IEnhancerService` (startup info: generative available + reason), `ViewModels/QueueItemViewModel*.cs`, `QueueViewModel.cs`, `Controls/SettingsPanel.xaml`, `Controls/Glyphs.cs`, `Strings.*.cs`, `RtxEnhancer.App.csproj` (copy `models\`, skip `DirectML.Debug.dll`, keep ONNX files out of `worker\`), fakes and tests.

- Settings panel, above "Escala": title "Método" and two choice buttons, `RTX VSR` and `Generativo` (same `ChoiceItem` style as the scale buttons). Unavailable → disabled with its reason as tooltip.
- A warning icon (`0xE7BA`) beside the selector, visible only when `Generativo` is selected; tooltip from `Settings_MethodGenerativeTip`.
- With `Generativo`: quality disabled; the row summary adds the method name; "Aplicar a todos" copies the method; rows whose input is larger than 2048 per side cannot select it (disabled with reason).
- "Limpiar imagen" unticked at 1x still means no upscaling: the method selector is disabled then.
- `StartupInfo` gains `GenerativeAvailable` and `GenerativeReason`; the header text does not change.

**Tests:** view-model rules above with the fake service; one real-GPU service test per kind (image and video preview with the generative method); a VSR preview followed by a generative preview and a VSR preview again in the same shared service.

## After the tasks (main model)

Review each diff; run all suites; measure image 656×519 and video 640×360 end to end with both methods; check in the running app: selector, warning, disabled quality, preview, VSR then generative; write `docs/m11-cierre.md`.
