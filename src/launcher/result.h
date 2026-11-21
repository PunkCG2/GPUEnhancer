// result.h - outcome type shared by the launcher library and its exe.
#pragma once

#include <string>
#include <utility>

namespace rl {

// `detail` is technical text (English). The exe maps `status` to the localized message.
enum class Status {
    Ok,
    Cancelled,
    Refused,       // URL or redirect outside the HTTPS rule
    Network,       // WinHTTP error, HTTP status other than 200, timeout, connection closed early
    SizeMismatch,  // Content-Length or body size differs from the pinned size
    TooLarge,      // body grew past the pinned size (hard cap)
    HashMismatch,  // SHA-512 differs from the pinned value
    BadArchive,    // tar failed, unsafe entry in the listing, missing .NET layout, or links in the result
    Io,            // file system or process error
    Busy,          // another download holds the named mutex past the wait limit
};

struct Result {
    Status status = Status::Ok;
    std::wstring detail;
    bool ok() const { return status == Status::Ok; }
};

inline Result Success() { return Result{}; }

inline Result Failure(Status status, std::wstring detail)
{
    Result r;
    r.status = status;
    r.detail = std::move(detail);
    return r;
}

}  // namespace rl
