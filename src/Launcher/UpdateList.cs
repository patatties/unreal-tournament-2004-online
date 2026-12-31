using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UpdateSource;

/// <summary>
/// Updates from the signed update list first, GitHub second; used by the launcher and by the starter of the repack (same file in both repos).
/// The rules, the format, the file names in the cache and the test variables are those of updatelist.h of Call of Duty 2 (cod2-online), in C#:
///   "updates 1 &lt;128 hex&gt;\n" + JSON   signature: ECDSA P-256 (r and s) over the SHA-256 of everything after the first line
///   files: &lt;base&gt;r/&lt;repo&gt;/&lt;version&gt;/&lt;name&gt;, checked for size and SHA-256
/// Not an answer: a wrong signature, a lower serial than the last list, half a file. A wrong file comes from GitHub instead and has to be the
/// same file there. When the list was compared with GitHub more than a day ago, GitHub is asked too, once a day.
/// </summary>
internal static class UpdateList
{
    private const string Address = "https://pub-6d88bf66a8a74ce9a05b48099553c365.r2.dev/";
    private const string PublicKey = "32a3d645d74101cfa100f4fd55c67a3ca9a30290baceace904590ab5bd858453922c042fdbd487bb6a402ba1cffed54eb8225924af4520872d1f02051fe3d412";
    private const string Repo = "unreal-tournament-2004-online";
    private const string Downloads = "https://github.com/patatties/unreal-tournament-2004-online/releases/download/";
    private const long Day = 24 * 3600;

    private sealed record Listed(string Version, string Name, string Sha, long Size);
    private static bool _tried;
    private static JsonElement? _repo;
    private static string _base = "";
    private static readonly Dictionary<string, Listed> _files = new();   // by address at GitHub

    private static string Env(string n) => Environment.GetEnvironmentVariable(n) ?? "";
    private static bool Local(string u) => u.StartsWith("http://127.0.0.1:", StringComparison.Ordinal);
    /// <summary>Tests: a list at http://127.0.0.1:&lt;port&gt;/.../ with the key in COD2O_TEST_UPDATES_KEY.</summary>
#if UPDATE_LIST_TESTS
    public static string TestAddress { get { var t = Env("COD2O_TEST_UPDATES"); return Local(t) && t.EndsWith('/') ? t : ""; } }
#else
    public static string TestAddress => "";
#endif

    /// <summary>The latest release in the form of GitHub's API, or null. testFeed: api is a test address, so without a test list there is no list.</summary>
    public static async Task<string?> LatestAsync(HttpClient http, string cache, string api, bool testFeed, Action<string> log)
    {
        async Task<string?> GitHub()
        {
            var a = await UpdateNet.GetAsync(http, api, 1 << 20, UpdateNet.Question);
            if (a.Ok) return Encoding.UTF8.GetString(a.Body);
            log($"GitHub: {a.Why}");
            return null;
        }
        if (testFeed && TestAddress == "") return await GitHub();
        string? mine = null;
        try { if (await LoadAsync(http, cache, log)) mine = Make(); }
        catch (Exception e) { log($"the list is not used: {e.GetType().Name}"); }
        if (mine == null) return await GitHub();

        // updates-github.txt: "<time> <newest version>" of the last look at GitHub
        var latest = Str(_repo!.Value, "latest");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), chk = Time(Str(_repo.Value, "checked"));
        var notePath = Path.Combine(cache, "updates-github.txt");
        var note = (Read(notePath) is { } b ? Encoding.UTF8.GetString(b) : "").Split(' ', 2);
        long at = long.TryParse(note[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= now ? n : 0;
        bool counts = at > chk && note.Length == 2 && note[1] != "" && note[1] != latest;
        if (counts || now - Math.Max(at, chk) > Day)
        {
            var g = await GitHub();
            var ver = g == null ? "" : TagVersion(g);
            if (ver != "")
            {
                Write(notePath, Encoding.UTF8.GetBytes($"{now} {ver}"));
                if (ver != latest) { log($"GitHub has {ver}, the list {latest}: GitHub counts"); return g; }
            }
        }
        return mine;
    }

    /// <summary>A file by its address at GitHub: from the address of the list when it is on it, else (or when that one is not right) from GitHub. Null: no.</summary>
    public static async Task<byte[]?> FileAsync(HttpClient http, string url, long max, bool question, Action<string> log)
    {
        int budget = question ? UpdateNet.Question : UpdateNet.Download;
        UpdateNet.Answer a;
        if (!_files.TryGetValue(url, out var f))
        {
            a = await UpdateNet.GetAsync(http, url, max, budget);
            if (!a.Ok) log($"download: {a.Why}");
            return a.Ok ? a.Body : null;
        }
        bool Right(UpdateNet.Answer x) => x.Ok && x.Body.LongLength == f.Size && Convert.ToHexStringLower(SHA256.HashData(x.Body)) == f.Sha;
        if (f.Size > max) return null;
        a = await UpdateNet.GetAsync(http, $"{_base}r/{Repo}/{f.Version}/{f.Name}", f.Size + 1, budget);
        if (Right(a)) { log($"{f.Name} {f.Version} from the list's address, SHA-256 is right"); return a.Body; }
        log($"{f.Name} {f.Version} is not right there ({(a.Ok ? $"{a.Body.Length} of {f.Size} bytes" : a.Why)}), GitHub is next");
        a = await UpdateNet.GetAsync(http, TestAddress != "" ? Env("COD2O_TEST_UPDATES_GITHUB") + f.Name : url, f.Size + 1, budget);
        if (Right(a)) return a.Body;
        log($"{f.Name} {f.Version} is not right at GitHub either ({(a.Ok ? $"{a.Body.Length} of {f.Size} bytes" : a.Why)})");
        return null;
    }

    private static async Task<bool> LoadAsync(HttpClient http, string cache, Action<string> log)
    {
        if (_tried) return _repo != null;
        _tried = true;
        string key = TestAddress == "" ? PublicKey : Env("COD2O_TEST_UPDATES_KEY"), first = TestAddress == "" ? Address : TestAddress, path = Path.Combine(cache, "updates-list.json");
        string BaseOf(JsonElement l) { var b = Str(l, "base"); return (b.StartsWith("https://", StringComparison.Ordinal) || (Local(b) && Local(first))) && b.EndsWith('/') && b.Length < 200 ? b : first; }
        JsonElement? old = Read(path) is { } raw ? Open(raw, key, out _) : null, now = null;
        if (old != null && (DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds is >= 0 and < 60) now = old;
        else
            foreach (var at in new[] { old is { } o ? BaseOf(o) : first, first }.Distinct())
            {
                var a = await UpdateNet.GetAsync(http, at + "list.json", 4 << 20, UpdateNet.Question);
                if (!a.Ok) { log($"no list ({a.Why})"); continue; }
                if (Open(a.Body, key, out var why) is not { } j) { log($"the list is not used: {why}"); continue; }
                if (old is { } last && Serial(j) < Serial(last)) { log($"the list is not used: serial {Serial(j)} is older than {Serial(last)}"); continue; }
                now = j;
                Write(path, a.Body);
                break;
            }
        if (now is not { } list || !list.GetProperty("repos").TryGetProperty(Repo, out var r) || !r.TryGetProperty("releases", out var rel) || rel.ValueKind != JsonValueKind.Array || !IsVersion(Str(r, "latest"))) return false;
        _repo = r; _base = BaseOf(list);
        log($"list {Serial(list)}, newest {Str(r, "latest")}");
        return true;
    }

    /// <summary>The latest release of the list in the form of GitHub's API; null when it or its files are not on the list.</summary>
    private static string? Make()
    {
        var latest = Str(_repo!.Value, "latest");
        foreach (var x in _repo.Value.GetProperty("releases").EnumerateArray())
        {
            string ver = Str(x, "version"), tag = Str(x, "tag");
            if (ver != latest || !IsVersion(tag) || !x.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            using var ms = new MemoryStream();
            int count = 0;
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject(); w.WriteString("tag_name", tag); w.WriteStartArray("assets");
                foreach (var a in assets.EnumerateArray())
                {
                    string name = Str(a, "name"), sha = Str(a, "sha256");
                    if (!Plain(name) || sha.Length != 64 || !sha.All(char.IsAsciiHexDigitLower) || !a.TryGetProperty("size", out var s) || !s.TryGetInt64(out var size) || size < 0 || size > 256 << 20) continue;
                    var at = $"{Downloads}{tag}/{name}";
                    _files[at] = new(ver, name, sha, size);
                    w.WriteStartObject(); w.WriteString("name", name); w.WriteNumber("size", size); w.WriteString("browser_download_url", at); w.WriteEndObject();
                    count++;
                }
                w.WriteEndArray(); w.WriteEndObject();
            }
            return count == 0 ? null : Encoding.UTF8.GetString(ms.ToArray());
        }
        return null;
    }

    /// <summary>The JSON in a signed list; null + why when it is not ours or cannot be read.</summary>
    internal static JsonElement? Open(byte[] raw, string key, out string why)
    {
        const int head = 10, body = head + 128 + 1;
        why = "this is not a list";
        if (raw.Length <= body || Encoding.ASCII.GetString(raw, 0, head) != "updates 1 " || raw[body - 1] != '\n') return null;
        why = "its signature is wrong";
        try
        {
            var xy = Convert.FromHexString(key);
            using var ec = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = xy[..32], Y = xy[32..] } });
            if (!ec.VerifyHash(SHA256.HashData(raw.AsSpan(body)), Convert.FromHexString(Encoding.ASCII.GetString(raw, head, 128)))) return null;
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return null; }
        why = "it cannot be read";
        try
        {
            using var d = JsonDocument.Parse(raw.AsMemory(body));
            var j = d.RootElement.Clone();
            return j.GetProperty("format").GetInt32() == 1 && Serial(j) >= 1 && j.GetProperty("repos").ValueKind == JsonValueKind.Object ? j : null;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    private static long Serial(JsonElement j) => j.GetProperty("serial").GetInt64();
    private static string Str(JsonElement j, string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static bool Plain(string s) => s.Length is > 0 and <= 100 && s[0] != '.' && !s.Contains("..") && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
    private static bool IsVersion(string v)
    {
        var p = (v.StartsWith('v') || v.StartsWith('V') ? v[1..] : v).Split('.');
        return p.Length <= 4 && p.All(x => x.Length is > 0 and <= 6 && x.All(char.IsAsciiDigit));
    }
    private static string TagVersion(string api)
    {
        try { using var d = JsonDocument.Parse(api); var t = Str(d.RootElement, "tag_name"); return IsVersion(t) ? t.TrimStart('v', 'V') : ""; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return ""; }
    }
    private static long Time(string s) =>
        DateTimeOffset.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeSeconds() : 0;
    private static byte[]? Read(string p) { try { return File.Exists(p) && new FileInfo(p).Length <= 4 << 20 ? File.ReadAllBytes(p) : null; } catch { return null; } }
    private static void Write(string p, byte[] d)   // whole or not at all; a failure costs only a request later
    {
        var t = $"{p}.{Environment.ProcessId}.tmp";
        try { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(t, d); File.Move(t, p, true); }
        catch { try { File.Delete(t); } catch { } }
    }
}

/// <summary>
/// One GET with a limit on what a silent or slow server can cost a start. Every question counts, and of a download the part in which (almost)
/// nothing came; after All ms nothing is asked any more. A download that keeps coming in may take its own time. The same limits as webget.h.
/// </summary>
internal static class UpdateNet
{
    public const int All = 9000, Wait = 4000, Question = 5000, Download = 300000, Least = 64 << 10;
    internal sealed record Answer(bool Ok, byte[] Body, string Why);
    private sealed class Progress { public long Have; public long First; }
    internal static long Waited;

    public static async Task<Answer> GetAsync(HttpClient http, string url, long max, int budget)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && !(u.Scheme == Uri.UriSchemeHttp && u.IsLoopback))) return new(false, [], "geen https");
        if (Env("COD2O_TEST_UNREACHABLE").Split(';', StringSplitOptions.RemoveEmptyEntries).Any(u.Host.Contains)) return new(false, [], "onbereikbaar (test)");
        long left = All - Waited, t0 = Environment.TickCount64;
        if (left < 300) return new(false, [], "genoeg gewacht op servers die niet antwoorden");
        bool question = budget <= Question;
        if (question) budget = (int)Math.Min(budget, left);
        var p = new Progress();
        var cts = new CancellationTokenSource();
        var work = Task.Run(() => AskAsync(http, u, max, p, cts.Token));
        long mark = t0, at = 0, wait = Math.Min(left, Wait);
        while (await Task.WhenAny(work, Task.Delay(20)) != work)
        {
            long now = Environment.TickCount64;
            if (now - t0 >= budget) break;
            if (now - mark < wait) continue;
            long have = Interlocked.Read(ref p.Have);
            if (have < at + Least) break;
            mark = now; at = have; wait = Wait;
        }
        bool done = work.IsCompleted;
        if (!done) cts.Cancel();   // the task ends by itself; AskAsync never throws
        var a = done ? await work : new Answer(false, [], "geen antwoord binnen de tijd");
        long end = Environment.TickCount64, first = Interlocked.Read(ref p.First);
        Waited += question ? end - t0 : a.Ok ? first - t0 : (first != 0 && mark != t0 ? first - t0 : 0) + end - mark;
        return a;
    }

    private static string Env(string n) => Environment.GetEnvironmentVariable(n) ?? "";
    private static async Task<Answer> AskAsync(HttpClient http, Uri u, long max, Progress p, CancellationToken stop)
    {
        try
        {
            using var r = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, stop);
            Interlocked.Exchange(ref p.First, Environment.TickCount64);
            if ((int)r.StatusCode != 200) return new(false, [], $"HTTP {(int)r.StatusCode}");
            await using var s = await r.Content.ReadAsStreamAsync(stop);
            using var ms = new MemoryStream();
            var buf = new byte[1 << 16];
            for (int n; (n = await s.ReadAsync(buf, stop)) > 0;)
            {
                if (ms.Length + n > max) return new(false, [], "te groot");
                ms.Write(buf, 0, n);
                Interlocked.Exchange(ref p.Have, ms.Length);
            }
            return new(true, ms.ToArray(), "");
        }
        catch (Exception e) { return new(false, [], $"{e.GetType().Name}: {e.Message}"); }
    }
}
