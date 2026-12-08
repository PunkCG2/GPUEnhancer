// download.cpp - see download.h.
#include "download.h"

#include "paths.h"

#include <windows.h>
#include <winhttp.h>

#include <algorithm>
#include <vector>

namespace rl {

namespace {

constexpr wchar_t kUserAgent[] = L"RtxEnhancer/1.0.1";
constexpr int kMaxRedirects = 5;

bool IsCancelled(const std::atomic<bool>* cancel)
{
    return cancel && cancel->load();
}

std::wstring LastErrorText(const wchar_t* what)
{
    return std::wstring(what) + L" failed, WinHTTP error " + std::to_wstring(GetLastError());
}

// Closes a WinHTTP handle however the function leaves.
class WinHandle {
public:
    explicit WinHandle(HINTERNET h) : h_(h) {}
    ~WinHandle()
    {
        if (h_) WinHttpCloseHandle(h_);
    }
    WinHandle(const WinHandle&) = delete;
    WinHandle& operator=(const WinHandle&) = delete;
    HINTERNET get() const { return h_; }

private:
    HINTERNET h_;
};

class FileHandle {
public:
    explicit FileHandle(HANDLE h) : h_(h) {}
    ~FileHandle()
    {
        if (h_ != INVALID_HANDLE_VALUE) CloseHandle(h_);
    }
    FileHandle(const FileHandle&) = delete;
    FileHandle& operator=(const FileHandle&) = delete;
    HANDLE get() const { return h_; }

private:
    HANDLE h_;
};

struct ParsedUrl {
    bool valid = false;
    bool https = false;
    bool plainHttp = false;
    bool hasUserInfo = false;
    std::wstring host;
    INTERNET_PORT port = 0;
    std::wstring pathAndQuery;
};

ParsedUrl ParseUrl(const std::wstring& url)
{
    ParsedUrl out;
    URL_COMPONENTS uc{};
    uc.dwStructSize = sizeof(uc);
    uc.dwSchemeLength = static_cast<DWORD>(-1);
    uc.dwHostNameLength = static_cast<DWORD>(-1);
    uc.dwUrlPathLength = static_cast<DWORD>(-1);
    uc.dwExtraInfoLength = static_cast<DWORD>(-1);
    uc.dwUserNameLength = static_cast<DWORD>(-1);
    if (!WinHttpCrackUrl(url.c_str(), static_cast<DWORD>(url.size()), 0, &uc)) return out;
    out.https = uc.nScheme == INTERNET_SCHEME_HTTPS;
    out.plainHttp = uc.nScheme == INTERNET_SCHEME_HTTP;
    if (!out.https && !out.plainHttp) return out;
    out.hasUserInfo = uc.dwUserNameLength != 0;
    if (uc.dwHostNameLength) out.host.assign(uc.lpszHostName, uc.dwHostNameLength);
    out.port = uc.nPort;
    if (uc.dwUrlPathLength) out.pathAndQuery.assign(uc.lpszUrlPath, uc.dwUrlPathLength);
    if (uc.dwExtraInfoLength) out.pathAndQuery.append(uc.lpszExtraInfo, uc.dwExtraInfoLength);
    if (out.pathAndQuery.empty()) out.pathAndQuery = L"/";
    out.valid = !out.host.empty();
    return out;
}

// Reads a string header (Location, Content-Length) from a response.
bool QueryHeaderString(HINTERNET request, DWORD what, std::wstring& out)
{
    DWORD bytes = 0;
    WinHttpQueryHeaders(request, what, WINHTTP_HEADER_NAME_BY_INDEX, nullptr, &bytes, WINHTTP_NO_HEADER_INDEX);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || bytes == 0) return false;
    std::vector<wchar_t> buf(bytes / sizeof(wchar_t) + 1, L'\0');
    if (!WinHttpQueryHeaders(request, what, WINHTTP_HEADER_NAME_BY_INDEX, buf.data(), &bytes, WINHTTP_NO_HEADER_INDEX))
        return false;
    out = buf.data();
    return true;
}

// Decimal digits only, at most 15 of them, so the value cannot overflow.
bool ParseDecimal(const std::wstring& text, uint64_t& value)
{
    if (text.empty() || text.size() > 15) return false;
    value = 0;
    for (wchar_t c : text) {
        if (c < L'0' || c > L'9') return false;
        value = value * 10 + static_cast<uint64_t>(c - L'0');
    }
    return true;
}

// Reads the body into outPath. Returns the first problem found.
Result ReadBody(HINTERNET request, uint64_t expected, const std::wstring& outPath, const ByteProgress& progress,
                const std::atomic<bool>* cancel)
{
    std::wstring declared;
    if (QueryHeaderString(request, WINHTTP_QUERY_CONTENT_LENGTH, declared)) {
        uint64_t announced = 0;
        if (!ParseDecimal(declared, announced) || announced != expected)
            return Failure(Status::SizeMismatch, L"server announces " + declared + L" bytes, expected " +
                                                     std::to_wstring(expected));
    }

    FileHandle file(CreateFileW(LongPath(outPath).c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW,
                                FILE_ATTRIBUTE_NORMAL, nullptr));
    if (file.get() == INVALID_HANDLE_VALUE) return Failure(Status::Io, L"cannot create " + outPath);

    std::vector<BYTE> buffer(64 * 1024);
    uint64_t total = 0;
    for (;;) {
        if (IsCancelled(cancel)) return Failure(Status::Cancelled, L"cancelled");
        // One byte past the pinned size is enough to see an overrun.
        const uint64_t room = expected + 1 - total;
        const DWORD want = static_cast<DWORD>(std::min<uint64_t>(buffer.size(), room));
        DWORD got = 0;
        if (!WinHttpReadData(request, buffer.data(), want, &got)) return Failure(Status::Network, LastErrorText(L"WinHttpReadData"));
        if (got == 0) break;
        total += got;
        if (total > expected)
            return Failure(Status::TooLarge, L"body is longer than the expected " + std::to_wstring(expected) + L" bytes");
        DWORD written = 0;
        if (!WriteFile(file.get(), buffer.data(), got, &written, nullptr) || written != got)
            return Failure(Status::Io, L"write failed, error " + std::to_wstring(GetLastError()));
        if (progress) progress(total, expected);
    }
    if (total != expected)
        return Failure(Status::SizeMismatch, L"received " + std::to_wstring(total) + L" of " +
                                                 std::to_wstring(expected) + L" bytes");
    return Success();
}

// One request. On a redirect, sets `redirectTo` and returns Success without a body.
Result FetchOnce(HINTERNET session, const ParsedUrl& target, uint64_t expected, const std::wstring& outPath,
                 const ByteProgress& progress, const std::atomic<bool>* cancel, std::wstring& redirectTo)
{
    WinHandle connect(WinHttpConnect(session, target.host.c_str(), target.port, 0));
    if (!connect.get()) return Failure(Status::Network, LastErrorText(L"WinHttpConnect"));

    const DWORD flags = target.https ? WINHTTP_FLAG_SECURE : 0;
    WinHandle request(WinHttpOpenRequest(connect.get(), L"GET", target.pathAndQuery.c_str(), nullptr,
                                         WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, flags));
    if (!request.get()) return Failure(Status::Network, LastErrorText(L"WinHttpOpenRequest"));

    // Redirects are checked here, one by one, so a plain-http hop is never followed.
    DWORD disable = WINHTTP_DISABLE_REDIRECTS;
    if (!WinHttpSetOption(request.get(), WINHTTP_OPTION_DISABLE_FEATURE, &disable, sizeof(disable)))
        return Failure(Status::Network, LastErrorText(L"WinHttpSetOption"));

    if (!WinHttpSendRequest(request.get(), WINHTTP_NO_ADDITIONAL_HEADERS, 0, nullptr, 0, 0, 0))
        return Failure(Status::Network, LastErrorText(L"WinHttpSendRequest"));
    if (!WinHttpReceiveResponse(request.get(), nullptr))
        return Failure(Status::Network, LastErrorText(L"WinHttpReceiveResponse"));

    DWORD status = 0;
    DWORD statusBytes = sizeof(status);
    if (!WinHttpQueryHeaders(request.get(), WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                             WINHTTP_HEADER_NAME_BY_INDEX, &status, &statusBytes, WINHTTP_NO_HEADER_INDEX))
        return Failure(Status::Network, LastErrorText(L"WinHttpQueryHeaders"));

    if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
        if (!QueryHeaderString(request.get(), WINHTTP_QUERY_LOCATION, redirectTo) || redirectTo.empty())
            return Failure(Status::Network, L"redirect without a Location header");
        return Success();
    }
    if (status != 200) return Failure(Status::Network, L"HTTP status " + std::to_wstring(status));

    return ReadBody(request.get(), expected, outPath, progress, cancel);
}

}  // namespace

Result CheckUrl(const std::wstring& from, const std::wstring& to, bool allowHttpForTests)
{
    const ParsedUrl target = ParseUrl(to);
    if (!target.valid) return Failure(Status::Refused, L"URL is not an absolute http or https URL");
    if (target.hasUserInfo) return Failure(Status::Refused, L"URL with user information is refused");
    if (target.https) return Success();

    // Plain http from here on.
    const ParsedUrl previous = from.empty() ? ParsedUrl{} : ParseUrl(from);
    if (previous.https) return Failure(Status::Refused, L"redirect from https to http is refused");
    if (!allowHttpForTests) return Failure(Status::Refused, L"plain http is refused");
    if (target.host != L"127.0.0.1") return Failure(Status::Refused, L"plain http is allowed only to 127.0.0.1");
    return Success();
}

Result DownloadFile(const std::wstring& url, uint64_t expectedSize, const std::wstring& outPath,
                    const DownloadOptions& options, const ByteProgress& progress, const std::atomic<bool>* cancel)
{
    if (IsCancelled(cancel)) return Failure(Status::Cancelled, L"cancelled");
    Result allowed = CheckUrl(L"", url, options.allowHttpForTests);
    if (!allowed.ok()) return allowed;

    WinHandle session(WinHttpOpen(kUserAgent, WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, WINHTTP_NO_PROXY_NAME,
                                  WINHTTP_NO_PROXY_BYPASS, 0));
    if (!session.get()) return Failure(Status::Network, LastErrorText(L"WinHttpOpen"));

    DWORD protocols = WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_2;
#ifdef WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_3
    protocols |= WINHTTP_FLAG_SECURE_PROTOCOL_TLS1_3;
#endif
    if (!WinHttpSetOption(session.get(), WINHTTP_OPTION_SECURE_PROTOCOLS, &protocols, sizeof(protocols)))
        return Failure(Status::Network, LastErrorText(L"WinHttpSetOption"));
    // Resolve, connect and send use fixed limits; the receive limit is the stall timeout.
    if (!WinHttpSetTimeouts(session.get(), 10000, 10000, 10000, static_cast<int>(options.stallTimeoutMs)))
        return Failure(Status::Network, LastErrorText(L"WinHttpSetTimeouts"));

    std::wstring current = url;
    for (int hop = 0;; ++hop) {
        const ParsedUrl target = ParseUrl(current);
        std::wstring redirectTo;
        Result r = FetchOnce(session.get(), target, expectedSize, outPath, progress, cancel, redirectTo);
        if (!r.ok()) {
            DeleteFileW(LongPath(outPath).c_str());
            return r;
        }
        if (redirectTo.empty()) break;

        if (hop >= kMaxRedirects) return Failure(Status::Network, L"too many redirects");
        Result next = CheckUrl(current, redirectTo, options.allowHttpForTests);
        if (!next.ok()) return next;
        current = redirectTo;
    }
    if (IsCancelled(cancel)) {
        DeleteFileW(LongPath(outPath).c_str());
        return Failure(Status::Cancelled, L"cancelled");
    }
    return Success();
}

}  // namespace rl
