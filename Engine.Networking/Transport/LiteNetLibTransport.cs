using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.ExceptionServices;
using LiteNetLib;
using LiteNetLib.Layers;
using LiteNetLib.Utils;

namespace Engine.Networking.Transport;

/// <summary>
/// <see cref="ITransport"/> implementation over LiteNetLib's <see cref="NetManager"/> (UDP).
/// </summary>
/// <remarks>
/// <para>
/// THREADING CONTRACT — the #1 LiteNetLib integration trap:
/// LiteNetLib's <see cref="NetManager"/> does socket I/O and keepalive processing on an
/// internal logic thread, and depending on its <c>UnsyncedEvents</c> /
/// <c>UnsyncedReceiveEvent</c> flags it may invoke <see cref="INetEventListener"/>
/// callbacks on that thread. This wrapper therefore enforces two rules:
/// </para>
/// <list type="number">
///   <item>
///   <b>No user code ever runs on LiteNetLib's thread.</b> Every listener callback only
///   copies its payload (the <c>NetPacketReader</c> is recycled right after the callback
///   returns, so nothing from it may escape) and enqueues a <see cref="TransportEvent"/>
///   into a thread-safe <see cref="ConcurrentQueue{T}"/>, then returns immediately.
///   </item>
///   <item>
///   <b>User events fire exclusively from <see cref="Poll"/>.</b> The game calls Poll on
///   its main thread; Poll drives the underlying <c>NetManager</c> and then drains the
///   queue, raising <see cref="ITransport.PeerConnected"/>,
///   <see cref="ITransport.PeerDisconnected"/> and <see cref="ITransport.DataReceived"/>
///   on the caller's thread. The <c>UnsyncedEvents</c> family of flags is left at the
///   (thread-safe) defaults — and even if they were flipped, this wrapper still holds
///   the contract, because the listener would only enqueue instead of calling user code.
///   </item>
/// </list>
/// </remarks>
/// <remarks>
/// <para>
/// <b>NAT PUNCH (opt-in)</b> — the same wrapper can play all three roles of a NAT
/// traversal over LiteNetLib's <c>NatPunchModule</c>:
/// </para>
/// <list type="number">
///   <item>The punch server (introducer) runs <see cref="StartNatPunchServer"/> on some
///   reachable machine (often this very transport, alongside a host).</item>
///   <item>The host (already started with <see cref="StartHost"/>) calls
///   <see cref="RegisterWithPunchServer"/>, handing out its punch token.</item>
///   <item>The client calls <see cref="ConnectWithNatPunch"/> instead of
///   <see cref="Connect"/>; the punch server introduces the two, both sides punch a NAT
///   hole, and the transport automatically opens the real connection to the punched
///   endpoint. Callers see the attempt as a <see cref="NatPunchResult"/> (success or a
///   timeout failure) and the connection itself as the usual
///   <see cref="ITransport.PeerConnected"/> — nothing about the queue contract changes:
///   punch results are also only ever raised from <see cref="Poll"/>.</item>
/// </list>
/// <para>
/// <b>ENCRYPTION (opt-in)</b> — construct the transport with a pre-shared key (string or
/// 16-byte array) to enable XTEA packet encryption on both sides
/// (<see cref="XteaPacketLayer"/> over LiteNetLib's packet-layer mechanism; 2.1.5 injects
/// the layer via the <c>NetManager</c> constructor, so the key must be known at
/// construction time). No key means unencrypted packets and keeps existing callers
/// unchanged.
/// </para>
/// </remarks>
public sealed class LiteNetLibTransport : ITransport, INetEventListener, INatPunchListener
{
    private readonly NetManager _manager;
    private readonly ConcurrentQueue<TransportEvent> _pendingEvents = new();
    private readonly ConcurrentDictionary<int, LiteNetPeer> _peers = new();

    /// <summary>Key required by the host before accepting a connection; null accepts anyone.</summary>
    private string? _connectionKey;

    /// <summary>True between a successful Start/Connect and Shutdown.</summary>
    private bool _started;

    /// <summary>Port passed to StartHost/StartNatPunchServer; 0 for client mode.</summary>
    private int _startedPort;

    // ---- NAT punch state (all of it only ever touched from Poll / punch callbacks,
    // which run on the main thread — see the threading contract above) ----

    /// <summary>Introducer role active on this transport's socket.</summary>
    private bool _punchServerMode;

    /// <summary>Started via StartNatPunchServer only: game connections are rejected.</summary>
    private bool _punchServerOnly;

    /// <summary>
    /// Optional public host endpoint advertised to remote clients when the registered
    /// host's observed source address is private (punch server co-located with the host).
    /// The host's own introduction packet still goes to its observed source endpoint.
    /// </summary>
    private IPEndPoint? _punchServerAdvertisedHostEndpoint;

    /// <summary>Registered hosts by punch token (punch server side).</summary>
    private readonly Dictionary<string, PunchHostEntry> _punchHosts = new();

    /// <summary>Client punch-connect in flight, with watchdog deadline.</summary>
    private PunchConnectRequest? _punchConnectPending;

    /// <summary>Host punch registration in flight, with watchdog deadline.</summary>
    private PunchRegisterRequest? _punchRegisterPending;

    /// <summary>How long a punch attempt may take before we report failure.</summary>
    private static readonly TimeSpan PunchTimeout = TimeSpan.FromSeconds(15);

    /// <summary>How long the punch server remembers a registered host entry.</summary>
    private static readonly TimeSpan PunchHostEntryLifetime = TimeSpan.FromSeconds(30);

    /// <summary>Internal role markers prepended to the caller's punch token.</summary>
    private const string HostTokenPrefix = "h:";

    private const string ClientTokenPrefix = "c:";

    /// <summary>Room for the role prefix while staying well under NatPunchModule.MaxTokenLength.</summary>
    private const int MaxPunchTokenLength = 128;

    public event Action<TransportConnectionId>? PeerConnected;
    public event Action<TransportConnectionId, TransportDisconnectReason>? PeerDisconnected;
    public event Action<TransportConnectionId, DeliveryMode, byte[]>? DataReceived;

    /// <summary>
    /// Raised from <see cref="Poll"/> once per NAT punch attempt: success (with the punched
    /// remote end point) or failure (with the reason, e.g. timeout).
    /// </summary>
    public event Action<NatPunchResult>? NatPunchResult;

    public LiteNetLibTransport()
        : this(encryptionKey: (byte[]?)null)
    {
    }

    /// <summary>
    /// Creates the transport with XTEA packet encryption enabled. Host and client must be
    /// given the same key (any non-empty string; see <see cref="XteaPacketLayer.KeyFromString"/>).
    /// </summary>
    public LiteNetLibTransport(string? encryptionKey)
        : this(encryptionKey is null ? null : XteaPacketLayer.KeyFromString(encryptionKey))
    {
    }

    /// <summary>
    /// Creates the transport with XTEA packet encryption enabled using a raw 128-bit key
    /// (exactly 16 bytes). LiteNetLib 2.1.5 only accepts a packet layer in the
    /// <c>NetManager</c> constructor, which is why the key lives here and not on
    /// StartHost/Connect.
    /// </summary>
    public LiteNetLibTransport(byte[]? encryptionKey)
    {
        _manager = new NetManager(this, encryptionKey is null ? null : new XteaPacketLayer(encryptionKey))
        {
            // Readers are recycled automatically once the listener callback returns;
            // we copy the payload inside the callback, so nothing escapes stale.
            AutoRecycle = true,
            // Keep the default: listener callbacks are dispatched from PollEvents()
            // (which Poll() calls), not thrown at us from the logic thread. The queue
            // below makes this safe even if a future LiteNetLib version changes that.
            UnsyncedEvents = false,
            UnsyncedReceiveEvent = false,
            UnsyncedDeliveryEvent = false,
            // NAT punch is wired unconditionally: NatPunchEnabled is checked per received
            // packet (cheap), the module queues its events for PollEvents() exactly like
            // the manager itself, and unused punch costs nothing. The public punch API
            // below is what makes it opt-in from the caller's point of view.
            NatPunchEnabled = true,
        };
        _manager.NatPunchModule.UnsyncedEvents = false;
        _manager.NatPunchModule.Init(this);
    }

    /// <summary>
    /// Seconds of complete silence (no packets at all, <b>including</b>
    /// LiteNetLib's own keepalive pings — LiteNetLib pings every
    /// <c>PingInterval</c> ms, so this only fires when a peer is truly gone)
    /// after which a peer is force-disconnected and
    /// <see cref="ITransport.PeerDisconnected"/> fires with
    /// <see cref="TransportDisconnectReason.Timeout"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Maps 1:1 onto LiteNetLib's <c>NetManager.DisconnectTimeout</c>: per the
    /// 2.1.5 decompile it is a public <c>int</c> field <b>in milliseconds</b>
    /// (default 5000 ms = 5 s), read live by <c>NetPeer.Update</c>, which
    /// accumulates <c>TimeSinceLastPacket</c> (milliseconds, fed from the
    /// manager's internal update thread) and force-disconnects the peer with
    /// <c>DisconnectReason.Timeout</c> once it exceeds the field.
    /// </para>
    /// <para>
    /// Set it any time before <see cref="StartHost"/> / <see cref="Connect"/>.
    /// Changing it mid-session also takes effect (LiteNetLib reads the field on
    /// every peer update), but pre-start is the supported window; each side of
    /// a connection uses its own value, so host and client may differ.
    /// </para>
    /// </remarks>
    public double TimeoutSeconds
    {
        get => _manager.DisconnectTimeout / 1000.0;
        set
        {
            if(value <= 0)
                throw new ArgumentOutOfRangeException(nameof(value), "The disconnect timeout must be positive.");
            _manager.DisconnectTimeout = (int)Math.Ceiling(value * 1000.0);
        }
    }

    /// <inheritdoc/>
    public void StartHost(int port, string? connectionKey = null)
    {
        ThrowIfAlreadyStarted();
        _connectionKey = connectionKey;
        if (!_manager.Start(port))
            throw new InvalidOperationException($"LiteNetLibTransport could not start host on port {port}.");
        _startedPort = port;
        _started = true;
    }

    /// <inheritdoc/>
    public void Connect(string host, int port, string? connectionKey = null)
    {
        ThrowIfAlreadyStarted();
        // Start() binds the local socket; it does not listen for anything in client mode.
        if (!_manager.Start())
            throw new InvalidOperationException("LiteNetLibTransport could not start client socket.");
        _connectionKey = connectionKey;
        _startedPort = 0;
        _manager.Connect(host, port, connectionKey ?? string.Empty);
        _started = true;
    }

    /// <summary>
    /// Runs the introducer role of the NAT punch protocol on this transport's socket
    /// (a "punch server" / mediator). Call either before anything else (the transport
    /// becomes a dedicated punch server that rejects game connections) or after
    /// <see cref="StartHost"/> with the <b>same</b> port (the host socket then also
    /// introduces peers — LiteNetLib gives a transport exactly one socket, so the punch
    /// server cannot live on a second port of the same instance).
    /// </summary>
    public void StartNatPunchServer(int port) => StartNatPunchServer(port, advertisedHostEndpoint: null);

    /// <summary>
    /// Same as <see cref="StartNatPunchServer(int)"/>, but when <paramref name="advertisedHostEndpoint"/>
    /// is set, any host registration whose observed source address is private/loopback/link-local
    /// (the punch server is running on the host's own LAN, so it sees the host's LAN address) is
    /// advertised to clients with <paramref name="advertisedHostEndpoint"/> as its public endpoint.
    /// Clients are never substituted, the host's internal endpoint is preserved, and the host's
    /// own introduction packet is still sent to its observed source endpoint so hairpinning the
    /// public address is not required on the host side.
    /// </summary>
    public void StartNatPunchServer(int port, IPEndPoint? advertisedHostEndpoint)
    {
        if (_started)
        {
            if (_startedPort != port)
                throw new InvalidOperationException(
                    "The punch server must use the same port as the transport's existing socket " +
                    "(LiteNetLib binds one socket per transport). Call StartNatPunchServer before " +
                    "StartHost, or with the host's port.");
            _punchServerMode = true;
            _punchServerAdvertisedHostEndpoint = advertisedHostEndpoint;
            return;
        }

        if (!_manager.Start(port))
            throw new InvalidOperationException($"LiteNetLibTransport could not start punch server on port {port}.");
        _startedPort = port;
        _punchServerMode = true;
        _punchServerAdvertisedHostEndpoint = advertisedHostEndpoint;
        _punchServerOnly = true;
        _started = true;
    }

    /// <summary>
    /// True when <paramref name="address"/> is not globally routable: RFC1918 private
    /// IPv4 (10/8, 172.16/12, 192.168/16), loopback, link-local (169.254/16, fe80::/10),
    /// IPv6 unique-local (fc00::/7), or the unspecified/this-network range (0/8).
    /// IPv4-mapped IPv6 addresses are classified by their IPv4 form.
    /// </summary>
    public static bool IsPrivateOrLocalAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address))
            return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254)
                || bytes[0] == 0;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal)
                return true;
            var bytes = address.GetAddressBytes();
            return (bytes[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    /// <summary>
    /// Host side of NAT punch: registers this (already started) host with the punch server
    /// under <paramref name="punchToken"/>, so clients that present the same token get
    /// introduced to us. A <see cref="NatPunchResult"/> is raised from <see cref="Poll"/>
    /// when the first client's punch reaches us, or after a timeout if the punch server
    /// was unreachable. Safe to call again to refresh/repair the registration.
    /// </summary>
    public void RegisterWithPunchServer(string punchServerHost, int punchServerPort, string punchToken)
    {
        if (!_started)
            throw new InvalidOperationException("RegisterWithPunchServer requires StartHost to have been called first.");
        ValidatePunchToken(punchToken);

        _punchRegisterTarget = new PunchRegisterTarget(punchServerHost, punchServerPort, punchToken);
        _punchRegisterPending = new PunchRegisterRequest(DateTime.UtcNow + PunchTimeout);
        _punchRegisterNextRefreshUtc = DateTime.UtcNow + PunchRefreshInterval;
        _manager.NatPunchModule.SendNatIntroduceRequest(punchServerHost, punchServerPort, HostTokenPrefix + punchToken);
    }

    /// <summary>
    /// Client side of NAT punch: asks the punch server to introduce us to the host that
    /// registered under <paramref name="punchToken"/>. The transport then opens the real
    /// connection automatically once the hole is punched, so the caller observes the
    /// normal <see cref="ITransport.PeerConnected"/> flow plus one
    /// <see cref="NatPunchResult"/> event. On punch timeout a <see cref="NatPunchResult"/>
    /// failure is raised; if <paramref name="hostIp"/> was given, a direct connect to
    /// <paramref name="hostIp"/>:<paramref name="hostPort"/> is attempted as a fallback.
    /// </summary>
    /// <param name="hostIp">
    /// Optional known public IP of the host — used only as a direct-connect fallback if
    /// the punch times out. Pass null for a pure punch connect.
    /// </param>
    public void ConnectWithNatPunch(string? hostIp, int hostPort, string punchServerHost, int punchServerPort, string punchToken, string? connectionKey = null)
    {
        ThrowIfAlreadyStarted();
        ValidatePunchToken(punchToken);

        if (!_manager.Start())
            throw new InvalidOperationException("LiteNetLibTransport could not start client socket.");
        _connectionKey = connectionKey;
        _startedPort = 0;
        _started = true;

        _punchConnectPending = new PunchConnectRequest(hostIp, hostPort, connectionKey, DateTime.UtcNow + PunchTimeout);
        _manager.NatPunchModule.SendNatIntroduceRequest(punchServerHost, punchServerPort, ClientTokenPrefix + punchToken);
    }

    /// <inheritdoc/>
    public void Disconnect(TransportConnectionId connection)
    {
        if (_peers.TryRemove(connection.Value, out var peer))
            peer.Disconnect();
    }

    /// <inheritdoc/>
    public void Send(TransportConnectionId connection, ReadOnlySpan<byte> data, DeliveryMode mode = DeliveryMode.ReliableOrdered)
    {
        if (!_peers.TryGetValue(connection.Value, out var peer))
            throw new ArgumentException($"No open connection with id {connection.Value}.", nameof(connection));

        // LiteNetPeer-level send: single default channel (NetManager ships one QoS
        // channel by default; per-channel QoS routing is a later-phase concern).
        peer.Send(data, MapDelivery(mode));
    }

    /// <summary>
    /// Drive the network stack and raise pending events.
    /// MUST be called from the game's main thread — see the class doc comment.
    /// </summary>
    public void Poll()
    {
        if (_started)
        {
            _manager.PollEvents();
            PollNatPunchModule();
            CheckPunchTimeouts();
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
                case TransportEventType.NatPunchSucceeded:
                    NatPunchResult?.Invoke(new NatPunchResult(true, transportEvent.RemoteEndPoint, null));
                    break;
                case TransportEventType.NatPunchFailed:
                    NatPunchResult?.Invoke(new NatPunchResult(false, null, transportEvent.Error));
                    break;
            }
        }
    }

    /// <summary>
    /// Dispatches the punch module's queued events (main thread, <c>UnsyncedEvents=false</c>),
    /// which drives <see cref="INatPunchListener.OnNatIntroductionRequest"/> /
    /// <see cref="INatPunchListener.OnNatIntroductionSuccess"/> below. A punch-server crash
    /// must never break the game loop, so exceptions degrade to a punch-failure event.
    /// </summary>
    private void PollNatPunchModule()
    {
        try
        {
            _manager.NatPunchModule.PollEvents();
        }
        catch (Exception exception)
        {
            _punchConnectPending = null;
            _punchRegisterPending = null;
            _pendingEvents.Enqueue(new TransportEvent
            {
                Type = TransportEventType.NatPunchFailed,
                Connection = default,
                Error = exception.Message,
            });
        }
    }

    /// <summary>Watchdog: punch attempts that produced no success event fail here.</summary>
    private void CheckPunchTimeouts()
    {
        var now = DateTime.UtcNow;

        if (_punchConnectPending is { } connect && now >= connect.DeadlineUtc)
        {
            _punchConnectPending = null;
            _pendingEvents.Enqueue(new TransportEvent
            {
                Type = TransportEventType.NatPunchFailed,
                Connection = default,
                Error = "NAT punch timed out (no introduction success from the punch server).",
            });

            // Direct-connect fallback for a known public host address.
            if (connect.HostIp is not null && _peers.IsEmpty)
                _manager.Connect(connect.HostIp, connect.HostPort, connect.ConnectionKey ?? string.Empty);
        }

        if (_punchRegisterPending is { } register && now >= register.DeadlineUtc)
        {
            // Registration is fire-and-forget and a host naturally waits for a
            // client to ask for it (the punch server only confirms when it
            // introduces the first client), so a quiet registration is not a
            // failure. Keep the entry alive by refreshing below instead.
            _punchRegisterPending = null;
        }

        if (_punchRegisterTarget is { } target && now >= _punchRegisterNextRefreshUtc)
        {
            _punchRegisterNextRefreshUtc = now + PunchRefreshInterval;
            try
            {
                _manager.NatPunchModule.SendNatIntroduceRequest(
                    target.ServerHost, target.ServerPort, HostTokenPrefix + target.Token);
            }
            catch (Exception exception)
            {
                _pendingEvents.Enqueue(new TransportEvent
                {
                    Type = TransportEventType.NatPunchFailed,
                    Connection = default,
                    Error = $"NAT punch registration refresh failed: {exception.Message}",
                });
            }
        }
    }

    /// <inheritdoc/>
    public void Shutdown()
    {
        if (!_started)
            return;

        _started = false;
        _startedPort = 0;
        _punchServerMode = false;
        _punchServerOnly = false;
        _punchServerAdvertisedHostEndpoint = null;
        _punchConnectPending = null;
        _punchRegisterPending = null;
        _punchRegisterTarget = null;
        _punchHosts.Clear();
        _manager.DisconnectAll();
        _manager.Stop();
        _peers.Clear();
        _pendingEvents.Clear();
    }

    private void ThrowIfAlreadyStarted()
    {
        if (_started)
            throw new InvalidOperationException("Transport has already been started.");
    }

    private void EnqueueConnect(TransportConnectionId connection) =>
        _pendingEvents.Enqueue(new TransportEvent { Type = TransportEventType.PeerConnected, Connection = connection });

    private void EnqueueData(TransportConnectionId connection, DeliveryMode mode, byte[] data) =>
        _pendingEvents.Enqueue(new TransportEvent { Type = TransportEventType.DataReceived, Connection = connection, Mode = mode, Data = data });

    private void EnqueueDisconnect(TransportConnectionId connection, TransportDisconnectReason reason) =>
        _pendingEvents.Enqueue(new TransportEvent { Type = TransportEventType.PeerDisconnected, Connection = connection, Reason = reason });

    private static DeliveryMethod MapDelivery(DeliveryMode mode) => mode switch
    {
        DeliveryMode.Unreliable => DeliveryMethod.Unreliable,
        DeliveryMode.Sequenced => DeliveryMethod.Sequenced,
        DeliveryMode.ReliableUnordered => DeliveryMethod.ReliableUnordered,
        DeliveryMode.ReliableOrdered => DeliveryMethod.ReliableOrdered,
        _ => DeliveryMethod.ReliableOrdered,
    };

    private static DeliveryMode MapDeliveryInverse(DeliveryMethod method) => method switch
    {
        DeliveryMethod.Unreliable => DeliveryMode.Unreliable,
        DeliveryMethod.Sequenced => DeliveryMode.Sequenced,
        DeliveryMethod.ReliableUnordered => DeliveryMode.ReliableUnordered,
        DeliveryMethod.ReliableOrdered => DeliveryMode.ReliableOrdered,
        _ => DeliveryMode.ReliableOrdered,
    };

    private static TransportDisconnectReason MapDisconnect(DisconnectReason reason) => reason switch
    {
        DisconnectReason.RemoteConnectionClose => TransportDisconnectReason.ClosedByRemote,
        DisconnectReason.DisconnectPeerCalled => TransportDisconnectReason.ClosedByLocal,
        DisconnectReason.Timeout => TransportDisconnectReason.Timeout,
        DisconnectReason.ConnectionFailed => TransportDisconnectReason.ConnectionFailed,
        DisconnectReason.HostUnreachable => TransportDisconnectReason.HostUnreachable,
        DisconnectReason.NetworkUnreachable => TransportDisconnectReason.NetworkUnreachable,
        DisconnectReason.ConnectionRejected => TransportDisconnectReason.Rejected,
        DisconnectReason.InvalidProtocol => TransportDisconnectReason.InvalidProtocol,
        DisconnectReason.UnknownHost => TransportDisconnectReason.Unknown,
        _ => TransportDisconnectReason.Unknown,
    };

    // ---- INetEventListener -------------------------------------------------
    // All of these may run on LiteNetLib's internal logic thread. They MUST only
    // enqueue: no user callbacks, no exception escaping, no heavy work.

    /// <inheritdoc cref="INetEventListener.OnPeerConnected"/>
    void INetEventListener.OnPeerConnected(NetPeer peer)
    {
        _peers[peer.Id] = peer;
        EnqueueConnect(new TransportConnectionId(peer.Id));
    }

    /// <inheritdoc cref="INetEventListener.OnPeerDisconnected"/>
    void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        _peers.TryRemove(peer.Id, out _);
        EnqueueDisconnect(new TransportConnectionId(peer.Id), MapDisconnect(disconnectInfo.Reason));
    }

    /// <inheritdoc cref="INetEventListener.OnNetworkReceive"/>
    void INetEventListener.OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        // Copy now: the reader is recycled as soon as this callback returns.
        byte[] data = reader.GetRemainingBytesSpan().ToArray();
        EnqueueData(new TransportConnectionId(peer.Id), MapDeliveryInverse(deliveryMethod), data);
    }

    /// <inheritdoc cref="INetEventListener.OnConnectionRequest"/>
    void INetEventListener.OnConnectionRequest(ConnectionRequest request)
    {
        try
        {
            // A dedicated punch server only introduces peers; it never hosts a session.
            if (_punchServerOnly)
            {
                request.Reject();
                return;
            }

            if (_connectionKey is not null)
                request.AcceptIfKey(_connectionKey);
            else
                request.Accept();
        }
        catch (ArgumentException)
        {
            // AcceptIfKey throws when the client's key does not match the host key.
            request.Reject();
        }
    }

    // ---- INatPunchListener -------------------------------------------------
    // Both callbacks fire from PollNatPunchModule() (NatPunchModule.PollEvents) on the
    // main thread because the module's UnsyncedEvents stays false — same contract as the
    // NetManager listener above. No exception may escape either callback.

    /// <summary>Host registration record kept by the punch server role.</summary>
    private sealed record PunchHostEntry(IPEndPoint Internal, IPEndPoint External, DateTime LastSeenUtc);

    /// <summary>Client punch connect in flight.</summary>
    private sealed record PunchConnectRequest(string? HostIp, int HostPort, string? ConnectionKey, DateTime DeadlineUtc);

    /// <summary>Host punch registration in flight.</summary>
    private sealed record PunchRegisterRequest(DateTime DeadlineUtc);

    /// <summary>
    /// Live host registration target: re-sent every <see cref="PunchRefreshInterval"/>
    /// so the punch server's 30 s host-entry lifetime never expires while a host
    /// waits for a friend to type the room code.
    /// </summary>
    private sealed record PunchRegisterTarget(string ServerHost, int ServerPort, string Token);

    private PunchRegisterTarget? _punchRegisterTarget;
    private DateTime _punchRegisterNextRefreshUtc;
    private static readonly TimeSpan PunchRefreshInterval = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Wire-compatible builder for LiteNetLib 2.1.5's private
    /// <c>NatPunchModule.NatIntroduceResponsePacket</c>. Used only for the advertised-host
    /// substitution path, where the host's advertised public endpoint differs from the
    /// observed endpoint its introduction packet must be sent to.
    /// </summary>
    private readonly NatIntroduceResponsePacketProcessor _natIntroduceResponseProcessor = new();
    private readonly NetDataWriter _natIntroduceResponseWriter = new();
    private MethodInfo? _natPunchSendRawMethod;

    /// <summary>Mirror of LiteNetLib's private NatIntroduceResponsePacket (same property order/types).</summary>
    private sealed class NatIntroduceResponsePacket
    {
        public IPEndPoint Internal { get; set; } = null!;

        public IPEndPoint External { get; set; } = null!;

        public string Token { get; set; } = string.Empty;
    }

    /// <summary>
    /// NetPacketProcessor hashes the packet type name via FNV-1a. LiteNetLib's NAT punch
    /// response DTO is private, so override the hash to match its type name and reuse the
    /// public serializer for the payload bytes.
    /// </summary>
    private sealed class NatIntroduceResponsePacketProcessor : NetPacketProcessor
    {
        private const string ResponsePacketTypeName = "LiteNetLib.NatPunchModule+NatIntroduceResponsePacket";
        private static readonly ulong ResponsePacketHash = ComputeTypeHash(ResponsePacketTypeName);

        public NatIntroduceResponsePacketProcessor()
            : base(256)
        {
        }

        protected override ulong GetHash<T>() => ResponsePacketHash;

        private static ulong ComputeTypeHash(string typeName)
        {
            const ulong offsetBasis = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;
            ulong hash = offsetBasis;
            foreach (char c in typeName)
            {
                hash ^= c;
                hash *= prime;
            }
            return hash;
        }
    }

    /// <summary>
    /// Sends one NAT introduction response packet to <paramref name="target"/> using the
    /// same wire format and socket (including any packet layer) as NatPunchModule.NatIntroduce.
    /// LiteNetLib 2.1.5's NatIntroduce ties the target of the host-side introduction to the
    /// host's advertised external endpoint, so it cannot advertise a substituted public
    /// endpoint while still delivering the host's own packet to its observed LAN endpoint.
    /// </summary>
    private void SendNatIntroduceResponse(IPEndPoint target, IPEndPoint internalEndPoint, IPEndPoint externalEndPoint, string token)
    {
        _natIntroduceResponseWriter.Reset();
        _natIntroduceResponseWriter.Put((byte)17); // LiteNetLib PacketProperty.NatMessage
        _natIntroduceResponseProcessor.Write(_natIntroduceResponseWriter, new NatIntroduceResponsePacket
        {
            Internal = internalEndPoint,
            External = externalEndPoint,
            Token = token,
        });

        _natPunchSendRawMethod ??= ResolveNatPunchSendRawMethod();
        try
        {
            _natPunchSendRawMethod.Invoke(
                _manager,
                new object[] { _natIntroduceResponseWriter.Data, 0, _natIntroduceResponseWriter.Length, target });
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
        }
    }

    private static MethodInfo ResolveNatPunchSendRawMethod()
    {
        for (var type = typeof(NetManager); type is not null; type = type.BaseType)
        {
            var method = type.GetMethod(
                "SendRaw",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                binder: null,
                types: new[] { typeof(byte[]), typeof(int), typeof(int), typeof(IPEndPoint) },
                modifiers: null);
            if (method is not null)
                return method;
        }

        throw new InvalidOperationException(
            "LiteNetLib NetManager.SendRaw(byte[], int, int, IPEndPoint) was not found; " +
            "the advertised-host NAT punch substitution requires LiteNetLib 2.1.5 internals.");
    }

    /// <inheritdoc cref="INatPunchListener.OnNatIntroductionRequest"/>
    void INatPunchListener.OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
    {
        if (!_punchServerMode)
            return;

        var now = DateTime.UtcNow;
        if (token.StartsWith(HostTokenPrefix, StringComparison.Ordinal))
        {
            // Host registering (or refreshing): remember both of its end points. Entries
            // are kept so several clients can be introduced to the same host over time.
            var punchToken = token[HostTokenPrefix.Length..];
            _punchHosts[punchToken] = new PunchHostEntry(localEndPoint, remoteEndPoint, now);
            PrunePunchHosts(now);
            Engine.Core.Utilities.Log.Info(
                $"[NatPunch] Host token '{punchToken}' registered: internal {localEndPoint}, external {remoteEndPoint}");
        }
        else if (token.StartsWith(ClientTokenPrefix, StringComparison.Ordinal))
        {
            var punchToken = token[ClientTokenPrefix.Length..];
            Engine.Core.Utilities.Log.Info(
                $"[NatPunch] Client punch request for token '{punchToken}' from {remoteEndPoint} (local {localEndPoint})");
            if (_punchHosts.TryGetValue(punchToken, out var host) && now - host.LastSeenUtc <= PunchHostEntryLifetime)
            {
                _punchHosts[punchToken] = host with { LastSeenUtc = now };
                // Introduce: the stored host to this client. Each side will punch a hole
                // and report success through OnNatIntroductionSuccess.
                var advertisedHost = _punchServerAdvertisedHostEndpoint;
                if (advertisedHost is not null && IsPrivateOrLocalAddress(host.External.Address))
                {
                    // Co-located punch server: the host registered from its private LAN
                    // address. Advertise the configured public host endpoint to the client,
                    // but send the host's own introduction to its observed source endpoint
                    // (hairpinning the public address from the LAN often fails).
                    SendNatIntroduceResponse(remoteEndPoint, host.Internal, advertisedHost, token);
                    SendNatIntroduceResponse(host.External, localEndPoint, remoteEndPoint, token);
                    Engine.Core.Utilities.Log.Info(
                        $"[NatPunch] Introduction sent for token '{punchToken}': host {host.Internal}/{advertisedHost} <-> client {localEndPoint}/{remoteEndPoint} " +
                        $"(host public substituted for private source {host.External}; host packet sent to {host.External})");
                }
                else
                {
                    _manager.NatPunchModule.NatIntroduce(host.Internal, host.External, localEndPoint, remoteEndPoint, token);
                    Engine.Core.Utilities.Log.Info(
                        $"[NatPunch] Introduction sent for token '{punchToken}': host {host.Internal}/{host.External} <-> client {localEndPoint}/{remoteEndPoint}");
                }
            }
            else
            {
                Engine.Core.Utilities.Log.Info(
                    $"[NatPunch] No live host registered for token '{punchToken}' (client {remoteEndPoint} must wait/retry)");
            }

            // Unknown or expired token: ignore — the client's own watchdog reports the
            // failure via NatPunchFailed.
        }
    }

    /// <inheritdoc cref="INatPunchListener.OnNatIntroductionSuccess"/>
    void INatPunchListener.OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType addressType, string token)
    {
        // Surface the punch result first so callers learn the hole is open before
        // PeerConnected (which needs the connection handshake to finish) arrives.
        _pendingEvents.Enqueue(new TransportEvent
        {
            Type = TransportEventType.NatPunchSucceeded,
            Connection = default,
            RemoteEndPoint = targetEndPoint.ToString(),
        });

        if (_punchConnectPending is { } pending)
        {
            _punchConnectPending = null;
            try
            {
                // The hole is punched — open the actual connection now. PeerConnected
                // then fires as usual once the handshake completes.
                _manager.Connect(targetEndPoint, pending.ConnectionKey ?? string.Empty);
            }
            catch (Exception exception)
            {
                _pendingEvents.Enqueue(new TransportEvent
                {
                    Type = TransportEventType.NatPunchFailed,
                    Connection = default,
                    Error = $"NAT punch succeeded but the connect failed: {exception.Message}",
                });
            }
        }
    }

    private void PrunePunchHosts(DateTime now)
    {
        List<string>? expired = null;
        foreach (var (token, entry) in _punchHosts)
        {
            if (now - entry.LastSeenUtc > PunchHostEntryLifetime)
                (expired ??= new List<string>()).Add(token);
        }

        if (expired is not null)
        {
            foreach (var token in expired)
                _punchHosts.Remove(token);
        }
    }

    private static void ValidatePunchToken(string punchToken)
    {
        if (string.IsNullOrEmpty(punchToken))
            throw new ArgumentException("Punch token must not be empty.", nameof(punchToken));
        if (punchToken.Length > MaxPunchTokenLength)
            throw new ArgumentException(
                $"Punch token must be at most {MaxPunchTokenLength} characters (we prepend a role marker and " +
                "must stay under LiteNetLib's NatPunchModule.MaxTokenLength).",
                nameof(punchToken));
    }

    // Events we deliberately do not surface in Phase 1; keep them as no-ops so the
    // listener stays complete and a future transport needs no interface churn.

    void INetEventListener.OnNetworkError(IPEndPoint endPoint, SocketError socketError) { }

    void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) { }

    void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency) { }

    void INetEventListener.OnMessageDelivered(NetPeer peer, object userData) { }

    void INetEventListener.OnPeerAddressChanged(NetPeer peer, IPEndPoint previousAddress) { }
}
