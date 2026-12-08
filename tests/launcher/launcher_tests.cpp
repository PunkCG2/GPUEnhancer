// launcher_tests.cpp - native tests for the launcher library (no UI, no internet).
// run_tests.ps1 starts a local HTTP server on 127.0.0.1 and builds the fixtures (ZIPs) in --work.
//
// The same executable doubles as the fake app: the launcher starts app\GpuEnhancer.exe, which here is a copy of
// this file with another name. Any executable name other than launcher_tests.exe runs FakeAppMain(), which
// writes what it received (module, DOTNET_ROOT, arguments) to the file named by GPUENH_TEST_RECORD.
//
// No framework: CHECK counts failures and prints file, line and expression. main prints PASS or FAIL per test
// and returns the number of failed tests.

#include <windows.h>
#include <shellapi.h>

#include "dotnet_locator.h"
#include "download.h"
#include "ensure_dotnet.h"
#include "extract.h"
#include "hashing.h"
#include "paths.h"
#include "pinned.h"
#include "result.h"
#include "start_app.h"

#include <atomic>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cwctype>
#include <mutex>
#include <optional>
#include <string>
#include <thread>
#include <vector>

namespace {

int g_failures = 0;

#define CHECK(cond)                                                                 \
    do {                                                                            \
        if (!(cond)) {                                                              \
            ++g_failures;                                                           \
            std::printf("  %s:%d: CHECK failed: %s\n", __FILE__, __LINE__, #cond); \
        }                                                                           \
    } while (0)

std::string Narrow(const std::wstring& text)
{
    if (text.empty()) return {};
    const int bytes = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0,
                                          nullptr, nullptr);
    std::string out(static_cast<size_t>(bytes), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), out.data(), bytes, nullptr, nullptr);
    return out;
}

// Prints a detail line (status text, paths) without failing anything.
void Note(const char* label, const std::wstring& text)
{
    std::printf("  info: %s: %s\n", label, Narrow(text).c_str());
}

struct Globals {
    std::wstring server;   // http://127.0.0.1:<port>
    int port = 0;
    int deadPort = 0;      // a port with nothing listening
    std::wstring work;     // scratch root, created by run_tests.ps1
    std::wstring fixtures; // <work>\fixtures: runtime.zip, desktop.zip, hostile.zip
    std::wstring id;       // run token used in the hostile archive's names
    std::wstring self;     // full path of this executable
};

Globals g;

// ---------------------------------------------------------------------------
// Helpers

std::wstring Scratch(const std::wstring& name)
{
    const std::wstring full = rl::JoinPath(rl::JoinPath(g.work, L"t"), name);
    rl::RemoveTree(full);
    rl::CreateDirectories(full);
    return full;
}

std::wstring Url(const std::wstring& path)
{
    return g.server + path;
}

std::wstring MutexName(const std::wstring& tag)
{
    return L"Local\\GpuEnhancerTest-" + g.id + L"-" + tag;
}

uint64_t FileSize(const std::wstring& full)
{
    HANDLE h = CreateFileW(rl::LongPath(full).c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE |
                           FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return 0;
    LARGE_INTEGER size{};
    GetFileSizeEx(h, &size);
    CloseHandle(h);
    return static_cast<uint64_t>(size.QuadPart);
}

std::wstring Sha(const std::wstring& full)
{
    rl::LockedFile file;
    std::wstring hex;
    if (file.Open(full).ok()) rl::Sha512Hex(file.Get(), hex);
    return hex;
}

// Values of the two fixture archives, computed once from the files run_tests.ps1 made.
struct FixtureInfo {
    uint64_t runtimeSize = 0;
    uint64_t desktopSize = 0;
    std::wstring runtimeHash;
    std::wstring desktopHash;
};

const FixtureInfo& Fx()
{
    static const FixtureInfo info = [] {
        FixtureInfo f;
        f.runtimeSize = FileSize(rl::JoinPath(g.fixtures, L"runtime.zip"));
        f.desktopSize = FileSize(rl::JoinPath(g.fixtures, L"desktop.zip"));
        f.runtimeHash = Sha(rl::JoinPath(g.fixtures, L"runtime.zip"));
        f.desktopHash = Sha(rl::JoinPath(g.fixtures, L"desktop.zip"));
        return f;
    }();
    return info;
}

// Writes an empty file, creating the folders above it.
void TouchFile(const std::wstring& full)
{
    const size_t slash = full.find_last_of(L'\\');
    rl::CreateDirectories(full.substr(0, slash));
    HANDLE h = CreateFileW(rl::LongPath(full).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (h != INVALID_HANDLE_VALUE) CloseHandle(h);
}

// The layout the library accepts as .NET 10: the same names as the real runtime archives, empty files.
void MakeFakeLayout(const std::wstring& root, bool withHostfxr, bool withDesktop)
{
    TouchFile(rl::JoinPath(root, L"dotnet.exe"));
    if (withHostfxr) TouchFile(rl::JoinPath(root, L"host\\fxr\\10.0.15\\hostfxr.dll"));
    TouchFile(rl::JoinPath(root, L"shared\\Microsoft.NETCore.App\\10.0.15\\x.dll"));
    if (withDesktop) TouchFile(rl::JoinPath(root, L"shared\\Microsoft.WindowsDesktop.App\\10.0.15\\y.dll"));
}

// EnsureDotnet request whose roots live under `dir`: <dir>\launcher\dotnet and <dir>\la\GpuEnhancer\dotnet.
rl::EnsureRequest Request(const std::wstring& dir, const std::wstring& tag, const std::wstring& runtimeUrl,
                          const std::wstring& desktopUrl)
{
    rl::EnsureRequest r;
    r.roots.beside = rl::JoinPath(rl::JoinPath(dir, L"launcher"), L"dotnet");
    r.roots.privateRoot = rl::JoinPath(dir, L"la\\GpuEnhancer\\dotnet");
    r.runtime = rl::Package{runtimeUrl, Fx().runtimeSize, Fx().runtimeHash};
    r.desktop = rl::Package{desktopUrl, Fx().desktopSize, Fx().desktopHash};
    r.mutexName = MutexName(tag);
    r.mutexWaitMs = 60000;
    r.download.allowHttpForTests = true;
    r.download.stallTimeoutMs = 5000;
    return r;
}

std::wstring Sibling(const std::wstring& target, const wchar_t* suffix)
{
    return target + suffix;
}

bool NothingLeft(const std::wstring& beside)
{
    return !rl::DirExists(beside) && !rl::DirExists(Sibling(beside, L".partial")) &&
           !rl::DirExists(Sibling(beside, L".download"));
}

// Reads the fake app's record: UTF-16 text, one "key=value" per line, ending with "end=1".
bool ReadRecord(const std::wstring& path, std::wstring& text)
{
    HANDLE h = CreateFileW(rl::LongPath(path).c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                           OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    GetFileSizeEx(h, &size);
    std::vector<BYTE> bytes(static_cast<size_t>(size.QuadPart));
    DWORD got = 0;
    const bool ok = bytes.empty() || ReadFile(h, bytes.data(), static_cast<DWORD>(bytes.size()), &got, nullptr);
    CloseHandle(h);
    if (!ok) return false;
    text.assign(reinterpret_cast<const wchar_t*>(bytes.data()), bytes.size() / sizeof(wchar_t));
    return text.find(L"end=1") != std::wstring::npos;
}

// Waits up to `ms` for a complete record.
bool WaitForRecord(const std::wstring& path, std::wstring& text, DWORD ms)
{
    const ULONGLONG deadline = GetTickCount64() + ms;
    while (GetTickCount64() < deadline) {
        if (ReadRecord(path, text)) return true;
        Sleep(20);
    }
    return false;
}

// The record line "<key>=" value, or empty.
std::wstring RecordValue(const std::wstring& text, const std::wstring& key)
{
    const std::wstring needle = L"\n" + key + L"=";
    std::wstring body = L"\n" + text;
    const size_t at = body.find(needle);
    if (at == std::wstring::npos) return {};
    const size_t start = at + needle.size();
    const size_t end = body.find(L'\n', start);
    return body.substr(start, end == std::wstring::npos ? std::wstring::npos : end - start);
}

// Executable name of a full path, lower-cased.
std::wstring BaseNameLower(const std::wstring& full)
{
    const size_t slash = full.find_last_of(L'\\');
    std::wstring name = slash == std::wstring::npos ? full : full.substr(slash + 1);
    for (wchar_t& c : name) c = static_cast<wchar_t>(towlower(c));
    return name;
}

// ---------------------------------------------------------------------------
// Fake app (see the header comment)

int FakeAppMain()
{
    const auto record = rl::EnvVar(L"GPUENH_TEST_RECORD");
    if (!record) return 0;

    std::vector<wchar_t> module(32768);
    GetModuleFileNameW(nullptr, module.data(), static_cast<DWORD>(module.size()));
    const auto dotnetRoot = rl::EnvVar(L"DOTNET_ROOT");
    const auto dotnetRootX64 = rl::EnvVar(L"DOTNET_ROOT_X64");
    const auto dotnetRootX86 = rl::EnvVar(L"DOTNET_ROOT(x86)");

    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    std::wstring text = L"module=" + std::wstring(module.data()) + L"\n";
    text += L"dotnet_root=" + (dotnetRoot ? *dotnetRoot : std::wstring(L"<unset>")) + L"\n";
    text += L"dotnet_root_x64=" + (dotnetRootX64 ? *dotnetRootX64 : std::wstring(L"<unset>")) + L"\n";
    text += L"dotnet_root_x86=" + (dotnetRootX86 ? *dotnetRootX86 : std::wstring(L"<unset>")) + L"\n";
    text += L"argc=" + std::to_wstring(argc > 0 ? argc - 1 : 0) + L"\n";
    for (int i = 1; argv && i < argc; ++i) text += L"arg=" + std::wstring(argv[i]) + L"\n";
    if (argv) LocalFree(argv);
    text += L"end=1\n";

    HANDLE h = CreateFileW(rl::LongPath(*record).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS,
                           FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return 2;
    DWORD written = 0;
    WriteFile(h, text.data(), static_cast<DWORD>(text.size() * sizeof(wchar_t)), &written, nullptr);
    CloseHandle(h);
    return 0;
}

// ---------------------------------------------------------------------------
// Security tests

void test_sec_wrong_sha512_rejected_and_nothing_left()
{
    const std::wstring dir = Scratch(L"sec_wrong_sha");
    rl::EnsureRequest r = Request(dir, L"wrongsha", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    std::wstring wrong = Fx().runtimeHash;
    wrong[0] = wrong[0] == L'0' ? L'1' : L'0';  // one digit off
    r.runtime.sha512Hex = wrong;

    const rl::EnsureOutcome out = rl::EnsureDotnet(r, nullptr, nullptr);
    CHECK(out.result.status == rl::Status::HashMismatch);
    CHECK(!out.result.ok());
    CHECK(NothingLeft(r.roots.beside));
    CHECK(!rl::DotnetPresent(r.roots.beside));
}

void test_sec_body_one_byte_too_long_rejected()
{
    const std::wstring dir = Scratch(L"sec_long");
    const std::wstring a = rl::JoinPath(dir, L"a.zip");
    const std::wstring b = rl::JoinPath(dir, L"b.zip");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 5000;

    // Content-Length says one byte more than pinned: refused before the body is read.
    rl::Result r = rl::DownloadFile(Url(L"/long-cl/runtime.zip"), Fx().runtimeSize, a, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::SizeMismatch);
    CHECK(!rl::FileExists(a));

    // No Content-Length, body one byte longer: stopped at the cap.
    r = rl::DownloadFile(Url(L"/long/runtime.zip"), Fx().runtimeSize, b, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::TooLarge);
    CHECK(!rl::FileExists(b));
}

void test_sec_plain_http_refused_without_test_flag()
{
    const std::wstring dir = Scratch(L"sec_http");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = false;
    rl::Result r = rl::DownloadFile(Url(L"/ok/runtime.zip"), Fx().runtimeSize, out, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::Refused);
    CHECK(!rl::FileExists(out));
    CHECK(rl::CheckUrl(L"", L"http://127.0.0.1:1/x", false).status == rl::Status::Refused);
}

void test_sec_redirect_https_to_http_refused()
{
    // Rule level (no connection): https to http is refused even where plain http is otherwise allowed.
    CHECK(rl::CheckUrl(L"https://builds.dotnet.microsoft.com/a.zip", L"http://builds.dotnet.microsoft.com/a.zip",
                       false).status == rl::Status::Refused);
    CHECK(rl::CheckUrl(L"https://builds.dotnet.microsoft.com/a.zip", L"http://127.0.0.1:1/a.zip", true).status ==
          rl::Status::Refused);
    CHECK(rl::CheckUrl(L"https://a.example/x", L"https://b.example/y", false).ok());
    CHECK(rl::CheckUrl(L"", L"http://example.invalid/x", true).status == rl::Status::Refused);
    CHECK(rl::CheckUrl(L"", L"ftp://127.0.0.1/x", true).status == rl::Status::Refused);

    // Flow level: the local server redirects to http://example.invalid. The library refuses before any
    // connection, so the result is Refused, not Network.
    const std::wstring dir = Scratch(L"sec_redir");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 5000;
    rl::Result r = rl::DownloadFile(Url(L"/redir-remote/runtime.zip"), Fx().runtimeSize, out, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::Refused);
    CHECK(!rl::FileExists(out));
}

void test_sec_hostile_archive_writes_nothing_outside()
{
    const std::wstring dir = Scratch(L"sec_hostile");
    const std::wstring dest = rl::JoinPath(dir, L"dest");
    rl::CreateDirectories(dest);
    const std::wstring drive = g.work.substr(0, 3);  // e.g. "E:\"

    // The archive sits beside the destination, as the launcher's own download folder does.
    const std::wstring zip = rl::JoinPath(dir, L"hostile.zip");
    CHECK(CopyFileW(rl::LongPath(rl::JoinPath(g.fixtures, L"hostile.zip")).c_str(), rl::LongPath(zip).c_str(), FALSE) != 0);
    const rl::Result r = rl::ExtractZip(zip, dest, nullptr);
    CHECK(!r.ok());
    Note("hostile archive result", r.detail);

    // Where the entries would land if they were honoured.
    CHECK(!rl::FileExists(rl::JoinPath(dir, L"gpuenh_escape_" + g.id + L".txt")));   // "..\x"
    CHECK(!rl::FileExists(rl::JoinPath(drive, L"gpuenh_drive_" + g.id + L".txt")));   // "E:\x"
    CHECK(!rl::FileExists(rl::JoinPath(drive, L"gpuenh_abs_" + g.id + L".txt")));     // "\x"
    CHECK(!rl::FileExists(rl::JoinPath(dir, L"gpuenh_link_" + g.id + L".txt")));      // "lnk\x" through a link to ".."
}

void test_sec_symlink_entry_writes_nothing_outside()
{
    const std::wstring dir = Scratch(L"sec_symlink");
    const std::wstring dest = rl::JoinPath(dir, L"dest");
    rl::CreateDirectories(dest);
    const std::wstring zip = rl::JoinPath(dir, L"link.zip");
    CHECK(CopyFileW(rl::LongPath(rl::JoinPath(g.fixtures, L"link.zip")).c_str(), rl::LongPath(zip).c_str(), FALSE) != 0);

    const rl::Result r = rl::ExtractZip(zip, dest, nullptr);
    Note("symlink archive result", r.detail);
    Note("link created in destination", rl::ContainsReparsePoint(dest) ? L"yes" : L"no");
    CHECK(!r.ok());
    // Through the link the file would land beside the destination.
    CHECK(!rl::FileExists(rl::JoinPath(dir, L"gpuenh_link_" + g.id + L".txt")));
}

void test_sec_planted_tar_not_run()
{
    const std::wstring dir = Scratch(L"sec_tar");
    const std::wstring planted = rl::JoinPath(dir, L"planted");
    rl::CreateDirectories(planted);
    // A zero-byte tar.exe is not a valid program: running it would fail the extraction.
    TouchFile(rl::JoinPath(planted, L"tar.exe"));
    const std::wstring dest = rl::JoinPath(dir, L"dest");
    rl::CreateDirectories(dest);
    const std::wstring zip = rl::JoinPath(dir, L"runtime.zip");
    CHECK(CopyFileW(rl::LongPath(rl::JoinPath(g.fixtures, L"runtime.zip")).c_str(), rl::LongPath(zip).c_str(), FALSE) != 0);

    wchar_t oldDir[MAX_PATH * 4] = {};
    GetCurrentDirectoryW(static_cast<DWORD>(sizeof(oldDir) / sizeof(oldDir[0])), oldDir);
    const auto oldPath = rl::EnvVar(L"PATH");
    SetCurrentDirectoryW(planted.c_str());
    SetEnvironmentVariableW(L"PATH", (planted + L";" + (oldPath ? *oldPath : std::wstring())).c_str());

    const rl::Result r = rl::ExtractZip(zip, dest, nullptr);

    SetCurrentDirectoryW(oldDir);
    SetEnvironmentVariableW(L"PATH", oldPath ? oldPath->c_str() : nullptr);

    CHECK(r.ok());
    CHECK(rl::FileExists(rl::JoinPath(dest, L"dotnet.exe")));
}

void test_sec_downloaded_file_locked_against_writers()
{
    const std::wstring dir = Scratch(L"sec_lock");
    const std::wstring copy = rl::JoinPath(dir, L"locked.zip");
    CHECK(CopyFileW(rl::LongPath(rl::JoinPath(g.fixtures, L"runtime.zip")).c_str(), rl::LongPath(copy).c_str(),
                    TRUE) != 0);

    rl::LockedFile lock;
    CHECK(lock.Open(copy).ok());

    // Another writer, even one that shares everything else, must fail while the lock is held.
    HANDLE writer = CreateFileW(rl::LongPath(copy).c_str(), GENERIC_WRITE,
                                FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0,
                                nullptr);
    CHECK(writer == INVALID_HANDLE_VALUE);
    if (writer != INVALID_HANDLE_VALUE) CloseHandle(writer);
    CHECK(!DeleteFileW(rl::LongPath(copy).c_str()));

    // Readers (tar.exe) are still allowed during extraction.
    const std::wstring dest = rl::JoinPath(dir, L"dest");
    rl::CreateDirectories(dest);
    CHECK(rl::ExtractZip(copy, dest, nullptr).ok());

    lock.Close();
    CHECK(DeleteFileW(rl::LongPath(copy).c_str()) != 0);
}

void test_sec_command_line_round_trip()
{
    const std::wstring appPath = L"C:\\Program Files\\Rtx App\\app\\GpuEnhancer.exe";
    // Quotes, a trailing backslash, a blank-containing argument, non-ASCII text and a surrogate pair.
    const std::wstring tail = L"--one \"two words\" \"say \\\"hi\\\"\" \"C:\\dir\\\\\" C:\\dir\\ \"ñ 😀\" x";

    const auto child = rl::BuildChildCommandLine(appPath, tail);
    CHECK(child.has_value());
    if (!child) return;

    int childArgc = 0;
    int expectedArgc = 0;
    LPWSTR* childArgv = CommandLineToArgvW(child->c_str(), &childArgc);
    LPWSTR* expectedArgv = CommandLineToArgvW((L"prog " + tail).c_str(), &expectedArgc);
    CHECK(childArgv && expectedArgv);
    if (childArgv && expectedArgv) {
        CHECK(childArgc == expectedArgc);
        CHECK(std::wstring(childArgv[0]) == appPath);
        for (int i = 1; i < childArgc && i < expectedArgc; ++i) CHECK(std::wstring(childArgv[i]) == expectedArgv[i]);
    }
    if (childArgv) LocalFree(childArgv);
    if (expectedArgv) LocalFree(expectedArgv);

    // A quote in the application path cannot be quoted safely: refused.
    CHECK(!rl::BuildChildCommandLine(L"C:\\a\"b\\x.exe", L"").has_value());
    // Tail extraction from the launcher's own command line.
    CHECK(rl::RawArgumentTail(L"\"C:\\a b\\GpuEnhancer.exe\"   --x \"y z\"") == L"--x \"y z\"");
    CHECK(rl::RawArgumentTail(L"GpuEnhancer.exe a  b") == L"a  b");
    CHECK(rl::RawArgumentTail(L"GpuEnhancer.exe") == L"");
}

void test_sec_unquoted_prefix_not_started()
{
    const std::wstring dir = Scratch(L"sec_prefix");
    const std::wstring appDir = rl::JoinPath(dir, L"my app");
    rl::CreateDirectories(appDir);
    const std::wstring app = rl::JoinPath(appDir, L"GpuEnhancer.exe");
    CHECK(CopyFileW(rl::LongPath(g.self).c_str(), rl::LongPath(app).c_str(), FALSE) != 0);
    // With an unquoted command line the system would try "<dir>\my.exe" first. The planted copy writes a
    // record with its own module path, so a wrong launch shows up in the record.
    const std::wstring planted = rl::JoinPath(dir, L"my.exe");
    CHECK(CopyFileW(rl::LongPath(g.self).c_str(), rl::LongPath(planted).c_str(), FALSE) != 0);

    const std::wstring record = rl::JoinPath(dir, L"record.txt");
    SetEnvironmentVariableW(L"GPUENH_TEST_RECORD", record.c_str());
    CHECK(rl::StartApp(app, L"--marker", dir).ok());

    std::wstring text;
    const bool got = WaitForRecord(record, text, 15000);
    SetEnvironmentVariableW(L"GPUENH_TEST_RECORD", nullptr);
    CHECK(got);
    if (!got) return;
    const std::wstring module = RecordValue(text, L"module");
    Note("started module", module);
    CHECK(BaseNameLower(module) == L"gpuenhancer.exe");
    CHECK(module.find(L"my app") != std::wstring::npos);
    CHECK(RecordValue(text, L"arg") == L"--marker");
}

// The child always gets DOTNET_ROOT set to the root the launcher found. DOTNET_ROOT_X64 and DOTNET_ROOT(x86) are
// removed from its block, because the apphost reads them before DOTNET_ROOT.
void test_child_env_root_vars_replaced()
{
    const std::wstring dir = Scratch(L"env_root");
    const std::wstring app = rl::JoinPath(dir, L"GpuEnhancer.exe");
    CHECK(CopyFileW(rl::LongPath(g.self).c_str(), rl::LongPath(app).c_str(), FALSE) != 0);
    const std::wstring record = rl::JoinPath(dir, L"record.txt");
    const std::wstring root = rl::JoinPath(dir, L"found");

    // Other roots set in this process; the child must not see them.
    const auto oldRoot = rl::EnvVar(L"DOTNET_ROOT");
    const auto oldX64 = rl::EnvVar(L"DOTNET_ROOT_X64");
    const auto oldX86 = rl::EnvVar(L"DOTNET_ROOT(x86)");
    SetEnvironmentVariableW(L"DOTNET_ROOT", rl::JoinPath(dir, L"other").c_str());
    SetEnvironmentVariableW(L"DOTNET_ROOT_X64", rl::JoinPath(dir, L"x64").c_str());
    SetEnvironmentVariableW(L"DOTNET_ROOT(x86)", rl::JoinPath(dir, L"x86").c_str());
    SetEnvironmentVariableW(L"GPUENH_TEST_RECORD", record.c_str());

    const rl::Result started = rl::StartApp(app, L"--env", root);
    std::wstring text;
    const bool got = started.ok() && WaitForRecord(record, text, 15000);

    SetEnvironmentVariableW(L"GPUENH_TEST_RECORD", nullptr);
    SetEnvironmentVariableW(L"DOTNET_ROOT", oldRoot ? oldRoot->c_str() : nullptr);
    SetEnvironmentVariableW(L"DOTNET_ROOT_X64", oldX64 ? oldX64->c_str() : nullptr);
    SetEnvironmentVariableW(L"DOTNET_ROOT(x86)", oldX86 ? oldX86->c_str() : nullptr);

    CHECK(started.ok());
    CHECK(got);
    if (!got) return;
    CHECK(RecordValue(text, L"dotnet_root") == root);
    CHECK(RecordValue(text, L"dotnet_root_x64") == L"<unset>");
    CHECK(RecordValue(text, L"dotnet_root_x86") == L"<unset>");
}

// DOTNET_ROOT_X64 is read by the apphost before DOTNET_ROOT, so it is the first system root.
void test_default_roots_dotnet_root_x64_first()
{
    const std::wstring dir = Scratch(L"roots_order");
    const auto oldRoot = rl::EnvVar(L"DOTNET_ROOT");
    const auto oldX64 = rl::EnvVar(L"DOTNET_ROOT_X64");
    SetEnvironmentVariableW(L"DOTNET_ROOT", rl::JoinPath(dir, L"from_root").c_str());
    SetEnvironmentVariableW(L"DOTNET_ROOT_X64", rl::JoinPath(dir, L"from_x64").c_str());
    const auto roots = rl::DefaultRoots(dir);
    SetEnvironmentVariableW(L"DOTNET_ROOT", oldRoot ? oldRoot->c_str() : nullptr);
    SetEnvironmentVariableW(L"DOTNET_ROOT_X64", oldX64 ? oldX64->c_str() : nullptr);

    CHECK(roots.has_value());
    if (!roots) return;
    CHECK(roots->system.size() >= 2);
    if (roots->system.size() < 2) return;
    CHECK(roots->system[0] == rl::FullPath(rl::JoinPath(dir, L"from_x64")).value_or(L""));
    CHECK(roots->system[1] == rl::FullPath(rl::JoinPath(dir, L"from_root")).value_or(L""));
}

void test_sec_placeholder_hash_fails_closed()
{
    // The placeholder in pinned.h is not 128 hex digits: the download must fail, never skip the check.
    const std::wstring dir = Scratch(L"sec_placeholder");
    rl::EnsureRequest r = Request(dir, L"placeholder", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    r.runtime.sha512Hex = rl::pinned::kRuntimeSha512;
    const rl::EnsureOutcome out = rl::EnsureDotnet(r, nullptr, nullptr);
    CHECK(out.result.status == rl::Status::HashMismatch);
    CHECK(NothingLeft(r.roots.beside));
}

// ---------------------------------------------------------------------------
// Stability tests

void test_stab_cut_body_then_retry()
{
    const std::wstring dir = Scratch(L"stab_cut");
    rl::EnsureRequest bad = Request(dir, L"cut1", Url(L"/cut/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome first = rl::EnsureDotnet(bad, nullptr, nullptr);
    CHECK(!first.result.ok());
    Note("cut body result", first.result.detail);
    CHECK(NothingLeft(bad.roots.beside));

    rl::EnsureRequest good = Request(dir, L"cut2", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome second = rl::EnsureDotnet(good, nullptr, nullptr);
    CHECK(second.result.ok());
    CHECK(rl::DotnetPresent(second.root));
    CHECK(second.isPrivate);
}

void test_stab_stall_times_out()
{
    const std::wstring dir = Scratch(L"stab_stall");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 3000;  // short timeout passed in, as the production value is never used by tests

    const ULONGLONG start = GetTickCount64();
    const rl::Result r = rl::DownloadFile(Url(L"/stall/runtime.zip"), Fx().runtimeSize, out, opt, nullptr, nullptr);
    const ULONGLONG elapsed = GetTickCount64() - start;
    Note("stall result", r.detail);
    CHECK(r.status == rl::Status::Network);
    CHECK(elapsed < 10000);
    CHECK(elapsed >= 2000);  // the timeout is what ended the wait
    CHECK(!rl::FileExists(out));
}

void test_stab_http_404_and_500()
{
    const std::wstring dir = Scratch(L"stab_http_err");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 5000;

    const std::wstring a = rl::JoinPath(dir, L"a.zip");
    rl::Result r = rl::DownloadFile(Url(L"/notfound/runtime.zip"), Fx().runtimeSize, a, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::Network);
    CHECK(r.detail.find(L"404") != std::wstring::npos);
    CHECK(!rl::FileExists(a));

    const std::wstring b = rl::JoinPath(dir, L"b.zip");
    r = rl::DownloadFile(Url(L"/error/runtime.zip"), Fx().runtimeSize, b, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::Network);
    CHECK(r.detail.find(L"500") != std::wstring::npos);
    CHECK(!rl::FileExists(b));
}

void test_stab_no_server()
{
    const std::wstring dir = Scratch(L"stab_dead");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 5000;
    const std::wstring url = L"http://127.0.0.1:" + std::to_wstring(g.deadPort) + L"/ok/runtime.zip";
    const rl::Result r = rl::DownloadFile(url, Fx().runtimeSize, out, opt, nullptr, nullptr);
    CHECK(r.status == rl::Status::Network);
    CHECK(!rl::FileExists(out));
}

void test_stab_cancel_before()
{
    const std::wstring dir = Scratch(L"stab_cancel_before");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    std::atomic<bool> cancel{true};
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    CHECK(rl::DownloadFile(Url(L"/ok/runtime.zip"), Fx().runtimeSize, out, opt, nullptr, &cancel).status ==
          rl::Status::Cancelled);
    CHECK(!rl::FileExists(out));

    rl::EnsureRequest r = Request(dir, L"cancel_before", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome o = rl::EnsureDotnet(r, nullptr, &cancel);
    CHECK(o.result.status == rl::Status::Cancelled);
    CHECK(NothingLeft(r.roots.beside));
}

void test_stab_cancel_during_download()
{
    const std::wstring dir = Scratch(L"stab_cancel_during");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    std::atomic<bool> cancel{false};
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 5000;
    // Cancel as soon as the first bytes arrive. The library must stop and leave no file.
    const rl::Result r = rl::DownloadFile(Url(L"/ok/runtime.zip"), Fx().runtimeSize, out, opt,
                                          [&cancel](uint64_t, uint64_t) { cancel = true; }, &cancel);
    CHECK(r.status == rl::Status::Cancelled);
    CHECK(!rl::FileExists(out));

    std::atomic<bool> cancel2{false};
    rl::EnsureRequest e = Request(dir, L"cancel_during", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome o = rl::EnsureDotnet(
        e, [&cancel2](const rl::EnsureProgress& p) {
            if (p.phase == rl::Phase::Download) cancel2 = true;
        },
        &cancel2);
    CHECK(o.result.status == rl::Status::Cancelled);
    CHECK(NothingLeft(e.roots.beside));
}

void test_stab_cancel_before_move()
{
    // Cancel is raised after the runtime archive was verified and extracted, when the desktop one starts.
    // Nothing may be left in the target folder.
    const std::wstring dir = Scratch(L"stab_cancel_end");
    std::atomic<bool> cancel{false};
    rl::EnsureRequest r = Request(dir, L"cancel_end", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome o = rl::EnsureDotnet(
        r, [&cancel](const rl::EnsureProgress& p) {
            if (p.package == 1 && p.phase == rl::Phase::Download && p.done == 0) cancel = true;
        },
        &cancel);
    CHECK(o.result.status == rl::Status::Cancelled);
    CHECK(NothingLeft(r.roots.beside));
    CHECK(!rl::DotnetPresent(r.roots.beside));
}

void test_stab_half_written_dotnet_replaced()
{
    const std::wstring dir = Scratch(L"stab_half");
    rl::EnsureRequest r = Request(dir, L"half", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    // Looks installed but has no hostfxr.dll: counts as absent, and must be replaced.
    MakeFakeLayout(r.roots.beside, false, false);
    TouchFile(rl::JoinPath(r.roots.beside, L"stale.txt"));
    CHECK(!rl::DotnetPresent(r.roots.beside));

    const rl::EnsureOutcome o = rl::EnsureDotnet(r, nullptr, nullptr);
    CHECK(o.result.ok());
    CHECK(o.root == r.roots.beside);
    CHECK(o.isPrivate);
    CHECK(rl::DotnetPresent(r.roots.beside));
    CHECK(!rl::FileExists(rl::JoinPath(r.roots.beside, L"stale.txt")));
}

void test_stab_unwritable_folder_falls_back()
{
    const std::wstring dir = Scratch(L"stab_fallback");
    rl::EnsureRequest r = Request(dir, L"fallback", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    // The launcher folder is a file here, so nothing can be created beside it.
    const std::wstring blocker = rl::JoinPath(dir, L"blocker.txt");
    TouchFile(blocker);
    r.roots.beside = rl::JoinPath(blocker, L"dotnet");

    const rl::EnsureOutcome o = rl::EnsureDotnet(r, nullptr, nullptr);
    CHECK(o.result.ok());
    CHECK(o.root == r.roots.privateRoot);
    CHECK(rl::DotnetPresent(r.roots.privateRoot));
    CHECK(o.isPrivate);
}

void test_stab_two_callers_one_download()
{
    const std::wstring dir = Scratch(L"stab_two");
    const rl::EnsureRequest r = Request(dir, L"two", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));

    std::atomic<int> downloadsStarted{0};
    const rl::EnsureProgressFn onProgress = [&downloadsStarted](const rl::EnsureProgress& p) {
        if (p.package == 0 && p.phase == rl::Phase::Download && p.done == 0) ++downloadsStarted;
    };
    rl::EnsureOutcome first;
    rl::EnsureOutcome second;
    std::thread a([&] { first = rl::EnsureDotnet(r, onProgress, nullptr); });
    std::thread b([&] { second = rl::EnsureDotnet(r, onProgress, nullptr); });
    a.join();
    b.join();

    CHECK(first.result.ok());
    CHECK(second.result.ok());
    CHECK(first.root == second.root);
    CHECK(downloadsStarted.load() == 1);
    CHECK(rl::DotnetPresent(r.roots.beside));
}

// A folder beyond MAX_PATH: tar.exe cannot extract into it, so the launcher must refuse it before downloading.
std::wstring LongFolder(const std::wstring& base, const std::wstring& name)
{
    std::wstring folder = rl::JoinPath(base, name);
    for (int i = 0; i < 6; ++i) folder = rl::JoinPath(folder, L"d_long_segment_0123456789abcdefghij");
    return folder;
}

void test_stab_unicode_folder_with_spaces()
{
    // Spaces, a non-ASCII letter and an emoji in the launcher folder, path below the tar.exe limit.
    const std::wstring folder = rl::JoinPath(rl::JoinPath(g.work, L"t"), L"unicode ñ carpeta 😀");
    rl::RemoveTree(folder);
    rl::CreateDirectories(folder);
    rl::EnsureRequest r = Request(folder, L"unicode", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome o = rl::EnsureDotnet(r, nullptr, nullptr);
    if (!o.result.ok()) Note("unicode folder failure", o.result.detail);
    CHECK(o.result.ok());
    CHECK(rl::DotnetPresent(r.roots.beside));
    rl::RemoveTree(folder);
}

void test_stab_long_folder_refused_before_download()
{
    const std::wstring folder = LongFolder(rl::JoinPath(g.work, L"t"), L"long ñ carpeta 😀");
    CHECK(folder.size() > 260);
    rl::RemoveTree(folder);
    rl::CreateDirectories(folder);

    std::atomic<int> events{0};
    rl::EnsureRequest r = Request(folder, L"long", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    const rl::EnsureOutcome o = rl::EnsureDotnet(
        r, [&events](const rl::EnsureProgress&) { ++events; }, nullptr);
    CHECK(o.result.status == rl::Status::Io);
    CHECK(o.result.detail.find(L"tar.exe") != std::wstring::npos);
    CHECK(events.load() == 0);  // refused before any download started
    CHECK(NothingLeft(r.roots.beside));
    rl::RemoveTree(folder);
}

void test_stab_start_app_from_long_path()
{
    // Starting the app from a path beyond MAX_PATH: the application path is passed to CreateProcessW as is.
    const std::wstring dir = Scratch(L"long_start");
    const std::wstring folder = LongFolder(dir, L"app ñ 😀");
    rl::CreateDirectories(folder);
    const std::wstring app = rl::JoinPath(folder, L"GpuEnhancer.exe");
    CHECK(app.size() > 260);
    CHECK(CopyFileW(rl::LongPath(g.self).c_str(), rl::LongPath(app).c_str(), FALSE) != 0);

    const std::wstring record = rl::JoinPath(dir, L"record.txt");
    SetEnvironmentVariableW(L"GPUENH_TEST_RECORD", record.c_str());
    const rl::Result started = rl::StartApp(app, L"--long", dir);
    if (!started.ok()) Note("start from long path", started.detail);
    CHECK(started.ok());

    std::wstring text;
    const bool got = started.ok() && WaitForRecord(record, text, 15000);
    SetEnvironmentVariableW(L"GPUENH_TEST_RECORD", nullptr);
    CHECK(got);
    if (got) {
        CHECK(BaseNameLower(RecordValue(text, L"module")) == L"gpuenhancer.exe");
        CHECK(RecordValue(text, L"arg") == L"--long");
    }
}

void test_stab_present_no_download()
{
    const std::wstring dir = Scratch(L"stab_present");
    rl::EnsureRequest r = Request(dir, L"present", Url(L"/notfound/runtime.zip"), Url(L"/notfound/desktop.zip"));
    MakeFakeLayout(r.roots.beside, true, true);

    std::atomic<int> events{0};
    const rl::EnsureOutcome o = rl::EnsureDotnet(
        r, [&events](const rl::EnsureProgress&) { ++events; }, nullptr);
    CHECK(o.result.ok());
    CHECK(o.root == r.roots.beside);
    CHECK(events.load() == 0);
}

void test_stab_redirect_followed_on_local_server()
{
    const std::wstring dir = Scratch(L"stab_redirect");
    const std::wstring out = rl::JoinPath(dir, L"x.zip");
    rl::DownloadOptions opt;
    opt.allowHttpForTests = true;
    opt.stallTimeoutMs = 5000;
    const rl::Result r = rl::DownloadFile(Url(L"/redir-local/runtime.zip"), Fx().runtimeSize, out, opt, nullptr,
                                          nullptr);
    CHECK(r.ok());
    CHECK(rl::FileExists(out));
    CHECK(FileSize(out) == Fx().runtimeSize);
}

// ---------------------------------------------------------------------------
// Unit tests

void test_dotnet_present_rule()
{
    const std::wstring dir = Scratch(L"rule");
    const std::wstring full = rl::JoinPath(dir, L"full");
    MakeFakeLayout(full, true, true);
    CHECK(rl::DotnetPresent(full));

    const std::wstring noFxr = rl::JoinPath(dir, L"nofxr");
    MakeFakeLayout(noFxr, false, true);
    CHECK(!rl::DotnetPresent(noFxr));

    const std::wstring noDesktop = rl::JoinPath(dir, L"nodesktop");
    MakeFakeLayout(noDesktop, true, false);
    CHECK(!rl::DotnetPresent(noDesktop));

    // Runtime 9 is not what the app needs.
    const std::wstring v9 = rl::JoinPath(dir, L"v9");
    MakeFakeLayout(v9, false, true);
    TouchFile(rl::JoinPath(v9, L"host\\fxr\\9.0.1\\hostfxr.dll"));
    CHECK(!rl::DotnetPresent(v9));

    CHECK(!rl::DotnetPresent(rl::JoinPath(dir, L"missing")));
}

// A preview or RC folder (name with a '-') is not .NET 10 for this app: the release app does not roll forward to it.
void test_dotnet_present_rejects_preview()
{
    const std::wstring dir = Scratch(L"preview");
    const std::wstring rc = rl::JoinPath(dir, L"rc");
    const wchar_t* ver = L"10.0.0-rc.2.25502.107";
    TouchFile(rl::JoinPath(rc, L"dotnet.exe"));
    TouchFile(rl::JoinPath(rc, rl::JoinPath(L"host\\fxr", rl::JoinPath(ver, L"hostfxr.dll"))));
    TouchFile(rl::JoinPath(rc, rl::JoinPath(L"shared\\Microsoft.NETCore.App", rl::JoinPath(ver, L"x.dll"))));
    TouchFile(rl::JoinPath(rc, rl::JoinPath(L"shared\\Microsoft.WindowsDesktop.App", rl::JoinPath(ver, L"y.dll"))));
    CHECK(!rl::DotnetPresent(rc));

    // A release 10.0.x folder next to the preview is enough.
    MakeFakeLayout(rc, true, true);
    CHECK(rl::DotnetPresent(rc));
}

// The folder RTX Enhancer 1.0.x used: a usable copy there is found when no other root has one.
void test_locate_legacy_root_only()
{
    const std::wstring dir = Scratch(L"legacy_only");
    rl::DotnetRoots roots;
    roots.beside = rl::JoinPath(rl::JoinPath(dir, L"launcher"), L"dotnet");
    roots.privateRoot = rl::JoinPath(dir, L"la\\GpuEnhancer\\dotnet");
    roots.legacyRoot = rl::JoinPath(dir, L"la\\RtxEnhancer\\dotnet");
    MakeFakeLayout(roots.legacyRoot, true, true);

    const auto found = rl::LocateDotnet(roots, false);
    CHECK(found.has_value());
    if (!found) return;
    CHECK(found->root == roots.legacyRoot);
    CHECK(found->isPrivate);

    // The same folder without hostfxr.dll is not .NET 10 for the app: nothing is found.
    rl::DotnetRoots broken = roots;
    broken.legacyRoot = rl::JoinPath(dir, L"la\\RtxEnhancer\\broken");
    MakeFakeLayout(broken.legacyRoot, false, true);
    CHECK(!rl::LocateDotnet(broken, false).has_value());
}

// The legacy folder is only searched: a download with it present but unusable lands in the private root.
void test_legacy_root_not_download_target()
{
    const std::wstring dir = Scratch(L"legacy_target");
    rl::EnsureRequest r = Request(dir, L"legacytarget", Url(L"/ok/runtime.zip"), Url(L"/ok/desktop.zip"));
    r.roots.legacyRoot = rl::JoinPath(dir, L"la\\RtxEnhancer\\dotnet");
    TouchFile(rl::JoinPath(r.roots.legacyRoot, L"dotnet.exe"));
    // The launcher folder is a file here, so the download cannot use it.
    const std::wstring blocker = rl::JoinPath(dir, L"blocker.txt");
    TouchFile(blocker);
    r.roots.beside = rl::JoinPath(blocker, L"dotnet");

    const rl::EnsureOutcome o = rl::EnsureDotnet(r, nullptr, nullptr);
    CHECK(o.result.ok());
    CHECK(o.root == r.roots.privateRoot);
    CHECK(rl::DotnetPresent(r.roots.privateRoot));
    CHECK(!rl::DotnetPresent(r.roots.legacyRoot));
}

// ---------------------------------------------------------------------------

struct TestCase {
    const char* name;
    void (*fn)();
};

const TestCase kTests[] = {
    {"sec_wrong_sha512_rejected_and_nothing_left", test_sec_wrong_sha512_rejected_and_nothing_left},
    {"sec_body_one_byte_too_long_rejected", test_sec_body_one_byte_too_long_rejected},
    {"sec_plain_http_refused_without_test_flag", test_sec_plain_http_refused_without_test_flag},
    {"sec_redirect_https_to_http_refused", test_sec_redirect_https_to_http_refused},
    {"sec_hostile_archive_writes_nothing_outside", test_sec_hostile_archive_writes_nothing_outside},
    {"sec_symlink_entry_writes_nothing_outside", test_sec_symlink_entry_writes_nothing_outside},
    {"sec_planted_tar_not_run", test_sec_planted_tar_not_run},
    {"sec_downloaded_file_locked_against_writers", test_sec_downloaded_file_locked_against_writers},
    {"sec_command_line_round_trip", test_sec_command_line_round_trip},
    {"sec_unquoted_prefix_not_started", test_sec_unquoted_prefix_not_started},
    {"sec_placeholder_hash_fails_closed", test_sec_placeholder_hash_fails_closed},
    {"stab_cut_body_then_retry", test_stab_cut_body_then_retry},
    {"stab_stall_times_out", test_stab_stall_times_out},
    {"stab_http_404_and_500", test_stab_http_404_and_500},
    {"stab_no_server", test_stab_no_server},
    {"stab_cancel_before", test_stab_cancel_before},
    {"stab_cancel_during_download", test_stab_cancel_during_download},
    {"stab_cancel_before_move", test_stab_cancel_before_move},
    {"stab_half_written_dotnet_replaced", test_stab_half_written_dotnet_replaced},
    {"stab_unwritable_folder_falls_back", test_stab_unwritable_folder_falls_back},
    {"stab_two_callers_one_download", test_stab_two_callers_one_download},
    {"stab_unicode_folder_with_spaces", test_stab_unicode_folder_with_spaces},
    {"stab_long_folder_refused_before_download", test_stab_long_folder_refused_before_download},
    {"stab_start_app_from_long_path", test_stab_start_app_from_long_path},
    {"stab_present_no_download", test_stab_present_no_download},
    {"stab_redirect_followed_on_local_server", test_stab_redirect_followed_on_local_server},
    {"dotnet_present_rule", test_dotnet_present_rule},
    {"dotnet_present_rejects_preview", test_dotnet_present_rejects_preview},
    {"locate_legacy_root_only", test_locate_legacy_root_only},
    {"legacy_root_not_download_target", test_legacy_root_not_download_target},
    {"child_env_root_vars_replaced", test_child_env_root_vars_replaced},
    {"default_roots_dotnet_root_x64_first", test_default_roots_dotnet_root_x64_first},
};

// Port of "http://127.0.0.1:<port>" as a number.
int PortOf(const std::wstring& url)
{
    const size_t colon = url.rfind(L':');
    return colon == std::wstring::npos ? 0 : _wtoi(url.substr(colon + 1).c_str());
}

bool ParseArguments(int argc, wchar_t** argv)
{
    for (int i = 1; i + 1 < argc; i += 2) {
        const std::wstring key = argv[i];
        const std::wstring value = argv[i + 1];
        if (key == L"--server") {
            g.server = value;
            g.port = PortOf(value);
        } else if (key == L"--work") {
            g.work = value;
        } else if (key == L"--id") {
            g.id = value;
        } else if (key == L"--dead") {
            g.deadPort = _wtoi(value.c_str());
        } else {
            return false;
        }
    }
    if (g.server.empty() || g.work.empty() || g.id.empty() || g.deadPort == 0) return false;
    g.fixtures = rl::JoinPath(g.work, L"fixtures");
    return true;
}

}  // namespace

int wmain(int argc, wchar_t** argv)
{
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);

    std::vector<wchar_t> self(32768);
    GetModuleFileNameW(nullptr, self.data(), static_cast<DWORD>(self.size()));
    g.self = self.data();
    if (BaseNameLower(g.self) != L"launcher_tests.exe") return FakeAppMain();

    if (!ParseArguments(argc, argv)) {
        std::printf("usage: launcher_tests.exe --server http://127.0.0.1:<port> --work <dir> --id <token> --dead <port>\n");
        return 255;
    }

    int failedTests = 0;
    for (const TestCase& t : kTests) {
        const int before = g_failures;
        t.fn();
        if (g_failures == before) {
            std::printf("PASS %s\n", t.name);
        } else {
            std::printf("FAIL %s\n", t.name);
            ++failedTests;
        }
    }
    const int total = static_cast<int>(sizeof(kTests) / sizeof(kTests[0]));
    std::printf("%d de %d pruebas fallidas\n", failedTests, total);
    return failedTests;
}
