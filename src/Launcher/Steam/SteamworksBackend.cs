using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace UT2004Online.Steam;

/// <summary>
/// Echte Steam-koppeling (AppID 480, Spacewar) via <see cref="SteamNative"/>. Start nooit de Steam-client:
/// draait Steam niet, dan wordt de dll niet eens geladen.
/// </summary>
public sealed unsafe class SteamworksBackend : ISteamBackend, IPeerTransport
{
    private readonly SteamNative _n;
    private readonly Log _log;
    private readonly int _pipe;
    private readonly nint _mm, _friends, _user, _utils, _netMsgs;
    private readonly Dictionary<ulong, Action<byte[]?, bool>> _calls = new();
    private readonly object _sendLock = new();
    private bool _disposed;

    public bool IsAvailable => !_disposed;
    public string UnavailableReason => _disposed ? "Steam afgesloten" : "";
    public ulong LocalSteamId { get; }
    public string PersonaName { get; }
    public IPeerTransport Transport => this;

    public event Action<ulong>? JoinRequested;
    public event Action<ulong, ulong>? InviteReceived;
    public event Action<ulong, ulong, bool>? LobbyMemberChanged;
    public event Action<ulong>? SessionRequested;

    /// <summary>Is er een Steam-client actief? (Zonder iets te laden of te starten.)</summary>
    public static bool IsSteamProcessRunning()
    {
        try
        {
            var ps = Process.GetProcessesByName("steam");
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Steam proberen te starten voor deze launcher. Geeft altijd een backend terug; bij een probleem een
    /// <see cref="UnavailableSteamBackend"/> met de reden (gelogd), nooit een dialoog of exception.
    /// </summary>
    public static ISteamBackend Create(string dllDir, Log log, bool requireSteamProcess = true, Func<bool>? isSteamRunning = null)
    {
        if (requireSteamProcess && !(isSteamRunning ?? IsSteamProcessRunning)())
        {
            log.Info("Steam niet actief (geen steam.exe): Steam-multiplayer uit, LAN/internet werken gewoon.");
            return new UnavailableSteamBackend("Steam niet actief");
        }
        var dll = Path.Combine(dllDir, SteamNative.DllName);
        var n = SteamNative.TryLoad(dll, out var err);
        if (n == null)
        {
            log.Warn($"Steam niet actief: {err}. LAN/internet werken gewoon.");
            return new UnavailableSteamBackend("Steam niet beschikbaar (" + err + ")");
        }
        if (n.IsSteamRunning() == 0)
        {
            log.Info("Steam niet actief (SteamAPI_IsSteamRunning = false).");
            return new UnavailableSteamBackend("Steam niet actief");
        }

        // AppID 480 zonder steam_appid.txt naast de exe (AGENTS 5.4): via de omgeving, alleen tijdens de init.
        var oldApp = Environment.GetEnvironmentVariable("SteamAppId");
        var oldGame = Environment.GetEnvironmentVariable("SteamGameId");
        Environment.SetEnvironmentVariable("SteamAppId", LobbyMeta.SpacewarAppId.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", LobbyMeta.SpacewarAppId.ToString());
        int rc;
        string msg;
        try
        {
            var buf = stackalloc byte[1024];
            buf[0] = 0;
            rc = n.InitFlat(buf);
            msg = Marshal.PtrToStringUTF8((nint)buf) ?? "";
        }
        catch (Exception e) { rc = -1; msg = e.Message; }
        finally
        {
            Environment.SetEnvironmentVariable("SteamAppId", oldApp);
            Environment.SetEnvironmentVariable("SteamGameId", oldGame);
        }
        if (rc != 0)
        {
            log.Warn($"Steam niet actief: SteamAPI_InitFlat gaf {rc} ({msg}). LAN/internet werken gewoon.");
            return new UnavailableSteamBackend("Steam niet actief");
        }
        try { return new SteamworksBackend(n, log); }
        catch (Exception e)
        {
            log.Error($"Steam-interfaces niet beschikbaar: {e.Message}");
            try { n.Shutdown(); } catch { }
            return new UnavailableSteamBackend("Steam niet beschikbaar");
        }
    }

    private SteamworksBackend(SteamNative n, Log log)
    {
        _n = n;
        _log = log;
        n.ManualDispatch_Init();
        _pipe = n.GetHSteamPipe();
        _mm = n.SteamMatchmaking();
        _friends = n.SteamFriends();
        _user = n.SteamUser();
        _utils = n.SteamUtils();
        _netMsgs = n.SteamNetworkingMessages();
        if (_mm == 0 || _friends == 0 || _user == 0 || _netMsgs == 0) throw new InvalidOperationException("interface null");
        LocalSteamId = n.GetSteamID(_user);
        PersonaName = Str(n.GetPersonaName(_friends));
        var nu = n.SteamNetworkingUtils();
        if (nu != 0) n.InitRelayNetworkAccess(nu); // SDR alvast opwarmen
        _log.Info($"Steam actief (AppID {LobbyMeta.SpacewarAppId}): {PersonaName} ({LocalSteamId}), overlay {(n.IsOverlayEnabled(_utils) != 0 ? "aan" : "uit")}.");
    }

    private static string Str(byte* p) => p == null ? "" : Marshal.PtrToStringUTF8((nint)p) ?? "";

    private static byte[] Utf8(string s)
    {
        var b = new byte[Encoding.UTF8.GetByteCount(s) + 1];
        Encoding.UTF8.GetBytes(s, 0, s.Length, b, 0);
        return b;
    }

    // --- Callbacks ------------------------------------------------------------------------------------------------
    public void RunFrame()
    {
        if (_disposed) return;
        _n.ManualDispatch_RunFrame(_pipe);
        SteamNative.CallbackMsg msg;
        while (_n.ManualDispatch_GetNextCallback(_pipe, &msg) != 0)
        {
            if (Trace) TraceCallback("callback", msg.Callback, msg.Param, msg.ParamSize);
            try { Dispatch(msg); }
            catch (Exception e) { _log.Warn($"Steam-callback {msg.Callback}: {e.Message}"); }
            finally { _n.ManualDispatch_FreeLastCallback(_pipe); }
        }
    }

    private void Dispatch(SteamNative.CallbackMsg m)
    {
        var p = m.Param;
        switch (m.Callback)
        {
            case SteamNative.CB_SteamAPICallCompleted:
            {
                ulong call = *(ulong*)p;
                int cb = *(int*)(p + 8);
                int size = *(int*)(p + 12);
                if (!_calls.Remove(call, out var handler)) return;
                var buf = new byte[Math.Max(size, 1)];
                byte failed = 0;
                byte ok;
                fixed (byte* b = buf)
                {
                    ok = _n.ManualDispatch_GetAPICallResult(_pipe, call, b, size, cb, &failed);
                    if (Trace) TraceCallback($"call-result ok={ok} failed={failed}", cb, b, size);
                }
                handler(ok != 0 && failed == 0 ? buf : null, failed != 0);
                break;
            }
            case SteamNative.CB_GameLobbyJoinRequested:
                JoinRequested?.Invoke(*(ulong*)p);
                break;
            case SteamNative.CB_GameRichPresenceJoinRequested:
            {
                var connect = Marshal.PtrToStringUTF8((nint)(p + 8)) ?? "";
                if (TryParseConnect(connect, out var lobby)) JoinRequested?.Invoke(lobby);
                else _log.Info($"Rich-presence-join zonder lobby: '{connect}'.");
                break;
            }
            case SteamNative.CB_LobbyInvite:
                InviteReceived?.Invoke(*(ulong*)(p + 8), *(ulong*)p);
                break;
            case SteamNative.CB_LobbyDataUpdate:
            {
                // LobbyDataUpdate_t: lobby @0, lid @8 (= lobby als het om de lobby zelf gaat), gelukt @16.
                ulong lobby = *(ulong*)p, member = *(ulong*)(p + 8);
                if (lobby == member && _dataRequests.Remove(lobby, out var done)) done(p[16] != 0);
                break;
            }
            case SteamNative.CB_LobbyChatUpdate:
            {
                ulong lobby = *(ulong*)p, user = *(ulong*)(p + 8);
                uint change = *(uint*)(p + 24);
                LobbyMemberChanged?.Invoke(lobby, user, (change & 1) != 0);
                break;
            }
            case SteamNative.CB_NetMessagesSessionRequest:
                if (*(int*)p == SteamNative.k_ESteamNetworkingIdentityType_SteamID) SessionRequested?.Invoke(*(ulong*)(p + 8));
                break;
            case SteamNative.CB_NetMessagesSessionFailed:
                _log.Info("Steam-P2P: sessie mislukt (peer weg of SDR-probleem).");
                break;
        }
    }

    /// <summary>UT2004ONLINE_STEAM_TRACE=1: elke callback met grootte en ruwe bytes loggen (controle van de struct-layouts).</summary>
    public static bool Trace { get; set; } = Environment.GetEnvironmentVariable("UT2004ONLINE_STEAM_TRACE") == "1";

    /// <summary>Verwachte groottes (SDK 1.65, x64, pack 8) van de callbacks die we lezen.</summary>
    internal static readonly Dictionary<int, (string Name, int Size)> KnownCallbacks = new()
    {
        [SteamNative.CB_SteamAPICallCompleted] = ("SteamAPICallCompleted_t", 16),
        [SteamNative.CB_GameLobbyJoinRequested] = ("GameLobbyJoinRequested_t", 16),
        [SteamNative.CB_GameRichPresenceJoinRequested] = ("GameRichPresenceJoinRequested_t", 264),
        [SteamNative.CB_LobbyInvite] = ("LobbyInvite_t", 24),
        [SteamNative.CB_LobbyEnter] = ("LobbyEnter_t", 24),
        [SteamNative.CB_LobbyDataUpdate] = ("LobbyDataUpdate_t", 24),
        [SteamNative.CB_LobbyChatUpdate] = ("LobbyChatUpdate_t", 32),
        [SteamNative.CB_LobbyMatchList] = ("LobbyMatchList_t", 4),
        [SteamNative.CB_LobbyCreated] = ("LobbyCreated_t", 16),
        [SteamNative.CB_NetMessagesSessionRequest] = ("SteamNetworkingMessagesSessionRequest_t", 136),
    };

    private void TraceCallback(string kind, int id, byte* p, int size)
    {
        var known = KnownCallbacks.TryGetValue(id, out var k);
        var hex = p == null ? "" : Convert.ToHexString(new ReadOnlySpan<byte>(p, Math.Min(size, 48)));
        var check = known ? (k.Size == size ? $"{k.Name} grootte OK" : $"{k.Name} GROOTTE AFWIJKEND (verwacht {k.Size})") : "niet gebruikt";
        _log.Info($"[steam-trace] {kind} id={id} size={size} ({check}) bytes={hex}");
    }

    /// <summary>"+connect_lobby 1234" of "connect_lobby 1234".</summary>
    public static bool TryParseConnect(string s, out ulong lobby)
    {
        lobby = 0;
        var parts = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < parts.Length; i++)
            if (parts[i].TrimStart('+').Equals("connect_lobby", StringComparison.OrdinalIgnoreCase) && ulong.TryParse(parts[i + 1], out lobby))
                return lobby != 0;
        return false;
    }

    private void Track(ulong call, Action<byte[]?, bool> h)
    {
        if (call == 0) { h(null, true); return; }
        _calls[call] = h;
    }

    // --- Lobbies ------------------------------------------------------------------------------------------------
    public void CreateLobby(LobbyVisibility visibility, int maxMembers, Action<ulong, string?> done)
    {
        int type = visibility == LobbyVisibility.FriendsOnly ? SteamNative.k_ELobbyTypeFriendsOnly : SteamNative.k_ELobbyTypePublic;
        Track(_n.CreateLobby(_mm, type, maxMembers), (b, failed) =>
        {
            if (b == null) { done(0, "Steam: lobby maken mislukt (IO)"); return; }
            fixed (byte* p = b)
            {
                int result = *(int*)p;
                ulong id = *(ulong*)(p + 8);
                if (result == SteamNative.k_EResultOK && id != 0) done(id, null);
                else done(0, $"Steam: lobby maken mislukt (EResult {result})");
            }
        });
    }

    public void RequestLobbyList(IReadOnlyList<KeyValuePair<string, string>> stringFilters, Action<IReadOnlyList<ulong>> done)
    {
        foreach (var f in stringFilters)
        {
            fixed (byte* k = Utf8(f.Key)) fixed (byte* v = Utf8(f.Value))
                _n.AddRequestLobbyListStringFilter(_mm, k, v, SteamNative.k_ELobbyComparisonEqual);
        }
        _n.AddRequestLobbyListDistanceFilter(_mm, SteamNative.k_ELobbyDistanceFilterWorldwide);
        _n.AddRequestLobbyListResultCountFilter(_mm, 50);
        Track(_n.RequestLobbyList(_mm), (b, failed) =>
        {
            var ids = new List<ulong>();
            if (b != null)
            {
                uint count = BitConverter.ToUInt32(b, 0);
                for (int i = 0; i < count; i++)
                {
                    var id = _n.GetLobbyByIndex(_mm, i);
                    if (id != 0) ids.Add(id);
                }
            }
            done(ids);
        });
    }

    private readonly Dictionary<ulong, Action<bool>> _dataRequests = new();

    public void RequestLobbyData(ulong lobby, Action<bool> done)
    {
        _dataRequests[lobby] = done;
        if (_n.RequestLobbyData(_mm, lobby) == 0 && _dataRequests.Remove(lobby)) done(false);
    }

    /// <summary>EChatRoomEnterResponse als tekst voor de speler.</summary>
    internal static string JoinRefusedText(uint response) => response switch
    {
        2 => "deze lobby bestaat niet meer",
        3 => "je mag deze lobby niet in",
        4 => "de lobby is vol",
        6 => "je bent uit deze lobby verbannen",
        7 or 9 => "je Steam-account heeft een beperking en mag niet joinen",
        10 => "iemand in de lobby heeft jou geblokkeerd",
        11 => "er zit iemand in de lobby die jij geblokkeerd hebt",
        15 => "te veel pogingen achter elkaar; wacht even",
        _ => $"Steam weigert de lobby (code {response})",
    };

    public void JoinLobby(ulong lobby, Action<bool, string?> done)
    {
        Track(_n.JoinLobby(_mm, lobby), (b, failed) =>
        {
            if (b == null) { done(false, "Steam: joinen mislukt (IO)"); return; }
            uint response = BitConverter.ToUInt32(b, 16); // LobbyEnter_t.m_EChatRoomEnterResponse
            done(response == 1, response == 1 ? null : JoinRefusedText(response));
        });
    }

    public void LeaveLobby(ulong lobby) { if (lobby != 0) _n.LeaveLobby(_mm, lobby); }

    public string GetLobbyData(ulong lobby, string key)
    {
        fixed (byte* k = Utf8(key)) return Str(_n.GetLobbyData(_mm, lobby, k));
    }

    public bool SetLobbyData(ulong lobby, string key, string value)
    {
        fixed (byte* k = Utf8(key)) fixed (byte* v = Utf8(value)) return _n.SetLobbyData(_mm, lobby, k, v) != 0;
    }

    public void SetLobbyJoinable(ulong lobby, bool joinable) => _n.SetLobbyJoinable(_mm, lobby, joinable ? (byte)1 : (byte)0);
    public ulong GetLobbyOwner(ulong lobby) => _n.GetLobbyOwner(_mm, lobby);
    public int GetNumLobbyMembers(ulong lobby) => _n.GetNumLobbyMembers(_mm, lobby);

    public bool IsLobbyMember(ulong lobby, ulong user)
    {
        int c = _n.GetNumLobbyMembers(_mm, lobby);
        for (int i = 0; i < c; i++) if (_n.GetLobbyMemberByIndex(_mm, lobby, i) == user) return true;
        return false;
    }

    // --- Vrienden ------------------------------------------------------------------------------------------------
    public bool OpenInviteDialog(ulong lobby)
    {
        _n.ActivateGameOverlayInviteDialog(_friends, lobby);
        return _n.IsOverlayEnabled(_utils) != 0;
    }

    public bool InviteUserToLobby(ulong lobby, ulong user) => _n.InviteUserToLobby(_mm, lobby, user) != 0;

    public IReadOnlyList<FriendInfo> GetFriends()
    {
        var list = new List<FriendInfo>();
        int c = _n.GetFriendCount(_friends, SteamNative.k_EFriendFlagImmediate);
        for (int i = 0; i < c && i < 500; i++)
        {
            var id = _n.GetFriendByIndex(_friends, i, SteamNative.k_EFriendFlagImmediate);
            if (id == 0) continue;
            list.Add(new FriendInfo(id, Str(_n.GetFriendPersonaName(_friends, id)), _n.GetFriendPersonaState(_friends, id) != 0));
        }
        return list;
    }

    public string GetFriendName(ulong user) => Str(_n.GetFriendPersonaName(_friends, user));

    public void SetRichPresence(string key, string? value)
    {
        fixed (byte* k = Utf8(key)) fixed (byte* v = Utf8(value ?? "")) _n.SetRichPresence(_friends, k, value == null ? null : v);
    }

    // --- Transport (ISteamNetworkingMessages, kanaal 0) ---------------------------------------------------------
    public bool Send(ulong peer, ReadOnlySpan<byte> data)
    {
        if (_disposed) return false;
        var id = SteamNative.NetIdentity.For(peer);
        fixed (byte* d = data)
        {
            lock (_sendLock) return _n.SendMessageToUser(_netMsgs, &id, d, (uint)data.Length, SteamNative.SendFlags, 0) == SteamNative.k_EResultOK;
        }
    }

    public int Receive(Action<ulong, ReadOnlySpan<byte>> sink, int max = 256)
    {
        if (_disposed) return 0;
        const int batch = 64;
        var msgs = stackalloc nint[batch];
        int total = 0;
        while (total < max)
        {
            int n = _n.ReceiveMessagesOnChannel(_netMsgs, 0, msgs, Math.Min(batch, max - total));
            if (n <= 0) break;
            for (int i = 0; i < n; i++)
            {
                var m = (byte*)msgs[i];
                try
                {
                    var data = *(byte**)(m + SteamNative.Msg_Data);
                    int size = *(int*)(m + SteamNative.Msg_Size);
                    int type = *(int*)(m + SteamNative.Msg_IdentityPeer);
                    ulong from = *(ulong*)(m + SteamNative.Msg_IdentityPeer + 8);
                    if (type == SteamNative.k_ESteamNetworkingIdentityType_SteamID) sink(from, new ReadOnlySpan<byte>(data, size));
                }
                finally { _n.MessageRelease((nint)m); }
            }
            total += n;
        }
        return total;
    }

    public void AcceptSession(ulong peer) { var id = SteamNative.NetIdentity.For(peer); _n.AcceptSessionWithUser(_netMsgs, &id); }
    public void CloseSession(ulong peer) { var id = SteamNative.NetIdentity.For(peer); _n.CloseSessionWithUser(_netMsgs, &id); }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _n.ClearRichPresence(_friends); } catch { }
        try { _n.Shutdown(); } catch { }
        _log.Info("Steam afgesloten.");
    }
}
