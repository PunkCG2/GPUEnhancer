// paths.cpp - see paths.h.
#include "paths.h"

#include <windows.h>

#include <vector>

namespace rl {

namespace {

std::optional<DWORD> Attributes(const std::wstring& full)
{
    const DWORD a = GetFileAttributesW(LongPath(full).c_str());
    if (a == INVALID_FILE_ATTRIBUTES) return std::nullopt;
    return a;
}

bool IsDotEntry(const std::wstring& name)
{
    return name == L"." || name == L"..";
}

}  // namespace

std::optional<std::wstring> FullPath(const std::wstring& p)
{
    const DWORD need = GetFullPathNameW(p.c_str(), 0, nullptr, nullptr);
    if (need == 0) return std::nullopt;
    std::vector<wchar_t> buf(need);
    const DWORD got = GetFullPathNameW(p.c_str(), static_cast<DWORD>(buf.size()), buf.data(), nullptr);
    if (got == 0 || got >= buf.size()) return std::nullopt;
    return std::wstring(buf.data(), got);
}

std::wstring LongPath(const std::wstring& full)
{
    if (full.rfind(L"\\\\?\\", 0) == 0) return full;
    if (full.rfind(L"\\\\", 0) == 0) return L"\\\\?\\UNC\\" + full.substr(2);
    return L"\\\\?\\" + full;
}

std::optional<std::wstring> ModuleDirectory()
{
    std::wstring path;
    for (DWORD size = MAX_PATH; size <= 32768; size *= 2) {
        std::vector<wchar_t> buf(size);
        const DWORD n = GetModuleFileNameW(nullptr, buf.data(), size);
        if (n == 0) return std::nullopt;
        if (n < size) {
            path.assign(buf.data(), n);
            break;
        }
    }
    const size_t slash = path.find_last_of(L'\\');
    if (slash == std::wstring::npos || slash == 0) return std::nullopt;
    return path.substr(0, slash);
}

std::optional<std::wstring> EnvVar(const wchar_t* name)
{
    const DWORD need = GetEnvironmentVariableW(name, nullptr, 0);
    if (need == 0) return std::nullopt;
    std::vector<wchar_t> buf(need);
    const DWORD got = GetEnvironmentVariableW(name, buf.data(), need);
    if (got == 0 || got >= need) return std::nullopt;
    return std::wstring(buf.data(), got);
}

std::wstring JoinPath(const std::wstring& dir, const std::wstring& name)
{
    if (dir.empty() || dir.back() == L'\\') return dir + name;
    return dir + L"\\" + name;
}

bool FileExists(const std::wstring& full)
{
    const auto a = Attributes(full);
    return a && !(*a & FILE_ATTRIBUTE_DIRECTORY);
}

bool DirExists(const std::wstring& full)
{
    const auto a = Attributes(full);
    return a && (*a & FILE_ATTRIBUTE_DIRECTORY);
}

bool CreateDirectories(const std::wstring& full)
{
    if (DirExists(full)) return true;
    const size_t slash = full.find_last_of(L'\\');
    if (slash == std::wstring::npos) return false;
    std::wstring parent = full.substr(0, slash);
    if (parent.size() == 2 && parent[1] == L':') parent += L'\\';
    if (parent != full && !CreateDirectories(parent)) return false;
    if (CreateDirectoryW(LongPath(full).c_str(), nullptr)) return true;
    return GetLastError() == ERROR_ALREADY_EXISTS && DirExists(full);
}

bool IsWritableDirectory(const std::wstring& full)
{
    if (!CreateDirectories(full)) return false;
    // Probe name includes a tick count so a probe left by a crash cannot block this one.
    const std::wstring probe = JoinPath(full, L".rtxenh_probe_" + std::to_wstring(GetTickCount64()));
    // DELETE_ON_CLOSE: the probe disappears when the handle is closed.
    HANDLE h = CreateFileW(LongPath(probe).c_str(), GENERIC_WRITE | DELETE, 0, nullptr, CREATE_NEW,
                           FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE, nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;
    CloseHandle(h);
    return true;
}

void RemoveTree(const std::wstring& full)
{
    const auto a = Attributes(full);
    if (!a) return;
    const std::wstring lp = LongPath(full);
    if (!(*a & FILE_ATTRIBUTE_DIRECTORY)) {
        SetFileAttributesW(lp.c_str(), FILE_ATTRIBUTE_NORMAL);  // read-only files would block the delete
        DeleteFileW(lp.c_str());
        return;
    }
    if (*a & FILE_ATTRIBUTE_REPARSE_POINT) {
        RemoveDirectoryW(lp.c_str());  // removes the link only
        return;
    }
    for (const std::wstring& name : ChildNames(full)) RemoveTree(JoinPath(full, name));
    RemoveDirectoryW(lp.c_str());
}

bool ContainsReparsePoint(const std::wstring& full)
{
    const auto a = Attributes(full);
    if (!a) return false;
    if (*a & FILE_ATTRIBUTE_REPARSE_POINT) return true;
    if (!(*a & FILE_ATTRIBUTE_DIRECTORY)) return false;
    for (const std::wstring& name : ChildNames(full)) {
        if (ContainsReparsePoint(JoinPath(full, name))) return true;
    }
    return false;
}

std::optional<std::wstring> SystemDirectory()
{
    const UINT need = GetSystemDirectoryW(nullptr, 0);
    if (need == 0) return std::nullopt;
    std::vector<wchar_t> buf(need);
    const UINT got = GetSystemDirectoryW(buf.data(), need);
    if (got == 0 || got >= need) return std::nullopt;
    return std::wstring(buf.data(), got);
}

std::vector<std::wstring> ChildNames(const std::wstring& full)
{
    std::vector<std::wstring> names;
    WIN32_FIND_DATAW fd{};
    HANDLE h = FindFirstFileW(LongPath(JoinPath(full, L"*")).c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return names;
    do {
        const std::wstring name = fd.cFileName;
        if (!IsDotEntry(name)) names.push_back(name);
    } while (FindNextFileW(h, &fd));
    FindClose(h);
    return names;
}

}  // namespace rl
