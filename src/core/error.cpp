// error.cpp - per-thread last error message and UTF-16 to UTF-8 conversion.

#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>

#include "error.h"

#include <cstdarg>
#include <cstdio>

namespace rtxenh_core {

namespace {

thread_local std::string g_last_error;

}  // namespace

void clear_error() noexcept
{
    try {
        g_last_error.clear();
    } catch (...) {
        // Clearing never allocates; nothing else to do.
    }
}

void set_error(rtxenh_status status, const char* fmt, ...) noexcept
{
    (void)status;  // the status is returned by the caller; only the text is kept here
    try {
        va_list args;
        va_start(args, fmt);
        va_list copy;
        va_copy(copy, args);

        const int needed = std::vsnprintf(nullptr, 0, fmt, args);
        va_end(args);

        std::string msg;
        if (needed > 0) {
            msg.resize(static_cast<size_t>(needed) + 1);
            std::vsnprintf(&msg[0], msg.size(), fmt, copy);
            msg.resize(static_cast<size_t>(needed));
        }
        va_end(copy);

        g_last_error = std::move(msg);
    } catch (...) {
        // Out of memory while recording an error: the message stays as it was.
    }
}

const char* last_error() noexcept
{
    return g_last_error.c_str();
}

std::string to_utf8(const wchar_t* text)
{
    if (text == nullptr) {
        return std::string();
    }
    const int needed = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
    if (needed <= 1) {
        return std::string();
    }
    std::string out(static_cast<size_t>(needed), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text, -1, &out[0], needed, nullptr, nullptr);
    out.resize(static_cast<size_t>(needed) - 1);  // drop the terminating NUL
    return out;
}

}  // namespace rtxenh_core
