using System.IO.Compression;
using System.Text.Json;

namespace UT2004Online;

public sealed record ReleaseAsset(string Name, string Url);
public sealed record ReleaseInfo(string Tag, SemVer Version, List<ReleaseAsset> Assets);

public sealed record VerifiedUpdate(ReleaseInfo Release, string Dir, string? ModZip, string? LauncherExe);

public sealed class Updater
{
    public const string Repo = "patatties/unreal-tournament-2004-online";
    public const string LauncherAsset = "UT2004Online.exe";

    private readonly HttpClient _http;
    private readonly Log _log;
    private readonly string _apiBase;
    private readonly bool _allowInsecure;
    public TimeSpan ApiTimeout { get; set; } = TimeSpan.FromSeconds(3);
    public TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromMinutes(10);

    public Updater(HttpClient http, Log log, string? apiBaseOverride = null)
    {
        _http = http; _log = log;
        _allowInsecure = !string.IsNullOrWhiteSpace(apiBaseOverride);
        _apiBase = (apiBaseOverride ?? "https://api.github.com").TrimEnd('/');
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("UT2004Online-Launcher");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static string ModZipName(SemVer v) => $"unreal-tournament-2004-online-{v}.zip";

    /// <summary>Vraagt de laatste release op. Null bij offline, 404, timeout of ongeldige data (nooit een exception).</summary>
    public async Task<ReleaseInfo?> GetLatestAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(ApiTimeout);
            using var resp = await _http.GetAsync($"{_apiBase}/repos/{Repo}/releases/latest", cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                _log.Info($"Update-check: HTTP {(int)resp.StatusCode} (geen release of niet bereikbaar), doorgaan met huidige versie.");
                return null;
            }
            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!SemVer.TryParse(tag, out var ver)) { _log.Warn($"Update-check: tag '{tag}' is geen semver."); return null; }
            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var arr))
                foreach (var a in arr.EnumerateArray())
                {
                    var n = a.GetProperty("name").GetString();
                    var u = a.GetProperty("browser_download_url").GetString();
                    if (n != null && u != null) assets.Add(new ReleaseAsset(n, u));
                }
            return new ReleaseInfo(tag, ver, assets);
        }
        catch (Exception e)
        {
            _log.Info($"Update-check overgeslagen: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    /// <summary>Downloadt de relevante assets + checksums.txt en controleert SHA-256. Null bij elke fout (update afgebroken).</summary>
    public async Task<VerifiedUpdate?> DownloadAndVerifyAsync(ReleaseInfo rel, string updateCacheRoot)
    {
        try
        {
            var dir = Path.Combine(updateCacheRoot, SafeName(rel.Tag));
            Directory.CreateDirectory(dir);
            var sums = rel.Assets.FirstOrDefault(a => a.Name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase));
            if (sums == null) { _log.Warn("Update afgebroken: geen checksums.txt in de release."); return null; }
            var sumsPath = Path.Combine(dir, "checksums.txt");
            if (!await DownloadAsync(sums.Url, sumsPath)) return null;
            var table = Checksums.Parse(File.ReadAllText(sumsPath));

            var wanted = rel.Assets.Where(a => a.Name == ModZipName(rel.Version) || a.Name == LauncherAsset).ToList();
            if (wanted.Count == 0) { _log.Info("Release bevat geen mod-pakket of launcher; niets te updaten."); return null; }

            string? zip = null, exe = null;
            foreach (var a in wanted)
            {
                var path = Path.Combine(dir, SafeName(a.Name));
                if (!await DownloadAsync(a.Url, path)) return null;
                if (!table.TryGetValue(a.Name, out var expected))
                { _log.Error($"Update afgebroken: {a.Name} staat niet in checksums.txt."); return null; }
                if (!Checksums.Verify(path, expected))
                { _log.Error($"Update afgebroken: SHA-256 van {a.Name} klopt niet."); TryDelete(path); return null; }
                _log.Info($"SHA-256 ok: {a.Name}");
                if (a.Name == LauncherAsset) exe = path; else zip = path;
            }
            return new VerifiedUpdate(rel, dir, zip, exe);
        }
        catch (Exception e)
        {
            _log.Error($"Update afgebroken: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    private async Task<bool> DownloadAsync(string url, string dest)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) { _log.Error("Ongeldige download-URL."); return false; }
        if (!_allowInsecure && u.Scheme != Uri.UriSchemeHttps) { _log.Error($"Download geweigerd (geen https): {u.Host}"); return false; }
        using var cts = new CancellationTokenSource(DownloadTimeout);
        using var resp = await _http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        if (!resp.IsSuccessStatusCode) { _log.Error($"Download mislukt ({(int)resp.StatusCode}): {Path.GetFileName(dest)}"); return false; }
        await using var fs = File.Create(dest);
        await resp.Content.CopyToAsync(fs, cts.Token);
        return true;
    }

    private static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    private static void TryDelete(string p) { try { File.Delete(p); } catch { } }

    /// <summary>Pakt een zip uit; weigert paden die buiten de doelmap vallen (zip-slip). skipPath: bestand dat niet overschreven wordt (de lopende launcher-exe; die wordt via het losse asset vervangen).</summary>
    public static void ExtractZip(string zipPath, string destDir, string? skipPath = null)
    {
        Directory.CreateDirectory(destDir);
        var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var z = ZipFile.OpenRead(zipPath);
        foreach (var e in z.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(destDir, e.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Onveilig pad in zip: {e.FullName}");
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (skipPath != null && target.Equals(Path.GetFullPath(skipPath), StringComparison.OrdinalIgnoreCase)) continue;
            ExtractEntry(e, target);
        }
    }

    /// <summary>
    /// Pakt een bestand uit. Is het doelbestand in gebruik (bv. steam_api64.dll geladen door een lopende launcher: niet te
    /// overschrijven) dan: identiek = overslaan; anders het bestaande hernoemen naar .old (mag bij een geladen dll) en het nieuwe
    /// ernaast zetten. De .old wordt bij de volgende start opgeruimd (CleanOld).
    /// </summary>
    internal static void ExtractEntry(ZipArchiveEntry e, string target)
    {
        try { e.ExtractToFile(target, true); }
        catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && File.Exists(target))
        {
            if (SameContent(e, target)) return;
            var old = target + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(target, old);
            try { e.ExtractToFile(target, false); }
            catch { File.Move(old, target, true); throw; }
        }
    }

    private static bool SameContent(ZipArchiveEntry e, string path)
    {
        try
        {
            using var s = e.Open();
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (f.Length != e.Length) return false;
            return System.Security.Cryptography.SHA256.HashData(s).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(f));
        }
        catch { return false; }
    }

    public static bool IsWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var p = Path.Combine(dir, $".w{Environment.ProcessId}.tmp");
            File.WriteAllText(p, "x"); File.Delete(p);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Hernoemt de lopende exe naar .old en zet de nieuwe op zijn plek. True bij succes.</summary>
    public static bool SwapExe(string currentExe, string newExe, Log log)
    {
        var old = currentExe + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(currentExe, old);
            try { File.Copy(newExe, currentExe, false); }
            catch { File.Move(old, currentExe, true); throw; }
            return true;
        }
        catch (Exception e) { log.Warn($"Launcher vervangen mislukt: {e.Message}"); return false; }
    }

    public static void CleanOld(string exeDir, Log log)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(exeDir, "*.old"))
                try { File.Delete(f); log.Info($"Opgeruimd: {Path.GetFileName(f)}"); } catch { }
        }
        catch { }
    }
}
