// start_app.h - command line of the child (app\RtxEnhancer.exe) and starting it.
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
// path cannot be run instead. When dotnetRoot is set, DOTNET_ROOT is set for the child (any value already
// there is replaced). The child's folder is the app's folder. Does not wait for the child.
Result StartApp(const std::wstring& appPath, const std::wstring& tail, const std::optional<std::wstring>& dotnetRoot);

}  // namespace rl
