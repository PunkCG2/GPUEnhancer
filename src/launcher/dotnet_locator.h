// dotnet_locator.h - finding a .NET 10 Desktop Runtime folder (presence only, no download).
#pragma once

#include <optional>
#include <string>
#include <vector>

namespace rl {

// True when `fullRoot` holds the parts the app needs: dotnet.exe, host\fxr\10.x.y\hostfxr.dll,
// shared\Microsoft.NETCore.App\10.x.y and shared\Microsoft.WindowsDesktop.App\10.x.y. A half-written folder
// (for example without hostfxr.dll) is not present.
bool DotnetPresent(const std::wstring& fullRoot);

struct DotnetRoots {
    // Searched first. The child gets DOTNET_ROOT set to the one found, as for the private copies.
    std::vector<std::wstring> system;
    // <launcher folder>\dotnet. A private copy, so DOTNET_ROOT is set for the child.
    std::wstring beside;
    // %LOCALAPPDATA%\GpuEnhancer\dotnet. A private copy, used when `beside` cannot be written.
    std::wstring privateRoot;
    // %LOCALAPPDATA%\RtxEnhancer\dotnet. The folder RTX Enhancer 1.0.x downloaded into. Searched last, only to
    // reuse a usable copy: never a download target. Empty when not used.
    std::wstring legacyRoot;
};

struct FoundDotnet {
    std::wstring root;
    bool isPrivate = false;
};

// First present root, in order: system, beside, privateRoot, legacyRoot. With forcePrivate the system roots are
// skipped (test hook GPUENH_LAUNCHER_FORCE_PRIVATE).
std::optional<FoundDotnet> LocateDotnet(const DotnetRoots& roots, bool forcePrivate);

// Roots from the environment: DOTNET_ROOT_X64, DOTNET_ROOT and %ProgramFiles%\dotnet as system roots,
// `<launcherDir>\dotnet`,
// %LOCALAPPDATA%\GpuEnhancer\dotnet, and the legacy %LOCALAPPDATA%\RtxEnhancer\dotnet last. nullopt when
// LOCALAPPDATA is not set.
std::optional<DotnetRoots> DefaultRoots(const std::wstring& launcherDir);

}  // namespace rl
