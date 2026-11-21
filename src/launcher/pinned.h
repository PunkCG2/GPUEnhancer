// pinned.h - the only download targets the launcher ever uses. Nothing else is read from the outside.
//
// Sizes and SHA-512 values come from Microsoft's release metadata: release-metadata/10.0/releases.json,
// the "win-x64" zip files of runtime 10.0.15, read on 2026-11-21.
// A value that is not the real hash makes the download fail closed: nothing is extracted.
#pragma once

#include <cstdint>

namespace rl::pinned {

inline constexpr wchar_t kRuntimeUrl[] =
    L"https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.15/dotnet-runtime-10.0.15-win-x64.zip";
inline constexpr std::uint64_t kRuntimeSize = 36980907ull;
inline constexpr wchar_t kRuntimeSha512[] = 
    L"06f0bedd59ae4ac722ada805a6d6bbf605bcdc790c71f59b7003878072902b5cde5dec8c40c0baa81192660d4748e9d79afdbdcb0c0ea9d6b821d0a044c4c6dd";

inline constexpr wchar_t kDesktopUrl[] =
    L"https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.15/windowsdesktop-runtime-10.0.15-win-x64.zip";
inline constexpr std::uint64_t kDesktopSize = 39170881ull;
inline constexpr wchar_t kDesktopSha512[] = 
    L"d82ee2e70f0c1ee7af3a908a944541993782aa80a3fd2b2e02a3fdf27edc81c0ad946f14a3fe34bae295f1b7a23f5d35a466239726e4457bb200de0344e077c4";

// Host shown to the user in the progress window.
inline constexpr wchar_t kHostForDisplay[] = L"builds.dotnet.microsoft.com";

}  // namespace rl::pinned
