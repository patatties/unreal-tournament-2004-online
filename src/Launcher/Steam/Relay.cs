using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace UT2004Online.Steam;

/// <summary>Gedeelde UDP-hulpjes: alleen loopback, en ICMP "port unreachable" mag de ontvangstlus niet breken.</summary>
internal static class Udp
{
    private const int SIO_UDP_CONNRESET = -1744830452;

    public static Socket Bind(int port = 0)
    {
        var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try { s.IOControl(SIO_UDP_CONNRESET, new byte[4], null); } catch { /* niet-Windows */ }
        s.ReceiveBufferSize = 1 << 20;
        s.SendBufferSize = 1 << 20;
        s.Bind(new IPEndPoint(IPAddress.Loopback, port));
        return s;
    }

    public static int LocalPort(Socket s) => ((IPEndPoint)s.LocalEndPoint!).Port;

    /// <summary>Ontvangstlus op een eigen achtergrondthread; stopt als de socket dicht gaat.</summary>
    public static Thread ReceiveLoop(Socket s, string name, Action<EndPoint, ReadOnlySpan<byte>> onPacket, Log? log)
    {
        var t = new Thread(() =>
        {
            var buf = new byte[65536];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (true)
            {
                int n;
                try { n = s.ReceiveFrom(buf, ref from); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException e) when (e.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted or SocketError.NotSocket) { return; }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                catch (SocketException e) { log?.Warn($"{name}: ontvangen mislukt ({e.SocketErrorCode}); lus stopt."); return; }
                try { onPacket(from, buf.AsSpan(0, n)); }
                catch (Exception e) { log?.Warn($"{name}: pakket verwerken mislukt: {e.Message}"); }
            }
        }) { IsBackground = true, Name = name };
        t.Start();
        return t;
    }
}

public sealed class RelayStats
{
    public long ToPeerPackets, ToPeerBytes, ToGamePackets, ToGameBytes;
    public override string ToString() => $"naar peer {ToPeerPackets} pkt/{ToPeerBytes} B, naar game {ToGamePackets} pkt/{ToGameBytes} B";
}

/// <summary>
/// Host-kant: datagrams van Steam-peers gaan naar de lokale listen server (127.0.0.1:GamePort), elk via een eigen
/// UDP-socket, zodat de game elke peer als een apart adres ziet. Antwoorden van de game gaan terug naar die peer.
/// </summary>
public sealed class HostRelay : IDisposable
{
    private sealed class PeerLink(ulong peer, Socket socket)
    {
        public ulong Peer { get; } = peer;
        public Socket Socket { get; } = socket;
        public long LastSeenTicks = Environment.TickCount64;
    }

    private readonly IPeerTransport _transport;
    private readonly Log? _log;
    private readonly ConcurrentDictionary<ulong, PeerLink> _peers = new();
    private volatile IPEndPoint _game;
    private bool _disposed;

    public RelayStats Stats { get; } = new();
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public HostRelay(IPeerTransport transport, int gamePort, Log? log = null)
    {
        _transport = transport;
        _log = log;
        _game = new IPEndPoint(IPAddress.Loopback, gamePort);
    }

    public int GamePort
    {
        get => _game.Port;
        set { if (value > 0 && value != _game.Port) { _game = new IPEndPoint(IPAddress.Loopback, value); _log?.Info($"Host-relay: gamepoort nu {value}."); } }
    }

    public int PeerCount => _peers.Count;
    public IReadOnlyCollection<ulong> Peers => _peers.Keys.ToArray();

    /// <summary>Lokale poort van de socket die voor <paramref name="peer"/> naar de game stuurt (0 = geen).</summary>
    public int LocalPortFor(ulong peer) => _peers.TryGetValue(peer, out var p) ? Udp.LocalPort(p.Socket) : 0;

    /// <summary>Datagram van een Steam-peer (pomp-thread).</summary>
    public void Deliver(ulong peer, ReadOnlySpan<byte> data)
    {
        if (_disposed) return;
        var link = _peers.GetOrAdd(peer, CreatePeer);
        link.LastSeenTicks = Environment.TickCount64;
        try
        {
            link.Socket.SendTo(data, SocketFlags.None, _game);
            Interlocked.Increment(ref Stats.ToGamePackets);
            Interlocked.Add(ref Stats.ToGameBytes, data.Length);
        }
        catch (SocketException e) { _log?.Warn($"Host-relay: naar game sturen mislukt ({e.SocketErrorCode})."); }
        catch (ObjectDisposedException) { }
    }

    private PeerLink CreatePeer(ulong peer)
    {
        var s = Udp.Bind();
        var link = new PeerLink(peer, s);
        Udp.ReceiveLoop(s, $"relay-host-{peer}", (from, data) =>
        {
            // Alleen wat van de game komt, terug naar deze peer.
            if (from is IPEndPoint ep && ep.Port == _game.Port && IPAddress.IsLoopback(ep.Address))
            {
                if (_transport.Send(peer, data))
                {
                    Interlocked.Increment(ref Stats.ToPeerPackets);
                    Interlocked.Add(ref Stats.ToPeerBytes, data.Length);
                }
                link.LastSeenTicks = Environment.TickCount64;
            }
        }, _log);
        _log?.Info($"Host-relay: nieuwe peer {peer} via 127.0.0.1:{Udp.LocalPort(s)} -> {_game}.");
        return link;
    }

    public void RemovePeer(ulong peer)
    {
        if (_peers.TryRemove(peer, out var p))
        {
            try { p.Socket.Dispose(); } catch { }
            _log?.Info($"Host-relay: peer {peer} weg.");
        }
    }

    /// <summary>Stille peers opruimen; geeft de verwijderde peers terug.</summary>
    public List<ulong> Prune()
    {
        var removed = new List<ulong>();
        var limit = (long)IdleTimeout.TotalMilliseconds;
        foreach (var p in _peers.Values)
            if (Environment.TickCount64 - p.LastSeenTicks > limit) { RemovePeer(p.Peer); removed.Add(p.Peer); }
        return removed;
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var k in _peers.Keys.ToArray()) RemovePeer(k);
    }
}

/// <summary>
/// Client-kant: de game verbindt met 127.0.0.1:LocalPort; alles gaat naar de host (lobby-eigenaar) en terug.
/// </summary>
public sealed class ClientRelay : IDisposable
{
    private readonly IPeerTransport _transport;
    private readonly Socket _socket;
    private readonly Log? _log;
    private volatile EndPoint? _game;

    public ulong Host { get; }
    public int LocalPort { get; }
    public RelayStats Stats { get; } = new();
    public long LastFromHostTicks { get; private set; }

    public ClientRelay(IPeerTransport transport, ulong host, Log? log = null, int port = 0)
    {
        _transport = transport;
        _log = log;
        Host = host;
        _socket = Udp.Bind(port);
        LocalPort = Udp.LocalPort(_socket);
        Udp.ReceiveLoop(_socket, "relay-client", OnFromGame, log);
        _log?.Info($"Client-relay: 127.0.0.1:{LocalPort} -> host {host}.");
    }

    private void OnFromGame(EndPoint from, ReadOnlySpan<byte> data)
    {
        if (from is not IPEndPoint ep || !IPAddress.IsLoopback(ep.Address)) return;
        if (_game == null || !_game.Equals(ep))
        {
            if (_game != null) _log?.Info($"Client-relay: game nu op {ep} (was {_game}).");
            _game = new IPEndPoint(ep.Address, ep.Port);
        }
        if (_transport.Send(Host, data))
        {
            Interlocked.Increment(ref Stats.ToPeerPackets);
            Interlocked.Add(ref Stats.ToPeerBytes, data.Length);
        }
    }

    /// <summary>Datagram van een peer (pomp-thread); alleen van de host.</summary>
    public void Deliver(ulong peer, ReadOnlySpan<byte> data)
    {
        if (peer != Host) return;
        LastFromHostTicks = Environment.TickCount64;
        var g = _game;
        if (g == null) return; // de game heeft nog niets gestuurd: we weten niet waarheen
        try
        {
            _socket.SendTo(data, SocketFlags.None, g);
            Interlocked.Increment(ref Stats.ToGamePackets);
            Interlocked.Add(ref Stats.ToGameBytes, data.Length);
        }
        catch (SocketException e) { _log?.Warn($"Client-relay: naar game sturen mislukt ({e.SocketErrorCode})."); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        try { _socket.Dispose(); } catch { }
    }
}
