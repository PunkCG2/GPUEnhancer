# Contributing to GPU Enhancer

Thank you for your interest. This project is a Windows desktop app and a console tool for NVIDIA RTX graphics cards. This file explains how to build, test and send a change.

For the full design, layout and packaging details, read [docs/PROJECT.md](docs/PROJECT.md), sections 10 (Building from source) and 11 (Tests).

## What you need

- Windows 10 version 1703 or later, x64.
- Visual Studio 2026 with the C++ desktop workload (platform toolset v145).
- Windows SDK 10.0.26100.
- .NET SDK 10.
- FFmpeg with NVENC on `PATH`. The tests use it.
- An NVIDIA RTX graphics card for the GPU tests. The other tests do not need one.

## NVIDIA SDKs

The app uses two NVIDIA SDKs. They are not part of this repository, and you must download them yourself:

- RTX Video SDK 1.1.0.
- Optical Flow SDK 5.0.7.

Extract them into `third_party/` in the layout shown in [docs/PROJECT.md](docs/PROJECT.md) (section 10, "NVIDIA SDKs and models").

Never commit SDK files, zip files, headers or DLLs. `third_party/` and `*.zip` are in `.gitignore` on purpose. Check `git status` before each commit. If an SDK file shows up, remove it from the index and do not add it again.

## Build

Run these commands from the repository root in PowerShell:

```powershell
msbuild src\core\gpuenh.vcxproj -p:Configuration=Release -p:Platform=x64
msbuild src\launcher\launcher.vcxproj -p:Configuration=Release -p:Platform=x64
dotnet build GpuEnhancer.sln -c Release
```

Build the native core first. The App and CLI projects fail with a clear message if `build\<Config>\gpuenh.dll` or the NVIDIA DLLs are missing.

To build the portable package:

```powershell
pwsh -File tools\publicar.ps1
```

## Tests

```powershell
build\Release\core_tests.exe
dotnet test GpuEnhancer.sln -c Release --blame-hang-timeout 5m
pwsh -File tests\launcher\run_tests.ps1
```

GitHub Actions runs only the app-logic tests (`tests/GpuEnhancer.App.Logic.Tests`). The GitHub runner has no GPU and no NVIDIA SDKs. Run the GPU tests on your own machine before you open a pull request. The test table in [docs/PROJECT.md](docs/PROJECT.md) lists which tests need a GPU.

## Code style

- Follow `.editorconfig` and the code around your change.
- Write comments and identifiers in English.
- UI text goes only through the localization tables: `Strings.En`, `Strings.Es` and `Strings.PtBr` (C#), and `EngineText.*`. Add every new text in all three languages.
- Do not put literal UI text in XAML. A test checks this.

## Pull requests

- Keep one topic per pull request.
- Add or update tests for every behavior change.
- Describe how you tested the change in the pull request. Say which tests you ran and whether you used a GPU.
- Update the docs when behavior, options or paths change.
- Do not commit NVIDIA SDK files, FFmpeg or other third-party binaries.

By contributing, you agree that your contribution is released under the [MIT License](LICENSE), the same as the project's own code.

## Reporting bugs and security problems

- For a bug, open an issue with the bug report form.
- For a security problem, do not open a public issue. Follow [SECURITY.md](SECURITY.md).
