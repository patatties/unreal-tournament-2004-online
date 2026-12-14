using System.Runtime.InteropServices;

namespace UT2004Online;

/// <summary>State: Documenten\My Games\Unreal Tournament 2004\{config,saves,logs,cache}. Nooit naast de exe.</summary>
public sealed class StateDirs
{
    public const string GameTitle = "Unreal Tournament 2004";
    public string Root { get; }
    public string Config => Path.Combine(Root, "config");
    public string Saves => Path.Combine(Root, "saves");
    public string Logs => Path.Combine(Root, "logs");
    public string Cache => Path.Combine(Root, "cache");

    public StateDirs(string root) => Root = root;

    public static StateDirs ForDocuments(string documents) =>
        new(Path.Combine(documents, "My Games", GameTitle));

    public static StateDirs Resolve(string? overrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot)) return new StateDirs(Path.GetFullPath(overrideRoot));
        return ForDocuments(GetDocumentsFolder());
    }

    public void EnsureCreated()
    {
        foreach (var d in new[] { Root, Config, Saves, Logs, Cache }) Directory.CreateDirectory(d);
    }

    private static readonly Guid FolderIdDocuments = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid rfid, uint dwFlags, nint hToken, out nint ppszPath);

    public static string GetDocumentsFolder()
    {
        int hr = SHGetKnownFolderPath(FolderIdDocuments, 0, 0, out nint p);
        try
        {
            if (hr == 0 && p != 0) return Marshal.PtrToStringUni(p)!;
        }
        finally { if (p != 0) Marshal.FreeCoTaskMem(p); }
        throw new InvalidOperationException("Documenten-map niet te bepalen (SHGetKnownFolderPath mislukt).");
    }
}
