namespace UT2004Online.Steam;

/// <summary>Datagram-transport tussen Steam-gebruikers (echt: ISteamNetworkingMessages; test: in-process).</summary>
public interface IPeerTransport
{
    /// <summary>Onbetrouwbaar, zonder vertraging. Thread-safe.</summary>
    bool Send(ulong peer, ReadOnlySpan<byte> data);

    /// <summary>Haalt maximaal <paramref name="max"/> wachtende berichten op (niet blokkerend). Alleen vanaf de pomp-thread.</summary>
    int Receive(Action<ulong, ReadOnlySpan<byte>> sink, int max = 256);

    /// <summary>Sessie met een peer toestaan (na een SessionRequested).</summary>
    void AcceptSession(ulong peer);

    void CloseSession(ulong peer);
}

public enum LobbyVisibility { Public, FriendsOnly }

public sealed record FriendInfo(ulong Id, string Name, bool Online);

/// <summary>
/// Wat de sidecar van Steam nodig heeft. Asynchrone resultaten en events komen alleen binnen tijdens
/// <see cref="RunFrame"/>, op de thread die RunFrame aanroept (de pomp-thread van de sidecar).
/// </summary>
public interface ISteamBackend : IDisposable
{
    bool IsAvailable { get; }
    /// <summary>Waarom Steam niet beschikbaar is (voor log en UI), leeg als het wel werkt.</summary>
    string UnavailableReason { get; }
    ulong LocalSteamId { get; }
    string PersonaName { get; }
    IPeerTransport Transport { get; }

    void RunFrame();

    void CreateLobby(LobbyVisibility visibility, int maxMembers, Action<ulong, string?> done);
    void RequestLobbyList(IReadOnlyList<KeyValuePair<string, string>> stringFilters, Action<IReadOnlyList<ulong>> done);
    /// <summary>Metadata ophalen van een lobby waar je niet in zit (bv. uit +connect_lobby). False = de lobby bestaat niet (meer).</summary>
    void RequestLobbyData(ulong lobby, Action<bool> done);
    void JoinLobby(ulong lobby, Action<bool, string?> done);
    void LeaveLobby(ulong lobby);

    string GetLobbyData(ulong lobby, string key);
    bool SetLobbyData(ulong lobby, string key, string value);
    void SetLobbyJoinable(ulong lobby, bool joinable);
    ulong GetLobbyOwner(ulong lobby);
    int GetNumLobbyMembers(ulong lobby);
    bool IsLobbyMember(ulong lobby, ulong user);

    bool OpenInviteDialog(ulong lobby);
    bool InviteUserToLobby(ulong lobby, ulong user);
    IReadOnlyList<FriendInfo> GetFriends();
    string GetFriendName(ulong user);
    void SetRichPresence(string key, string? value);

    /// <summary>De speler wil een lobby in (uitnodiging aangenomen of "Join game" bij een vriend).</summary>
    event Action<ulong>? JoinRequested;
    /// <summary>Uitnodiging ontvangen: (lobby, van wie).</summary>
    event Action<ulong, ulong>? InviteReceived;
    /// <summary>(lobby, gebruiker, true = binnengekomen / false = weg).</summary>
    event Action<ulong, ulong, bool>? LobbyMemberChanged;
    /// <summary>Een peer wil datagrams sturen; de sidecar roept <see cref="IPeerTransport.AcceptSession"/> aan als hij in de lobby zit.</summary>
    event Action<ulong>? SessionRequested;
}

/// <summary>Steam niet beschikbaar: alles faalt netjes, de rest (LAN/internet) werkt gewoon.</summary>
public sealed class UnavailableSteamBackend(string reason) : ISteamBackend, IPeerTransport
{
    public bool IsAvailable => false;
    public string UnavailableReason { get; } = reason;
    public ulong LocalSteamId => 0;
    public string PersonaName => "";
    public IPeerTransport Transport => this;
    public void RunFrame() { }
    public void CreateLobby(LobbyVisibility visibility, int maxMembers, Action<ulong, string?> done) => done(0, UnavailableReason);
    public void RequestLobbyList(IReadOnlyList<KeyValuePair<string, string>> stringFilters, Action<IReadOnlyList<ulong>> done) => done(Array.Empty<ulong>());
    public void RequestLobbyData(ulong lobby, Action<bool> done) => done(false);
    public void JoinLobby(ulong lobby, Action<bool, string?> done) => done(false, UnavailableReason);
    public void LeaveLobby(ulong lobby) { }
    public string GetLobbyData(ulong lobby, string key) => "";
    public bool SetLobbyData(ulong lobby, string key, string value) => false;
    public void SetLobbyJoinable(ulong lobby, bool joinable) { }
    public ulong GetLobbyOwner(ulong lobby) => 0;
    public int GetNumLobbyMembers(ulong lobby) => 0;
    public bool IsLobbyMember(ulong lobby, ulong user) => false;
    public bool OpenInviteDialog(ulong lobby) => false;
    public bool InviteUserToLobby(ulong lobby, ulong user) => false;
    public IReadOnlyList<FriendInfo> GetFriends() => Array.Empty<FriendInfo>();
    public string GetFriendName(ulong user) => "";
    public void SetRichPresence(string key, string? value) { }
    public bool Send(ulong peer, ReadOnlySpan<byte> data) => false;
    public int Receive(Action<ulong, ReadOnlySpan<byte>> sink, int max = 256) => 0;
    public void AcceptSession(ulong peer) { }
    public void CloseSession(ulong peer) { }
    public void Dispose() { }
#pragma warning disable CS0067
    public event Action<ulong>? JoinRequested;
    public event Action<ulong, ulong>? InviteReceived;
    public event Action<ulong, ulong, bool>? LobbyMemberChanged;
    public event Action<ulong>? SessionRequested;
#pragma warning restore CS0067
}
