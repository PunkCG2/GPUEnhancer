# GPU Enhancer: project document

Version 1.1.0 (tag `v1.1.0`), December 2026. Called RTX Enhancer until version 1.0.1.

This document describes the whole project in English: what it does, how it is built, how its parts fit together, what was measured, and what is still open. The working documents in `docs/` (design, plans, milestone reports) are in Spanish; this document summarizes them. Every number below was measured on one machine: an RTX 5070 Ti 16 GB, driver 621.14, Windows 11, 16 logical CPUs.

## Contents

1. [Purpose](#1-purpose)
2. [Features](#2-features)
3. [System requirements](#3-system-requirements)
4. [Architecture](#4-architecture)
5. [Processing pipelines](#5-processing-pipelines)
6. [The native core API](#6-the-native-core-api)
7. [Command-line tool](#7-command-line-tool)
8. [Desktop app](#8-desktop-app)
9. [Distribution and first run](#9-distribution-and-first-run)
10. [Building from source](#10-building-from-source)
11. [Tests](#11-tests)
12. [Performance](#12-performance)
13. [Development history](#13-development-history)
14. [Research findings](#14-research-findings)
15. [Known limits and open items](#15-known-limits-and-open-items)
16. [Licensing](#16-licensing)
17. [Repository map](#17-repository-map)

---

## 1. Purpose

GPU Enhancer is a Windows desktop application that uses an NVIDIA RTX graphics card to:

1. Enlarge and sharpen PNG, JPG and WebP images without losing detail.
2. Enlarge and improve video (mainly MP4, also MKV, AVI, FLV and others).
3. Make 60 fps and 120 fps versions of a video by generating new frames.

Later milestones added a generative upscaler, a mixed method, SDR-to-HDR10 conversion, a video edit tab, a processing queue, three languages and a portable package that installs its own dependencies.

It is meant for anyone with a compatible RTX card, not only its author. It ships as a desktop app (`GpuEnhancer.exe`) and a console tool (`gpuenh.exe`) with the same engine.

## 2. Features

### Inputs and outputs

| | Input | Output |
|---|---|---|
| Images | PNG, JPG/JPEG, WebP (animated WebP refused) | PNG, JPG, WebP, WebP lossless, or same as input |
| Video | MP4, MKV, MOV, AVI, WebM, M4V, WMV, FLV (anything FFmpeg reads as multi-frame) | MP4 with HEVC (default), H.264 or AV1 |
| Audio | any track FFmpeg reads | original copy (AAC re-encode if MP4 cannot hold it), AAC 96-320 kbps, or none |

Notes:
- Image transparency is kept in PNG and WebP. Alpha is scaled separately with bicubic, because VSR does not process it.
- H.264 output is limited to 4096 px per side and cannot carry HDR.
- AV1 is offered only when a short test encode succeeds, so it does not appear on RTX 30 and older cards.
- Subtitles are not copied.
- Variable frame rate sources are normalized to constant frame rate.
- Output never overwrites the original. Default names look like `clip_2x_60fps_hdr.mp4` or `photo_2x.jpg`.

### Upscaling

- **Scale**: 1x, 1.5x, 2x, 3x, 4x, or an exact size with the aspect ratio locked (shortcuts for 1080p, 1440p and 4K). The aspect ratio is always kept; sizes above 4x on either axis are refused. Video sizes are rounded to even numbers. Upscaling can be turned off for jobs that only add frames, convert to HDR or edit.
- **RTX VSR**: NVIDIA RTX Video Super Resolution through NGX. Quality levels 1-4 (shown as Low, Medium, High, Maximum); default 4.
- **Generative**: Real-ESRGAN general x4v3, converted to FP16 ONNX and run with ONNX Runtime 1.24.4 on DirectML. It always computes 4x and then reduces to the target size on the GPU. Input is limited to 2048 px per side. It gives clearly more detail on text and graphics, and can smooth skin to a "painted" look.
- **Mixed**: each frame goes through VSR and Generative; the two results are blended. Intensity 10-90 in steps of 10 sets the generative share (default 50).
- **Presets**: Fast = VSR quality 4. Balanced = Mixed, quality 4, intensity 50. Quality = Generative. The app shows the matching preset, derived from the current settings.

### Frame interpolation

- NVIDIA Optical Flow FRUC raises the frame rate to 60 or 120 fps.
- Every generated frame comes from two real frames, never from another generated frame.
- If the source rate times an integer lands within 0.2 % of the target, that exact multiple is used and every original frame is kept (29.97 → 59.94 / 119.88). Otherwise the exact target is used (24 or 25 → 60).
- A source that already reaches the target is refused; in the app the option is disabled with its reason.
- Order: interpolate first (default for VSR; faster, fewer repeats) or upscale first (default for Generative and Mixed).
- FRUC returns the previous frame when its confidence is too low. The app warns when more than 10 % of generated frames are repeats.
- Duplicate frames in the source are detected (`mpdecimate` criterion, at most 2 consecutive copies) and skipped, and the gap is filled with frames at the correct phases.

### HDR

- SDR to HDR10 with RTX Video TrueHDR, as the last step. Output is HEVC Main10 or AV1 10-bit, BT.2020, PQ (SMPTE 2084), limited range.
- Settings: contrast 0-200 (100), saturation 0-200 (100), middle gray 10-100 (50), peak brightness 400-2000 nits (1000).
- Video only; works with every upscaling method. The preview does not show HDR. Mastering metadata is not written.

### Automatic cleanup

- Video that declares interlacing is deinterlaced with FFmpeg `bwdif`.
- Non-square pixels are corrected to square pixels at display size, without shrinking either side (720×480 4:3 → 720×540).

### Edit tab

One video at a time:
- Trim with in and out marks.
- Up to three slow-motion sections at 2x or 4x. Frames come from the CPU (FFmpeg `minterpolate`, default, better with text) or from FRUC on the GPU.
- Slow-section audio: silence, lowered pitch, or time-stretched (`rubberband`).
- Crop with presets: Original, Free, 16:9, 9:16, 1:1, 4:3, 4:5, 21:9.
- Volume 0-200 % in steps of 10.
- The same export controls as the Enhance tab. Exports wait while the Enhance queue uses the GPU.

### Queue and preview

- Mixed queue of images and videos, each row with its own settings; "Apply to all" copies settings to rows of the same type.
- Up to 8 images run at once (half the logical CPUs, at most 8; one slot per 32 MP of output). Videos always run alone. One failure does not stop the batch.
- Batch output goes to one folder with `Video` and `Img` subfolders; name clashes get `(2)`, `(3)`.
- Before/after split preview. The video preview covers at most `min(5 s, 15 % of the duration)`.
- Single instance: launching the app again forwards the files to the running window.

### Languages

The window, engine messages and launcher are in Spanish, English and Brazilian Portuguese, switchable live. The first language is the saved one, else the Windows language. The console and native core are Spanish only.

## 3. System requirements

| | Requirement |
|---|---|
| OS | Windows 10 version 1703 or later, x64 |
| GPU | NVIDIA RTX 20 series (Turing) or newer |
| Driver | 550.58 or later (VSR; FRUC alone needs 511.65) |
| Runtime | .NET 10 Runtime and Desktop Runtime (downloaded on first run if missing) |
| FFmpeg | with `h264_nvenc`, `hevc_nvenc` and `aac` (downloaded on first run if missing) |
| AV1 output | RTX 40 series or newer |
| Frame interpolation | `NvOFFRUC.dll` and `cudart64_110.dll` added by the user (section 9); driver 522.25 or later; not available on GPUs after the RTX 50 series (NVIDIA retires the Optical Flow hardware) |
| VRAM | developed on 16 GB. 4K with added frames used 12.5 GB; it may not fit on an 8 GB card (untested) |

HDR conversion needs `nvngx_truehdr.dll` and a driver that supports it; the minimum driver is reported by NGX at run time. Only the RTX 5070 Ti was tested.

## 4. Architecture

```
GpuEnhancer.exe (native launcher)
        |
        v
GpuEnhancer.App (WPF)            gpuenh.exe (console)
  GpuEnhancer.App.Logic                |
           \                          /
            GpuEnhancer.Engine (C#, net10.0)
            - jobs, progress, cancellation
            - FFmpeg processes (decode / encode / probe)
            - upscalers: VSR, Generative (ONNX + DirectML), Mixed
            - interpolation: FRUC lanes behind IFrameInterpolator
            - P/Invoke
                     |
              gpuenh.dll (C++)
              - D3D11 device, NGX session
              - VSR, TrueHDR, FRUC
              - NV12 / RGBA / P010 conversion on the GPU
```

Key decisions:

- **Native core with a pure C API.** All NVIDIA SDKs are C/C++, so `gpuenh.dll` wraps them behind `include/gpuenh.h`. The API is frozen: since M1 it only grows (new functions, new fields at the end of structures with `struct_size`).
- **FFmpeg as external processes.** One `ffmpeg.exe` decodes to raw frames on stdout, the engine processes them, and a second `ffmpeg.exe` encodes with NVENC from stdin and takes audio from the original file. Frames travel GPU → CPU → GPU. This is simple, easy to debug, and covers every container. A zero-copy path (NVDEC → VSR → NVENC) was built as a spike and measured slower; see section 14.
- **Layered UI.** The WPF app talks only to `IEnhancerService`; `EnhancerService` is the only class that uses the engine. Logic that does not need WPF lives in `GpuEnhancer.App.Logic` and is tested without a window.
- **One FRUC per process.** Two FRUC instances in one process do not work, so extra interpolation runs in helper processes ("lanes"), started as `GpuEnhancer.exe fruc-worker` (or `gpuenh.exe fruc-worker`). When one generated frame per pair is enough (30 → 60, 60 → 120) the lane runs in process.
- **NGX limits.** NGX allows one init per process and one VSR instance per process. GPU work is serialized through gates (`GpuWorkGate`, `WeightedGate`) shared by the queue and the Edit tab.
- **DirectML calls serialized.** Concurrent calls on one DirectML session crashed the process; VSR and DirectML coexist in one process.

## 5. Processing pipelines

### Image

1. `ffprobe` identifies the file; `ffmpeg` decodes it to RGBA (one path for PNG, JPG and WebP). The ICC profile and orientation are handled.
2. The core upscales it (VSR, Generative or Mixed) directly to the target size.
3. `ffmpeg` encodes the result in the chosen format and compression (export quality in steps of 10, default 90).

### Video

1. One `ffprobe` call reads size, frame rate, duration, color matrix and range, rotation, interlacing, audio and HDR flags.
2. The decoder process outputs NV12 frames (deinterlaced and pixel-corrected when needed, VFR normalized to CFR).
3. The engine runs three stages with bounded queues: decode → process → encode. Processing is, per frame and in the chosen order, interpolation (FRUC) and upscaling (VSR, Generative or Mixed), then optionally TrueHDR. NV12 ↔ RGBA conversion runs on the GPU (D3D11 video processor; a custom shader for RGB → 10-bit YUV in HDR).
4. The encoder process receives NV12 (or P010 for HDR) on stdin and encodes with NVENC. Export quality 10-100 maps to `-cq` per codec (80 = HEVC/H.264 cq 20, AV1 cq 25). Audio is copied or re-encoded.
5. Cancel stops both processes and deletes the partial file. Progress is frames done over estimated total, with ETA.

## 6. The native core API

`include/gpuenh.h`, `GPUENH_ABI_VERSION 1`. Every function returns an `gpuenh_status`; `gpuenh_last_error_message()` gives readable text.

- **Status codes**: OK, INVALID_ARG, NO_NVIDIA_GPU, DEVICE, MISSING_DLL, DRIVER_TOO_OLD, VSR_UNAVAILABLE, OUT_OF_MEMORY, NOT_IMPLEMENTED, FRUC_UNAVAILABLE, HDR_UNAVAILABLE, INTERNAL.
- **Frame descriptor** `gpuenh_frame`: `struct_size`, memory type (`CPU` or `D3D11`), format (`RGBA8`, `NV12`, `P010` for HDR output), width, height, stride, data pointer (CPU buffer or `ID3D11Texture2D*`), timestamp in ms. The D3D11 memory type is declared to keep a zero-copy path open; the product uses CPU frames.
- **Session**: `gpuenh_session_create(nvidia_dll_dir, &s)`, `gpuenh_session_create_ex(dir, flags, &s)` (`GPUENH_SESSION_NO_VSR` skips NGX for FRUC-only jobs: 26-28 ms instead of 2.2-3.3 s), `gpuenh_session_destroy`, `gpuenh_query_capabilities` (GPU name, driver, VSR/FRUC availability, quality range 1-4, max scale 4.0, max dimension 16384), `gpuenh_nvidia_adapter_index` (matches the DirectML device id).
- **VSR**: `gpuenh_vsr_create(session, in_w, in_h, out_w, out_h, quality, &vsr)`, `gpuenh_vsr_set_colorspace(matrix, full_range)`, `gpuenh_vsr_process(in, out)`, `gpuenh_vsr_destroy`.
- **FRUC**: `gpuenh_fruc_create(session, w, h, &f)`, `gpuenh_fruc_set_colorspace`, `gpuenh_fruc_process(frame, out_timestamp_ms, out_frame, &out_repeated)` with strictly increasing timestamps, `gpuenh_fruc_destroy`. One per process.
- **HDR**: `gpuenh_hdr_query`, `gpuenh_hdr_create(session, w, h)`, `gpuenh_hdr_set_colorspace`, `gpuenh_hdr_set_settings(contrast, saturation, middle_gray, max_luminance)`, `gpuenh_hdr_process` (NV12 in, P010 out), `gpuenh_hdr_destroy`.

Rules: one thread per session; destroy VSR objects before their session. The core is built with the static CRT (`/MT`, required by `nvsdk_ngx_s.lib`), Control Flow Guard and LTCG, and takes the folder of the NVIDIA DLLs as a parameter. `GPUENH_NGX_LOG` turns on NGX logging.

## 7. Command-line tool

`gpuenh.exe` (net10.0). Exit codes: 0 success, 1 failure, 2 usage error. Progress goes to stderr. Ctrl+C cancels. Messages are in Spanish.

### Commands

| Command | Purpose |
|---|---|
| `info` | GPU, driver, availability of VSR, FRUC, Generative and HDR, and the FFmpeg path |
| `image <in>` | process an image |
| `video <in>` | process a video |
| `probe <in>` | show resolution, frame rate, duration, frames, codec, color, rotation, interlacing, audio, HDR |
| `fruc-worker` | internal helper process for interpolation lanes |

### Options for images and videos

| Option | Meaning | Default |
|---|---|---|
| `-o <out>` | output path | name derived from input |
| `--scale 1\|1.5\|2\|3\|4` | scale factor (not with `--size`) | 2 |
| `--size WxH` | exact size, aspect kept | — |
| `--quality 1-4` | VSR quality | 4 |
| `--method vsr\|generative\|mixed` | upscaling method | vsr |
| `--intensity 10-90` | generative share, Mixed only, steps of 10 | 50 |
| `--preset fast\|balanced\|quality` | sets method, quality and intensity (not with those options) | — |
| `--overwrite` | allow replacing an existing output | off |

### Image options

| Option | Meaning | Default |
|---|---|---|
| `--format same\|png\|jpg\|webp` | output format | same |
| `--compression 1-100` | JPG/WebP quality | 92 |
| `--lossless` | lossless WebP | off |

### Video options

| Option | Meaning | Default |
|---|---|---|
| `--codec hevc\|h264\|av1` | output codec | hevc |
| `--encode-quality 10-100` | export quality, steps of 10 | 80 |
| `--start <s>`, `--duration <s>` | process only a segment | whole video |
| `--fps 60\|120` | add frames | off |
| `--order interp-first\|upscale-first` | order of interpolation and upscaling | by method |
| `--no-upscale` | keep size; needs `--fps`, `--hdr` or an edit | off |
| `--audio original\|aac\|none` | audio handling | original |
| `--audio-bitrate 96..320` | AAC bitrate, with `--audio aac` | 192 |
| `--hdr` | convert to HDR10 (HEVC or AV1) | off |
| `--hdr-contrast 0-200`, `--hdr-saturation 0-200` | TrueHDR settings | 100 |
| `--hdr-middle-gray 10-100` | TrueHDR middle gray | 50 |
| `--hdr-max-nits 400-2000` | TrueHDR peak brightness | 1000 |
| `--crop x,y,w,h` | crop rectangle | — |
| `--slow start-end:2\|4[:cpu]` | slow-motion section, up to 3; `:cpu` uses `minterpolate` instead of FRUC | — |
| `--slow-audio silence\|pitch\|stretch` | audio in slow sections | silence |
| `--volume N` | volume percent, 0-200 in steps of 10 | 100 |

### Examples

```powershell
gpuenh image photo.jpg --scale 4 --format png --preset quality
gpuenh video clip.mp4 --scale 2 --fps 60 --codec av1 --encode-quality 90 --audio aac --audio-bitrate 160
gpuenh video clip.mp4 --no-upscale --hdr --hdr-max-nits 1000 --start 10 --duration 20 -o clip_hdr.mp4
gpuenh video in.mp4 --no-upscale --crop 0,0,608,1080 --slow 3.5-5:4:cpu --slow-audio stretch --volume 150
```

## 8. Desktop app

- WPF on .NET 10 with the built-in Fluent theme (`ThemeMode="System"`): it follows the Windows light/dark mode and accent color.
- Two tabs: **Enhance** (queue, settings, preview) and **Edit** (one video).
- Three layouts chosen by window shape: horizontal, ultrawide and vertical, with 5 % hysteresis.
- Header shows the detected GPU and available features; unavailable options are disabled with their reason.
- Settings are stored in `%APPDATA%\GpuEnhancer\settings.json`; crash logs in `%LOCALAPPDATA%\GpuEnhancer\logs`; previews in `%TEMP%\GpuEnhancer\preview\<pid>`.
- Single instance through a per-user mutex and named pipe.
- Self-test mode for automation: `GpuEnhancer.exe --selftest --out <dir> <inputs...>` and `--selftest --edit --out <dir> <video>`.

## 9. Distribution and first run

`tools\publicar.ps1` builds a framework-dependent portable package:

```
GpuEnhancer\
  GpuEnhancer.exe        native launcher (245 KB)
  app\                   WPF app, engine, core, RTX Video DLLs, ONNX Runtime, DirectML, models\
  LICENCIAS.txt          third-party licence list (Spanish)
  NVIDIA-EULA.txt        end-user terms for the NVIDIA components
  FRUC-SETUP.txt         how to add the FRUC DLLs for 60/120 fps (en, es, pt-BR)
  licencias\
```

v1.0.0: 72 MB folder, 43.2 MB ZIP, 28 files.

**FRUC libraries (from v1.0.1).** NVIDIA's Optical Flow licence does not allow shipping `NvOFFRUC.dll` and `cudart64_110.dll`, so the package leaves them out. `publicar.ps1` still runs `fruc-worker --probe` with them, then deletes them and fails if either is left. At start the app looks for both next to `app\GpuEnhancer.exe` (`FrucDlls.Missing`). If one is missing it skips the FRUC probe, and the 60/120 fps options and GPU slow-motion frames are disabled with a message that names the files, the folder and `FRUC-SETUP.txt`. The user downloads Optical Flow SDK 5.0.7 from NVIDIA (free NVIDIA Developer Program account), copies the two files from `NvOFFRUC\NvOFFRUCSample\bin\win64\` into `app\` and restarts. The steps are in the README and in `FRUC-SETUP.txt`.

**Launcher** (`src/launcher`, C++):
1. Restricts DLL loading to System32.
2. Looks for .NET 10 on the system, next to itself, or in `%LOCALAPPDATA%\GpuEnhancer\dotnet`.
3. If found, starts `app\GpuEnhancer.exe` (152 ms) and forwards the arguments.
4. If not, shows a progress window, downloads .NET 10.0.15 Runtime and Desktop Runtime from Microsoft over HTTPS, checks size and SHA-512 (pinned in `pinned.h`), extracts with System32 `tar.exe`, and starts the app.

**FFmpeg**: the app looks on PATH, in an `ffmpeg\` folder next to the app, and in `%LOCALAPPDATA%\GpuEnhancer\ffmpeg`. A location counts only if `ffmpeg.exe` and `ffprobe.exe` both exist and list NVENC and AAC. Otherwise an in-app panel downloads FFmpeg 9.1 essentials (gyan.dev) with pinned size and SHA-256, and extracts only the two executables and the licence. The console and self-test never download.

All engine downloads use HTTPS only, a hard size cap, a hash check before extraction, fixed entry names, and an exclusive file lock.

## 10. Building from source

### Tools

- Visual Studio 2026 with the C++ desktop workload (platform toolset v145), Windows SDK 10.0.26100.
- .NET SDK 10.
- FFmpeg with NVENC on PATH (for tests).
- Python 3 (only to regenerate models).

### NVIDIA SDKs and models

The SDKs are not in the repository and must never be committed (`.gitignore` excludes `*.zip` and `third_party/`). Download them from NVIDIA and extract them so these paths exist:

```
third_party\rtx_video_sdk\include\
third_party\rtx_video_sdk\lib\Windows\x64\nvsdk_ngx_s.lib            (nvsdk_ngx_s_dbg.lib for Debug)
third_party\rtx_video_sdk\bin\Windows\x64\rel\nvngx_vsr.dll
third_party\rtx_video_sdk\bin\Windows\x64\rel\nvngx_truehdr.dll
third_party\optical_flow_sdk\NvOFFRUC\Interface\NvOFFRUC.h
third_party\optical_flow_sdk\NvOFFRUC\NvOFFRUCSample\bin\win64\NvOFFRUC.dll
third_party\optical_flow_sdk\NvOFFRUC\NvOFFRUCSample\bin\win64\cudart64_110.dll
third_party\realesrgan_model\prepared\real_esrgan_general_x4v3_fp16*.onnx   (optional)
```

Use the `rel` NVIDIA binaries; the `dev` ones add a watermark.

Generative models: start from the Real-ESRGAN general x4v3 ONNX export (Qualcomm AI Hub), then:

```powershell
python -I tools\make_onnx_dynamic.py <in.onnx> <out.onnx>
python -I tools\make_onnx_fast.py third_party\realesrgan_model\prepared
```

The second script writes the five FP16 files (4x, 2x, NV12 4x, NV12 2x, NV12 any size). If they are missing, the Generative and Mixed methods are disabled.

### Build

The solution holds only the C# projects. Build the native core first; the App and CLI projects fail with a clear message if `build\<Config>\gpuenh.dll` or the NVIDIA DLLs are missing.

```powershell
msbuild src\core\gpuenh.vcxproj -p:Configuration=Release -p:Platform=x64
msbuild src\launcher\launcher.vcxproj -p:Configuration=Release -p:Platform=x64
dotnet build GpuEnhancer.sln -c Release
```

### Package

```powershell
pwsh -File tools\publicar.ps1
```

The script finds MSBuild with vswhere, builds the core and launcher, publishes the app framework-dependent for win-x64, writes the licence files, removes debug files, checks the required files, runs `fruc-worker --probe` and the launcher in no-start mode, and zips the result to `dist\GpuEnhancer-<version>-win-x64.zip`. It refuses to package FFmpeg or a self-contained runtime.

## 11. Tests

| Project | Covers | GPU |
|---|---|---|
| `tests/core` (`core_tests.exe`) | native core: session, VSR, FRUC, HDR on synthetic frames | yes |
| `tests/launcher` (`launcher_tests.exe`, `run_tests.ps1`) | downloads against a local HTTP server, bad hash, oversize body, redirect downgrade, path traversal, binary hardening | no |
| `tests/GpuEnhancer.Engine.Tests` | engine with a fake core and synthetic media made by FFmpeg | mostly no; GPU tests carry `[Trait("Gpu","true")]` |
| `tests/GpuEnhancer.Cli.Tests` | console and end-to-end checks with `ffprobe` | yes |
| `tests/GpuEnhancer.App.Logic.Tests` | app logic without WPF | no |
| `tests/GpuEnhancer.App.Tests` | view models, real service, self-test | some |
| `tests/GpuEnhancer.FakeWorker` | fake FRUC helper used by tests | — |

Latest counts: logic 179, engine 699, app 430, CLI 230, core 55, launcher 35.

```powershell
build\Release\core_tests.exe
dotnet test GpuEnhancer.sln -c Release --blame-hang-timeout 5m
pwsh -File tests\launcher\run_tests.ps1
```

End-to-end tests check resolution, frame count, frame rate, duration and audio presence. Visual quality is judged by a person; metrics check structure only. Personal test media in `tests/media/` are not versioned.

## 12. Performance

All on the RTX 5070 Ti 16 GB.

| Case | Result |
|---|---|
| VSR per frame (CPU frames, quality 4) | 720p→1440p 4.3 ms; 1080p→4K 10.0 ms; 4K→8K 41.9 ms |
| Video 1080p→4K, VSR | 99-116 fps (13 fps with the first RGBA pipe) |
| Video 4K→8K, VSR | 29 fps |
| VSR 2x steady state at 720×1280 | 208 fps |
| Generative per frame 720×1280 2x (FP16) | 62.2 ms (138.9 ms before M14) |
| Presets, 5 s clip | Fast 149.5 fps; Balanced 20.0; Quality 20.3 |
| 1080p 30 s to 60 fps | 8.5 s |
| 4K 30 s to 120 fps | 81.7 s (FRUC is the limit) |
| HDR alone | 1080p 427 fps; 4K 77 fps |
| HDR added to VSR | about −43 % (177 → 100 fps) |
| 120 small images in the queue | 9.5 s (36.4 s before parallel images) |
| Edit: 6 s 1080p clip with a 2 s 4x section | FRUC 5.5 s; CPU `minterpolate` 90 s |
| App start to ready | 3.6-3.7 s, about 2.4 s of it NGX init inside the driver |

What changes speed: only the method matters a lot (Generative and Mixed are 8-14× slower than VSR). 60 fps costs 2.4-3.8×, and 120 fps about twice that. HDR with VSR costs 1.5-1.6×. H.264 is 20-40 % slower than HEVC above 576×1024. VSR quality, AV1 vs HEVC, export quality and intensity barely matter.

## 13. Development history

The project was built in milestones. Each one ended with a report in `docs/mN-cierre.md` and a user review.

| Milestone | Content |
|---|---|
| M0 | Risk spikes: VSR on a PNG, FRUC on the RTX 50 series, FFmpeg pipe round trip, limits |
| M1 | Native core with VSR, engine, console for images |
| M2 | Video pipeline: NV12, GPU color conversion, three stages, audio |
| M3 | FRUC interpolation to 60/120 fps with helper lanes |
| M4 | WPF app: Fluent theme, before/after preview, progress, cancel |
| M5 | Mixed queue, batch output folders, three adaptive layouts |
| M6 | Fast FRUC startup without NGX, in-process lane (−44 % at 1080p 60 fps) |
| M7 | Spanish, English and Brazilian Portuguese |
| M8 | Security: safe FFmpeg lookup, temp folders, CFG, DLL load paths |
| M9 | Single instance, faster previews |
| M10 | Code cleanup, no behavior change |
| M11 | Generative upscaling with Real-ESRGAN on ONNX Runtime + DirectML |
| M12 | Portable distribution, version 1.0.0 |
| M13 | Native launcher, .NET and FFmpeg download with hash checks |
| M14 | FP16 and NV12 generative models (2.2× faster per frame) |
| M15 | Parallel images, performance map |
| M16 | Remaining measured gains: one probe per file, GPU downsampling, NV12 to encoder |
| M17 | Enhance/Edit tabs, export quality, AV1, audio options, lossless WebP |
| M18 | Mixed method |
| M19 | Deinterlacing and square pixels |
| M20 | SDR to HDR10 with TrueHDR |
| M21 | Edit tab: trim, slow motion, crop, volume |
| M22 | Duplicate source frames detected and skipped |
| M23 | Quality presets Fast, Balanced, Quality |
| M24 | Application icon, tag `v1.0.0` |
| 1.0.1 | NVIDIA Optical Flow FRUC libraries left out of the package; About window, NVIDIA end-user terms |
| 1.1.0 | Renamed from RTX Enhancer to GPU Enhancer (`RtxEnhancer` → `GpuEnhancer`, `rtxenh` → `gpuenh`), so the name does not use NVIDIA's RTX trademark; data in the old `RtxEnhancer` folders is reused |

The design (`docs/superpowers/specs/`) and plans (`docs/superpowers/plans/`) record each decision and who made it.

## 14. Research findings

Each spike in `spikes/` has a written conclusion in `docs/*-conclusiones.md`.

- **M0 risks**: VSR has no practical size limit up to 15360×8640 (D3D11 allows 16384 per side), accepts non-integer factors and 1x. Quality 0 is bicubic. FRUC works on the RTX 50 series. RGBA was chosen over BGRA.
- **Zero-copy path ("camino C")**: NVDEC → D3D11 → VSR → NVENC without CPU copies works, but measured 74 fps at 1080p → 4K against 99-116 fps for the FFmpeg pipe, because the stages ran serially. Its real benefit was CPU use near 1 %. The NV12 pipe had already taken most of the gain, so the pipe stayed.
- **Export quality**: a VMAF/SSIM sweep of `-cq` built the 10-100 quality scale. AV1 reaches the same VMAF with files about 25 % smaller. HEVC gains nothing below cq 14.
- **HDR**: TrueHDR works outside a video player, coexists with VSR, and produces valid HEVC Main10. RGB → YUV 10-bit must run on the GPU with a custom shader; the D3D11 video processor and NVENC RGB input gave wrong matrices.
- **"Pastel" look**: mixing in a denoise model added no detail; blending generative and VSR outputs did. At 4x: VSR VMAF 64.2, 50 % blend 76.7, generative 78.4. This led to the Mixed method.
- **NGX startup**: `NVSDK_NGX_D3D11_Init` takes 2.35-2.62 s inside the driver and cannot be shortened by the app. The app creates the core once in the background and skips NGX for jobs that do not need it.
- **Parallelism**: GPU tasks serialize in practice; two VSR instances per process are impossible; FRUC works only on its creating thread. For images, FFmpeg I/O dominates, so 8 at once gives about 6×.
- **Generative upscaler**: Real-ESRGAN general x4v3 has 1.2 M parameters (4.8 MB). Full-frame 1080p → 4x takes 262 ms.
- **Speed matrix**: see section 12.

## 15. Known limits and open items

- 8-bit SDR processing; 10-bit input is reduced to 8-bit. HDR output is converted from SDR.
- Subtitles are not copied.
- Telecine is not reversed; a file wrongly labeled progressive keeps its combing.
- Generative input is limited to 2048 px per side; tiled processing is not implemented.
- FRUC will not run on GPUs after the RTX 50 series. A replacement interpolator (for example a RIFE-type ONNX model) is listed as future work.
- Frame interpolation at 4K uses a lot of VRAM; 8 GB cards are untested.
- Only the RTX 5070 Ti was tested. HDR on a real HDR display, Mixed and deinterlacing on real DVD material, and the light theme were not checked by eye.
- Not verified: whether the downloaded FFmpeg 9.1 essentials build includes `av1_nvenc` and `rubberband`.
- Ideas parked: trimming without re-encoding, image editing, rotation, VSR and HDR in one GPU call.

## 16. Licensing

GPU Enhancer's own code is released under the [MIT License](../LICENSE). The MIT License covers only this repository's code, not the third-party components below.

Third-party components (from `tools/LICENCIAS.plantilla.txt`; informative, not legal advice):

| Component | Shipped | Terms |
|---|---|---|
| NVIDIA RTX Video SDK (`nvngx_vsr.dll`, `nvngx_truehdr.dll`) | yes | NVIDIA SDK licence |
| NVIDIA Optical Flow FRUC (`NvOFFRUC.dll`, `cudart64_110.dll`) | no, added by the user | NVIDIA Optical Flow SDK licence, accepted by the user at download |
| ONNX Runtime | yes | MIT |
| DirectML | yes | Microsoft terms |
| Real-ESRGAN general x4v3 model | yes | BSD-3 (ONNX export by Qualcomm AI Hub) |
| .NET 10 | downloaded | MIT |
| FFmpeg 9.1 essentials (gyan.dev) | downloaded | GPL v3 |

The NVIDIA SDK archives and headers are never stored in this repository.

**NVIDIA components.** The package ships the RTX Video runtime libraries with end-user terms, `NVIDIA-EULA.txt` (source: `tools/NVIDIA-EULA.txt`), which pass on the protections the NVIDIA licences require: NVIDIA ownership, use only inside GPU Enhancer, no reverse engineering or separate redistribution, no critical-use applications, no warranty, export rules, and NVIDIA as third-party beneficiary. The app's About window (the info button in the header) attributes the RTX Video SDK and the Optical Flow SDK, states NVIDIA's trademarks, and opens `LICENCIAS.txt` and `NVIDIA-EULA.txt`.

Open licensing points, from a reading of the NVIDIA licences (not legal advice):
- The NVIDIA DesignWorks SDK License of the Optical Flow SDK grants distribution of sample source code only. It does not cover `NvOFFRUC.dll` and `cudart64_110.dll`, so the v1.0.0 download was withdrawn and from v1.0.1 the package leaves them out (section 9).
- The RTX supplement asks for notice to NVIDIA before a commercial release that uses NGX, and for NVIDIA's approval of uses of its marks. The product was called RTX Enhancer until 1.0.1; from 1.1.0 it is GPU Enhancer, so its name no longer uses the RTX mark. NVIDIA product names (RTX Video, NVIDIA RTX) appear only to describe what the app uses.

GPU Enhancer is not sponsored or endorsed by NVIDIA; the icon avoids the NVIDIA logo and brand color on purpose.

## 17. Repository map

| Path | Content |
|---|---|
| `assets/` | `GpuEnhancer.ico` and `GpuEnhancer.png` |
| `include/gpuenh.h` | C API of the native core |
| `src/core/` | `gpuenh.dll`: session, VSR, FRUC, HDR, color conversion, errors |
| `src/GpuEnhancer.Engine/` | Components (downloads), Core (interop), Ffmpeg, Imaging, Interpolation, Media, Text (messages), Upscaling, Video |
| `src/GpuEnhancer.App/` | WPF app: Controls, ViewModels, Services, Localization, SelfTest |
| `src/GpuEnhancer.App.Logic/` | Batch planner, crop, edit timeline, GPU gates, settings, layouts, strings, crash log |
| `src/GpuEnhancer.Cli/` | `gpuenh.exe` |
| `src/launcher/` | Native launcher: .NET lookup, download, hash check, extraction, progress window |
| `tests/` | Test projects listed in section 11 |
| `tools/publicar.ps1` | Packaging script |
| `tools/make_onnx_*.py` | Model preparation |
| `tools/icono/` | Icon generator |
| `tools/LICENCIAS.plantilla.txt` | Licence file template |
| `spikes/` | Throwaway prototypes and benchmarks |
| `docs/` | Design, plans, milestone reports and spike conclusions (Spanish) |
| `third_party/`, `build/`, `dist/` | Local only, not versioned |
