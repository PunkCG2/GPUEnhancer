// start_app.h - command line of the child (app\GpuEnhancer.exe) and starting it.
#pragma once

#include "result.h"

#include <optional>
#include <string>

namespace rl {

// The launcher's command line after its own program name, unchanged. Leading blanks are removed.
std::wstring RawArgumentTail(const wchar_t* commandLine);

// "\"appPath\"" followed by a space and `tail` when it is not empty. The tail is never edited.
// nullopt when appPath contains a double quote (it cannot be quoted safely).
std::optional<std::wstring> BuildChildCommandLine(const std::wstring& appPath, const std::wstring& tail);

// Starts appPath (a full path) with the raw tail. lpApplicationName is the full path, so a prefix of the
// path cannot be run instead. The child always gets DOTNET_ROOT=dotnetRoot (the root the launcher found);
// DOTNET_ROOT_X64 and DOTNET_ROOT(x86) are removed from its environment. The child's folder is the app's
// folder. Does not wait for the child.
Result StartApp(const std::wstring& appPath, const std::wstring& tail, const std::wstring& dotnetRoot);

}  // namespace rl
