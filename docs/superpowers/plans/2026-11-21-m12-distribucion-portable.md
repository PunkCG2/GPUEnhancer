# M12 — Portable distribution: implementation plan

**Goal:** deliver GPU Enhancer as `dist\GpuEnhancer-1.0.0-win-x64.zip`: unzip and run, .NET included, no installer.

**Architecture:** the app's own output folder, published self-contained, plus ffmpeg and the generative model. The FRUC worker becomes `GpuEnhancer.exe fruc-worker` (no `worker\` folder). The generative method checks all its files and is disabled, with a reason, when one is missing or the model cannot be opened.

**Spec:** `docs/superpowers/specs/2026-11-20-distribucion-portable-design.md` (approved 2026-11-21).

## Global constraints

- Three tasks, in series: they share one build and the single GPU.
- Tests always with `--blame-hang-timeout 5m`, one run at a time. No git commands by subagents.
- Nothing is ever published or built into a project's `bin` or `obj` by the publish script: it uses its own folders under `dist\`.
- `tests\media` is the user's personal media: never written to, never committed. `third_party\` and `dist\` stay out of git.
- Texts in the three catalogues with the same keys; XAML holds no literal text.
- No downloads. ffmpeg comes from `third_party\ffmpeg\` when the user has put it there.
- Folder names and file-name tags stay language-independent.

## Review focus

1. A missing generative file (any of six): the app starts, VSR works, "Generativo" is disabled and its reason names the file. No exception reaches the user.
2. A model that cannot be opened (damaged `.onnx`): the job fails with a clear message, and from then on the option is disabled with that reason; rows that had it fall back to VSR.
3. `GpuEnhancer.exe fruc-worker` must not create a window, take the single-instance mutex, or write anything but protocol bytes to stdout.
4. After running the publish script, the development build still works (FRUC included) and `git status` is clean.
5. The published folder copied elsewhere runs with no .NET-dependent file missing and finds its own ffmpeg before the one in `PATH`.

## Task 1 — Component detection for the generative method

**Files:** create `src/GpuEnhancer.Engine/Upscaling/GenerativeComponents.cs`; modify `GenerativeUpscaler.cs`, `Text/EngineText.{Es,En,PtBr}.cs`, `src/GpuEnhancer.Cli/Program.cs` (the `info` line), `src/GpuEnhancer.App/Services/EnhancerService.cs`, `IEnhancerService.cs`, `ViewModels/QueueViewModel.cs`, `QueueItemViewModel.Rules.cs`, the fake service and tests.

**Produces:**
```csharp
// No ONNX Runtime type may appear in this class (not even in a field): a missing Microsoft.ML.OnnxRuntime.dll
// must give "not available", not a load exception.
public static class GenerativeComponents
{
    // Model files, relative to the model folder; libraries, relative to the application folder.
    public static IReadOnlyList<string> ModelFiles { get; }     // the .onnx and the .data
    public static IReadOnlyList<string> LibraryFiles { get; }   // onnxruntime.dll, onnxruntime_providers_shared.dll,
                                                                // DirectML.dll, Microsoft.ML.OnnxRuntime.dll
    public static bool Check(string modelDirectory, string libraryDirectory, out string reason);
    public static void ReportOpenFailure(string modelDirectory, string message);   // remembered for the process
}
```
- `Check` returns false with the first missing file's full path in `reason` (new key `Err_GenerativeComponentMissing`, `{0}` = path), or with the remembered open failure (`Err_GenerativeUnusable`, `{0}` = message). Existence only: nothing is opened.
- `GenerativeUpscaler.IsAvailable(modelDirectory, out reason)` keeps its signature and calls `Check(modelDirectory, AppContext.BaseDirectory, …)`. `LoadModel` calls `ReportOpenFailure` when the session cannot be created.
- `IEnhancerService` gains `(bool Available, string? Reason) GenerativeStatus()`. `QueueViewModel` reads it again after a job or a preview fails and refreshes the rows: a row with the generative method selected goes back to VSR with the notice already used by "Aplicar a todos".

**Tests (write first, see them fail):** for each of the six files, a temp folder without it gives `Check` false and a reason holding that file name; all present gives true; a damaged `.onnx` (the real `.data`, 10 random bytes as `.onnx`) makes `GenerativeUpscaler.Create` throw `EngineException` and afterwards `IsAvailable` false with a reason; view model with the fake service: status turning false after a failed job moves the row to VSR and disables the option with the reason.

## Task 2 — The FRUC worker inside GpuEnhancer.exe

**Files:** create `src/GpuEnhancer.Engine/Interpolation/FrucWorkerProgram.cs`, `src/GpuEnhancer.App/Program.cs`; modify `src/GpuEnhancer.Cli/Program.cs`, `src/GpuEnhancer.App/GpuEnhancer.App.csproj`, `Services/EnhancerService.cs`, tests.

**Produces:**
```csharp
public static class FrucWorkerProgram
{
    public const string Argument = "fruc-worker";
    // args[0] is Argument. Returns the process exit code. Moved as it is from the console's RunFrucWorker.
    public static int Run(string[] args, string nativeDirectory);
}
```
- `GpuEnhancer.App.Program.Main` (`[STAThread]`, set as `<StartupObject>`): when `args[0] == FrucWorkerProgram.Argument` it returns `FrucWorkerProgram.Run(args, AppContext.BaseDirectory)` before any WPF type is touched; otherwise it creates `App`, calls `InitializeComponent()` and `Run()`.
- `EnhancerService` uses `<appDirectory>\GpuEnhancer.exe fruc-worker`. The `worker\` folder, the `StageFrucWorker` target, the `worker\` entries of `RemoveOnnxDebugFiles` and the app's `ProjectReference` to the console go away, unless a test project still needs the console built first (then say so in the report).
- The console keeps `gpuenh.exe fruc-worker` through the same `FrucWorkerProgram`.
- The app is a window program: check that `Console.OpenStandardInput/Output` and `Console.Error` work there with redirected handles. If they do not, stop and report; do not work around it silently.

**Tests:** the existing real-GPU FRUC tests of the app (preview and job at 60 and 120 fps) pass with the new worker; `GpuEnhancer.exe fruc-worker --probe` exits 0; `GpuEnhancer.exe fruc-worker --bad` exits with the usage code and writes to stderr only; a second `GpuEnhancer.exe fruc-worker --probe` runs while the app is open (no single-instance interference).

## Task 3 — Version, publish script and licences

**Files:** create `tools/publicar.ps1`, `tools/LICENCIAS.plantilla.txt`; modify `src/GpuEnhancer.App/GpuEnhancer.App.csproj` (`<Version>1.0.0</Version>`), `.gitignore` (`dist/`).

`tools\publicar.ps1 [-SinFfmpeg]`, one command, stops at the first failure with a clear Spanish message:
1. Build `src\core\gpuenh.vcxproj` in Release with MSBuild (found with `vswhere`).
2. `dotnet publish src\GpuEnhancer.App -c Release -r win-x64 --self-contained true --artifacts-path dist\obj -o dist\GpuEnhancer`. The `--artifacts-path` keeps every intermediate file out of the projects' `bin` and `obj`.
3. Read the version from the published `GpuEnhancer.exe`.
4. ffmpeg: copy `third_party\ffmpeg\bin\ffmpeg.exe`, `ffprobe.exe` and the `.dll` files beside them to where `FfmpegLocator` looks first (read `FfmpegLocator` for the exact place). Check `ffmpeg -encoders` lists `h264_nvenc`, `hevc_nvenc` and `aac`, and `ffmpeg -buildconf`: `--enable-nonfree` fails; `--enable-gpl` prints a warning. Without the folder: fail, unless `-SinFfmpeg`, which packages without ffmpeg and says so in the summary.
5. Generative model: the two files must be in `dist\GpuEnhancer\models\`. Missing: warning and "Generativo: no incluido" in the summary; not a failure.
6. `LICENCIAS.txt` from the template, plus the licence files that ship in the NuGet packages of ONNX Runtime and DirectML (copied into `dist\GpuEnhancer\licencias\`).
7. Check the folder: `GpuEnhancer.exe`, `gpuenh.dll`, `nvngx_vsr.dll`, `NvOFFRUC.dll`, `cudart64_110.dll` present; no `.pdb`, no `DirectML.Debug.dll`, no `onnxruntime.lib`; `GpuEnhancer.exe fruc-worker --probe` exits 0.
8. Compress to `dist\GpuEnhancer-<version>-win-x64.zip` (top folder `GpuEnhancer\`). Print a summary: size of the folder and of the ZIP, file count, ffmpeg and generative included or not.

**Tests:** run the script with `-SinFfmpeg`; afterwards `git status` shows no change and the development build's FRUC still works (one app FRUC test).

## After the tasks (main model)

Review each diff; all suites; copy the published folder to another path and run it: image at 2x, video at 2x, video at 120 fps, image and video with the generative method, generative at 60 fps; remove `DirectML.dll` from the copy and check the option is disabled while VSR works; measure the sizes; write `docs/m12-cierre.md`.

Not possible on this machine: a Windows without .NET installed, and the "no ffmpeg in `PATH`" check until an ffmpeg build is in `third_party\ffmpeg\`.
