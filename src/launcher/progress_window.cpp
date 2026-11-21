// progress_window.cpp - see progress_window.h.
#include "progress_window.h"

#include "pinned.h"
#include "start_app.h"

#include <windows.h>
#include <commctrl.h>

#include <atomic>
#include <mutex>
#include <optional>
#include <thread>
#include <utility>
#include <vector>

namespace {

constexpr wchar_t kClassName[] = L"RtxEnhancerLauncherWindow";
constexpr UINT kMsgProgress = WM_APP + 1;
constexpr UINT kMsgDone = WM_APP + 2;
constexpr int kIdCancel = 1001;
constexpr int kIdRetry = 1002;
constexpr int kIdClose = 1003;

// Logical (96 dpi) sizes, scaled to the monitor's DPI.
int Scale(int logical)
{
    return MulDiv(logical, static_cast<int>(GetDpiForSystem()), 96);
}

struct Window {
    const LaunchPlan* plan = nullptr;
    const Texts* texts = nullptr;
    HWND hwnd = nullptr;
    HWND title = nullptr;
    HWND info = nullptr;
    HWND bar = nullptr;
    HWND status = nullptr;
    HWND message = nullptr;
    HWND cancelButton = nullptr;
    HWND retryButton = nullptr;
    HWND closeButton = nullptr;

    std::atomic<bool> cancel{false};
    std::thread worker;
    bool running = false;        // UI thread only
    bool closeWhenDone = false;  // UI thread only: the window was closed while the worker ran
    int exitCode = 1;            // UI thread only

    std::mutex mutex;            // guards the two fields below, written by the worker
    rl::EnsureProgress progress;
    rl::EnsureOutcome outcome;
};

void ShowFailure(Window* w, const std::wstring& reason, bool withHint)
{
    w->exitCode = 1;
    std::wstring text = reason;
    if (withHint) text += L"\r\n" + w->texts->hint;
    SetWindowTextW(w->title, w->texts->failTitle.c_str());
    SetWindowTextW(w->message, text.c_str());
    ShowWindow(w->cancelButton, SW_HIDE);
    ShowWindow(w->retryButton, SW_SHOW);
    ShowWindow(w->closeButton, SW_SHOW);
    SetWindowTextW(w->status, L"");
}

void StartWorker(Window* w)
{
    w->cancel = false;
    w->running = true;
    w->worker = std::thread([w]() {
        rl::EnsureProgressFn onProgress = [w](const rl::EnsureProgress& p) {
            {
                std::lock_guard<std::mutex> lock(w->mutex);
                w->progress = p;
            }
            PostMessageW(w->hwnd, kMsgProgress, 0, 0);
        };
        rl::EnsureOutcome result = rl::EnsureDotnet(w->plan->request, onProgress, &w->cancel);
        {
            std::lock_guard<std::mutex> lock(w->mutex);
            w->outcome = std::move(result);
        }
        PostMessageW(w->hwnd, kMsgDone, 0, 0);
    });
}

void OnProgress(Window* w)
{
    rl::EnsureProgress p;
    {
        std::lock_guard<std::mutex> lock(w->mutex);
        p = w->progress;
    }
    const uint64_t runtimeSize = w->plan->request.runtime.size;
    const uint64_t total = runtimeSize + w->plan->request.desktop.size;
    const uint64_t done = (p.package == 1 ? runtimeSize : 0) + p.done;
    const int position = total ? static_cast<int>(done * 1000 / total) : 0;
    SendMessageW(w->bar, PBM_SETPOS, position, 0);

    std::wstring text;
    switch (p.phase) {
    case rl::Phase::Download:
        text = Fill(w->texts->progress, {std::to_wstring(p.package + 1), L"2", Megabytes(done, *w->texts),
                                         Megabytes(total, *w->texts)});
        break;
    case rl::Phase::Verify: text = w->texts->verifying; break;
    case rl::Phase::Extract: text = w->texts->extracting; break;
    }
    SetWindowTextW(w->status, text.c_str());
}

void OnDone(Window* w)
{
    w->worker.join();
    w->running = false;
    rl::EnsureOutcome out;
    {
        std::lock_guard<std::mutex> lock(w->mutex);
        out = w->outcome;
    }

    if (w->closeWhenDone || out.result.status == rl::Status::Cancelled) {
        w->exitCode = 2;
        DestroyWindow(w->hwnd);
        return;
    }
    if (!out.result.ok()) {
        ShowFailure(w, ReasonFor(*w->texts, out.result), true);
        return;
    }
    if (w->plan->noStart) {
        w->exitCode = 0;
        DestroyWindow(w->hwnd);
        return;
    }
    const std::optional<std::wstring> dotnetRoot =
        out.isPrivate ? std::optional<std::wstring>(out.root) : std::nullopt;
    const rl::Result started = rl::StartApp(w->plan->appPath, w->plan->tail, dotnetRoot);
    if (started.ok()) {
        w->exitCode = 0;
        DestroyWindow(w->hwnd);
        return;
    }
    ShowFailure(w, Fill(w->texts->appStartFailed, {started.detail}), false);
}

void OnRetry(Window* w)
{
    SetWindowTextW(w->title, w->texts->title.c_str());
    SetWindowTextW(w->message, L"");
    SetWindowTextW(w->status, L"");
    SendMessageW(w->bar, PBM_SETPOS, 0, 0);
    ShowWindow(w->retryButton, SW_HIDE);
    ShowWindow(w->closeButton, SW_HIDE);
    ShowWindow(w->cancelButton, SW_SHOW);
    EnableWindow(w->cancelButton, TRUE);
    StartWorker(w);
}

LRESULT CALLBACK WindowProc(HWND hwnd, UINT msg, WPARAM wParam, LPARAM lParam)
{
    Window* w = reinterpret_cast<Window*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (!w) return DefWindowProcW(hwnd, msg, wParam, lParam);

    switch (msg) {
    case kMsgProgress:
        OnProgress(w);
        return 0;
    case kMsgDone:
        OnDone(w);
        return 0;
    case WM_COMMAND:
        switch (LOWORD(wParam)) {
        case kIdCancel:
            w->cancel = true;
            EnableWindow(w->cancelButton, FALSE);
            SetWindowTextW(w->status, w->texts->cancelling.c_str());
            return 0;
        case kIdRetry:
            OnRetry(w);
            return 0;
        case kIdClose:
            DestroyWindow(hwnd);
            return 0;
        }
        break;
    case WM_CLOSE:
        if (w->running) {
            // Closing during a download cancels it; the window closes when the worker has stopped.
            w->cancel = true;
            w->closeWhenDone = true;
            EnableWindow(w->cancelButton, FALSE);
            return 0;
        }
        DestroyWindow(hwnd);
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    default:
        break;
    }
    return DefWindowProcW(hwnd, msg, wParam, lParam);
}

HWND MakeControl(HWND parent, HINSTANCE instance, const wchar_t* cls, const std::wstring& text, DWORD style,
                 int x, int y, int width, int height, int id)
{
    HWND control = CreateWindowExW(0, cls, text.c_str(), WS_CHILD | WS_VISIBLE | style, Scale(x), Scale(y), Scale(width),
                                   Scale(height), parent, reinterpret_cast<HMENU>(static_cast<INT_PTR>(id)),
                                   instance, nullptr);
    if (control) SendMessageW(control, WM_SETFONT, reinterpret_cast<WPARAM>(GetStockObject(DEFAULT_GUI_FONT)), TRUE);
    return control;
}

}  // namespace

int RunDownloadWindow(HINSTANCE instance, const LaunchPlan& plan, const Texts& texts)
{
    INITCOMMONCONTROLSEX icc{sizeof(icc), ICC_PROGRESS_CLASS};
    if (!InitCommonControlsEx(&icc)) return 1;

    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hbrBackground = reinterpret_cast<HBRUSH>(COLOR_BTNFACE + 1);  // the colour the static controls paint with
    wc.lpszClassName = kClassName;
    if (!RegisterClassExW(&wc)) return 1;

    Window w;
    w.plan = &plan;
    w.texts = &texts;

    RECT frame{0, 0, Scale(460), Scale(236)};
    AdjustWindowRect(&frame, WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, FALSE);
    w.hwnd = CreateWindowExW(0, kClassName, texts.windowTitle.c_str(),
                             WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX, CW_USEDEFAULT, CW_USEDEFAULT,
                             frame.right - frame.left, frame.bottom - frame.top, nullptr, nullptr, instance, nullptr);
    if (!w.hwnd) return 1;
    SetWindowLongPtrW(w.hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(&w));

    const std::wstring origin = Fill(texts.origin, {rl::pinned::kHostForDisplay});
    w.title = MakeControl(w.hwnd, instance, L"STATIC", texts.title, SS_LEFT, 16, 14, 428, 22, 0);
    w.info = MakeControl(w.hwnd, instance, L"STATIC", texts.component + L"\r\n" + origin, SS_LEFT, 16, 40, 428, 40, 0);
    w.bar = MakeControl(w.hwnd, instance, PROGRESS_CLASSW, L"", 0, 16, 86, 428, 18, 0);
    SendMessageW(w.bar, PBM_SETRANGE32, 0, 1000);
    w.status = MakeControl(w.hwnd, instance, L"STATIC", L"", SS_LEFT, 16, 110, 428, 18, 0);
    w.message = MakeControl(w.hwnd, instance, L"STATIC", L"", SS_LEFT, 16, 134, 428, 52, 0);
    w.cancelButton = MakeControl(w.hwnd, instance, L"BUTTON", texts.cancel, BS_PUSHBUTTON | WS_TABSTOP, 336, 196,
                                 108, 28, kIdCancel);
    w.retryButton = MakeControl(w.hwnd, instance, L"BUTTON", texts.retry, BS_PUSHBUTTON | WS_TABSTOP, 224, 196, 100,
                                28, kIdRetry);
    w.closeButton = MakeControl(w.hwnd, instance, L"BUTTON", texts.close, BS_PUSHBUTTON | WS_TABSTOP, 336, 196, 108,
                                28, kIdClose);
    if (!w.title || !w.info || !w.bar || !w.status || !w.message || !w.cancelButton || !w.retryButton ||
        !w.closeButton) {
        DestroyWindow(w.hwnd);
        return 1;
    }
    ShowWindow(w.retryButton, SW_HIDE);
    ShowWindow(w.closeButton, SW_HIDE);
    ShowWindow(w.hwnd, SW_SHOW);

    StartWorker(&w);

    MSG msg{};
    BOOL got = 0;
    while ((got = GetMessageW(&msg, nullptr, 0, 0)) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    if (w.worker.joinable()) w.worker.join();
    return got == 0 ? w.exitCode : 1;
}

void ReportError(const Texts& texts, const std::wstring& text)
{
    (void)texts;
    const HANDLE err = GetStdHandle(STD_ERROR_HANDLE);
    if (err && err != INVALID_HANDLE_VALUE) {
        const int bytes = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0,
                                              nullptr, nullptr);
        if (bytes > 0) {
            std::vector<char> utf8(static_cast<size_t>(bytes) + 1);
            WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), utf8.data(), bytes, nullptr,
                                nullptr);
            DWORD written = 0;
            WriteFile(err, utf8.data(), static_cast<DWORD>(bytes), &written, nullptr);
            WriteFile(err, "\r\n", 2, &written, nullptr);
            return;
        }
    }
    MessageBoxW(nullptr, text.c_str(), L"RtxEnhancer", MB_OK | MB_ICONERROR);
}
