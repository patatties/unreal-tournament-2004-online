using System.Runtime.InteropServices;

namespace UT2004Online;

/// <summary>Start een proces zonder focus te stelen (SW_SHOWMINNOACTIVE) via CreateProcessW.</summary>
internal static class Native
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public nint lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public nint hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? app, char[] cmd, nint pa, nint ta, bool inherit, uint flags,
        nint env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(nint h, out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);

    public static string Quote(string a)
    {
        if (a.Length > 0 && a.IndexOfAny([' ', '\t', '"']) < 0) return a;
        return "\"" + a.Replace("\"", "\\\"") + "\"";
    }

    public static string CommandLine(string exe, IEnumerable<string> args) =>
        Quote(exe) + string.Concat(args.Select(a => " " + Quote(a)));

    public static int RunMinimizedNoActivate(string exe, IEnumerable<string> args, string cwd)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = 1 /*USESHOWWINDOW*/, wShowWindow = 7 /*SHOWMINNOACTIVE*/ };
        var cmd = (CommandLine(exe, args) + "\0").ToCharArray();
        if (!CreateProcessW(null, cmd, 0, 0, false, 0, 0, cwd, ref si, out var pi))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            WaitForSingleObject(pi.hProcess, 0xFFFFFFFF);
            GetExitCodeProcess(pi.hProcess, out var code);
            return (int)code;
        }
        finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
    }
}
