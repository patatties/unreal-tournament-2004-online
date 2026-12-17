// Native VFS for the UT2004 repack: serves the vanilla game files straight from the
// repack .bin parts (raw stored data) without unpacking them to disk.
// Only the small loader subset (System\*.exe, *.dll, Default.ini/DefUser.ini) is extracted
// to %TEMP%\UT2004-online by the stub; everything else is read/mapped through these hooks.
#pragma once
#include <windows.h>
#include <cstdint>
#include <string>

namespace vfs {

void InitRealFns();
void LogError(const std::wstring& msg);
bool Init(const std::wstring& gameRoot, const std::wstring& repackExe, const std::wstring& modRoot,
          const std::wstring& stateRoot, const std::wstring& logPath);
bool Active();

// Path helpers: returns true if the hook must open/list the returned physical path instead.
bool ResolvePhysical(const wchar_t* path, std::wstring& outPath);
bool PrepareWrite(const wchar_t* path, std::wstring& outPath);
bool CreateDirectoryRedirect(const wchar_t* path, std::wstring& outPath);
bool IsDirectoryVirtual(const wchar_t* path);

bool TryOpen(const wchar_t* path, DWORD access, DWORD disposition, DWORD flags, HANDLE* out);
bool GetAttributes(const wchar_t* path, DWORD* attrs, uint64_t* size);
bool IsFileHandle(HANDLE h);
bool Read(HANDLE h, void* buf, DWORD n, DWORD* got);
bool Seek(HANDLE h, int64_t dist, DWORD method, int64_t* newPos);
bool Size(HANDLE h, uint64_t* size);
bool Info(HANDLE h, BY_HANDLE_FILE_INFORMATION* info);
bool Close(HANDLE h);
bool CreateMapping(HANDLE hFile, HANDLE* outMap);
bool MapView(HANDLE hMap, uint64_t off, uint64_t bytes, void** outPtr);
bool UnmapView(void* ptr);
bool FindFirst(const wchar_t* pattern, WIN32_FIND_DATAW* out, HANDLE* outHandle);
bool FindNext(HANDLE h, WIN32_FIND_DATAW* out);
bool FindClose(HANDLE h);
bool IsFindHandle(HANDLE h);
bool IsMapHandle(HANDLE h);

void InstallHooks();

} // namespace vfs
