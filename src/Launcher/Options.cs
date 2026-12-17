namespace UT2004Online;

public sealed class Options
{
    public string? GameDir, GameExe, ModDir, StateDir, VfsExe, VfsDll;
    public bool Test, Windowed, DryRun, NoUpdate, NoSteam, SteamCheck, ShowVersion, Help;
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
                case "--steam-check": o.SteamCheck = true; break;
                case "--version": o.ShowVersion = true; break;
                case "--help": case "-h": case "-?": o.Help = true; break;
                default: o.PassThrough.Add(a); break; // onbekend: doorgeven aan de game
            }
        }
        return o;
    }
}
