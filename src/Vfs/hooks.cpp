// IAT hooks (main module + explicitly proven Core.dll/Engine.dll) that route file I/O
// through the VFS for paths inside the game root (the extracted loader temp dir).
#include "vfs.h"
#include <cstring>
#include <cwctype>
#include <mutex>
#include <string>
#include <vector>

namespace vfs {
namespace {

std::wstring Env(const wchar_t* name) {
    wchar_t buf[2048];
    DWORD n = GetEnvironmentVariableW(name, buf, 2048);
    if (!n || n >= 2048) return L"";
    return std::wstring(buf, n);
}

using CreateFileW_t = HANDLE(WINAPI*)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using CreateFileA_t = HANDLE(WINAPI*)(LPCSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE);
using GetFileAttributesW_t = DWORD(WINAPI*)(LPCWSTR);
using GetFileAttributesA_t = DWORD(WINAPI*)(LPCSTR);
using GetFileAttributesExW_t = BOOL(WINAPI*)(LPCWSTR, GET_FILEEX_INFO_LEVELS, LPVOID);
using GetFileAttributesExA_t = BOOL(WINAPI*)(LPCSTR, GET_FILEEX_INFO_LEVELS, LPVOID);
using FindFirstFileW_t = HANDLE(WINAPI*)(LPCWSTR, LPWIN32_FIND_DATAW);
using FindFirstFileA_t = HANDLE(WINAPI*)(LPCSTR, LPWIN32_FIND_DATAA);
using FindNextFileW_t = BOOL(WINAPI*)(HANDLE, LPWIN32_FIND_DATAW);
using FindNextFileA_t = BOOL(WINAPI*)(HANDLE, LPWIN32_FIND_DATAA);
using FindClose_t = BOOL(WINAPI*)(HANDLE);
using ReadFile_t = BOOL(WINAPI*)(HANDLE, LPVOID, DWORD, LPDWORD, LPOVERLAPPED);
using SetFilePointer_t = DWORD(WINAPI*)(HANDLE, LONG, PLONG, DWORD);
using SetFilePointerEx_t = BOOL(WINAPI*)(HANDLE, LARGE_INTEGER, PLARGE_INTEGER, DWORD);
using GetFileSize_t = DWORD(WINAPI*)(HANDLE, LPDWORD);
using GetFileSizeEx_t = BOOL(WINAPI*)(HANDLE, PLARGE_INTEGER);
using GetFileInfoBH_t = BOOL(WINAPI*)(HANDLE, LPBY_HANDLE_FILE_INFORMATION);
using CloseHandle_t = BOOL(WINAPI*)(HANDLE);
using CreateFileMappingW_t = HANDLE(WINAPI*)(HANDLE, LPSECURITY_ATTRIBUTES, DWORD, DWORD, DWORD, LPCWSTR);
using CreateFileMappingA_t = HANDLE(WINAPI*)(HANDLE, LPSECURITY_ATTRIBUTES, DWORD, DWORD, DWORD, LPCSTR);
using MapViewOfFile_t = LPVOID(WINAPI*)(HANDLE, DWORD, DWORD, DWORD, SIZE_T);
using MapViewOfFileEx_t = LPVOID(WINAPI*)(HANDLE, DWORD, DWORD, DWORD, SIZE_T, LPVOID);
using UnmapViewOfFile_t = BOOL(WINAPI*)(LPCVOID);
using CreateDirectoryW_t = BOOL(WINAPI*)(LPCWSTR, LPSECURITY_ATTRIBUTES);
using CreateDirectoryA_t = BOOL(WINAPI*)(LPCSTR, LPSECURITY_ATTRIBUTES);
using MoveFileW_t = BOOL(WINAPI*)(LPCWSTR, LPCWSTR);
using MoveFileExW_t = BOOL(WINAPI*)(LPCWSTR, LPCWSTR, DWORD);
using DeleteFileW_t = BOOL(WINAPI*)(LPCWSTR);

template <typename T> T Resolve(const char* name) {
    return reinterpret_cast<T>(GetProcAddress(GetModuleHandleW(L"kernel32.dll"), name));
}
CreateFileW_t oCreateFileW = nullptr;
CreateFileA_t oCreateFileA = nullptr;
GetFileAttributesW_t oGetFileAttributesW = nullptr;
GetFileAttributesA_t oGetFileAttributesA = nullptr;
GetFileAttributesExW_t oGetFileAttributesExW = nullptr;
GetFileAttributesExA_t oGetFileAttributesExA = nullptr;
FindFirstFileW_t oFindFirstFileW = nullptr;
FindFirstFileA_t oFindFirstFileA = nullptr;
FindNextFileW_t oFindNextFileW = nullptr;
FindNextFileA_t oFindNextFileA = nullptr;
FindClose_t oFindClose = nullptr;
ReadFile_t oReadFile = nullptr;
SetFilePointer_t oSetFilePointer = nullptr;
SetFilePointerEx_t oSetFilePointerEx = nullptr;
GetFileSize_t oGetFileSize = nullptr;
GetFileSizeEx_t oGetFileSizeEx = nullptr;
GetFileInfoBH_t oGetFileInformationByHandle = nullptr;
CloseHandle_t oCloseHandle = nullptr;
CreateFileMappingW_t oCreateFileMappingW = nullptr;
CreateFileMappingA_t oCreateFileMappingA = nullptr;
MapViewOfFile_t oMapViewOfFile = nullptr;
MapViewOfFileEx_t oMapViewOfFileEx = nullptr;
UnmapViewOfFile_t oUnmapViewOfFile = nullptr;
CreateDirectoryW_t oCreateDirectoryW = nullptr;
CreateDirectoryA_t oCreateDirectoryA = nullptr;
MoveFileW_t oMoveFileW = nullptr;
MoveFileExW_t oMoveFileExW = nullptr;
DeleteFileW_t oDeleteFileW = nullptr;

std::wstring WidenA(const char* s) {
    if (!s) return L"";
    int n = MultiByteToWideChar(CP_ACP, 0, s, -1, nullptr, 0);
    if (n <= 1) return L"";
    std::wstring w((size_t)(n - 1), L'\0');
    MultiByteToWideChar(CP_ACP, 0, s, -1, w.data(), n);
    return w;
}
bool IsWrite(DWORD access, DWORD disp) {
    return (access & (GENERIC_WRITE | FILE_WRITE_DATA | FILE_APPEND_DATA | GENERIC_ALL)) ||
           disp == CREATE_ALWAYS || disp == CREATE_NEW || disp == TRUNCATE_EXISTING;
}
void ConvFind(const WIN32_FIND_DATAW& w, WIN32_FIND_DATAA& a) {
    memset(&a, 0, sizeof a);
    a.dwFileAttributes = w.dwFileAttributes;
    a.ftCreationTime = w.ftCreationTime;
    a.ftLastAccessTime = w.ftLastAccessTime;
    a.ftLastWriteTime = w.ftLastWriteTime;
    a.nFileSizeHigh = w.nFileSizeHigh;
    a.nFileSizeLow = w.nFileSizeLow;
    WideCharToMultiByte(CP_ACP, 0, w.cFileName, -1, a.cFileName, MAX_PATH, nullptr, nullptr);
    WideCharToMultiByte(CP_ACP, 0, w.cAlternateFileName, -1, a.cAlternateFileName, 14, nullptr, nullptr);
}

HANDLE WINAPI hCreateFileW(LPCWSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disp,
                           DWORD flags, HANDLE tmpl) {
    if (Active()) {
        std::wstring out;
        if (IsWrite(access, disp)) {
            if (PrepareWrite(name, out)) return oCreateFileW(out.c_str(), access, share, sa, disp, flags, tmpl);
        } else {
            if (ResolvePhysical(name, out)) return oCreateFileW(out.c_str(), access, share, sa, disp, flags, tmpl);
            HANDLE vh = nullptr;
            if (TryOpen(name, access, disp, flags, &vh)) return vh;
        }
    }
    return oCreateFileW(name, access, share, sa, disp, flags, tmpl);
}
HANDLE WINAPI hCreateFileA(LPCSTR name, DWORD access, DWORD share, LPSECURITY_ATTRIBUTES sa, DWORD disp,
                           DWORD flags, HANDLE tmpl) {
    if (Active() && name) {
        std::wstring w = WidenA(name);
        std::wstring out;
        if (IsWrite(access, disp)) {
            if (PrepareWrite(w.c_str(), out)) return oCreateFileW(out.c_str(), access, share, sa, disp, flags, tmpl);
        } else {
            if (ResolvePhysical(w.c_str(), out)) return oCreateFileW(out.c_str(), access, share, sa, disp, flags, tmpl);
            HANDLE vh = nullptr;
            if (TryOpen(w.c_str(), access, disp, flags, &vh)) return vh;
        }
    }
    return oCreateFileA(name, access, share, sa, disp, flags, tmpl);
}
DWORD WINAPI hGetFileAttributesW(LPCWSTR name) {
    if (Active()) {
        std::wstring out;
        if (ResolvePhysical(name, out)) return oGetFileAttributesW(out.c_str());
        DWORD phys = oGetFileAttributesW(name);
        if (phys != INVALID_FILE_ATTRIBUTES) return phys;
        DWORD a = 0; uint64_t sz = 0;
        if (GetAttributes(name, &a, &sz)) return a;
    }
    return oGetFileAttributesW(name);
}
DWORD WINAPI hGetFileAttributesA(LPCSTR name) {
    if (Active() && name) {
        std::wstring w = WidenA(name);
        std::wstring out;
        if (ResolvePhysical(w.c_str(), out)) return oGetFileAttributesW(out.c_str());
        DWORD phys = oGetFileAttributesA(name);
        if (phys != INVALID_FILE_ATTRIBUTES) return phys;
        DWORD a = 0; uint64_t sz = 0;
        if (GetAttributes(w.c_str(), &a, &sz)) return a;
    }
    return oGetFileAttributesA(name);
}
BOOL WINAPI hGetFileAttributesExW(LPCWSTR name, GET_FILEEX_INFO_LEVELS lvl, LPVOID info) {
    if (Active() && lvl == GetFileExInfoStandard) {
        std::wstring out;
        if (ResolvePhysical(name, out)) return oGetFileAttributesExW(out.c_str(), lvl, info);
        if (oGetFileAttributesExW(name, lvl, info)) return TRUE;
        DWORD a = 0; uint64_t sz = 0;
        if (GetAttributes(name, &a, &sz)) {
            auto* d = static_cast<WIN32_FILE_ATTRIBUTE_DATA*>(info);
            memset(d, 0, sizeof *d);
            d->dwFileAttributes = a;
            d->nFileSizeHigh = (DWORD)(sz >> 32);
            d->nFileSizeLow = (DWORD)sz;
            return TRUE;
        }
        return FALSE;
    }
    return oGetFileAttributesExW(name, lvl, info);
}
BOOL WINAPI hGetFileAttributesExA(LPCSTR name, GET_FILEEX_INFO_LEVELS lvl, LPVOID info) {
    if (Active() && name && lvl == GetFileExInfoStandard) {
        std::wstring w = WidenA(name);
        std::wstring out;
        if (ResolvePhysical(w.c_str(), out)) return oGetFileAttributesExW(out.c_str(), lvl, info);
        if (oGetFileAttributesExA(name, lvl, info)) return TRUE;
        DWORD a = 0; uint64_t sz = 0;
        if (GetAttributes(w.c_str(), &a, &sz)) {
            auto* d = static_cast<WIN32_FILE_ATTRIBUTE_DATA*>(info);
            memset(d, 0, sizeof *d);
            d->dwFileAttributes = a;
            d->nFileSizeHigh = (DWORD)(sz >> 32);
            d->nFileSizeLow = (DWORD)sz;
            return TRUE;
        }
        return FALSE;
    }
    return oGetFileAttributesExA(name, lvl, info);
}
HANDLE WINAPI hFindFirstFileW(LPCWSTR name, LPWIN32_FIND_DATAW fd) {
    if (Active()) {
        HANDLE vh = nullptr;
        if (FindFirst(name, fd, &vh)) return vh;
    }
    return oFindFirstFileW(name, fd);
}
HANDLE WINAPI hFindFirstFileA(LPCSTR name, LPWIN32_FIND_DATAA fd) {
    if (Active() && name) {
        std::wstring w = WidenA(name);
        WIN32_FIND_DATAW wd{};
        HANDLE vh = nullptr;
        if (FindFirst(w.c_str(), &wd, &vh)) { ConvFind(wd, *fd); return vh; }
    }
    return oFindFirstFileA(name, fd);
}
BOOL WINAPI hFindNextFileW(HANDLE h, LPWIN32_FIND_DATAW fd) {
    if (IsFindHandle(h)) return FindNext(h, fd) ? TRUE : FALSE;
    return oFindNextFileW(h, fd);
}
BOOL WINAPI hFindNextFileA(HANDLE h, LPWIN32_FIND_DATAA fd) {
    if (IsFindHandle(h)) {
        WIN32_FIND_DATAW wd{};
        if (!FindNext(h, &wd)) return FALSE;
        ConvFind(wd, *fd);
        return TRUE;
    }
    return oFindNextFileA(h, fd);
}
BOOL WINAPI hFindClose(HANDLE h) {
    if (FindClose(h)) return TRUE;
    return oFindClose(h);
}
BOOL WINAPI hCloseHandle(HANDLE h) {
    if (IsFileHandle(h) || IsMapHandle(h) || IsFindHandle(h)) {
        if (Close(h)) return TRUE;
    }
    return oCloseHandle(h);
}
BOOL WINAPI hReadFile(HANDLE h, LPVOID buf, DWORD n, LPDWORD got, LPOVERLAPPED ov) {
    if (IsFileHandle(h)) {
        if (ov) LogError(L"vfs: ReadFile with OVERLAPPED on a virtual file (served synchronously)");
        DWORD g = 0;
        BOOL ok = Read(h, buf, n, &g) ? TRUE : FALSE;
        if (got) *got = g;
        return ok;
    }
    return oReadFile(h, buf, n, got, ov);
}
DWORD WINAPI hSetFilePointer(HANDLE h, LONG dist, PLONG high, DWORD method) {
    if (IsFileHandle(h)) {
        int64_t d = (int64_t)dist;
        if (high) d |= ((int64_t)*high << 32);
        int64_t np = 0;
        if (!Seek(h, d, method, &np)) return INVALID_SET_FILE_POINTER;
        if (high) *high = (LONG)((uint64_t)np >> 32);
        return (DWORD)((uint64_t)np & 0xFFFFFFFFu);
    }
    return oSetFilePointer(h, dist, high, method);
}
BOOL WINAPI hSetFilePointerEx(HANDLE h, LARGE_INTEGER dist, PLARGE_INTEGER newPos, DWORD method) {
    if (IsFileHandle(h)) {
        int64_t np = 0;
        if (!Seek(h, dist.QuadPart, method, &np)) return FALSE;
        if (newPos) newPos->QuadPart = np;
        return TRUE;
    }
    return oSetFilePointerEx(h, dist, newPos, method);
}
DWORD WINAPI hGetFileSize(HANDLE h, LPDWORD high) {
    if (IsFileHandle(h)) {
        uint64_t sz = 0;
        if (!Size(h, &sz)) return INVALID_FILE_SIZE;
        if (high) *high = (DWORD)(sz >> 32);
        return (DWORD)(sz & 0xFFFFFFFFu);
    }
    return oGetFileSize(h, high);
}
BOOL WINAPI hGetFileSizeEx(HANDLE h, PLARGE_INTEGER sz) {
    if (IsFileHandle(h)) {
        uint64_t s = 0;
        if (!Size(h, &s)) return FALSE;
        sz->QuadPart = (LONGLONG)s;
        return TRUE;
    }
    return oGetFileSizeEx(h, sz);
}
BOOL WINAPI hGetFileInformationByHandle(HANDLE h, LPBY_HANDLE_FILE_INFORMATION info) {
    if (IsFileHandle(h)) return Info(h, info) ? TRUE : FALSE;
    return oGetFileInformationByHandle(h, info);
}
HANDLE WINAPI hCreateFileMappingW(HANDLE h, LPSECURITY_ATTRIBUTES sa, DWORD prot, DWORD hi, DWORD lo, LPCWSTR name) {
    if (IsFileHandle(h)) {
        HANDLE m = nullptr;
        if (CreateMapping(h, &m)) return m;
        SetLastError(ERROR_NOT_ENOUGH_MEMORY);
        return nullptr;
    }
    return oCreateFileMappingW(h, sa, prot, hi, lo, name);
}
HANDLE WINAPI hCreateFileMappingA(HANDLE h, LPSECURITY_ATTRIBUTES sa, DWORD prot, DWORD hi, DWORD lo, LPCSTR name) {
    if (IsFileHandle(h)) {
        HANDLE m = nullptr;
        if (CreateMapping(h, &m)) return m;
        SetLastError(ERROR_NOT_ENOUGH_MEMORY);
        return nullptr;
    }
    return oCreateFileMappingA(h, sa, prot, hi, lo, name);
}
LPVOID WINAPI hMapViewOfFile(HANDLE hMap, DWORD access, DWORD hi, DWORD lo, SIZE_T bytes) {
    if (IsMapHandle(hMap)) {
        uint64_t off = ((uint64_t)hi << 32) | lo;
        void* p = nullptr;
        if (MapView(hMap, off, bytes, &p)) return p;
        SetLastError(ERROR_NOT_ENOUGH_MEMORY);
        return nullptr;
    }
    return oMapViewOfFile(hMap, access, hi, lo, bytes);
}
LPVOID WINAPI hMapViewOfFileEx(HANDLE hMap, DWORD access, DWORD hi, DWORD lo, SIZE_T bytes, LPVOID base) {
    if (IsMapHandle(hMap)) {
        uint64_t off = ((uint64_t)hi << 32) | lo;
        void* p = nullptr;
        if (MapView(hMap, off, bytes, &p)) return p;
        SetLastError(ERROR_NOT_ENOUGH_MEMORY);
        return nullptr;
    }
    return oMapViewOfFileEx(hMap, access, hi, lo, bytes, base);
}
BOOL WINAPI hUnmapViewOfFile(LPCVOID p) {
    if (UnmapView(const_cast<void*>(p))) return TRUE;
    return oUnmapViewOfFile(p);
}
BOOL WINAPI hCreateDirectoryW(LPCWSTR name, LPSECURITY_ATTRIBUTES sa) {
    if (Active()) {
        std::wstring out;
        if (CreateDirectoryRedirect(name, out)) {
            if (out.empty()) return TRUE;
            return oCreateDirectoryW(out.c_str(), sa);
        }
    }
    return oCreateDirectoryW(name, sa);
}
BOOL WINAPI hMoveFileW(LPCWSTR from, LPCWSTR to) {
    if (Active()) {
        std::wstring rf, rt;
        bool hasF = ResolvePhysical(from, rf);
        bool hasT = PrepareWrite(to, rt);
        return oMoveFileW(hasF ? rf.c_str() : from, hasT ? rt.c_str() : to);
    }
    return oMoveFileW(from, to);
}
BOOL WINAPI hMoveFileExW(LPCWSTR from, LPCWSTR to, DWORD flags) {
    if (Active()) {
        std::wstring rf, rt;
        bool hasF = ResolvePhysical(from, rf);
        bool hasT = PrepareWrite(to, rt);
        return oMoveFileExW(hasF ? rf.c_str() : from, hasT ? rt.c_str() : to, flags);
    }
    return oMoveFileExW(from, to, flags);
}
BOOL WINAPI hDeleteFileW(LPCWSTR name) {
    if (Active()) {
        std::wstring r;
        if (ResolvePhysical(name, r)) return oDeleteFileW(r.c_str());
    }
    return oDeleteFileW(name);
}
BOOL WINAPI hCreateDirectoryA(LPCSTR name, LPSECURITY_ATTRIBUTES sa) {
    if (Active() && name) {
        std::wstring w = WidenA(name);
        std::wstring out;
        if (CreateDirectoryRedirect(w.c_str(), out)) {
            if (out.empty()) return TRUE;
            return oCreateDirectoryW(out.c_str(), sa);
        }
    }
    return oCreateDirectoryA(name, sa);
}

// ---- IAT patching ----
struct IatHook { HMODULE mod; std::string dll, func; void* hook; };
std::vector<IatHook> g_hooks;
std::mutex g_hooksMx;

ULONG_PTR* FindSlot(HMODULE mod, const char* dll, const char* func) {
    auto base = reinterpret_cast<BYTE*>(mod);
    auto dos = reinterpret_cast<IMAGE_DOS_HEADER*>(base);
    auto nt = reinterpret_cast<IMAGE_NT_HEADERS*>(base + dos->e_lfanew);
    auto& dir = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!dir.VirtualAddress) return nullptr;
    HMODULE target = GetModuleHandleA(dll);
    void* real = target ? reinterpret_cast<void*>(GetProcAddress(target, func)) : nullptr;
    for (auto imp = reinterpret_cast<IMAGE_IMPORT_DESCRIPTOR*>(base + dir.VirtualAddress); imp->Name; ++imp) {
        if (_stricmp(reinterpret_cast<char*>(base + imp->Name), dll) != 0) continue;
        auto thunk = reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->FirstThunk);
        auto orig = imp->OriginalFirstThunk ? reinterpret_cast<IMAGE_THUNK_DATA*>(base + imp->OriginalFirstThunk) : nullptr;
        for (; thunk->u1.Function; ++thunk, orig = orig ? orig + 1 : nullptr) {
            bool match = false;
            if (orig && !(orig->u1.Ordinal & IMAGE_ORDINAL_FLAG)) {
                auto ibn = reinterpret_cast<IMAGE_IMPORT_BY_NAME*>(base + orig->u1.AddressOfData);
                match = strcmp(reinterpret_cast<char*>(ibn->Name), func) == 0;
            } else if (real) {
                match = reinterpret_cast<void*>(thunk->u1.Function) == real;
            }
            if (match) return reinterpret_cast<ULONG_PTR*>(&thunk->u1.Function);
        }
    }
    return nullptr;
}
bool PatchOne(HMODULE mod, const char* func, void* hook) {
    for (const char* dll : {"kernel32.dll", "KERNELBASE.dll"}) {
        if (!GetModuleHandleA(dll)) continue;
        ULONG_PTR* slot = FindSlot(mod, dll, func);
        if (!slot) continue;
        void* prev = reinterpret_cast<void*>(*slot);
        if (prev == hook) return false;
        DWORD old;
        if (!VirtualProtect(slot, sizeof(void*), PAGE_READWRITE, &old)) return false;
        *slot = reinterpret_cast<ULONG_PTR>(hook);
        VirtualProtect(slot, sizeof(void*), old, &old);
        std::lock_guard<std::mutex> lk(g_hooksMx);
        g_hooks.push_back({mod, dll, func, hook});
        return true;
    }
    return false;
}

} // namespace

void InstallHooks() {
    InitRealFns();
    std::wstring exe = Env(L"UT2004VFS_EXE");
    if (exe.empty()) return; // not launched by the repack launcher: do nothing
    std::wstring root = Env(L"UT2004VFS_ROOT");
    std::wstring mod = Env(L"UT2004VFS_MOD");
    std::wstring state = Env(L"UT2004VFS_STATE");
    std::wstring log = Env(L"UT2004VFS_LOG");
    if (!Init(root, exe, mod, state, log)) return;

    oCreateFileW = Resolve<CreateFileW_t>("CreateFileW");
    oCreateFileA = Resolve<CreateFileA_t>("CreateFileA");
    oGetFileAttributesW = Resolve<GetFileAttributesW_t>("GetFileAttributesW");
    oGetFileAttributesA = Resolve<GetFileAttributesA_t>("GetFileAttributesA");
    oGetFileAttributesExW = Resolve<GetFileAttributesExW_t>("GetFileAttributesExW");
    oGetFileAttributesExA = Resolve<GetFileAttributesExA_t>("GetFileAttributesExA");
    oFindFirstFileW = Resolve<FindFirstFileW_t>("FindFirstFileW");
    oFindFirstFileA = Resolve<FindFirstFileA_t>("FindFirstFileA");
    oFindNextFileW = Resolve<FindNextFileW_t>("FindNextFileW");
    oFindNextFileA = Resolve<FindNextFileA_t>("FindNextFileA");
    oFindClose = Resolve<FindClose_t>("FindClose");
    oReadFile = Resolve<ReadFile_t>("ReadFile");
    oSetFilePointer = Resolve<SetFilePointer_t>("SetFilePointer");
    oSetFilePointerEx = Resolve<SetFilePointerEx_t>("SetFilePointerEx");
    oGetFileSize = Resolve<GetFileSize_t>("GetFileSize");
    oGetFileSizeEx = Resolve<GetFileSizeEx_t>("GetFileSizeEx");
    oGetFileInformationByHandle = Resolve<GetFileInfoBH_t>("GetFileInformationByHandle");
    oCloseHandle = Resolve<CloseHandle_t>("CloseHandle");
    oCreateFileMappingW = Resolve<CreateFileMappingW_t>("CreateFileMappingW");
    oCreateFileMappingA = Resolve<CreateFileMappingA_t>("CreateFileMappingA");
    oMapViewOfFile = Resolve<MapViewOfFile_t>("MapViewOfFile");
    oMapViewOfFileEx = Resolve<MapViewOfFileEx_t>("MapViewOfFileEx");
    oUnmapViewOfFile = Resolve<UnmapViewOfFile_t>("UnmapViewOfFile");
    oCreateDirectoryW = Resolve<CreateDirectoryW_t>("CreateDirectoryW");
    oCreateDirectoryA = Resolve<CreateDirectoryA_t>("CreateDirectoryA");
    oMoveFileW = Resolve<MoveFileW_t>("MoveFileW");
    oMoveFileExW = Resolve<MoveFileExW_t>("MoveFileExW");
    oDeleteFileW = Resolve<DeleteFileW_t>("DeleteFileW");

    struct HookDef { const char* name; void* fn; };
    const HookDef hooks[] = {
        {"CreateFileW", (void*)hCreateFileW}, {"CreateFileA", (void*)hCreateFileA},
        {"ReadFile", (void*)hReadFile},
        {"SetFilePointer", (void*)hSetFilePointer}, {"SetFilePointerEx", (void*)hSetFilePointerEx},
        {"GetFileSize", (void*)hGetFileSize}, {"GetFileSizeEx", (void*)hGetFileSizeEx},
        {"GetFileInformationByHandle", (void*)hGetFileInformationByHandle},
        {"CloseHandle", (void*)hCloseHandle},
        {"CreateFileMappingW", (void*)hCreateFileMappingW}, {"CreateFileMappingA", (void*)hCreateFileMappingA},
        {"MapViewOfFile", (void*)hMapViewOfFile}, {"MapViewOfFileEx", (void*)hMapViewOfFileEx},
        {"UnmapViewOfFile", (void*)hUnmapViewOfFile},
        {"GetFileAttributesW", (void*)hGetFileAttributesW}, {"GetFileAttributesA", (void*)hGetFileAttributesA},
        {"GetFileAttributesExW", (void*)hGetFileAttributesExW}, {"GetFileAttributesExA", (void*)hGetFileAttributesExA},
        {"FindFirstFileW", (void*)hFindFirstFileW}, {"FindFirstFileA", (void*)hFindFirstFileA},
        {"FindNextFileW", (void*)hFindNextFileW}, {"FindNextFileA", (void*)hFindNextFileA},
        {"FindClose", (void*)hFindClose},
        {"CreateDirectoryW", (void*)hCreateDirectoryW}, {"CreateDirectoryA", (void*)hCreateDirectoryA},
        {"MoveFileW", (void*)hMoveFileW}, {"MoveFileExW", (void*)hMoveFileExW}, {"DeleteFileW", (void*)hDeleteFileW},
    };
    // Explicitly proven modules: the game exe (main) and the engine/Core modules that do package I/O.
    const wchar_t* mods[] = { nullptr, L"Core.dll", L"Engine.dll" };
    for (const wchar_t* m : mods) {
        HMODULE mod = m ? GetModuleHandleW(m) : GetModuleHandleW(nullptr);
        if (!mod) { if (m) LogError(L"vfs: module not loaded: " + std::wstring(m)); continue; }
        int n = 0;
        for (const auto& h : hooks) if (PatchOne(mod, h.name, h.fn)) ++n;
        LogError(L"vfs hooks: " + std::to_wstring(n) + L" slots in " + (m ? std::wstring(m) : std::wstring(L"main")));
    }
}

} // namespace vfs
