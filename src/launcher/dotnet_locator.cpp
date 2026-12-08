// dotnet_locator.cpp - see dotnet_locator.h.
#include "dotnet_locator.h"

#include "paths.h"

namespace rl {

namespace {

// True when `parent` has a sub-folder whose name starts with "10." and, when `requiredFile` is not empty,
// that folder also holds that file. Preview and RC folders (a '-' in the name) do not count: the app asks for
// the release 10.0.0 and does not roll forward to a prerelease.
bool HasMajorVersion10(const std::wstring& parent, const wchar_t* requiredFile)
{
    const auto names = ChildNames(parent);
    for (const std::wstring& name : names) {
        if (name.rfind(L"10.", 0) != 0) continue;
        if (name.find(L'-') != std::wstring::npos) continue;
        const std::wstring child = JoinPath(parent, name);
        if (!DirExists(child)) continue;
        if (requiredFile && !FileExists(JoinPath(child, requiredFile))) continue;
        return true;
    }
    return false;
}

}  // namespace

bool DotnetPresent(const std::wstring& fullRoot)
{
    if (!FileExists(JoinPath(fullRoot, L"dotnet.exe"))) return false;
    if (!HasMajorVersion10(JoinPath(fullRoot, L"host\\fxr"), L"hostfxr.dll")) return false;
    if (!HasMajorVersion10(JoinPath(fullRoot, L"shared\\Microsoft.NETCore.App"), nullptr)) return false;
    if (!HasMajorVersion10(JoinPath(fullRoot, L"shared\\Microsoft.WindowsDesktop.App"), nullptr)) return false;
    return true;
}

std::optional<FoundDotnet> LocateDotnet(const DotnetRoots& roots, bool forcePrivate)
{
    if (!forcePrivate) {
        for (const std::wstring& root : roots.system) {
            if (DotnetPresent(root)) return FoundDotnet{root, false};
        }
    }
    if (DotnetPresent(roots.beside)) return FoundDotnet{roots.beside, true};
    if (DotnetPresent(roots.privateRoot)) return FoundDotnet{roots.privateRoot, true};
    // An empty legacyRoot is not a path: skip it, or a relative "dotnet.exe" in the working folder would match.
    if (!roots.legacyRoot.empty() && DotnetPresent(roots.legacyRoot)) return FoundDotnet{roots.legacyRoot, true};
    return std::nullopt;
}

std::optional<DotnetRoots> DefaultRoots(const std::wstring& launcherDir)
{
    const auto localAppData = EnvVar(L"LOCALAPPDATA");
    if (!localAppData) return std::nullopt;

    DotnetRoots roots;
    // The root variables come first: if the user set one, it names the runtime to use. The apphost reads
    // DOTNET_ROOT_X64 before DOTNET_ROOT, so it goes first.
    if (const auto x64Root = EnvVar(L"DOTNET_ROOT_X64")) {
        if (const auto full = FullPath(*x64Root)) roots.system.push_back(*full);
    }
    if (const auto envRoot = EnvVar(L"DOTNET_ROOT")) {
        if (const auto full = FullPath(*envRoot)) roots.system.push_back(*full);
    }
    if (const auto programFiles = EnvVar(L"ProgramFiles")) {
        roots.system.push_back(JoinPath(*programFiles, L"dotnet"));
    }
    roots.beside = JoinPath(launcherDir, L"dotnet");
    roots.privateRoot = JoinPath(JoinPath(*localAppData, L"GpuEnhancer"), L"dotnet");
    roots.legacyRoot = JoinPath(JoinPath(*localAppData, L"RtxEnhancer"), L"dotnet");
    return roots;
}

}  // namespace rl
