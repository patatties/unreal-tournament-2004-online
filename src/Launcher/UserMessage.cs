using System.Runtime.InteropServices;

namespace UT2004Online;

/// <summary>
/// Het enige pad voor meldingvensters. Elke melding komt ook in het log. Geen venster bij --test, --dry-run, omgeleide uitvoer of
/// <c>UT2004ONLINE_NO_DIALOGS=1</c>; unit-tests vangen meldingen op via <see cref="Sink"/>.
/// </summary>
public static class UserMessage
{
    /// <summary>Geen vensters tonen (alleen loggen).</summary>
    public static bool Quiet { get; set; }

    /// <summary>Tests: krijgt elke melding in plaats van een venster.</summary>
    public static Action<string>? Sink { get; set; }

    public const string Title = "Unreal Tournament 2004 Online";

    /// <summary>Na zoveel seconden sluit een melding waarna de game gewoon start vanzelf, zodat het starten nooit blijft hangen.</summary>
    public const int AutoCloseSeconds = 30;

    public static bool ShouldBeQuiet(Options o, bool outputRedirected, string? noDialogs) =>
        o.Test || o.DryRun || outputRedirected || noDialogs == "1";

    /// <summary>De launcher stopt hierna.</summary>
    public static void Fatal(Log log, string text) { log.Error("Melding: " + OneLine(text)); Show(text, 0x10 /*MB_ICONERROR*/, 0); }

    /// <summary>De game start hierna gewoon; de melding sluit vanzelf na <see cref="AutoCloseSeconds"/>.</summary>
    public static void Notice(Log log, string text) { log.Warn("Melding: " + OneLine(text)); Show(text, 0x30 /*MB_ICONWARNING*/, AutoCloseSeconds * 1000); }

    private static string OneLine(string s) => string.Join(" ", s.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private static void Show(string text, uint icon, uint timeoutMs)
    {
        if (Sink is { } sink) { sink(text); return; }
        if (Quiet) return;
        const uint MB_SETFOREGROUND = 0x10000;
        try
        {
            if (timeoutMs == 0) { MessageBoxW(0, text, Title, icon | MB_SETFOREGROUND); return; }
            // Niet gedocumenteerd, wel al sinds XP in user32; ontbreekt hij ooit, dan een gewoon venster.
            try { MessageBoxTimeoutW(0, text, Title, icon | MB_SETFOREGROUND, 0, timeoutMs); }
            catch (EntryPointNotFoundException) { MessageBoxW(0, text, Title, icon | MB_SETFOREGROUND); }
        }
        catch { /* een melding mag het starten nooit breken */ }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxTimeoutW(nint owner, string text, string caption, uint type, ushort lang, uint ms);
}
