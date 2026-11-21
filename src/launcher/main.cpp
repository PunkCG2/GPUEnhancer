// main.cpp - RtxEnhancer.exe: a native launcher. Starts app\RtxEnhancer.exe with .NET 10 found on the system or
// in a private copy, downloading the private copy (with a progress window) when none exists.
//
// Exit codes: 0 app started (or RTXENH_LAUNCHER_NO_START=1), 1 failure shown to the user,
// 2 cancelled, 3 app\RtxEnhancer.exe missing.

#include "pinned.h"
#include "progress_window.h"
#include "texts.h"

#include "dotnet_locator.h"
#include "paths.h"
#include "start_app.h"

#include <windows.h>

#include <optional>

namespace {

// Named mutex: one download per user session, across launchers.
constexpr wchar_t kDownloadMutexName[] = L"Local\\RtxEnhancer.Launcher.DotnetDownload";

bool EnvIsOne(const wchar_t* name)
{
    const auto value = rl::EnvVar(name);
    return value && *value == L"1";
}

}  // namespace

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE /*previous*/, LPWSTR /*commandLine*/, int /*show*/)
{
    // First statement: DLLs load only from System32, never from the launcher's folder.
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);

    const Texts& texts = CurrentTexts();

    const auto launcherDir = rl::ModuleDirectory();
    if (!launcherDir) {
        ReportError(texts, texts.internalError);
        return 1;
    }
    const auto appPath = rl::FullPath(rl::JoinPath(*launcherDir, L"app\\RtxEnhancer.exe"));
    if (!appPath || !rl::FileExists(*appPath)) {
        ReportError(texts, texts.appMissing);
        return 3;
    }
    const auto roots = rl::DefaultRoots(*launcherDir);
    if (!roots) {
        ReportError(texts, texts.internalError);
        return 1;
    }

    const bool noStart = EnvIsOne(L"RTXENH_LAUNCHER_NO_START");
    const bool forcePrivate = EnvIsOne(L"RTXENH_LAUNCHER_FORCE_PRIVATE");
    const std::wstring tail = rl::RawArgumentTail(GetCommandLineW());

    // .NET already there: no window, no download.
    if (const auto found = rl::LocateDotnet(*roots, forcePrivate)) {
        if (noStart) return 0;
        const std::optional<std::wstring> dotnetRoot =
            found->isPrivate ? std::optional<std::wstring>(found->root) : std::nullopt;
        const rl::Result started = rl::StartApp(*appPath, tail, dotnetRoot);
        if (started.ok()) return 0;
        ReportError(texts, Fill(texts.appStartFailed, {started.detail}));
        return 1;
    }

    // Only compiled-in constants reach the library.
    LaunchPlan plan;
    plan.appPath = *appPath;
    plan.tail = tail;
    plan.noStart = noStart;
    plan.request.roots = *roots;
    plan.request.forcePrivate = forcePrivate;
    plan.request.runtime = rl::Package{rl::pinned::kRuntimeUrl, rl::pinned::kRuntimeSize,
                                       rl::pinned::kRuntimeSha512};
    plan.request.desktop = rl::Package{rl::pinned::kDesktopUrl, rl::pinned::kDesktopSize,
                                       rl::pinned::kDesktopSha512};
    plan.request.mutexName = kDownloadMutexName;
    plan.request.download.allowHttpForTests = false;
    plan.request.download.stallTimeoutMs = 30000;
    return RunDownloadWindow(instance, plan, texts);
}
