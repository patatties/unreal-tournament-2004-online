// ut2004vfs.dll: injected into the UT2004 game process by UT2004Online.exe.
// Initialises the VFS from the environment (UT2004VFS_EXE/ROOT/MOD/STATE/LOG) and
// installs IAT hooks before the game's main thread resumes.
#include "vfs.h"

BOOL APIENTRY DllMain(HMODULE mod, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(mod);
        vfs::InstallHooks();
    }
    return TRUE;
}
