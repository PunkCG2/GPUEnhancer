# GPUEnhancer

[![CI](https://github.com/PunkCG2/GPUEnhancer/actions/workflows/dotnet-desktop.yml/badge.svg?branch=main)](https://github.com/PunkCG2/GPUEnhancer/actions/workflows/dotnet-desktop.yml)
[![Latest release](https://img.shields.io/github/v/release/PunkCG2/GPUEnhancer)](https://github.com/PunkCG2/GPUEnhancer/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

[Español](README.es.md) · [Full project document](docs/PROJECT.md) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md)

GPU Enhancer is a Windows desktop app that uses an NVIDIA RTX graphics card to upscale and improve images and videos, add frames to videos (60 and 120 fps), and convert SDR video to HDR10. It also ships a command-line tool, `gpuenh.exe`, with the same features.

Until version 1.0.1 the project was called RTX Enhancer. It was renamed so that its name does not use NVIDIA's RTX trademark. Settings, FFmpeg and .NET downloaded by 1.0.x are reused after updating.

![icon](assets/GpuEnhancer.png)

## Features

- **Upscale images**: PNG, JPG and WebP, at 1x, 1.5x, 2x, 3x or 4x, or to an exact size. Transparency is kept.
- **Upscale videos**: MP4, MKV, MOV, AVI, WebM, M4V, WMV and FLV in; MP4 out with HEVC, H.264 or AV1 (NVENC). Audio is kept.
- **Three upscaling methods**:
  - *RTX VSR*: NVIDIA RTX Video Super Resolution. Fast, quality levels 1 to 4.
  - *Generative*: Real-ESRGAN general x4v3 (FP16) on ONNX Runtime with DirectML. More detail on text and graphics, slower.
  - *Mixed*: both of them, blended by an intensity setting from 10 to 90.
- **Quality presets**: Fast (VSR), Balanced (Mixed) and Quality (Generative).
- **More frames**: NVIDIA Optical Flow FRUC raises a video to 60 or 120 fps. Duplicate source frames are detected and skipped. Needs two NVIDIA files that you add yourself; see [Enabling 60 and 120 fps](#enabling-60-and-120-fps).
- **SDR to HDR10**: RTX Video TrueHDR, with contrast, saturation, middle gray and peak brightness settings.
- **Automatic cleanup**: interlaced video is deinterlaced; non-square pixels are corrected.
- **Edit tab**: trim, up to three slow-motion sections (2x or 4x), crop with aspect presets, and volume.
- **Queue**: mixed image and video queue with per-row settings, up to 8 images processed at once, before/after preview.
- **Languages**: English, Spanish and Brazilian Portuguese.
- **First-run setup**: the launcher downloads .NET 10 if missing, and the app downloads FFmpeg if missing. Every download has a pinned size and hash.

## Requirements

- Windows 10 version 1703 or later, x64.
- NVIDIA RTX graphics card, 20 series (Turing) or newer.
- NVIDIA driver 550.58 or later.
- AV1 output needs an RTX 40 series card or newer. Frame interpolation is not available on GPUs after the RTX 50 series, because NVIDIA retires the Optical Flow hardware.
- The app was developed and tested only on an RTX 5070 Ti 16 GB.

## Enabling 60 and 120 fps

Adding frames uses NVIDIA's Optical Flow FRUC library. Its licence does not allow GPU Enhancer to ship it, so the package leaves out `NvOFFRUC.dll` and `cudart64_110.dll`. Without them, everything else works (upscaling, HDR, editing, slow motion with CPU frames), and the 60/120 fps options are disabled with a message that says what is missing.

To add them:

1. Join the [NVIDIA Developer Program](https://developer.nvidia.com/developer-program) (free).
2. Download **Optical Flow 5.0** (`optical_flow_sdk_5.0.7.zip`) from the [Optical Flow SDK download page](https://developer.nvidia.com/opticalflow/download) with *Accept & Download*. Doing so accepts NVIDIA's SDK licence.
3. From `Optical_Flow_SDK_5.0.7\NvOFFRUC\NvOFFRUCSample\bin\win64\` in the zip, copy `NvOFFRUC.dll` and `cudart64_110.dll`.
4. Paste both into the `app` folder of GPU Enhancer, next to `app\GpuEnhancer.exe`.
5. Restart GPU Enhancer. The header shows *FRUC* and the 60/120 fps options are enabled.

This needs an RTX 20 series card or newer, up to the RTX 50 series, and driver 522.25 or later. Copy the files only from NVIDIA's own download. After updating GPU Enhancer, copy them into the new `app` folder again. The same steps ship in the package as `FRUC-SETUP.txt` (English, Spanish and Portuguese).

## Using the console

```powershell
gpuenh info
gpuenh image photo.jpg --scale 4 --format png --preset quality
gpuenh video clip.mp4 --scale 2 --fps 60 --codec av1 --encode-quality 90
gpuenh video clip.mp4 --no-upscale --hdr --start 10 --duration 20 -o clip_hdr.mp4
```

Run `gpuenh --help` for every option. The console messages are in Spanish. See [docs/PROJECT.md](docs/PROJECT.md#7-command-line-tool) for the full option list.

## Building from source

The NVIDIA SDKs are not in this repository and must never be committed. Get them from NVIDIA and extract them into `third_party/`:

- RTX Video SDK 1.1.0 → `third_party/rtx_video_sdk/`
- Optical Flow SDK 5.0.7 → `third_party/optical_flow_sdk/`
- Real-ESRGAN ONNX models (optional) → `third_party/realesrgan_model/prepared/`

Tools: Visual Studio 2026 with the C++ workload (toolset v145), Windows SDK 10.0.26100, .NET SDK 10, and FFmpeg with NVENC on `PATH` for the tests.

```powershell
msbuild src\core\gpuenh.vcxproj -p:Configuration=Release -p:Platform=x64
dotnet build GpuEnhancer.sln -c Release
pwsh -File tools\publicar.ps1
```

The last command builds everything and writes a portable package to `dist\GpuEnhancer-<version>-win-x64.zip`. Details on the folder layout, tests and packaging are in [docs/PROJECT.md](docs/PROJECT.md).

## Repository layout

| Folder | Content |
|---|---|
| `include/` | `gpuenh.h`, the C API of the native core |
| `src/core/` | `gpuenh.dll`, the C++ core (D3D11, NGX VSR/TrueHDR, FRUC) |
| `src/GpuEnhancer.Engine/` | C# engine: pipelines, FFmpeg, upscalers, interpolation |
| `src/GpuEnhancer.App/` | WPF app |
| `src/GpuEnhancer.App.Logic/` | App logic without WPF |
| `src/GpuEnhancer.Cli/` | Console `gpuenh.exe` |
| `src/launcher/` | Native launcher that installs .NET on first run |
| `tests/` | Native and xUnit tests |
| `tools/` | Packaging script, model tools, icon generator |
| `spikes/` | Throwaway measurement prototypes |
| [`docs/`](docs/README.md) | Design, plans and milestone reports (Spanish), plus the English project document; see the [index](docs/README.md) |

## License

GPU Enhancer's own code is released under the [MIT License](LICENSE). Third-party components keep their own terms (see below).

## Third-party software

This application uses the NVIDIA RTX Video SDK (RTX Video Super Resolution and RTX Video TrueHDR) and the NVIDIA Optical Flow SDK (frame rate up-conversion). The package bundles the RTX Video runtime libraries, which are owned by NVIDIA and are used under the end-user terms in [tools/NVIDIA-EULA.txt](tools/NVIDIA-EULA.txt) (shipped as `NVIDIA-EULA.txt`). The MIT License does not cover them. The Optical Flow FRUC libraries are not bundled: you get them from NVIDIA yourself (see [Enabling 60 and 120 fps](#enabling-60-and-120-fps)).

It also bundles ONNX Runtime (MIT), DirectML (Microsoft terms) and the Real-ESRGAN model (BSD-3). FFmpeg (GPL v3 build by gyan.dev) and .NET (MIT) are downloaded at first run and are not bundled.

NVIDIA and NVIDIA RTX are trademarks and/or registered trademarks of NVIDIA Corporation in the U.S. and other countries. GPU Enhancer is not sponsored or endorsed by NVIDIA.
