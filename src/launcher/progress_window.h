// progress_window.h - the launcher's native download window and its error reporting.
#pragma once

#include "ensure_dotnet.h"
#include "texts.h"

#include <windows.h>

#include <string>

struct LaunchPlan {
    std::wstring appPath;  // full path of app\RtxEnhancer.exe
    std::wstring tail;     // raw argument tail for the app
    bool noStart = false;  // test hook RTXENH_LAUNCHER_NO_START
    rl::EnsureRequest request;
};

// Shows the window, runs EnsureDotnet on a worker thread, then starts the app. Returns the process exit code:
// 0 started (or no start), 1 failure shown to the user, 2 cancelled.
int RunDownloadWindow(HINSTANCE instance, const LaunchPlan& plan, const Texts& texts);

// Reports a fatal message. With a standard error handle (console or redirected output) the text goes there,
// as UTF-8; otherwise a message box is shown.
void ReportError(const Texts& texts, const std::wstring& text);
