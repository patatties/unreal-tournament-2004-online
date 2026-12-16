using System.Runtime.InteropServices;

namespace UT2004Online;

/// <summary>
/// De launcher is een venster-programma (WinExe): Windows opent er nooit een console of Terminal voor.
/// Tekstuitvoer (--version, --help, --dry-run, --steam-check, --test) werkt toch:
///  - omgeleide stdout/stderr (pijp of bestand) blijft ongemoeid;
///  - anders koppelen we aan de console van het ouderproces, als die er is. Er wordt nooit een nieuwe console gemaakt.
/// </summary>
public static class ConsoleOutput
{
    private const int STD_OUTPUT_HANDLE = -11, STD_ERROR_HANDLE = -12, ATTACH_PARENT_PROCESS = -1;
    private const uint FILE_TYPE_DISK = 1, FILE_TYPE_CHAR = 2, FILE_TYPE_PIPE = 3;

    [DllImport("kernel32.dll")] private static extern nint GetStdHandle(int n);
    [DllImport("kernel32.dll")] private static extern bool SetStdHandle(int n, nint h);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(nint h);
    [DllImport("kernel32.dll")] private static extern bool GetConsoleMode(nint h, out uint mode);
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint CreateFileW(string name, uint access, uint share, nint sec, uint disposition, uint flags, nint template);

    /// <summary>Gaat de standaarduitvoer naar een pijp, bestand of NUL? (Geen console, en niet "geen uitvoer".)</summary>
    public static bool IsRedirected { get; } = Redirected(STD_OUTPUT_HANDLE);

    private static bool Redirected(int which)
    {
        var h = GetStdHandle(which);
        if (h is 0 or -1) return false;
        return GetFileType(h) switch
        {
            FILE_TYPE_DISK or FILE_TYPE_PIPE => true,
            FILE_TYPE_CHAR => !GetConsoleMode(h, out _), // NUL
            _ => false,
        };
    }

    /// <summary>Koppelt stdout/stderr aan de console van het ouderproces, behalve wat al omgeleid is. Aanroepen voor het eerste gebruik van Console.</summary>
    public static void AttachToParent()
    {
        var outH = GetStdHandle(STD_OUTPUT_HANDLE);
        var errH = GetStdHandle(STD_ERROR_HANDLE);
        bool outRedir = IsRedirected, errRedir = Redirected(STD_ERROR_HANDLE);
        if (outRedir && errRedir) return;
        if (!AttachConsole(ATTACH_PARENT_PROCESS)) return; // ouder heeft geen console (bv. TwoFly of Verkenner)
        Bind(STD_OUTPUT_HANDLE, outRedir, outH);
        Bind(STD_ERROR_HANDLE, errRedir, errH);
        // De prompt van de shell staat er al (een shell wacht niet op een venster-programma): begin op een nieuwe regel.
        if (!outRedir) Console.WriteLine();
    }

    private static void Bind(int which, bool redirected, nint original)
    {
        if (redirected) { SetStdHandle(which, original); return; }
        var con = CreateFileW("CONOUT$", 0xC0000000 /*GENERIC_READ|GENERIC_WRITE*/, 3 /*FILE_SHARE_READ|WRITE*/, 0, 3 /*OPEN_EXISTING*/, 0, 0);
        if (con is not (0 or -1)) SetStdHandle(which, con);
    }
}
