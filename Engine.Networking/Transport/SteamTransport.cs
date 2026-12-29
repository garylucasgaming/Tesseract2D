using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Steamworks;
using Steamworks.Data;

namespace Engine.Networking.Transport;

/// <summary>
/// <see cref="ITransport"/> implementation over Steam's relay network via Facepunch.Steamworks
/// (2.3.3) using the modern <see cref="SteamNetworkingSockets"/> P2P path: the host creates a
/// relay listen socket (<see cref="SteamNetworkingSockets.CreateRelaySocket{T}"/>), clients
/// connect by Steam identity (<see cref="SteamNetworkingSockets.ConnectRelay{T}"/>). Traffic is
/// relayed through Valve's network, so peers never see each other's IP addresses and NAT traversal
/// is not needed (the <see cref="NatPunchResult"/> machinery of <see cref="LiteNetLibTransport"/>
/// has no Steam equivalent and is deliberately absent here).
/// </summary>
/// <remarks>
/// <para>
/// <b>ADDRESSING</b> — Steam networking is identity-based, not ip:port-based:
/// </para>
/// <list type="bullet">
///   <item><see cref="ITransport.Connect"/>'s <paramref name="host"/> parameter carries the
///   <b>host's SteamId</b> as a decimal string (e.g. <c>"76561198000000000"</c>). It is a normal
///   64-bit SteamId (the same one <c>SteamClient.SteamId</c> reports on the host).</item>
///   <item><see cref="ITransport.StartHost"/>'s <paramref name="port"/> parameter is used as the
///   P2P <i>virtual port</i> of the relay listen socket — both sides must pass the same number,
///   but it never touches a real network port.</item>
/// </list>
/// <para>
/// <b>THREADING CONTRACT</b> — mirrors <see cref="LiteNetLibTransport"/>:
/// </para>
/// <list type="number">
///   <item>
///   <b>Callbacks only enqueue.</b> Facepunch dispatches
///   <c>SteamNetConnectionStatusChangedCallback_t</c> from <c>SteamClient.RunCallbacks()</c>
///   (on whatever thread calls it) and socket messages from
///   <see cref="SocketManager.Receive"/>/<see cref="ConnectionManager.Receive"/> (the calling
///   thread, where native message pointers are released immediately after the callback returns).
///   Every one of those callbacks only copies its payload and enqueues a
///   <see cref="TransportEvent"/> into a thread-safe <see cref="ConcurrentQueue{T}"/>.
///   </item>
///   <item>
///   <b>User events fire exclusively from <see cref="Poll"/>.</b> Poll drives the whole stack
///   (<c>SteamClient.RunCallbacks()</c> for status changes, then the manager <c>Receive</c> calls
///   for messages) and then drains the queue, raising
///   <see cref="ITransport.PeerConnected"/>, <see cref="ITransport.PeerDisconnected"/> and
///   <see cref="ITransport.DataReceived"/> on the caller's thread.
///   </item>
/// </list>
/// <para>
/// To make item 2 airtight the transport owns the callback pump itself. <b>The game must call
/// <c>SteamClient.Init(appId, asyncCallbacks: false)</c></b>: with <c>asyncCallbacks: true</c>
/// Facepunch would pump Dispatch on a private background thread (every 16 ms), and pumping it a
/// second time from Poll would race. With <c>asyncCallbacks: false</c> the game still may call
/// <c>RunCallbacks()</c> itself — same thread, harmless — but it does not need to.
/// </para>
/// <para>
/// <b>GAME-SIDE REQUIREMENTS</b> (all checked/required before constructing or starting this
/// transport):
/// </para>
/// <list type="number">
///   <item>Call <c>SteamClient.Init(uint appId, asyncCallbacks: false)</c> on the main thread and
///   check <c>SteamClient.IsValid</c>. <see cref="StartHost"/> and <see cref="Connect"/> throw
///   <see cref="InvalidOperationException"/> until that happened. <c>appId</c> must be a real app
///   id usable by the local Steam client (during development a <c>steam_appid.txt</c> next to the
///   exe is the usual placeholder).</item>
///   <item>Ship the Steamworks native libraries next to the game (<c>steam_api64.dll</c> plus the
///   Steam client DLLs — e.g. via the <c>Facepunch.Steamworks.Dll</c> nuget package). The
///   <c>Facepunch.Steamworks</c> nuget package itself ships only the managed assembly.</item>
///   <item>The local user must be logged into a running Steam client.</item>
///   <item>Optionally call <c>SteamClient.RestartAppIfNecessary(appId)</c> when not launched
///   through Steam.</item>
///   <item>Call <see cref="Poll"/> every frame on the main thread (same cadence as
///   <see cref="LiteNetLibTransport"/>).</item>
/// </list>
/// <para>
/// The game (not the transport) owns the Steam lifecycle: it must call
/// <c>SteamClient.Shutdown()</c> when exiting; this transport only closes its own sockets and
/// connections. A Steam ticket / lobby matchmaking flow is out of scope — this is the transport
/// only; the game is expected to have already learned the host's SteamId through some out-of-band
/// channel (friends list, lobby, invite).
/// </para>
/// <para>
/// <b>CONNECTION KEY</b> — <see cref="ITransport.StartHost"/>/<see cref="ITransport.Connect"/>
/// accept a <paramref name="connectionKey"/> like every transport, but Facepunch 2.3.3's sockets
/// API exposes no per-connection verification data to implement a join token with (its connection
/// options array is hard-wired empty), so the key is currently recorded only. Connections are
/// accepted based on Steam identity alone (<c>ConnectionInfo.Identity.SteamId</c> is
/// authentication-grade — every peer owns its SteamId), which covers the same trust level as the
/// key for the common case. TODO(transport-auth): add an app-level key handshake as the first
/// message after <see cref="ITransport.PeerConnected"/> once a dedicated session layer exists.
/// </para>
/// <para>
/// <b>DELIVERY MODES</b> map onto <see cref="SendType"/> flags:
/// <see cref="DeliveryMode.Unreliable"/> → <c>Unreliable</c>;
/// <see cref="DeliveryMode.Sequenced"/> → <c>Unreliable | NoDelay</c> (approximation — the sockets
/// API has no true "keep only the newest" mode);
/// <see cref="DeliveryMode.ReliableUnordered"/> → <c>Reliable</c>;
/// <see cref="DeliveryMode.ReliableOrdered"/> → <c>Reliable | NoNagle</c> (send immediately, like
/// the other transports do). Each payload is prefixed with a one-byte header carrying the sender's
/// <see cref="DeliveryMode"/> so <see cref="ITransport.DataReceived"/> can report it faithfully —
/// the sockets API does not surface the send flags on receive. That header is an implementation
/// detail of this transport pair; no other transport's traffic ever carries it.
/// </para>
/// </remarks>
public sealed class SteamTransport : ITransport
{
    private readonly ConcurrentQueue<TransportEvent> _pendingEvents = new();

    /// <summary>Open peers by our own connection id (assigned on accept/connect, never 0).</summary>
    private readonly ConcurrentDictionary<int, PeerEntry> _peers = new();

    /// <summary>Ids we closed locally in <see cref="Disconnect"/>; consumed by the status callback.</summary>
    private readonly ConcurrentDictionary<int, byte> _locallyClosing = new();

    /// <summary>Key required by the host before accepting a connection — see the class doc
    /// comment: recorded only, no per-connection verification exists in the current API.</summary>
    private string? _connectionKey;

    /// <summary>Virtual port passed to StartHost/Connect; 0 for an unused client slot.</summary>
    private int _startedPort;

    /// <summary>True between a successful StartHost/Connect and Shutdown.</summary>
    private bool _started;

    /// <summary>Our own connection ids: 0 is the "no connection" default, real ids start at 1.</summary>
    private int _nextConnectionId = 1;

    /// <summary>The client's own connection id, assigned eagerly in <see cref="Connect"/> so a
    /// failed handshake can still raise PeerDisconnected for it.</summary>
    private int _clientConnectionId;

    private HostSocketManager? _hostSocket;

    private ClientConnectionManager? _clientConnection;

    public event Action<TransportConnectionId>? PeerConnected;
    public event Action<TransportConnectionId, TransportDisconnectReason>? PeerDisconnected;
    public event Action<TransportConnectionId, DeliveryMode, byte[]>? DataReceived;

    /// <summary>
    /// SteamId (decimal string) the transport connected to in client mode, or null in host mode —
    /// handy for logging/debugging since Steam has no "port" to display.
    /// </summary>
    public string? RemoteAddress { get; private set; }

    /// <summary>
    /// Accepted for symmetry with <see cref="LiteNetLibTransport.TimeoutSeconds"/>,
    /// but deliberately a <b>no-op</b>: Steam networking sockets perform their
    /// own connection-quality tracking and dead-connection detection, and a
    /// remote timeout surfaces as a connection-end reason mapped to
    /// <see cref="TransportDisconnectReason.Timeout"/> — there is no local
    /// inactivity window to configure. Setting this property has no effect;
    /// the getter reports <see cref="double.PositiveInfinity"/> ("this
    /// transport never disconnects on its own inactivity timer"), which is the
    /// honest description of the behavior.
    /// </summary>
    public double TimeoutSeconds
    {
        get => double.PositiveInfinity;
        set { /* intentionally ignored — Steam owns timeout detection */ }
    }

    /// <inheritdoc/>
    public void StartHost(int port, string? connectionKey = null)
    {
        ThrowIfSteamNotInitialized();
        ThrowIfAlreadyStarted();

        _connectionKey = connectionKey;
        _startedPort = port;

        try
        {
            _hostSocket = SteamNetworkingSockets.CreateRelaySocket<HostSocketManager>(port);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"SteamTransport could not create the P2P listen socket for virtual port {port} " +
                "(Steam running? app id usable? native steam_api64.dll present?).", exception);
        }

        _hostSocket.Owner = this;
        _started = true;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <paramref name="host"/> is the host's <b>SteamId</b> as a decimal string;
    /// <paramref name="port"/> is the shared P2P virtual port. See the class doc comment.
    /// </remarks>
    public void Connect(string host, int port, string? connectionKey = null)
    {
        ThrowIfAlreadyStarted();

        if (!ulong.TryParse(host, out var rawSteamId) || rawSteamId == 0)
            throw new ArgumentException(
                $"'{host}' is not a SteamId. For SteamTransport the host parameter carries the " +
                "host's SteamId as a decimal string (Steam addressing is identity-based).", nameof(host));

        var steamId = (SteamId)rawSteamId;
        if (!steamId.IsValid)
            throw new ArgumentException($"'{host}' parses as a number but not as a valid SteamId.", nameof(host));

        ThrowIfSteamNotInitialized();
        _connectionKey = connectionKey;
        _startedPort = port;
        RemoteAddress = steamId.ToString();
        _clientConnectionId = _nextConnectionId++;

        try
        {
            _clientConnection = SteamNetworkingSockets.ConnectRelay<ClientConnectionManager>(steamId, port);
        }
        catch (Exception exception)
        {
            _clientConnectionId = 0;
            RemoteAddress = null;
            throw new InvalidOperationException(
                $"SteamTransport could not start a P2P connection to {steamId} on virtual port {port} " +
                "(Steam running? app id usable? native steam_api64.dll present?).", exception);
        }

        if (_clientConnection.Connection.Id == 0)
        {
            _clientConnection = null;
            _clientConnectionId = 0;
            RemoteAddress = null;
            throw new InvalidOperationException(
                $"Steam rejected the P2P connection to {steamId} on virtual port {port} (no connection handle).");
        }

        _clientConnection.Owner = this;
        _started = true;
    }

    /// <inheritdoc/>
    public void Disconnect(TransportConnectionId connection)
    {
        if (_peers.TryRemove(connection.Value, out var peer))
        {
            // The status-change callback (next Poll) reports the close as ClosedByLocal.
            _locallyClosing[connection.Value] = 1;
            peer.Connection.Close();
        }
    }

    /// <inheritdoc/>
    public void Send(TransportConnectionId connection, ReadOnlySpan<byte> data, DeliveryMode mode = DeliveryMode.ReliableOrdered)
    {
        if (!_peers.TryGetValue(connection.Value, out var peer))
            throw new ArgumentException($"No open connection with id {connection.Value}.", nameof(connection));

        // Wire format: [mode byte][payload]. SendMessage(byte[]) copies internally, so the
        // buffer we build here is safe to hand over.
        var buffer = new byte[data.Length + 1];
        buffer[0] = (byte)mode;
        data.CopyTo(buffer.AsSpan(1));
        peer.Connection.SendMessage(buffer, MapSend(mode));
    }

    /// <summary>
    /// Drive the network stack and raise pending events.
    /// MUST be called from the game's main thread — see the class doc comment. This includes
    /// <c>SteamClient.RunCallbacks()</c>, so with <c>asyncCallbacks: false</c> the game does not
    /// need to pump Steamworks callbacks itself.
    /// </summary>
    public void Poll()
    {
        if (_started && SteamClient.IsValid)
        {
            try
            {
                // Status-change callbacks (connect/accept/close) are Dispatch callbacks — they
                // fire during RunCallbacks, enqueueing into _pendingEvents.
                SteamClient.RunCallbacks();

                // Message callbacks fire during Receive on this (main) thread, also enqueueing.
                _hostSocket?.Receive();
                _clientConnection?.Receive();
            }
            catch (Exception exception)
            {
                // Never let a Steamworks-internal hiccup break the game loop; state is intact
                // and the next Poll retries. (User event handlers run below, outside this try.)
                Trace.WriteLine($"SteamTransport: dispatch/receive pump failed: {exception}");
            }
        }

        while (_pendingEvents.TryDequeue(out var transportEvent))
        {
            switch (transportEvent.Type)
            {
                case TransportEventType.PeerConnected:
                    PeerConnected?.Invoke(transportEvent.Connection);
                    break;
                case TransportEventType.PeerDisconnected:
                    PeerDisconnected?.Invoke(transportEvent.Connection, transportEvent.Reason);
                    break;
                case TransportEventType.DataReceived:
                    DataReceived?.Invoke(transportEvent.Connection, transportEvent.Mode, transportEvent.Data!);
                    break;
            }
        }
    }

    /// <inheritdoc/>
    public void Shutdown()
    {
        if (!_started)
            return;

        _started = false;
        _connectionKey = null;
        _startedPort = 0;
        _clientConnectionId = 0;
        RemoteAddress = null;

        foreach (var peer in _peers.Values)
            peer.Connection.Close();

        if (_hostSocket is not null)
        {
            _hostSocket.Owner = null!;
            _hostSocket.Close();
            _hostSocket = null;
        }

        if (_clientConnection is not null)
        {
            _clientConnection.Owner = null!;
            _clientConnection.Close();
            _clientConnection = null;
        }

        _peers.Clear();
        _locallyClosing.Clear();
        _pendingEvents.Clear();

        // Deliberately NOT SteamClient.Shutdown(): the game owns the Steam lifecycle.
    }

    // ---- Transport-owned callback entry points -----------------------------
    // All of these run either from Poll (main thread, asyncCallbacks:false) or — if a game
    // misconfigured asyncCallbacks:true — from Facepunch's background pump thread. Either way
    // they only enqueue, so the user-facing contract above holds.

    private void OnPeerConnected(Connection connection, ConnectionInfo info)
    {
        if (!_started)
            return;

        var id = _nextConnectionId++;
        _peers[id] = new PeerEntry(connection, info.Identity.SteamId);
        EnqueueConnect(new TransportConnectionId(id));
    }

    private void OnPeerDisconnected(Connection connection, ConnectionInfo info)
    {
        if (!_started)
            return;

        var id = -1;
        foreach (var entry in _peers)
        {
            if (entry.Value.Connection.Id == connection.Id)
            {
                id = entry.Key;
                _peers.TryRemove(entry.Key, out _);
                break;
            }
        }

        if (id < 0)
        {
            // A client whose handshake failed before the host ever confirmed it: it was assigned
            // an id eagerly in Connect, so it can still be reported.
            if (connection.Id == _clientConnection?.Connection.Id && _clientConnectionId != 0)
                id = _clientConnectionId;
            else
                return;
        }

        var locallyClosed = _locallyClosing.TryRemove(id, out _);
        EnqueueDisconnect(new TransportConnectionId(id), MapDisconnect(info, locallyClosed));
    }

    private void OnMessageFrom(Connection connection, IntPtr data, int size)
    {
        if (!_started || size <= 0)
            return;

        int id;
        if (connection.Id == _clientConnection?.Connection.Id && _clientConnectionId != 0)
        {
            id = _clientConnectionId;
        }
        else
        {
            id = -1;
            foreach (var entry in _peers)
            {
                if (entry.Value.Connection.Id == connection.Id)
                {
                    id = entry.Key;
                    break;
                }
            }
        }

        if (id < 0)
            return;

        // Copy now: the native message buffer is released as soon as this callback returns.
        var raw = new byte[size];
        Marshal.Copy(data, raw, 0, size);

        // First byte is the sender's DeliveryMode (see the class doc comment). Only trusted for
        // in-range values; anything else falls back to ReliableOrdered semantics.
        var mode = raw[0] <= (byte)DeliveryMode.ReliableOrdered ? (DeliveryMode)raw[0] : DeliveryMode.ReliableOrdered;
        var payload = new byte[raw.Length - 1];
        raw.AsSpan(1).CopyTo(payload);

        EnqueueData(new TransportConnectionId(id), mode, payload);
    }

    // ---- Enqueue helpers (called from Poll only, main thread) --------------

    private void EnqueueConnect(TransportConnectionId connection) =>
        _pendingEvents.Enqueue(new TransportEvent { Type = TransportEventType.PeerConnected, Connection = connection });

    private void EnqueueData(TransportConnectionId connection, DeliveryMode mode, byte[] data) =>
        _pendingEvents.Enqueue(new TransportEvent { Type = TransportEventType.DataReceived, Connection = connection, Mode = mode, Data = data });

    private void EnqueueDisconnect(TransportConnectionId connection, TransportDisconnectReason reason) =>
        _pendingEvents.Enqueue(new TransportEvent { Type = TransportEventType.PeerDisconnected, Connection = connection, Reason = reason });

    // ---- Guards ------------------------------------------------------------

    private static void ThrowIfSteamNotInitialized()
    {
        if (!SteamClient.IsValid)
            throw new InvalidOperationException(
                "SteamTransport requires a Steam app context: call SteamClient.Init(appId, " +
                "asyncCallbacks: false) on the main thread before starting the transport (and " +
                "ship steam_api64.dll next to the game).");
    }

    private void ThrowIfAlreadyStarted()
    {
        if (_started)
            throw new InvalidOperationException("Transport has already been started.");
    }

    // ---- Mapping helpers ---------------------------------------------------

    private static SendType MapSend(DeliveryMode mode) => mode switch
    {
        DeliveryMode.Unreliable => SendType.Unreliable,
        DeliveryMode.Sequenced => SendType.Unreliable | SendType.NoDelay,
        DeliveryMode.ReliableUnordered => SendType.Reliable,
        DeliveryMode.ReliableOrdered => SendType.Reliable | SendType.NoNagle,
        _ => SendType.Reliable | SendType.NoNagle,
    };

    /// <summary>
    /// Maps a Steam connection status/EndReason onto the transport's disconnect reasons.
    /// Facepunch's <see cref="NetConnectionEnd"/> value ranges (verified against the package's
    /// generated enums): 1000–1999 app-defined, 3000–3999 local problem, 4000–4999 remote
    /// (4001 = Remote_Timeout, 4006 = BadProtocolVersion), 5000–5999 misc (5003 = Misc_Timeout).
    /// </summary>
    private static TransportDisconnectReason MapDisconnect(ConnectionInfo info, bool locallyClosed)
    {
        if (locallyClosed)
            return TransportDisconnectReason.ClosedByLocal;

        var endReason = (int)info.EndReason;

        if (info.State == ConnectionState.ProblemDetectedLocally)
        {
            if (endReason == (int)NetConnectionEnd.Remote_Timeout || endReason == (int)NetConnectionEnd.Misc_Timeout)
                return TransportDisconnectReason.Timeout;
            return TransportDisconnectReason.ConnectionFailed;
        }

        if (endReason == (int)NetConnectionEnd.Remote_Timeout || endReason == (int)NetConnectionEnd.Misc_Timeout)
            return TransportDisconnectReason.Timeout;
        if (endReason == (int)NetConnectionEnd.Remote_BadProtocolVersion)
            return TransportDisconnectReason.InvalidProtocol;
        if (endReason is >= (int)NetConnectionEnd.App_Min and <= (int)NetConnectionEnd.App_Max)
            return TransportDisconnectReason.Rejected;
        if (endReason is >= (int)NetConnectionEnd.Remote_Min and <= (int)NetConnectionEnd.Remote_Max)
            return TransportDisconnectReason.ClosedByRemote;

        return TransportDisconnectReason.Unknown;
    }

    /// <summary>One open Steam connection as seen by this transport.</summary>
    /// <param name="Connection">The Facepunch connection handle (uint Steam handle inside).</param>
    /// <param name="SteamId">The remote peer's SteamId from the connection info.</param>
    private sealed record PeerEntry(Steamworks.Data.Connection Connection, SteamId SteamId);

    // ---- Host side ----------------------------------------------------------
    // Note on base calls: SocketManager.OnConnected assigns the receive poll group and
    // SocketManager.OnDisconnected cleans up — overriding without base would break message flow.

    private sealed class HostSocketManager : SocketManager
    {
        public SteamTransport Owner { get; set; } = null!;

        /// <summary>
        /// No per-connection key verification exists in the current API (class doc comment):
        /// accept everything, Steam identity is the authentication. Not calling base on purpose:
        /// the default with a null Interface would also Accept, this keeps the auth TODO visible.
        /// </summary>
        public override void OnConnecting(Connection connection, ConnectionInfo info) =>
            connection.Accept();

        public override void OnConnected(Connection connection, ConnectionInfo info)
        {
            base.OnConnected(connection, info);
            Owner.OnPeerConnected(connection, info);
        }

        public override void OnDisconnected(Connection connection, ConnectionInfo info)
        {
            base.OnDisconnected(connection, info);
            Owner.OnPeerDisconnected(connection, info);
        }

        public override void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel) =>
            Owner.OnMessageFrom(connection, data, size);
    }

    // ---- Client side ----------------------------------------------------------
    // ConnectionManager keeps its own Connected/Connecting flags in the base implementations,
    // which is why OnConnected/OnDisconnected call base first here.

    private sealed class ClientConnectionManager : ConnectionManager
    {
        public SteamTransport Owner { get; set; } = null!;

        public override void OnConnected(ConnectionInfo info)
        {
            base.OnConnected(info);
            Owner.OnPeerConnected(Connection, info);
        }

        public override void OnDisconnected(ConnectionInfo info)
        {
            base.OnDisconnected(info);
            Owner.OnPeerDisconnected(Connection, info);
        }

        public override void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel) =>
            Owner.OnMessageFrom(Connection, data, size);
    }
}
