// paths.h - Win32 path and file helpers used by the launcher library.
#pragma once

#include <optional>
#include <string>
#include <vector>

namespace rl {

// Full path (GetFullPathNameW, no \\?\ prefix). nullopt when it cannot be resolved.
std::optional<std::wstring> FullPath(const std::wstring& p);

// Prefix for Win32 file APIs so paths beyond MAX_PATH work. Expects a path from FullPath().
// Not for CreateProcess or tar.exe, which take plain paths.
std::wstring LongPath(const std::wstring& full);

// Folder of the running exe, without a trailing backslash.
std::optional<std::wstring> ModuleDirectory();

// Environment variable; nullopt when unset or empty.
std::optional<std::wstring> EnvVar(const wchar_t* name);

// dir + "\" + name, without doubling the backslash.
std::wstring JoinPath(const std::wstring& dir, const std::wstring& name);

bool FileExists(const std::wstring& full);
bool DirExists(const std::wstring& full);

// Creates the folder and its missing parents. True when it exists afterwards.
bool CreateDirectories(const std::wstring& full);

// True when a probe file can be created and deleted in the folder (the folder is created if missing).
bool IsWritableDirectory(const std::wstring& full);

// Deletes a tree. Links (symbolic links, junctions) are removed, never followed.
void RemoveTree(const std::wstring& full);

// True when the tree contains a reparse point (symbolic link, junction, ...). Also true for the root itself.
bool ContainsReparsePoint(const std::wstring& full);

// The folder of system DLLs and tools (GetSystemDirectoryW), e.g. C:\Windows\System32.
std::optional<std::wstring> SystemDirectory();

// Names of the direct entries of `full` (no "." or ".."), files and folders alike.
std::vector<std::wstring> ChildNames(const std::wstring& full);

}  // namespace rl
