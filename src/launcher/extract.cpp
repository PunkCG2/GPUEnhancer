// extract.cpp - see extract.h.
#include "extract.h"

#include "paths.h"

#include <windows.h>

#include <string>
#include <vector>

namespace rl {

namespace {

constexpr ULONGLONG kToolTimeoutMs = 10ull * 60 * 1000;

// Closes a handle however the function leaves.
class Handle {
public:
    Handle() = default;
    explicit Handle(HANDLE h) : h_(h) {}
    ~Handle() { Close(); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
    HANDLE get() const { return h_; }
    void Close()
    {
        if (h_ && h_ != INVALID_HANDLE_VALUE) CloseHandle(h_);
        h_ = nullptr;
    }

private:
    HANDLE h_ = nullptr;
};

bool IsCancelled(const std::atomic<bool>* cancel)
{
    return cancel && cancel->load();
}

bool IsPlainAscii(const std::wstring& text)
{
    for (wchar_t c : text) {
        if (c < 0x20 || c > 0x7E || c == L'"') return false;
    }
    return !text.empty();
}

// Every entry name must be relative, without ".." and without a drive letter.
bool ListingIsSafe(const std::string& listing)
{
    size_t start = 0;
    while (start < listing.size()) {
        size_t end = listing.find('\n', start);
        if (end == std::string::npos) end = listing.size();
        std::string line = listing.substr(start, end - start);
        if (!line.empty() && line.back() == '\r') line.pop_back();
        start = end + 1;
        if (line.empty()) continue;
        if (line.find("..") != std::string::npos) return false;
        if (line[0] == '/' || line[0] == '\\') return false;
        if (line.find(':') != std::string::npos) return false;
    }
    return true;
}

// Runs exePath with `arguments` (no shell) in `workingDir`. Standard output is collected into `output`; standard
// error and input go to NUL. Polls so that cancel and the tool timeout take effect while the tool is running.
Result RunTool(const std::wstring& exePath, const std::wstring& arguments, const std::wstring& workingDir,
               std::string& output, const std::atomic<bool>* cancel)
{
    SECURITY_ATTRIBUTES inheritable{};
    inheritable.nLength = sizeof(inheritable);
    inheritable.bInheritHandle = TRUE;

    HANDLE readRaw = nullptr;
    HANDLE writeRaw = nullptr;
    if (!CreatePipe(&readRaw, &writeRaw, &inheritable, 0)) return Failure(Status::Io, L"CreatePipe failed");
    Handle readEnd(readRaw);
    Handle writeEnd(writeRaw);
    if (!SetHandleInformation(readEnd.get(), HANDLE_FLAG_INHERIT, 0))
        return Failure(Status::Io, L"SetHandleInformation failed");

    Handle nul(CreateFileW(L"NUL", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, &inheritable,
                           OPEN_EXISTING, 0, nullptr));
    if (nul.get() == INVALID_HANDLE_VALUE) return Failure(Status::Io, L"cannot open NUL");

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESTDHANDLES;
    si.hStdInput = nul.get();
    si.hStdOutput = writeEnd.get();
    si.hStdError = nul.get();

    std::wstring commandLine = L"\"" + exePath + L"\" " + arguments;
    std::vector<wchar_t> mutableLine(commandLine.begin(), commandLine.end());
    mutableLine.push_back(L'\0');

    PROCESS_INFORMATION pi{};
    // Full path as lpApplicationName: nothing is searched in PATH or in the current folder.
    if (!CreateProcessW(exePath.c_str(), mutableLine.data(), nullptr, nullptr, TRUE, CREATE_NO_WINDOW, nullptr,
                        workingDir.c_str(), &si, &pi))
        return Failure(Status::Io, L"CreateProcessW failed, error " + std::to_wstring(GetLastError()));
    Handle process(pi.hProcess);
    Handle thread(pi.hThread);
    writeEnd.Close();  // the pipe breaks when the tool exits

    output.clear();
    char chunk[4096];
    const ULONGLONG deadline = GetTickCount64() + kToolTimeoutMs;
    for (;;) {
        DWORD available = 0;
        if (!PeekNamedPipe(readEnd.get(), nullptr, 0, nullptr, &available, nullptr)) {
            if (GetLastError() == ERROR_BROKEN_PIPE) break;
            TerminateProcess(process.get(), 1);
            return Failure(Status::Io, L"PeekNamedPipe failed");
        }
        if (available > 0) {
            DWORD got = 0;
            const DWORD want = available < sizeof(chunk) ? available : static_cast<DWORD>(sizeof(chunk));
            if (!ReadFile(readEnd.get(), chunk, want, &got, nullptr)) {
                if (GetLastError() == ERROR_BROKEN_PIPE) break;
                TerminateProcess(process.get(), 1);
                return Failure(Status::Io, L"ReadFile on the tool output failed");
            }
            output.append(chunk, got);
            continue;
        }
        if (IsCancelled(cancel) || GetTickCount64() > deadline) {
            TerminateProcess(process.get(), 1);
            WaitForSingleObject(process.get(), 5000);
            return IsCancelled(cancel) ? Failure(Status::Cancelled, L"cancelled")
                                       : Failure(Status::Io, L"tar.exe timed out");
        }
        Sleep(20);
    }

    if (WaitForSingleObject(process.get(), 10000) != WAIT_OBJECT_0) {
        TerminateProcess(process.get(), 1);
        return Failure(Status::Io, L"tar.exe did not finish");
    }
    DWORD code = 1;
    if (!GetExitCodeProcess(process.get(), &code)) return Failure(Status::Io, L"GetExitCodeProcess failed");
    if (code != 0) return Failure(Status::BadArchive, L"tar.exe exited with code " + std::to_wstring(code));
    return Success();
}

}  // namespace

Result ExtractZip(const std::wstring& zipPath, const std::wstring& destDir, const std::atomic<bool>* cancel)
{
    if (zipPath.find(L'"') != std::wstring::npos || destDir.find(L'"') != std::wstring::npos)
        return Failure(Status::Io, L"a path contains a double quote");

    const auto systemDir = SystemDirectory();
    if (!systemDir) return Failure(Status::Io, L"GetSystemDirectoryW failed");
    const std::wstring tar = JoinPath(*systemDir, L"tar.exe");
    if (!FileExists(tar)) return Failure(Status::Io, L"tar.exe not found in the system folder");

    // tar.exe reads its arguments in the ANSI code page, so characters such as emoji in a path make it fail.
    // It therefore runs in the destination's parent folder (given as a wide string) with ASCII-only relative
    // names. Both paths must be inside that folder, and the names must be plain ASCII.
    const size_t slash = destDir.find_last_of(L'\\');
    if (slash == std::wstring::npos) return Failure(Status::Io, L"the destination has no parent folder");
    const std::wstring parent = destDir.substr(0, slash);
    const std::wstring destName = destDir.substr(slash + 1);
    if (zipPath.size() <= parent.size() + 1 || zipPath.compare(0, parent.size() + 1, parent + L"\\") != 0)
        return Failure(Status::Io, L"the archive is not inside the destination's parent folder");
    const std::wstring zipName = zipPath.substr(parent.size() + 1);
    if (!IsPlainAscii(zipName) || !IsPlainAscii(destName))
        return Failure(Status::Io, L"tar.exe is given only plain ASCII relative names");

    if (IsCancelled(cancel)) return Failure(Status::Cancelled, L"cancelled");
    std::string listing;
    Result r = RunTool(tar, L"-tf \"" + zipName + L"\"", parent, listing, cancel);
    if (!r.ok()) return r;
    if (!ListingIsSafe(listing)) return Failure(Status::BadArchive, L"the archive has an unsafe entry name");

    if (IsCancelled(cancel)) return Failure(Status::Cancelled, L"cancelled");
    std::string ignored;
    r = RunTool(tar, L"-xf \"" + zipName + L"\" -C \"" + destName + L"\"", parent, ignored, cancel);
    if (!r.ok()) return r;

    if (ContainsReparsePoint(destDir)) return Failure(Status::BadArchive, L"the archive created a link");
    return Success();
}

}  // namespace rl
