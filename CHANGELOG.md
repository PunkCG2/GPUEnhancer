# Changelog

All notable changes to GPU Enhancer. Versions follow [Semantic Versioning](https://semver.org/). The project was called RTX Enhancer until 1.0.1.

## [1.1.0] - 2026-12-07

### Changed
- Renamed from RTX Enhancer to **GPU Enhancer**, so the name does not use NVIDIA's RTX trademark. The executables are `GpuEnhancer.exe` (app and launcher) and `gpuenh.exe` (console). The native core is `gpuenh.dll` with the `gpuenh_` C API, and environment variables use the `GPUENH_` prefix. The repository moved to [PunkCG2/GPUEnhancer](https://github.com/PunkCG2/GPUEnhancer).

### Added
- Upgrades from 1.0.x keep their data. Settings are copied once from `%APPDATA%\RtxEnhancer`. FFmpeg in `%LOCALAPPDATA%\RtxEnhancer\ffmpeg` and the launcher's .NET in `%LOCALAPPDATA%\RtxEnhancer\dotnet` are still used, so nothing is downloaded again.

## [1.0.1] - 2026-12-07

### Changed
- The package no longer includes `NvOFFRUC.dll` and `cudart64_110.dll`, because NVIDIA's Optical Flow SDK licence does not allow redistributing them. 60/120 fps works after you add them from NVIDIA's SDK; the steps are in `FRUC-SETUP.txt` and the README.

### Added
- A clear message when the FRUC libraries are missing: it names the files, the folder to copy them to and `FRUC-SETUP.txt`.
- About window, opened from the info button in the header. It shows the version, the licence and the NVIDIA attribution, and opens the licence files.
- `NVIDIA-EULA.txt`: end-user terms for the bundled NVIDIA RTX Video libraries.
- MIT licence for the project's own code.

## [1.0.0] - 2026-12-06

First release. Its download was withdrawn because it bundled the NVIDIA Optical Flow libraries; use 1.0.1 or later.

### Added
- Image and video upscaling with RTX Video Super Resolution, Generative (Real-ESRGAN on DirectML) and Mixed methods, with Fast, Balanced and Quality presets.
- 60 and 120 fps with NVIDIA Optical Flow FRUC, skipping duplicate source frames.
- SDR to HDR10 with RTX Video TrueHDR.
- MP4 output with HEVC, H.264 or AV1 (NVENC); audio copied or re-encoded to AAC.
- Automatic deinterlacing and square-pixel correction.
- Edit tab: trim, slow motion, crop, volume.
- Queue with per-file settings, parallel images and a before/after preview.
- English, Spanish and Brazilian Portuguese.
- Console tool with the same features.
- Portable package with a launcher that downloads .NET 10, and in-app FFmpeg download, both checked by hash.

[1.1.0]: https://github.com/PunkCG2/GPUEnhancer/releases/tag/v1.1.0
[1.0.1]: https://github.com/PunkCG2/GPUEnhancer/releases/tag/v1.0.1
[1.0.0]: https://github.com/PunkCG2/GPUEnhancer/releases/tag/v1.0.0
