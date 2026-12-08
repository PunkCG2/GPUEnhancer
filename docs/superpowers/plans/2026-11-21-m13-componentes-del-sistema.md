# M13 — System components and first-run downloads: implementation plan

**Goal:** the package carries neither ffmpeg nor .NET. The app uses the system's ffmpeg or downloads it on first run behind a progress panel; a native launcher uses the system's .NET or downloads it behind its own progress window.

**Architecture:** a verified downloader in the engine (size and SHA-256 checked before anything is extracted), a new ffmpeg search order with a usability check, a blocking download panel in the app, and a small native launcher (`GpuEnhancer.exe`) that finds or fetches .NET and then starts `app\GpuEnhancer.exe`.

**Spec:** `docs/superpowers/specs/2026-11-21-componentes-del-sistema-design.md` (approved 2026-11-21). `DirectML.dll` stays in the package: nothing about DirectML is built.

## Global constraints

- Fixed downloads, nothing else ever leaves or enters:
  - ffmpeg: `https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip`, 113.9 MB, SHA-256 `b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd`. The exact byte size is taken from the server's `Content-Length` by the main model before the constant is committed.
  - .NET: `https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip` (36 980 907 bytes) and `https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.zip` (39 170 881 bytes), each with the SHA-512 Microsoft publishes in `release-metadata/10.0/releases.json`.
- **Subagents download nothing from the internet.** Tests use a local HTTP server on `127.0.0.1` and small files made by the tests. The real downloads are done by the main model at the end.
- HTTPS only in production code paths; certificate errors are never ignored; no URL comes from a file, an argument or an environment variable.
- Nothing is extracted or executed before its size and hash match. Extraction never writes outside its destination folder.
- No user data in any request. User-Agent `GpuEnhancer/<version>`.
- Tests with `--blame-hang-timeout 5m`; one GPU suite at a time. No git commands by subagents. `tests\media`, `third_party\` and `dist\` untouched.
- Texts of the app in the three catalogues with the same keys; XAML holds no literal text.

## Review focus

1. A download that is cut, stalls, is too long, or has the wrong hash leaves nothing usable behind and can be retried.
2. Cancelling at any moment leaves no partial file and a responsive program.
3. An archive with entries that escape the destination (`..\`, absolute paths, drive letters) writes nothing outside it.
4. Folders with spaces and non-ASCII characters; a folder that cannot be written (falls back to `%LOCALAPPDATA%\GpuEnhancer\`).
5. With everything already in the system, nothing is downloaded and no window or panel appears.

## Task 1 — Engine: verified downloads and the ffmpeg search (parallel with Task 3)

**Files:** create `src/GpuEnhancer.Engine/Components/VerifiedDownload.cs`, `FfmpegProvider.cs`; modify `Ffmpeg/FfmpegLocator.cs`, `Text/EngineText.{Es,En,PtBr}.cs`; tests in `tests/GpuEnhancer.Engine.Tests`.

**Produces:**
```csharp
public readonly record struct DownloadProgress(long ReceivedBytes, long TotalBytes);

/// One file to extract: the archive entry whose path ends with EntrySuffix (exactly one must match) goes to TargetName.
public sealed record ArchiveEntry(string EntrySuffix, string TargetName);

public sealed record DownloadSpec(Uri Url, long SizeBytes, string Sha256Hex, IReadOnlyList<ArchiveEntry> Entries);

public static class VerifiedDownload
{
    /// Downloads to "<targetDirectory>.partial", checks size and SHA-256, extracts only the listed entries into a
    /// staging folder and moves it to targetDirectory. Throws EngineException with a clear message on any failure;
    /// OperationCanceledException on cancel. Leaves no partial file or folder behind in either case.
    public static Task FetchAsync(DownloadSpec spec, string targetDirectory, IProgress<DownloadProgress>? progress,
        CancellationToken cancel, HttpMessageHandler? handler = null, bool allowHttpForTests = false);
}

public sealed record FfmpegLocation(string Directory, string FfmpegPath, string FfprobePath);

public static class FfmpegProvider
{
    public static DownloadSpec Spec { get; }                       // the gyan.dev 9.1 archive
    /// PATH first, then "<appDirectory>\ffmpeg", then "%LOCALAPPDATA%\GpuEnhancer\ffmpeg". A place counts only when
    /// ffmpeg.exe and ffprobe.exe are both there and "ffmpeg -hide_banner -encoders" lists h264_nvenc, hevc_nvenc
    /// and aac. null when none is usable.
    public static FfmpegLocation? FindUsable(string appDirectory, string? pathValue, string localAppData);
    /// "<appDirectory>\ffmpeg" when that folder can be created and written, else "%LOCALAPPDATA%\GpuEnhancer\ffmpeg".
    public static string InstallDirectory(string appDirectory, string localAppData);
    public static Task<FfmpegLocation> DownloadAsync(string appDirectory, string localAppData,
        IProgress<DownloadProgress>? progress, CancellationToken cancel);
}
```
- `FfmpegLocator.Find` keeps its signature and its rule about non-absolute PATH entries, and returns the tool from the location `FfmpegProvider.FindUsable` chose (cached for the process; `FfmpegLocator.Reset()` clears the cache after a download). The order changes: PATH now comes before the application's own copy. Update the tests that pinned the old order.
- The response is read with a hard cap at `SizeBytes`: one byte more is a failure. `Content-Length`, when present, must equal `SizeBytes` before the body is read. Redirects are followed only to `https` (or to the same test host when `allowHttpForTests`).
- Entries are extracted by suffix match to fixed target names: no entry path is ever used as a file path.
- ffmpeg entries: suffixes `/bin/ffmpeg.exe`, `/bin/ffprobe.exe`, `/LICENSE` → `ffmpeg.exe`, `ffprobe.exe`, `LICENSE.txt`.
- New messages: `Err_DownloadFailed` ({0} detail), `Err_DownloadWrongSize`, `Err_DownloadWrongHash`, `Err_DownloadBadArchive` ({0} missing entry), `Err_FfmpegUnusableAfterDownload`.

**Tests (first; local `HttpListener` on 127.0.0.1, a ZIP built by the test):** good download gives the listed files and nothing else; wrong hash, wrong `Content-Length`, a body longer than announced, a body cut short, a connection closed mid-way, a 404, a redirect to another scheme: each throws `EngineException`, and afterwards neither the target folder nor any `.partial` exists; cancel mid-download gives `OperationCanceledException` and no leftovers; an archive holding `..\evil.exe` and `C:\evil.exe` beside the wanted entries writes only the wanted targets; zero or two matches for a suffix fails; an existing target folder is replaced only after success; a second fetch after a failure works. `FindUsable`: PATH with a usable fake ffmpeg wins; PATH with ffmpeg that lacks NVENC is skipped for the app copy; only ffmpeg.exe without ffprobe.exe does not count; nothing gives null. (A fake ffmpeg is a small script-free executable or a `.cmd`? No: use the real ffmpeg from PATH for the positive case and a copy of a tiny test .exe that prints no encoders for the negative case; say in the report what you used.) `InstallDirectory` with a read-only app folder gives the LOCALAPPDATA path.

## Task 3 — Native launcher (parallel with Task 1)

**Files:** create `src/launcher/` (`launcher_lib` static library: `dotnet_locator.{h,cpp}`, `download.{h,cpp}`, `hashing.{h,cpp}`, `extract.{h,cpp}`, `paths.{h,cpp}`; `launcher.vcxproj` for the exe: `main.cpp`, `progress_window.{h,cpp}`, `texts.{h,cpp}`, `launcher.rc`, manifest) and `tests/launcher/` (`launcher_tests.cpp`, `launcher_tests.vcxproj`, `run_tests.ps1` with the local server).

**Behaviour:** as in the spec, section ".NET y el lanzador nativo".
- .NET is "present" in a root when `<root>\dotnet.exe`, `<root>\host\fxr\<10.x.y>\hostfxr.dll`, `<root>\shared\Microsoft.NETCore.App\<10.x.y>\` and `<root>\shared\Microsoft.WindowsDesktop.App\<10.x.y>\` exist with major version 10. Roots, in order: the system (`%ProgramFiles%\dotnet`, and the `DOTNET_ROOT` already in the environment if any), `<launcher folder>\dotnet`, `%LOCALAPPDATA%\GpuEnhancer\dotnet`.
- System .NET: start `app\GpuEnhancer.exe` leaving the environment alone. Private .NET: set `DOTNET_ROOT` to that root for the child. Arguments are passed on unchanged (the raw tail of `GetCommandLineW`). `lpApplicationName` is the full path; the command line quotes it.
- Download: WinHTTP, HTTPS only, default certificate checks, hard cap at the expected size, SHA-512 with BCrypt computed on the downloaded file through a handle kept open without write or delete sharing until extraction ends.
- Extraction: `%SystemRoot%\System32\tar.exe` by its full path (never searched in PATH), via `CreateProcessW` without a shell, into `<target>.partial`; then check the four presence conditions above and rename to `<target>`. Any failure removes `<target>.partial`.
- Hardening: `SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32)` first thing; static CRT (`/MT`); manifest `asInvoker`, DPI aware; Control Flow Guard, `/DYNAMICBASE`, `/NXCOMPAT`, `/GS`, `/sdl`, warnings level 4 as errors; no `system()`, no shell, no temp files outside the target's parent folder.
- One download at a time per machine user: a named mutex; a second launcher waits for the first and then starts the app.
- The only test hooks: environment variable `GPUENH_LAUNCHER_FORCE_PRIVATE=1` (ignore the system's .NET, so the download path can be exercised on a machine that has .NET) and `GPUENH_LAUNCHER_NO_START=1` (do everything but start the app; exit 0). Neither changes a URL, a hash or a destination outside the two allowed roots.
- Window: native dialog with what is downloaded, from where, a progress bar, megabytes, Cancel; on failure the reason, Retry and Close. Texts in Spanish, English and Brazilian Portuguese by the Windows UI language.
- Exit codes: 0 app started (or `NO_START`), 1 failure shown to the user, 2 cancelled, 3 `app\GpuEnhancer.exe` missing.

**Tests — security:** a file with a wrong SHA-512 is rejected and deleted; a body one byte longer than expected is rejected at the cap; `http://` and a redirect from https to http are refused by the pinned-download function; the tar step is given an archive with `..\x`, `C:\x` and a symlink entry and nothing appears outside the destination; a `tar.exe` planted in the launcher's folder and at the front of PATH is not the one run; a `DirectML`-style planted DLL next to the launcher (`winhttp.dll`, `bcrypt.dll` named dummies) is not loaded; the downloaded file cannot be opened for writing by another process while it is hashed and extracted; the command line built for the child round-trips arguments with spaces, quotes, trailing backslashes and non-ASCII text; an app path with spaces is not started through an unquoted prefix (plant `C:\...\Rtx.exe`-style prefix file in the test folder).

**Tests — stability:** server closes mid-body, server stalls (timeout fires, error shown, no hang), 404, 500, no server at all: each ends with exit 1 semantics from the library, no `.partial` left, and a retry against a good server succeeds; cancel before, during and right at the end of the download leaves nothing; a half-written `dotnet` folder (missing `hostfxr.dll`) counts as absent and is replaced; a target folder that cannot be written falls back to LOCALAPPDATA (use an injected root, never the real profile); two launchers at once produce one download; launcher folder with spaces, `ñ`, an emoji and a path over 260 characters; `app\GpuEnhancer.exe` missing gives exit 3 and a message; with .NET present the launcher shows no window, starts the app in under 200 ms and passes the arguments; 50 consecutive runs with .NET present leave no launcher process behind.

The library takes URLs, sizes, hashes and roots as parameters so the tests can point it at `http://127.0.0.1:<port>`; the production `main.cpp` passes only the compiled-in HTTPS constants.

## Task 2 — App: the download panel (after Task 1)

**Files:** `Services/EnhancerService.cs`, `IEnhancerService.cs`, `ServiceTypes.cs`, `ViewModels/QueueViewModel.cs` (+ a small `DownloadViewModel`), `Controls/DownloadPanel.xaml(.cs)`, `MainWindow.xaml`, `Strings.*.cs`, `SelfTest.cs`, the fake service and tests.

- Startup no longer fails when ffmpeg is missing: `StartupInfo` reports `FfmpegMissing`. The window then shows the panel over everything (the rest disabled) and starts `IEnhancerService.DownloadFfmpegAsync(IProgress<DownloadProgress>, CancellationToken)` at once; when it ends, startup runs again.
- Panel: title, what and from where (host name and size), progress bar, "x of y MB", **Cancelar**. Failure or cancel: the reason, **Reintentar** and **Cerrar**; after Cerrar the header shows the missing-ffmpeg state with a **Descargar ffmpeg** button, and processing stays disabled with its reason.
- `--selftest` and the console never download: a missing ffmpeg is an error message and a non-zero exit.

**Tests:** view model with the fake service: panel visible and commands disabled while downloading; progress text; success re-runs startup and hides the panel; failure shows reason and Retry; cancel; Cerrar leaves the retry button; nothing shown when ffmpeg is present. Layout test: the panel covers the window in the three layout modes.

## Task 4 — Publish script and licences (after Tasks 2 and 3)

- `tools\publicar.ps1`: builds the launcher; publishes the app framework-dependent (`--self-contained false`) into `dist\GpuEnhancer\app\`; copies the launcher to `dist\GpuEnhancer\GpuEnhancer.exe`; removes every ffmpeg step and the `-SinFfmpeg` switch; keeps the model, licence and debug-file steps; `LICENCIAS.txt` at the root with a section "se descargan si hacen falta" for ffmpeg and .NET; checks `app\GpuEnhancer.exe fruc-worker --probe` and that the launcher with `GPUENH_LAUNCHER_NO_START=1` exits 0; ZIP and summary as before.

## After the tasks (main model)

Review every diff, the launcher line by line for the security list above. Run all suites and the launcher tests. Real downloads, each announced: ffmpeg from the published folder with ffmpeg removed from `PATH`, then an image and a video; .NET with `GPUENH_LAUNCHER_FORCE_PRIVATE=1`, then check the app loaded its runtime from `dotnet\` and a 120 fps video works. Measure the package. Write `docs/m13-cierre.md`.
