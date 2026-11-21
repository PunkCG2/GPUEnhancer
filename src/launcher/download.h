// download.h - HTTPS download with a hard size cap, through WinHTTP.
#pragma once

#include "result.h"

#include <windows.h>

#include <atomic>
#include <cstdint>
#include <functional>
#include <string>

namespace rl {

struct DownloadOptions {
    // Tests only: plain http to 127.0.0.1 is allowed. Production code never sets it.
    bool allowHttpForTests = false;
    // Longest wait for any single read. The production value is set by the caller; tests pass a short one.
    DWORD stallTimeoutMs = 30000;
};

// Called on the download thread with the bytes stored so far.
using ByteProgress = std::function<void(uint64_t received, uint64_t total)>;

// Decides whether a URL may be fetched. `from` is the previous URL of a redirect, or empty for the first URL.
// https is always allowed. Plain http only to 127.0.0.1, and only when allowHttpForTests. A redirect from https
// to http is refused in every case. Makes no connection.
Result CheckUrl(const std::wstring& from, const std::wstring& to, bool allowHttpForTests);

// Downloads `url` to `outPath`, which must not exist. The body must be exactly `expectedSize` bytes; a
// Content-Length that differs is refused before the body is read; a longer body stops at expectedSize + 1.
// Redirects (at most 5) are followed only when CheckUrl allows them. On any failure, or cancel, `outPath`
// is deleted. `cancel` may be null.
Result DownloadFile(const std::wstring& url, uint64_t expectedSize, const std::wstring& outPath,
                    const DownloadOptions& options, const ByteProgress& progress,
                    const std::atomic<bool>* cancel);

}  // namespace rl
