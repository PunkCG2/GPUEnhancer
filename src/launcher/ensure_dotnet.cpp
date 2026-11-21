// ensure_dotnet.cpp - see ensure_dotnet.h.
#include "ensure_dotnet.h"

#include "extract.h"
#include "hashing.h"
#include "paths.h"

#include <windows.h>

#include <utility>

namespace rl {

namespace {

// Longest folder tar.exe is given (measured: 255 characters extract; 270 characters extract nothing and exit 0).
// Room is kept for the longest archive entry below it. kStagingSuffix is the length of ".partial".
constexpr size_t kMaxTarFolderLength = 180;
constexpr size_t kStagingSuffix = 8;

bool IsCancelled(const std::atomic<bool>* cancel)
{
    return cancel && cancel->load();
}

std::wstring ParentOf(const std::wstring& full)
{
    const size_t slash = full.find_last_of(L'\\');
    return slash == std::wstring::npos ? std::wstring() : full.substr(0, slash);
}

// Removes the scratch folders when the function leaves, on success too (then nothing is left to remove).
class ScratchFolders {
public:
    ScratchFolders(std::wstring work, std::wstring partial) : work_(std::move(work)), partial_(std::move(partial)) {}
    ~ScratchFolders()
    {
        RemoveTree(work_);
        RemoveTree(partial_);
    }
    ScratchFolders(const ScratchFolders&) = delete;
    ScratchFolders& operator=(const ScratchFolders&) = delete;

private:
    std::wstring work_;
    std::wstring partial_;
};

// Named mutex held for the lifetime of the object. Waits in short steps so cancel is seen.
class NamedMutexLock {
public:
    NamedMutexLock() = default;
    ~NamedMutexLock()
    {
        if (owned_) ReleaseMutex(handle_);
        if (handle_) CloseHandle(handle_);
    }
    NamedMutexLock(const NamedMutexLock&) = delete;
    NamedMutexLock& operator=(const NamedMutexLock&) = delete;

    Result Acquire(const std::wstring& name, DWORD waitMs, const std::atomic<bool>* cancel)
    {
        handle_ = CreateMutexW(nullptr, FALSE, name.c_str());
        if (!handle_) return Failure(Status::Io, L"CreateMutexW failed, error " + std::to_wstring(GetLastError()));
        const ULONGLONG deadline = GetTickCount64() + waitMs;
        for (;;) {
            const DWORD w = WaitForSingleObject(handle_, 200);
            if (w == WAIT_OBJECT_0 || w == WAIT_ABANDONED) {
                owned_ = true;
                return Success();
            }
            if (w != WAIT_TIMEOUT) return Failure(Status::Io, L"WaitForSingleObject failed");
            if (IsCancelled(cancel)) return Failure(Status::Cancelled, L"cancelled");
            if (GetTickCount64() >= deadline) return Failure(Status::Busy, L"another download did not finish in time");
        }
    }

private:
    HANDLE handle_ = nullptr;
    bool owned_ = false;
};

EnsureOutcome Fail(Result r)
{
    EnsureOutcome out;
    out.result = std::move(r);
    return out;
}

}  // namespace

EnsureOutcome EnsureDotnet(const EnsureRequest& request, const EnsureProgressFn& progress,
                           const std::atomic<bool>* cancel)
{
    if (const auto found = LocateDotnet(request.roots, request.forcePrivate)) {
        EnsureOutcome out;
        out.root = found->root;
        out.isPrivate = found->isPrivate;
        return out;
    }
    if (IsCancelled(cancel)) return Fail(Failure(Status::Cancelled, L"cancelled"));

    NamedMutexLock lock;
    Result locked = lock.Acquire(request.mutexName, request.mutexWaitMs, cancel);
    if (!locked.ok()) return Fail(locked);

    // Another launcher may have installed .NET while this one waited.
    if (const auto found = LocateDotnet(request.roots, request.forcePrivate)) {
        EnsureOutcome out;
        out.root = found->root;
        out.isPrivate = found->isPrivate;
        return out;
    }

    // The launcher's own folder first; the per-user folder when that one cannot be written or the path is too
    // long for tar.exe (it resolves entry names against the folder, which must stay below MAX_PATH).
    std::wstring target;
    if (IsWritableDirectory(ParentOf(request.roots.beside)) &&
        request.roots.beside.size() + kStagingSuffix <= kMaxTarFolderLength) {
        target = request.roots.beside;
    } else if (IsWritableDirectory(ParentOf(request.roots.privateRoot)) &&
               request.roots.privateRoot.size() + kStagingSuffix <= kMaxTarFolderLength) {
        target = request.roots.privateRoot;
    } else {
        return Fail(Failure(Status::Io, L"no folder for the .NET copy is writable and short enough for tar.exe (up to " +
                                            std::to_wstring(kMaxTarFolderLength) + L" characters): move RtxEnhancer to a shorter folder"));
    }

    const std::wstring work = target + L".download";
    const std::wstring partial = target + L".partial";
    ScratchFolders scratch(work, partial);
    RemoveTree(work);
    RemoveTree(partial);
    if (!CreateDirectories(work) || !CreateDirectories(partial))
        return Fail(Failure(Status::Io, L"cannot create the scratch folders"));

    const Package* packages[2] = {&request.runtime, &request.desktop};
    const wchar_t* fileNames[2] = {L"runtime.zip", L"desktop.zip"};
    for (int i = 0; i < 2; ++i) {
        const Package& pkg = *packages[i];
        const std::wstring zip = JoinPath(work, fileNames[i]);
        const int index = i;

        if (IsCancelled(cancel)) return Fail(Failure(Status::Cancelled, L"cancelled"));
        if (progress) progress(EnsureProgress{index, Phase::Download, 0, pkg.size});
        Result r = DownloadFile(pkg.url, pkg.size, zip, request.download,
                                [&progress, index](uint64_t done, uint64_t total) {
                                    if (progress) progress(EnsureProgress{index, Phase::Download, done, total});
                                },
                                cancel);
        if (!r.ok()) return Fail(r);

        if (IsCancelled(cancel)) return Fail(Failure(Status::Cancelled, L"cancelled"));
        if (progress) progress(EnsureProgress{index, Phase::Verify, pkg.size, pkg.size});

        // The hash is read through a handle that blocks writers until the extraction is done.
        LockedFile archive;
        r = archive.Open(zip);
        if (!r.ok()) return Fail(r);
        std::wstring actual;
        r = Sha512Hex(archive.Get(), actual);
        if (!r.ok()) return Fail(r);
        if (!SameSha512Hex(actual, pkg.sha512Hex))
            return Fail(Failure(Status::HashMismatch, std::wstring(fileNames[i]) + L" SHA-512 differs from the pinned value"));

        if (IsCancelled(cancel)) return Fail(Failure(Status::Cancelled, L"cancelled"));
        if (progress) progress(EnsureProgress{index, Phase::Extract, pkg.size, pkg.size});
        r = ExtractZip(zip, partial, cancel);
        if (!r.ok()) return Fail(r);
        archive.Close();
        DeleteFileW(LongPath(zip).c_str());
    }

    if (IsCancelled(cancel)) return Fail(Failure(Status::Cancelled, L"cancelled"));
    if (!DotnetPresent(partial))
        return Fail(Failure(Status::BadArchive, L"the archives do not form a .NET 10 layout"));

    // A half-written folder at the target is replaced only now, after everything else succeeded.
    if (DirExists(target)) RemoveTree(target);
    if (!MoveFileW(LongPath(partial).c_str(), LongPath(target).c_str()))
        return Fail(Failure(Status::Io, L"cannot move the .NET folder into place, error " + std::to_wstring(GetLastError())));

    EnsureOutcome out;
    out.root = target;
    out.isPrivate = true;
    return out;
}

}  // namespace rl
