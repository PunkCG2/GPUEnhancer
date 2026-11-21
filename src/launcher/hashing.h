// hashing.h - SHA-512 through BCrypt, and a file handle that blocks writers while it is held.
#pragma once

#include "result.h"

#include <windows.h>

#include <string>

namespace rl {

// Lower-case hex SHA-512 of the whole file behind `file` (read from offset 0).
Result Sha512Hex(HANDLE file, std::wstring& hexOut);

// Case-insensitive comparison of two hex strings. Anything that is not 128 hex digits never matches.
bool SameSha512Hex(const std::wstring& actual, const std::wstring& expected);

// A file open for reading with FILE_SHARE_READ only: other processes cannot write or delete it
// while this object lives. Readers (tar.exe) may still open it.
class LockedFile {
public:
    LockedFile() = default;
    ~LockedFile();
    LockedFile(const LockedFile&) = delete;
    LockedFile& operator=(const LockedFile&) = delete;

    Result Open(const std::wstring& full);
    HANDLE Get() const { return handle_; }
    void Close();

private:
    HANDLE handle_ = INVALID_HANDLE_VALUE;
};

}  // namespace rl
