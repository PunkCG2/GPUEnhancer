// start_app.cpp - see start_app.h.
#include "start_app.h"

#include "paths.h"

#include <windows.h>

#include <cwchar>
#include <vector>

namespace rl {

namespace {

bool IsBlank(wchar_t c)
{
    return c == L' ' || c == L'\t';
}

// Variables that name a .NET root. The apphost reads DOTNET_ROOT_X64 before DOTNET_ROOT, so all of them are
// removed from the child's block. DOTNET_ROOT(x86) is the 32-bit form, removed for the same reason.
const wchar_t* const kRootVariables[] = {L"DOTNET_ROOT", L"DOTNET_ROOT_X64", L"DOTNET_ROOT(x86)"};

// True when the block entry `entry` (length `len`, without its NUL) is one of kRootVariables.
bool IsRootVariable(const wchar_t* entry, size_t len)
{
    for (const wchar_t* name : kRootVariables) {
        const size_t n = wcslen(name);
        // Names are case-insensitive. "=C:=..." style entries never match.
        if (len > n && entry[n] == L'=' &&
            CompareStringOrdinal(entry, static_cast<int>(n), name, static_cast<int>(n), TRUE) == CSTR_EQUAL) {
            return true;
        }
    }
    return false;
}

// Environment block (double-NUL terminated) without the root variables, plus DOTNET_ROOT=root.
std::vector<wchar_t> BuildEnvironment(const std::wstring& root)
{
    std::vector<wchar_t> block;
    const wchar_t* env = GetEnvironmentStringsW();
    if (env) {
        for (const wchar_t* p = env; *p;) {
            const size_t len = wcslen(p);
            if (!IsRootVariable(p, len)) block.insert(block.end(), p, p + len + 1);
            p += len + 1;
        }
        FreeEnvironmentStringsW(const_cast<LPWSTR>(env));
    }
    const std::wstring entry = L"DOTNET_ROOT=" + root;
    block.insert(block.end(), entry.begin(), entry.end());
    block.push_back(L'\0');
    block.push_back(L'\0');
    return block;
}

}  // namespace

std::wstring RawArgumentTail(const wchar_t* commandLine)
{
    if (!commandLine) return {};
    size_t i = 0;
    while (IsBlank(commandLine[i])) ++i;
    // The program name is quoted or ends at the first blank.
    if (commandLine[i] == L'"') {
        ++i;
        while (commandLine[i] && commandLine[i] != L'"') ++i;
        if (commandLine[i] == L'"') ++i;
    } else {
        while (commandLine[i] && !IsBlank(commandLine[i])) ++i;
    }
    while (IsBlank(commandLine[i])) ++i;
    return std::wstring(commandLine + i);
}

std::optional<std::wstring> BuildChildCommandLine(const std::wstring& appPath, const std::wstring& tail)
{
    if (appPath.find(L'"') != std::wstring::npos) return std::nullopt;
    std::wstring line = L"\"" + appPath + L"\"";
    if (!tail.empty()) line += L" " + tail;
    return line;
}

Result StartApp(const std::wstring& appPath, const std::wstring& tail, const std::wstring& dotnetRoot)
{
    const auto commandLine = BuildChildCommandLine(appPath, tail);
    if (!commandLine) return Failure(Status::Io, L"the application path contains a double quote");

    const auto appDir = [&]() -> std::optional<std::wstring> {
        const size_t slash = appPath.find_last_of(L'\\');
        if (slash == std::wstring::npos) return std::nullopt;
        return appPath.substr(0, slash);
    }();
    if (!appDir) return Failure(Status::Io, L"the application path has no folder");

    std::vector<wchar_t> mutableLine(commandLine->begin(), commandLine->end());
    mutableLine.push_back(L'\0');

    std::vector<wchar_t> environment = BuildEnvironment(dotnetRoot);

    STARTUPINFOW si{};
    si.cb = sizeof(si);
    PROCESS_INFORMATION pi{};
    // CreateProcessW rejects a current directory of MAX_PATH or more; then the child inherits ours.
    const wchar_t* workingDir = appDir->size() < MAX_PATH ? appDir->c_str() : nullptr;
    const BOOL created = CreateProcessW(appPath.c_str(), mutableLine.data(), nullptr, nullptr, FALSE,
                                        CREATE_UNICODE_ENVIRONMENT, environment.data(), workingDir, &si, &pi);
    if (!created) return Failure(Status::Io, L"CreateProcessW failed, error " + std::to_wstring(GetLastError()));
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return Success();
}

}  // namespace rl
