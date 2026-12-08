// error.h - last error message per thread, UTF-8 helper, and exception barrier for the public API.
#ifndef GPUENH_CORE_ERROR_H
#define GPUENH_CORE_ERROR_H

#include "gpuenh.h"

#include <new>
#include <string>
#include <utility>

namespace gpuenh_core {

// Clears the calling thread's last error message (leaves it empty).
void clear_error() noexcept;

// Stores a printf-style message (Spanish, UTF-8) for the calling thread.
// The caller returns `status` itself.
void set_error(gpuenh_status status, const char* fmt, ...) noexcept;

// Current thread's last error message. Never nullptr.
const char* last_error() noexcept;

// UTF-16 to UTF-8. Returns an empty string for nullptr.
std::string to_utf8(const wchar_t* text);

// Runs `body` (returns gpuenh_status) after clearing the error message.
// Converts any escaping C++ exception into a status and a message, so no C++ exception crosses the DLL boundary.
template <class Body>
gpuenh_status guarded(Body&& body) noexcept
{
    clear_error();
    try {
        return std::forward<Body>(body)();
    } catch (const std::bad_alloc&) {
        set_error(GPUENH_ERR_OUT_OF_MEMORY, "Memoria insuficiente.");
        return GPUENH_ERR_OUT_OF_MEMORY;
    } catch (...) {
        set_error(GPUENH_ERR_INTERNAL, "Error interno inesperado.");
        return GPUENH_ERR_INTERNAL;
    }
}

}  // namespace gpuenh_core

#endif
