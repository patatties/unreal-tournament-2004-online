namespace UT2004Online;

public sealed class Options
{
    public string? GameDir, GameExe, ModDir, StateDir, VfsExe, VfsDll;
    public bool Test, Windowed, DryRun, NoUpdate, NoSteam, SteamCheck, ShowVersion, Help;
    /// <summary>+connect_lobby / --connect-lobby: de waarde zoals opgegeven (kan ongeldig of null zijn; zie <see cref="StartActions"/>).</summary>
    public string? ConnectLobby;
    public bool HasConnectLobby;
    /// <summary>--host en zijn opties, zoals opgegeven ("" = waarde ontbrak); <see cref="HostSettings"/> controleert ze.</summary>
    public bool Host, FriendsOnly;
    public string? HostMap, HostGameType, HostMaxPlayers, HostName;
    public bool HasHostOptions => FriendsOnly || HostMap != null || HostGameType != null || HostMaxPlayers != null || HostName != null;
    public List<string> PassThrough { get; } = new();

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--")
            {
                for (int j = i + 1; j < args.Length; j++) o.PassThrough.Add(args[j]);
                break;
            }
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            // Waarde die ook kan ontbreken: een volgende optie niet opeten.
            string? Value() => i + 1 < args.Length && !args[i + 1].StartsWith('-') && !args[i + 1].StartsWith('+') ? args[++i] : null;
            // Als een argument doorgegeven: "+connect_lobby 123".
            if (a.StartsWith("+connect_lobby ", StringComparison.OrdinalIgnoreCase))
            {
                o.HasConnectLobby = true;
                o.ConnectLobby = a["+connect_lobby ".Length..].Trim();
                continue;
            }
            switch (a.ToLowerInvariant())
            {
                case "--game-dir": o.GameDir = Next(); break;
                case "--game-exe": o.GameExe = Next(); break;
                case "--mod-dir": o.ModDir = Next(); break;
                case "--state-dir": o.StateDir = Next(); break; // alleen voor tests
                case "--vfs-exe": o.VfsExe = Next(); break;
                case "--vfs-dll": o.VfsDll = Next(); break;
                case "--test": o.Test = true; o.Windowed = true; break;
                case "--windowed": o.Windowed = true; break;
                case "--dry-run": o.DryRun = true; break;
                case "--no-update": o.NoUpdate = true; break;
                case "--no-steam": o.NoSteam = true; break;
                case "+connect_lobby": case "--connect-lobby": o.HasConnectLobby = true; o.ConnectLobby = Value(); break;
                case "--host": o.Host = true; break;
                case "--map": o.HostMap = Value() ?? ""; break;
                case "--gametype": o.HostGameType = Value() ?? ""; break;
                case "--max-players": o.HostMaxPlayers = Value() ?? ""; break;
                case "--name": o.HostName = Value() ?? ""; break;
                case "--friends-only": o.FriendsOnly = true; break;
                case "--steam-check": o.SteamCheck = true; break;
                case "--version": o.ShowVersion = true; break;
                case "--help": case "-h": case "-?": o.Help = true; break;
                default: o.PassThrough.Add(a); break; // onbekend: doorgeven aan de game
            }
        }
        return o;
    }
}
