// Virtual filesystem for the UT2004 repack: reads vanilla files straight from the raw .bin parts.
// Format (written by repack/src/Packer, read by the stub):
//   .bin part  = [BinHeader 128 bytes][index (part 0 only)][raw file data]
//   index      = "UT2KIDX2" + format + count + totalSize + entries (path, size, part, offset, sha256)
#include "vfs.h"
#include <algorithm>
#include <cstring>
#include <cwctype>
#include <mutex>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace vfs {
namespace {

constexpr uint32_t kFormat = 2;
constexpr uint32_t kMaxParts = 16;
constexpr uint32_t kBinHeaderSize = 128;

#pragma pack(push, 1)
struct BinHeader {
    char magic[8];          // "UT2KBIN2"
    uint32_t format;
    uint32_t partIndex;
    uint32_t partCount;
    uint32_t reserved0;     // keep 8-byte fields aligned
    uint64_t indexLength;   // part 0: bytes of index after this header
    uint64_t dataSize;      // raw data bytes in this part
    uint64_t dataOffset;    // file offset where data starts
    uint8_t binId[32];
    uint8_t reserved[48];
};
static_assert(sizeof(BinHeader) == kBinHeaderSize, "BinHeader size");
struct IdxHeader {
    char magic[8];          // "UT2KIDX2"
    uint32_t format;
    uint32_t count;
    uint64_t totalSize;
};
#pragma pack(pop)

struct Entry {
    std::wstring path;   // original case, relative to game root, backslashes
    std::wstring lower;
    uint64_t size = 0;
    uint32_t part = 0;
    uint64_t off = 0;    // within part data
};
struct Bin {
    HANDLE h = INVALID_HANDLE_VALUE;
    uint64_t dataOffset = 0, dataSize = 0;
};
struct VFile { const Entry* e = nullptr; uint64_t pos = 0; };
struct VMap { const Entry* e = nullptr; uint64_t size = 0; };
struct VView { void* ptr = nullptr; size_t size = 0; };
struct VFind { std::vector<WIN32_FIND_DATAW> items; size_t idx = 0; };

// Real kernel32 functions (resolved once, used internally and as hook targets).
HANDLE(WINAPI* pCreateFileW)(LPCWSTR, DWORD, DWORD, LPSECURITY_ATTRIBUTES, DWORD, DWORD, HANDLE) = nullptr;
BOOL(WINAPI* pReadFile)(HANDLE, LPVOID, DWORD, LPDWORD, LPOVERLAPPED) = nullptr;
BOOL(WINAPI* pWriteFile)(HANDLE, LPCVOID, DWORD, LPDWORD, LPOVERLAPPED) = nullptr;
BOOL(WINAPI* pSetFilePointerEx)(HANDLE, LARGE_INTEGER, PLARGE_INTEGER, DWORD) = nullptr;
BOOL(WINAPI* pCloseHandle)(HANDLE) = nullptr;
DWORD(WINAPI* pGetFileAttributesW)(LPCWSTR) = nullptr;
BOOL(WINAPI* pCreateDirectoryW)(LPCWSTR, LPSECURITY_ATTRIBUTES) = nullptr;
HANDLE(WINAPI* pFindFirstFileW)(LPCWSTR, LPWIN32_FIND_DATAW) = nullptr;
BOOL(WINAPI* pFindNextFileW)(HANDLE, LPWIN32_FIND_DATAW) = nullptr;
BOOL(WINAPI* pFindClose)(HANDLE) = nullptr;
BOOL(WINAPI* pDeleteFileW)(LPCWSTR) = nullptr;

bool g_active = false;
std::wstring g_selfPath;      // repack exe (genuine disk handle for virtual handles)
std::wstring g_root;          // game root lower, no trailing slash
size_t g_rootLen = 0;
std::wstring g_modRoot;       // mod dir (no trailing slash), original case
std::wstring g_stateWritable; // <state>\writable
std::wstring g_logPath;
std::vector<Entry> g_entries;
std::unordered_map<std::wstring, size_t> g_fileMap;
std::unordered_set<std::wstring> g_dirs;
std::vector<Bin> g_parts;
std::recursive_mutex g_mx;
std::mutex g_logMx;
bool g_inLog = false;
std::unordered_map<HANDLE, VFile> g_files;
std::unordered_map<HANDLE, VMap> g_maps;
std::unordered_map<void*, VView> g_views;
std::unordered_map<HANDLE, VFind> g_finds;
std::unordered_set<std::wstring> g_logged;
long g_opens = 0, g_misses = 0;

std::wstring Lower(std::wstring s) { for (auto& c : s) c = towlower(c); return s; }
bool StartsWithI(const std::wstring& s, const std::wstring& p) {
    return s.size() >= p.size() && _wcsnicmp(s.c_str(), p.c_str(), p.size()) == 0;
}
std::wstring StripTrail(std::wstring s) {
    while (!s.empty() && (s.back() == L'\\' || s.back() == L'/')) s.pop_back();
    return s;
}
std::wstring ParentOf(const std::wstring& p) {
    size_t i = p.find_last_of(L'\\');
    return i == std::wstring::npos ? L"" : p.substr(0, i);
}
std::wstring FullPath(const wchar_t* p) {
    if (!p || !*p) return L"";
    wchar_t buf[4096];
    DWORD n = GetFullPathNameW(p, 4096, buf, nullptr);
    if (!n || n >= 4096) return p;
    std::wstring s(buf, n);
    if (s.rfind(L"\\\\?\\", 0) == 0) s = s.substr(4);
    return StripTrail(s);
}

void LoadRealFns() {
    if (pCreateFileW) return;
    HMODULE k = GetModuleHandleW(L"kernel32.dll");
    pCreateFileW = reinterpret_cast<decltype(pCreateFileW)>(GetProcAddress(k, "CreateFileW"));
    pReadFile = reinterpret_cast<decltype(pReadFile)>(GetProcAddress(k, "ReadFile"));
    pWriteFile = reinterpret_cast<decltype(pWriteFile)>(GetProcAddress(k, "WriteFile"));
    pSetFilePointerEx = reinterpret_cast<decltype(pSetFilePointerEx)>(GetProcAddress(k, "SetFilePointerEx"));
    pCloseHandle = reinterpret_cast<decltype(pCloseHandle)>(GetProcAddress(k, "CloseHandle"));
    pGetFileAttributesW = reinterpret_cast<decltype(pGetFileAttributesW)>(GetProcAddress(k, "GetFileAttributesW"));
    pCreateDirectoryW = reinterpret_cast<decltype(pCreateDirectoryW)>(GetProcAddress(k, "CreateDirectoryW"));
    pFindFirstFileW = reinterpret_cast<decltype(pFindFirstFileW)>(GetProcAddress(k, "FindFirstFileW"));
    pFindNextFileW = reinterpret_cast<decltype(pFindNextFileW)>(GetProcAddress(k, "FindNextFileW"));
    pFindClose = reinterpret_cast<decltype(pFindClose)>(GetProcAddress(k, "FindClose"));
    pDeleteFileW = reinterpret_cast<decltype(pDeleteFileW)>(GetProcAddress(k, "DeleteFileW"));
}

void Log(const std::wstring& line) {
    if (g_logPath.empty() || g_inLog) return;
    g_inLog = true;
    std::lock_guard<std::mutex> lk(g_logMx);
    HANDLE f = pCreateFileW(g_logPath.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f != INVALID_HANDLE_VALUE) {
        int n = WideCharToMultiByte(CP_UTF8, 0, line.c_str(), (int)line.size(), nullptr, 0, nullptr, nullptr);
        std::string s((size_t)n, '\0');
        WideCharToMultiByte(CP_UTF8, 0, line.c_str(), (int)line.size(), s.data(), n, nullptr, nullptr);
        s += "\r\n";
        DWORD w = 0;
        pWriteFile(f, s.data(), (DWORD)s.size(), &w, nullptr);
        pCloseHandle(f);
    }
    g_inLog = false;
}

bool PhysExists(const std::wstring& full) {
    DWORD a = pGetFileAttributesW(full.c_str());
    return a != INVALID_FILE_ATTRIBUTES;
}
bool IsJunctionDir(const std::wstring& relLower) {
    size_t s = relLower.find(L'\\');
    std::wstring first = s == std::wstring::npos ? relLower : relLower.substr(0, s);
    return first == L"demos" || first == L"saves" || first == L"screenshots" || first == L"userlogs";
}
bool EnsureDirChain(const std::wstring& dir) {
    if (dir.empty()) return true;
    DWORD a = pGetFileAttributesW(dir.c_str());
    if (a != INVALID_FILE_ATTRIBUTES) return (a & FILE_ATTRIBUTE_DIRECTORY) != 0;
    std::wstring parent = ParentOf(dir);
    if (!parent.empty()) EnsureDirChain(parent);
    pCreateDirectoryW(dir.c_str(), nullptr);
    return true;
}
const Entry* FindEntry(const std::wstring& lowerRel) {
    auto it = g_fileMap.find(lowerRel);
    return it == g_fileMap.end() ? nullptr : &g_entries[it->second];
}
bool UnderRoot(const wchar_t* path, std::wstring& relLower, bool* dirExists, bool* fileExists) {
    std::wstring full = FullPath(path);
    if (full.empty()) return false;
    std::wstring low = Lower(full);
    if (low.size() < g_rootLen || low.compare(0, g_rootLen, g_root) != 0) return false;
    if (low.size() > g_rootLen && low[g_rootLen] != L'\\') return false;
    std::wstring rel = low.size() == g_rootLen ? L"" : low.substr(g_rootLen + 1);
    if (IsJunctionDir(rel)) return false;
    relLower = rel;
    if (fileExists) *fileExists = FindEntry(rel) != nullptr;
    if (dirExists) *dirExists = rel.empty() || g_dirs.count(rel) != 0;
    return true;
}
HANDLE MakeFakeHandle() {
    HANDLE h = pCreateFileW(g_selfPath.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                            nullptr, OPEN_EXISTING, 0, nullptr);
    return h;
}
bool RealReadAt(HANDLE h, uint64_t off, void* buf, size_t n) {
    LARGE_INTEGER li{}; li.QuadPart = (LONGLONG)off;
    if (!pSetFilePointerEx(h, li, nullptr, FILE_BEGIN)) return false;
    auto* p = static_cast<uint8_t*>(buf);
    size_t done = 0;
    while (done < n) {
        DWORD got = 0;
        if (!pReadFile(h, p + done, (DWORD)(n - done), &got, nullptr) || !got) return false;
        done += got;
    }
    return true;
}
bool RealWriteAll(HANDLE h, const void* buf, size_t n) {
    auto* p = static_cast<const uint8_t*>(buf);
    size_t done = 0;
    while (done < n) {
        DWORD w = 0;
        if (!pWriteFile(h, p + done, (DWORD)(n - done), &w, nullptr) || !w) return false;
        done += w;
    }
    return true;
}
bool ReadEntryAt(const Entry* e, uint64_t off, void* buf, size_t n) {
    if (!e || off + n > e->size) return false;
    if (e->part >= g_parts.size()) return false;
    Bin& b = g_parts[e->part];
    if (e->off + off + n > b.dataSize) return false;
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    return RealReadAt(b.h, b.dataOffset + e->off + off, buf, n);
}
bool Materialize(const Entry* e, const std::wstring& full) {
    EnsureDirChain(ParentOf(full));
    HANDLE o = pCreateFileW(full.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (o == INVALID_HANDLE_VALUE) return false;
    std::vector<uint8_t> buf(4u << 20);
    uint64_t off = 0;
    bool ok = true;
    while (off < e->size) {
        DWORD k = (DWORD)std::min<uint64_t>(e->size - off, buf.size());
        if (!ReadEntryAt(e, off, buf.data(), k) || !RealWriteAll(o, buf.data(), k)) { ok = false; break; }
        off += k;
    }
    pCloseHandle(o);
    return ok;
}
bool WildMatch(const wchar_t* pat, const wchar_t* name) {
    if (!*pat) return !*name;
    if (*pat == L'*') {
        for (const wchar_t* n = name;; ++n) if (WildMatch(pat + 1, n)) return true; else if (!*n) return false;
        return false;
    }
    if (!*name) return false;
    if (*pat == L'?' || towlower(*pat) == towlower(*name)) return WildMatch(pat + 1, name + 1);
    return false;
}
void NoteOpen(const std::wstring& rel, uint64_t size) {
    if (g_logged.size() < 500 && g_logged.insert(rel).second)
        Log(L"vfs open " + rel + L" (" + std::to_wstring(size) + L" bytes)");
}
void NoteMiss(const std::wstring& rel, bool isDir) {
    if (g_misses++ < 200 && g_logged.insert(L"M:" + rel).second)
        Log(L"vfs MISS " + rel + L" (dir=" + (isDir ? L"1" : L"0") + L")");
}

} // namespace

void InitRealFns() { LoadRealFns(); }

bool Active() { return g_active; }

bool Init(const std::wstring& gameRoot, const std::wstring& repackExe, const std::wstring& modRoot,
          const std::wstring& stateRoot, const std::wstring& logPath) {
    if (repackExe.empty() || gameRoot.empty()) return false;
    LoadRealFns();
    g_logPath = logPath;
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    g_selfPath = FullPath(repackExe.c_str());
    g_root = Lower(StripTrail(FullPath(gameRoot.c_str())));
    g_rootLen = g_root.size();
    g_modRoot = StripTrail(FullPath(modRoot.c_str()));
    g_stateWritable = stateRoot.empty() ? L"" : StripTrail(FullPath(stateRoot.c_str())) + L"\\writable";

    // repack exe must exist for genuine handles
    HANDLE exe = pCreateFileW(repackExe.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                              nullptr, OPEN_EXISTING, 0, nullptr);
    if (exe == INVALID_HANDLE_VALUE) { Log(L"vfs: cannot open repack exe " + repackExe); return false; }
    pCloseHandle(exe);

    // .bin base path: same folder, .exe -> .bin
    std::wstring exeDir = ParentOf(g_selfPath);
    std::wstring leaf = g_selfPath.substr(g_selfPath.find_last_of(L'\\') + 1);
    size_t dot = leaf.find_last_of(L'.');
    if (dot != std::wstring::npos) leaf = leaf.substr(0, dot);
    std::wstring binBase = exeDir + L"\\" + leaf + L".bin";

    HANDLE p0 = pCreateFileW(binBase.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                             nullptr, OPEN_EXISTING, FILE_FLAG_RANDOM_ACCESS, nullptr);
    if (p0 == INVALID_HANDLE_VALUE) { Log(L"vfs: cannot open " + binBase); return false; }
    BinHeader h0{};
    if (!RealReadAt(p0, 0, &h0, sizeof h0) || memcmp(h0.magic, "UT2KBIN2", 8) != 0 || h0.format != kFormat ||
        h0.partIndex != 0 || h0.partCount == 0 || h0.partCount > kMaxParts || h0.indexLength < sizeof(IdxHeader) ||
        h0.indexLength > (64u << 20)) {
        pCloseHandle(p0);
        Log(L"vfs: no compatible raw bin in " + binBase);
        return false;
    }
    std::vector<uint8_t> idx(h0.indexLength);
    if (!RealReadAt(p0, sizeof(BinHeader), idx.data(), idx.size())) { pCloseHandle(p0); Log(L"vfs: cannot read index"); return false; }
    IdxHeader ih{};
    memcpy(&ih, idx.data(), sizeof ih);
    if (memcmp(ih.magic, "UT2KIDX2", 8) != 0 || ih.format != kFormat) { pCloseHandle(p0); Log(L"vfs: bad index magic/format"); return false; }
    size_t o = sizeof(IdxHeader);
    if (ih.count == 0 || ih.count > 100000) { pCloseHandle(p0); Log(L"vfs: bad index count"); return false; }
    g_entries.clear();
    g_entries.reserve(ih.count);
    for (uint32_t i = 0; i < ih.count; ++i) {
        if (o + 2 > idx.size()) { pCloseHandle(p0); Log(L"vfs: index truncated"); return false; }
        uint16_t plen = 0;
        memcpy(&plen, idx.data() + o, 2); o += 2;
        if (o + plen + 8 + 4 + 8 + 32 > idx.size()) { pCloseHandle(p0); Log(L"vfs: index truncated 2"); return false; }
        std::string utf8(reinterpret_cast<const char*>(idx.data() + o), plen); o += plen;
        Entry e;
        int wn = MultiByteToWideChar(CP_UTF8, 0, utf8.data(), (int)utf8.size(), nullptr, 0);
        e.path.resize(wn);
        MultiByteToWideChar(CP_UTF8, 0, utf8.data(), (int)utf8.size(), e.path.data(), wn);
        for (auto& c : e.path) if (c == L'/') c = L'\\';
        memcpy(&e.size, idx.data() + o, 8); o += 8;
        memcpy(&e.part, idx.data() + o, 4); o += 4;
        memcpy(&e.off, idx.data() + o, 8); o += 8;
        o += 32; // sha256 (verified by the stub at build/start)
        if (e.part >= h0.partCount) { pCloseHandle(p0); Log(L"vfs: entry with bad part"); return false; }
        e.lower = Lower(e.path);
        g_entries.push_back(std::move(e));
    }
    g_entries.shrink_to_fit();

    // open all parts and validate headers
    g_parts.clear();
    for (uint32_t i = 0; i < h0.partCount; ++i) {
        wchar_t suf[16] = L"";
        if (i) swprintf_s(suf, L".%03u", i);
        std::wstring p = binBase + suf;
        HANDLE h = i == 0 ? p0 : pCreateFileW(p.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                              nullptr, OPEN_EXISTING, FILE_FLAG_RANDOM_ACCESS, nullptr);
        if (h == INVALID_HANDLE_VALUE) { Log(L"vfs: missing " + p); return false; }
        LARGE_INTEGER sz{};
        GetFileSizeEx(h, &sz);
        BinHeader bh{};
        bool ok = RealReadAt(h, 0, &bh, sizeof bh) && memcmp(bh.magic, "UT2KBIN2", 8) == 0 && bh.format == kFormat &&
                  bh.partIndex == i && bh.partCount == h0.partCount && memcmp(bh.binId, h0.binId, 32) == 0 &&
                  bh.dataOffset >= kBinHeaderSize && (uint64_t)sz.QuadPart >= bh.dataOffset &&
                  bh.dataSize == (uint64_t)sz.QuadPart - bh.dataOffset;
        if (ok && i == 0 && (bh.dataOffset != kBinHeaderSize + h0.indexLength || bh.indexLength != h0.indexLength)) ok = false;
        if (i > 0 && bh.indexLength != 0) ok = false;
        if (!ok) { pCloseHandle(h); Log(L"vfs: part does not match: " + p); return false; }
        g_parts.push_back(Bin{h, bh.dataOffset, bh.dataSize});
    }

    // lookup structures
    g_fileMap.clear();
    g_dirs.clear();
    g_dirs.insert(L"");
    for (size_t i = 0; i < g_entries.size(); ++i) {
        Entry& e = g_entries[i];
        g_fileMap[e.lower] = i;
        std::wstring cur;
        size_t pos = 0;
        while (true) {
            size_t bs = e.path.find(L'\\', pos);
            if (bs == std::wstring::npos) break;
            if (!cur.empty()) cur += L'\\';
            cur += e.path.substr(pos, bs - pos);
            g_dirs.insert(Lower(cur));
            pos = bs + 1;
        }
    }
    g_files.clear(); g_maps.clear(); g_views.clear(); g_finds.clear(); g_logged.clear();
    g_opens = 0; g_misses = 0;
    g_active = true;
    Log(L"vfs active: root " + g_root + L", " + std::to_wstring(g_entries.size()) + L" files, " +
        std::to_wstring(h0.partCount) + L" parts, exe " + g_selfPath + L", mod " + g_modRoot + L", state " + g_stateWritable);
    return true;
}

bool ResolvePhysical(const wchar_t* path, std::wstring& outPath) {
    if (!g_active) return false;
    std::wstring rel; bool d = false, f = false;
    if (!UnderRoot(path, rel, &d, &f) || rel.empty()) return false;
    std::wstring full = FullPath(path);
    if (PhysExists(full)) return false; // extracted loader file wins
    if (!g_stateWritable.empty()) {
        std::wstring sw = g_stateWritable + L"\\" + rel;
        if (PhysExists(sw)) { outPath = sw; return true; }
    }
    if (!g_modRoot.empty()) {
        std::wstring mp = g_modRoot + L"\\" + rel;
        if (PhysExists(mp)) { outPath = mp; return true; }
    }
    return false;
}

bool PrepareWrite(const wchar_t* path, std::wstring& outPath) {
    if (!g_active) return false;
    std::wstring rel; bool d = false, f = false;
    if (!UnderRoot(path, rel, &d, &f) || rel.empty()) return false;
    std::wstring full = FullPath(path);
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    if (PhysExists(full)) return false; // junction target or extracted loader file
    if (g_stateWritable.empty()) return false;
    std::wstring target = g_stateWritable + L"\\" + rel;
    if (!PhysExists(target)) {
        std::wstring modPath = g_modRoot.empty() ? L"" : g_modRoot + L"\\" + rel;
        if (!modPath.empty() && PhysExists(modPath)) {
            EnsureDirChain(ParentOf(target));
            CopyFileW(modPath.c_str(), target.c_str(), FALSE);
        } else if (const Entry* e = FindEntry(rel)) {
            if (!Materialize(e, target)) { Log(L"vfs: materialize failed " + rel); return false; }
            Log(L"vfs materialized for write: " + rel + L" (" + std::to_wstring(e->size) + L" bytes)");
        }
    }
    EnsureDirChain(ParentOf(target));
    outPath = target;
    if (g_logged.size() < 500 && g_logged.insert(L"W:" + rel).second) Log(L"vfs write -> " + rel);
    return true;
}

bool CreateDirectoryRedirect(const wchar_t* path, std::wstring& outPath) {
    if (!g_active) return false;
    std::wstring rel; bool d = false, f = false;
    if (!UnderRoot(path, rel, &d, &f)) return false;
    std::wstring full = FullPath(path);
    if (PhysExists(full)) return false; // junction or extracted dir
    if (d) return true;                 // virtual directory already exists: report success (outPath empty)
    if (g_stateWritable.empty()) return false;
    outPath = g_stateWritable + L"\\" + rel;
    EnsureDirChain(outPath);
    return true;
}

bool IsDirectoryVirtual(const wchar_t* path) {
    if (!g_active) return false;
    std::wstring rel; bool d = false, f = false;
    if (!UnderRoot(path, rel, &d, &f)) return false;
    return d;
}

bool TryOpen(const wchar_t* path, DWORD access, DWORD disposition, DWORD flags, HANDLE* out) {
    if (!g_active) return false;
    std::wstring rel; bool isDir = false, isFile = false;
    if (!UnderRoot(path, rel, &isDir, &isFile)) return false;
    if (PhysExists(FullPath(path))) return false;
    const Entry* e = isFile ? FindEntry(rel) : nullptr;
    bool write = (access & (GENERIC_WRITE | FILE_WRITE_DATA | GENERIC_ALL)) || disposition == CREATE_ALWAYS ||
                 disposition == CREATE_NEW || disposition == TRUNCATE_EXISTING || disposition == OPEN_ALWAYS;
    if (!e) {
        if (!write) NoteMiss(rel, isDir);
        return false;
    }
    if (write) return false;
    if (disposition != OPEN_EXISTING && disposition != OPEN_ALWAYS) return false;
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    HANDLE h = MakeFakeHandle();
    if (h == INVALID_HANDLE_VALUE) return false;
    g_files[h] = VFile{e, 0};
    NoteOpen(rel, e->size);
    if (++g_opens % 200 == 0) Log(L"vfs: " + std::to_wstring(g_opens) + L" virtual opens");
    *out = h;
    return true;
}

bool GetAttributes(const wchar_t* path, DWORD* attrs, uint64_t* size) {
    if (!g_active) return false;
    std::wstring rel; bool isDir = false, isFile = false;
    if (!UnderRoot(path, rel, &isDir, &isFile)) return false;
    if (isFile) {
        const Entry* e = FindEntry(rel);
        if (!e) return false;
        if (attrs) *attrs = FILE_ATTRIBUTE_NORMAL | FILE_ATTRIBUTE_ARCHIVE;
        if (size) *size = e->size;
        return true;
    }
    if (isDir) {
        if (attrs) *attrs = FILE_ATTRIBUTE_DIRECTORY;
        if (size) *size = 0;
        return true;
    }
    return false;
}

bool IsFileHandle(HANDLE h) {
    if (!g_active) return false;
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    return g_files.count(h) != 0;
}
bool Read(HANDLE h, void* buf, DWORD n, DWORD* got) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_files.find(h);
    if (it == g_files.end()) return false;
    VFile& f = it->second;
    uint64_t avail = f.pos < f.e->size ? f.e->size - f.pos : 0;
    DWORD k = (DWORD)std::min<uint64_t>(n, avail);
    bool ok = k == 0 || ReadEntryAt(f.e, f.pos, buf, k);
    if (ok) f.pos += k;
    if (got) *got = ok ? k : 0;
    if (!ok) SetLastError(ERROR_READ_FAULT);
    return ok;
}
bool Seek(HANDLE h, int64_t dist, DWORD method, int64_t* newPos) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_files.find(h);
    if (it == g_files.end()) return false;
    VFile& f = it->second;
    int64_t base = method == FILE_BEGIN ? 0 : method == FILE_CURRENT ? (int64_t)f.pos : (int64_t)f.e->size;
    int64_t np = base + dist;
    if (np < 0) { SetLastError(ERROR_NEGATIVE_SEEK); return false; }
    f.pos = (uint64_t)np;
    if (newPos) *newPos = np;
    return true;
}
bool Size(HANDLE h, uint64_t* size) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_files.find(h);
    if (it == g_files.end()) return false;
    *size = it->second.e->size;
    return true;
}
bool Info(HANDLE h, BY_HANDLE_FILE_INFORMATION* info) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_files.find(h);
    if (it == g_files.end()) return false;
    memset(info, 0, sizeof *info);
    info->dwFileAttributes = FILE_ATTRIBUTE_NORMAL | FILE_ATTRIBUTE_ARCHIVE;
    info->nFileSizeHigh = (DWORD)(it->second.e->size >> 32);
    info->nFileSizeLow = (DWORD)(it->second.e->size);
    info->nNumberOfLinks = 1;
    info->nFileIndexHigh = 0x5554;
    info->nFileIndexLow = (DWORD)(uintptr_t)it->second.e;
    return true;
}
bool Close(HANDLE h) {
    if (!g_active) return false;
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    if (g_files.erase(h)) { pCloseHandle(h); return true; }
    if (g_finds.erase(h)) { pCloseHandle(h); return true; }
    if (g_maps.erase(h)) { pCloseHandle(h); return true; }
    return false;
}
bool CreateMapping(HANDLE hFile, HANDLE* outMap) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_files.find(hFile);
    if (it == g_files.end()) return false;
    HANDLE m = MakeFakeHandle();
    if (m == INVALID_HANDLE_VALUE) return false;
    g_maps[m] = VMap{it->second.e, it->second.e->size};
    *outMap = m;
    return true;
}
bool MapView(HANDLE hMap, uint64_t off, uint64_t bytes, void** outPtr) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_maps.find(hMap);
    if (it == g_maps.end()) return false;
    VMap& m = it->second;
    if (off > m.size) return false;
    uint64_t avail = m.size - off;
    uint64_t n = (bytes == 0 || bytes > avail) ? avail : bytes;
    void* p = VirtualAlloc(nullptr, (size_t)(n ? n : 1), MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
    if (!p) { Log(L"vfs: VirtualAlloc failed"); return false; }
    if (n && !ReadEntryAt(m.e, off, p, (size_t)n)) { VirtualFree(p, 0, MEM_RELEASE); return false; }
    g_views[p] = VView{p, (size_t)n};
    *outPtr = p;
    return true;
}
bool UnmapView(void* ptr) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_views.find(ptr);
    if (it == g_views.end()) return false;
    VirtualFree(it->second.ptr, 0, MEM_RELEASE);
    g_views.erase(it);
    return true;
}

bool FindFirst(const wchar_t* pattern, WIN32_FIND_DATAW* out, HANDLE* outHandle) {
    if (!g_active) return false;
    std::wstring full = FullPath(pattern);
    size_t sl = full.find_last_of(L'\\');
    if (sl == std::wstring::npos) return false;
    std::wstring dirFull = full.substr(0, sl);
    std::wstring pat = full.substr(sl + 1);
    std::wstring relDir; bool d = false, f = false;
    if (!UnderRoot(dirFull.c_str(), relDir, &d, &f)) return false;
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    bool virtDir = relDir.empty() || g_dirs.count(relDir) != 0;
    bool physDir = PhysExists(dirFull) && (pGetFileAttributesW(dirFull.c_str()) & FILE_ATTRIBUTE_DIRECTORY);
    std::wstring stateDir = g_stateWritable.empty() ? L"" : g_stateWritable + (relDir.empty() ? L"" : L"\\" + relDir);
    bool stateDirExists = !stateDir.empty() && PhysExists(stateDir);
    std::wstring modDir = g_modRoot.empty() ? L"" : g_modRoot + (relDir.empty() ? L"" : L"\\" + relDir);
    bool modDirExists = !modDir.empty() && PhysExists(modDir);
    if (!virtDir && !stateDirExists && !modDirExists) return false; // let the real filesystem handle it

    std::vector<WIN32_FIND_DATAW> items;
    std::unordered_map<std::wstring, size_t> index;
    auto add = [&](const WIN32_FIND_DATAW& fd, bool replace) {
        std::wstring key = Lower(fd.cFileName);
        auto it = index.find(key);
        if (it != index.end()) { if (replace) items[it->second] = fd; return; }
        index[key] = items.size();
        items.push_back(fd);
    };
    auto listReal = [&](const std::wstring& dir, bool replace) {
        if (dir.empty()) return;
        WIN32_FIND_DATAW fd{};
        HANDLE h = pFindFirstFileW((dir + L"\\" + pat).c_str(), &fd);
        if (h == INVALID_HANDLE_VALUE) return;
        do { add(fd, replace); } while (pFindNextFileW(h, &fd));
        pFindClose(h);
    };
    // 1. physical directory (extracted loader files or the temp root itself)
    if (physDir) listReal(dirFull, false);
    // 2. virtual dirs + files (vanilla)
    if (virtDir) {
        std::wstring prefix = relDir.empty() ? L"" : relDir + L"\\";
        for (const auto& d2 : g_dirs) {
            if (d2.empty() || d2.size() <= prefix.size() || !StartsWithI(d2, prefix)) continue;
            std::wstring rest = d2.substr(prefix.size());
            if (rest.find(L'\\') != std::wstring::npos) continue;
            if (!WildMatch(pat.c_str(), rest.c_str())) continue;
            WIN32_FIND_DATAW fd{};
            fd.dwFileAttributes = FILE_ATTRIBUTE_DIRECTORY;
            wcsncpy_s(fd.cFileName, rest.c_str(), _TRUNCATE);
            add(fd, false);
        }
        for (size_t i = 0; i < g_entries.size(); ++i) {
            const Entry& e = g_entries[i];
            if (e.lower.size() <= prefix.size() || !StartsWithI(e.lower, prefix)) continue;
            std::wstring rest = e.lower.substr(prefix.size());
            if (rest.find(L'\\') != std::wstring::npos) continue;
            if (!WildMatch(pat.c_str(), rest.c_str())) continue;
            std::wstring name = e.path.substr(e.path.find_last_of(L'\\') + 1);
            WIN32_FIND_DATAW fd{};
            fd.dwFileAttributes = FILE_ATTRIBUTE_NORMAL | FILE_ATTRIBUTE_ARCHIVE;
            fd.nFileSizeHigh = (DWORD)(e.size >> 32);
            fd.nFileSizeLow = (DWORD)e.size;
            wcsncpy_s(fd.cFileName, name.c_str(), _TRUNCATE);
            add(fd, false);
        }
    }
    // 3. state writable overlay wins, then mod files (mod before vanilla)
    if (stateDirExists) listReal(stateDir, true);
    if (modDirExists) listReal(modDir, true);
    if (items.empty()) { SetLastError(ERROR_FILE_NOT_FOUND); return false; }
    HANDLE h = MakeFakeHandle();
    if (h == INVALID_HANDLE_VALUE) return false;
    VFind vf;
    vf.items = std::move(items);
    vf.idx = 0;
    *out = vf.items[0];
    g_finds[h] = std::move(vf);
    *outHandle = h;
    return true;
}
bool FindNext(HANDLE h, WIN32_FIND_DATAW* out) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_finds.find(h);
    if (it == g_finds.end()) return false;
    if (++it->second.idx >= it->second.items.size()) { SetLastError(ERROR_NO_MORE_FILES); return false; }
    *out = it->second.items[it->second.idx];
    return true;
}
bool IsMapHandle(HANDLE h) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    return g_maps.count(h) != 0;
}
bool IsFindHandle(HANDLE h) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    return g_finds.count(h) != 0;
}
bool FindClose(HANDLE h) {
    std::lock_guard<std::recursive_mutex> lk(g_mx);
    auto it = g_finds.find(h);
    if (it == g_finds.end()) return false;
    pCloseHandle(h);
    g_finds.erase(it);
    return true;
}

void LogError(const std::wstring& msg) {
    if (g_logPath.empty()) return;
    Log(msg);
}

} // namespace vfs
