using System.Runtime.InteropServices;
using System.Text;

namespace UT2004Online;

/// <summary>Win32-hulpjes: proces starten (evt. zonder focus te stelen), korte paden, native resolutie.</summary>
public static class Native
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
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(string longPath, char[] shortPath, uint len);

    /// <summary>
    /// Quoting zoals UT2004 (3374) het verwacht. De game bouwt zijn commandoregel opnieuw op uit argv en zet een
    /// argument met spaties in zijn geheel tussen aanhalingstekens; zijn parser leest daarna "-ini=C:\My" (tot de spatie).
    /// Daarom voor "-sleutel=waarde met spaties": argv-element -sleutel="waarde", op de commandoregel "-sleutel=\"waarde\"".
    /// Getest: werkt voor -ini=. Niet voor -userini= en -abslog= (die lezen geen aanhalingstekens);
    /// gebruik daarvoor korte 8.3-paden (<see cref="ShortPath"/>).
    /// </summary>
    public static string Quote(string a)
    {
        if (a.Length > 0 && a.IndexOfAny([' ', '\t', '"']) < 0) return a;
        int eq = a.IndexOf('=');
        if (a.StartsWith('-') && eq > 1 && a.IndexOfAny([' ', '\t'], 0, eq) < 0 && !a.Contains('"'))
            return "\"" + a[..(eq + 1)] + "\\\"" + a[(eq + 1)..] + "\\\"\"";
        return "\"" + a.Replace("\"", "\\\"") + "\"";
    }

    public static string CommandLine(string exe, IEnumerable<string> args) =>
        "\"" + exe + "\"" + string.Concat(args.Select(a => " " + Quote(a)));

    /// <summary>
    /// Korte (8.3) vorm van een pad zonder spaties. Het bestand zelf mag nog niet bestaan: dan wordt de map verkort
    /// en de bestandsnaam erachter gezet. Lukt het niet (8.3 uit op dit volume), dan het originele pad.
    /// </summary>
    public static string ShortPath(string path)
    {
        if (path.IndexOf(' ') < 0) return path;
        string? dir = File.Exists(path) || Directory.Exists(path) ? null : Path.GetDirectoryName(path);
        var target = dir ?? path;
        var buf = new char[1024];
        uint n = GetShortPathNameW(target, buf, (uint)buf.Length);
        if (n == 0 || n >= buf.Length) return path;
        var s = new string(buf, 0, (int)n);
        return dir == null ? s : Path.Combine(s, Path.GetFileName(path));
    }

    /// <summary>Voegt HighDpiAware toe aan een bestaande __COMPAT_LAYER-waarde (niet overschrijven, niet dubbel).</summary>
    public static string AppendCompatLayer(string? existing, string flag = "HighDpiAware")
    {
        if (string.IsNullOrWhiteSpace(existing)) return flag;
        var parts = existing.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Contains(flag, StringComparer.OrdinalIgnoreCase) ? existing.Trim() : existing.Trim() + " " + flag;
    }

    public const short SW_SHOWMINNOACTIVE = 7;

    /// <summary>Start de game met precies deze commandoregel (zie <see cref="Quote"/>) en wacht tot hij stopt.</summary>
    public static int Run(string exe, IEnumerable<string> args, string cwd, short? showWindow)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        if (showWindow is { } sw) { si.dwFlags = 1 /*STARTF_USESHOWWINDOW*/; si.wShowWindow = sw; }
        var cmd = (CommandLine(exe, args) + "\0").ToCharArray();
        if (!CreateProcessW(exe, cmd, 0, 0, false, 0, 0, cwd, ref si, out var pi))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            WaitForSingleObject(pi.hProcess, 0xFFFFFFFF);
            GetExitCodeProcess(pi.hProcess, out var code);
            return (int)code;
        }
        finally { CloseHandle(pi.hThread); CloseHandle(pi.hProcess); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string cls, string? title);

    /// <summary>
    /// Draait er al een UT2004-venster? Dan stuurt een tweede UT2004.exe zijn opdrachtregel daarheen (WM_COPYDATA) en stopt meteen.
    /// Zelfde zoekgebied als de game: het eigen bureaublad.
    /// </summary>
    public static bool IsGameWindowOpen() => FindWindowW("UT2004UnrealWWindowsViewportWindow", null) != 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? device, int mode, ref DEVMODE dm);

    /// <summary>Huidige resolutie van het primaire beeldscherm in echte pixels (los van DPI-schaling).</summary>
    public static (int W, int H)? PrimaryDisplayResolution()
    {
        try
        {
            var dm = new DEVMODE { dmDeviceName = "", dmFormName = "", dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettingsW(null, -1 /*ENUM_CURRENT_SETTINGS*/, ref dm) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                return (dm.dmPelsWidth, dm.dmPelsHeight);
        }
        catch { }
        return null;
    }
}
