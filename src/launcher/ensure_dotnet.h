// ensure_dotnet.h - "make sure .NET 10 Desktop Runtime is there", downloading it when it is not.
#pragma once

#include "dotnet_locator.h"
#include "download.h"
#include "result.h"

#include <atomic>
#include <cstdint>
#include <functional>
#include <string>

namespace rl {

// One of the two archives. `sha512Hex` is the SHA-512 Microsoft publishes for it (128 hex digits).
struct Package {
    std::wstring url;
    uint64_t size = 0;
    std::wstring sha512Hex;
};

enum class Phase { Download, Verify, Extract };

// `package` is 0 for the runtime archive and 1 for the desktop archive. For Verify and Extract, done == total.
struct EnsureProgress {
    int package = 0;
    Phase phase = Phase::Download;
    uint64_t done = 0;
    uint64_t total = 0;
};

using EnsureProgressFn = std::function<void(const EnsureProgress&)>;

struct EnsureRequest {
    DotnetRoots roots;
    bool forcePrivate = false;
    Package runtime;  // Microsoft.NETCore.App runtime archive
    Package desktop;  // Microsoft.WindowsDesktop.App runtime archive
    // Named mutex: one download at a time per user session. Tests give each run its own name.
    std::wstring mutexName;
    // Waiting for another launcher's download gives up after this long.
    DWORD mutexWaitMs = 600000;
    DownloadOptions download;
};

struct EnsureOutcome {
    Result result;
    std::wstring root;       // set on success
    bool isPrivate = false;  // true when DOTNET_ROOT must be set for the child
};

// Returns at once when .NET is present. Otherwise takes the mutex, checks again (another launcher may have
// finished), downloads both archives into "<target>.download", checks each SHA-512 before extracting it with
// tar.exe into "<target>.partial", checks the layout and renames the folder to <target>. Any failure or cancel
// removes both scratch folders. `progress` and `cancel` may be empty or null.
EnsureOutcome EnsureDotnet(const EnsureRequest& request, const EnsureProgressFn& progress,
                           const std::atomic<bool>* cancel);

}  // namespace rl
