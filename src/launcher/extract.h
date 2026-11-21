// extract.h - unpacking a verified ZIP with the system tar.exe.
#pragma once

#include "result.h"

#include <atomic>
#include <string>

namespace rl {

// Extracts zipPath into destDir (an existing, empty folder) with %SystemRoot%\System32\tar.exe, started by its
// full path with no shell and no PATH search. Before extraction the listing is checked: an entry with "..",
// a leading slash or backslash, or a colon is refused. After extraction, any link in destDir is an error.
// `cancel` may be null; cancel stops tar.exe.
Result ExtractZip(const std::wstring& zipPath, const std::wstring& destDir, const std::atomic<bool>* cancel);

}  // namespace rl
