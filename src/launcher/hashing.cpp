// hashing.cpp - see hashing.h.
#include "hashing.h"

#include "paths.h"

#include <bcrypt.h>
#include <windows.h>

#include <cwctype>
#include <vector>

namespace rl {

namespace {

// Closes the algorithm and hash handles however the function leaves.
struct AlgorithmHandle {
    BCRYPT_ALG_HANDLE handle = nullptr;
    ~AlgorithmHandle()
    {
        if (handle) BCryptCloseAlgorithmProvider(handle, 0);
    }
};

struct HashHandle {
    BCRYPT_HASH_HANDLE handle = nullptr;
    ~HashHandle()
    {
        if (handle) BCryptDestroyHash(handle);
    }
};

}  // namespace

Result Sha512Hex(HANDLE file, std::wstring& hexOut)
{
    AlgorithmHandle alg;
    if (!BCRYPT_SUCCESS(BCryptOpenAlgorithmProvider(&alg.handle, BCRYPT_SHA512_ALGORITHM, nullptr, 0)))
        return Failure(Status::Io, L"BCryptOpenAlgorithmProvider failed");

    DWORD objectLength = 0;
    DWORD hashLength = 0;
    DWORD got = 0;
    if (!BCRYPT_SUCCESS(BCryptGetProperty(alg.handle, BCRYPT_OBJECT_LENGTH, reinterpret_cast<PUCHAR>(&objectLength),
                                          sizeof(objectLength), &got, 0)) ||
        !BCRYPT_SUCCESS(BCryptGetProperty(alg.handle, BCRYPT_HASH_LENGTH, reinterpret_cast<PUCHAR>(&hashLength),
                                          sizeof(hashLength), &got, 0)))
        return Failure(Status::Io, L"BCryptGetProperty failed");

    std::vector<UCHAR> hashObject(objectLength);
    HashHandle hash;
    if (!BCRYPT_SUCCESS(BCryptCreateHash(alg.handle, &hash.handle, hashObject.data(), objectLength, nullptr, 0, 0)))
        return Failure(Status::Io, L"BCryptCreateHash failed");

    LARGE_INTEGER start{};
    if (!SetFilePointerEx(file, start, nullptr, FILE_BEGIN))
        return Failure(Status::Io, L"SetFilePointerEx failed");

    std::vector<UCHAR> buffer(64 * 1024);
    for (;;) {
        DWORD read = 0;
        if (!ReadFile(file, buffer.data(), static_cast<DWORD>(buffer.size()), &read, nullptr))
            return Failure(Status::Io, L"ReadFile failed while hashing");
        if (read == 0) break;
        if (!BCRYPT_SUCCESS(BCryptHashData(hash.handle, buffer.data(), read, 0)))
            return Failure(Status::Io, L"BCryptHashData failed");
    }

    std::vector<UCHAR> digest(hashLength);
    if (!BCRYPT_SUCCESS(BCryptFinishHash(hash.handle, digest.data(), hashLength, 0)))
        return Failure(Status::Io, L"BCryptFinishHash failed");

    static const wchar_t kDigits[] = L"0123456789abcdef";
    hexOut.clear();
    hexOut.reserve(digest.size() * 2);
    for (UCHAR b : digest) {
        hexOut.push_back(kDigits[b >> 4]);
        hexOut.push_back(kDigits[b & 0xF]);
    }
    return Success();
}

bool SameSha512Hex(const std::wstring& actual, const std::wstring& expected)
{
    if (actual.size() != 128 || expected.size() != 128) return false;
    for (size_t i = 0; i < 128; ++i) {
        const wchar_t a = static_cast<wchar_t>(towlower(actual[i]));
        const wchar_t e = static_cast<wchar_t>(towlower(expected[i]));
        if (a != e) return false;
    }
    return true;
}

LockedFile::~LockedFile()
{
    Close();
}

Result LockedFile::Open(const std::wstring& full)
{
    Close();
    handle_ = CreateFileW(LongPath(full).c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
                          FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (handle_ == INVALID_HANDLE_VALUE) {
        handle_ = INVALID_HANDLE_VALUE;
        return Failure(Status::Io, L"cannot open the downloaded file for reading: " + full);
    }
    return Success();
}

void LockedFile::Close()
{
    if (handle_ != INVALID_HANDLE_VALUE) {
        CloseHandle(handle_);
        handle_ = INVALID_HANDLE_VALUE;
    }
}

}  // namespace rl
