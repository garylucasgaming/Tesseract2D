using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Networking.Id;
using Engine.Networking.Replication;
using Engine.Networking.Rpc;
using Engine.Networking.Transport;

namespace Engine.Networking.Session;

/// <summary>
/// Listen-server / client session orchestration (Networking-Plan Phase 1 item
/// 5, "Hosting"). A <see cref="GlobalManager"/> that owns the transports, pumps
/// them on the main thread every frame, and routes transport events into
/// <see cref="NetworkComponentSystem"/> (replication, spawn/despawn packets)
/// and <see cref="NetworkIdManager"/> (Guid ↔ wire-id mapping). It owns no
/// protocol logic of its own — it is wiring and lifecycle only.
/// </summary>
/// <remarks>
/// <para><b>Topology (per the plan's Hosting section):</b> a listen server runs
/// the normal game loop; its server transport listens on a port, and the
/// host's own player connects over loopback as a completely normal client.
/// Server code therefore has exactly one connection path. On a remote machine
/// the session runs client-only: a single transport connected to the server.</para>
/// <para><b>Main-thread rule:</b> transport events are only surfaced from
/// <see cref="ITransport.Poll"/>, and the session calls Poll from its
/// <see cref="GlobalManager.Update"/> — so every handler below (including the
/// spawn packet sends and the snapshot apply path) runs on the game thread and
/// no locking is needed anywhere downstream.</para>
/// <para><b>Opt-in:</b> no engine, editor, or GameHost hooks are involved.
/// Games opt in by creating the session through the static factories (which
/// register it, plus <see cref="NetworkComponentSystem"/> and
/// <see cref="NetworkIdManager"/> when absent, on the host's
/// <see cref="GameRuntime"/> and bind the host's active scenes as the
/// replication source) or by registering an instance themselves:
/// <code>
/// // Host (listen server): listens on 7777; the host's own player is the
/// // loopback client connection.
/// var session = NetworkSession.Host(myGameHost, 7777, "secret-key");
///
/// // Remote client: connect to the host.
/// var session = NetworkSession.Connect(myGameHost, "192.168.0.10", 7777, "secret-key");
///
/// // Later: session.DisconnectAll(); host.Runtime.Unregister(session);
/// </code>
/// Objects opt into replication by carrying a
/// <see cref="Engine.Networking.Replication.NetworkComponent"/> listing their
/// synced component types. No static mutable state is used anywhere.</para>
/// </remarks>
public sealed class NetworkSession : GlobalManager
{
    private const string LoopbackAddress = "127.0.0.1";

    private readonly GameHost? _host;
    private Func<IEnumerable<GameScene>>? _sceneSource;
    private ITransport? _serverTransport;
    private ITransport? _clientTransport;
    private NetworkComponentSystem? _replication;
    private NetworkIdManager? _ids;
    private RpcSystem? _rpc;
    private TransportConnectionId? _clientPeer;
    private int _droppedInboundPackets;

    /// <summary>
    /// Set by the client-transport PeerDisconnected handler (inside the
    /// transport's Poll) and applied at the end of <see cref="Update"/> —
    /// after both polls — so the server-loss handling below never runs
    /// re-entrantly from inside the transport's own event pump.
    /// </summary>
    private bool _pendingClientReset;

    /// <summary>Transport-reported reason for the pending client reset (for <see cref="ServerDisconnected"/>).</summary>
    private TransportDisconnectReason _lastServerLossReason;

    /// <summary>
    /// Server-side connection ids this session admitted through the
    /// <see cref="MaxPlayers"/> cap (the loopback client included). Peers the
    /// cap rejected are disconnected before admission and never enter this set.
    /// </summary>
    private readonly HashSet<int> _admittedServerPeers = new();

    /// <summary>Creates a session that binds the active scenes of <paramref name="host"/>.</summary>
    public NetworkSession(GameHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>Creates a session with no automatic scene binding; call <see cref="SetSceneSource"/> before hosting/connecting.</summary>
    public NetworkSession()
    {
    }

    /// <summary>The replication system this session drives (resolved on the runtime).</summary>
    public NetworkComponentSystem Replication => _replication ?? throw new InvalidOperationException("The session is not registered on a GameRuntime yet.");

    /// <summary>The network id manager this session drives (resolved on the runtime).</summary>
    public NetworkIdManager Ids => _ids ?? throw new InvalidOperationException("The session is not registered on a GameRuntime yet.");

    /// <summary>The RPC dispatch system this session drives (resolved on the runtime).</summary>
    public RpcSystem Rpc => _rpc ?? throw new InvalidOperationException("The session is not registered on a GameRuntime yet.");

    /// <summary>The listening (server) transport, or null when not hosting.</summary>
    public ITransport? ServerTransport => _serverTransport;

    /// <summary>The client transport (the host's loopback client, or a remote client's server connection), or null when not connected.</summary>
    public ITransport? ClientTransport => _clientTransport;

    /// <summary>True while the server transport is listening.</summary>
    public bool IsHosting => _serverTransport != null;

    /// <summary>
    /// Hosting services attached by <see cref="MultiplayerLauncher.Host"/>:
    /// background UPnP router-mapping status (plain-language status line and
    /// join address) plus the LAN discovery beacon. Null for sessions created
    /// directly through <see cref="NetworkSession.Host(GameHost,int,string?)"/>.
    /// Cleared and stopped when the session tears down.
    /// </summary>
    public HostingInfo? Hosting { get; internal set; }

    /// <summary>True once the client transport's PeerConnected fired (loopback or remote).</summary>
    public bool IsClientConnected { get; private set; }

    /// <summary>
    /// Raised when the client transport reports a connected peer (the host's
    /// loopback client, or a remote client's connection to the server). Raised
    /// from <see cref="Update"/>'s Poll, so subscribers run on the main thread.
    /// </summary>
    public event Action? ClientConnected;

    /// <summary>
    /// Server: maximum number of admitted peers, including the host's own
    /// loopback client (the topology treats it as a normal client). 0 (the
    /// default) disables the cap; the manifest-driven
    /// <see cref="MultiplayerLauncher.Host"/> sets it from the project's
    /// MaxPlayers. Excess connections are disconnected on arrival.
    /// </summary>
    public int MaxPlayers { get; set; }

    /// <summary>
    /// Server-side disconnect policy (Phase 3 item 18): when a peer leaves
    /// (any reason), the objects it owned (<see cref="NetworkComponent.OwnerPeerId"/>
    /// equal to its server-side connection id) are destroyed and despawned to
    /// the remaining clients (default <see langword="true"/>). When
    /// <see langword="false"/>, the objects survive: the server reclaims them
    /// (Ownership back to Server, OwnerPeerId cleared) and reannounces the
    /// ownership change so clients see them become server-owned.
    /// </summary>
    public bool DespawnOwnedObjectsOnDisconnect { get; set; } = true;

    /// <summary>
    /// Client-side server-loss policy (Phase 3 item 18): when the client's
    /// connection to the server ends (any reason, including a client-initiated
    /// disconnect — the peer is gone either way), every networked replica in
    /// the bound scenes is despawned locally (default
    /// <see langword="true"/>). The networking lifecycle is reset in both
    /// cases (transports shut down, id table / ClientSync baselines /
    /// spawn-announce and prediction / interest state cleared), so the same
    /// session instance can host or connect again either way; this flag only
    /// governs whether the replica <i>objects</i> survive as local ghosts.
    /// Never applied while hosting (a loopback drop must not wipe the
    /// authoritative world).
    /// </summary>
    public bool ClearReplicasOnServerLost { get; set; } = true;

    /// <summary>
    /// Inactivity timeout for transports this session constructs
    /// (<see cref="Host(int,string?)"/> and <see cref="Connect(string,int,string?)"/>):
    /// seconds without any traffic — keepalives included — before a peer is
    /// declared gone. Mapped onto LiteNetLib's <c>NetManager.DisconnectTimeout</c>
    /// (milliseconds; default 5000 ms), which is why the default is 5 s.
    /// Read once when <see cref="Host(int,string?)"/> / <see cref="Connect(string,int,string?)"/>
    /// create their transports; changing it mid-session does not retrofit the
    /// running transports (set it before hosting/connecting, or adjust the
    /// transport's own <c>TimeoutSeconds</c> afterwards). A transport built by
    /// the caller (<see cref="ConnectWithTransport"/>) owns its own timeout;
    /// on <c>SteamTransport</c> the property is a documented no-op — Steam
    /// networking performs its own dead-connection detection.
    /// </summary>
    public double TimeoutSeconds { get; set; } = 5.0;

    /// <summary>
    /// Raised when the client-side transport reports the server peer gone
    /// (any reason — remote close, timeout, or the client's own disconnect),
    /// with a human-readable reason derived from the transport's
    /// <see cref="TransportDisconnectReason"/>. Never raised while hosting
    /// (the loopback client's "server" is this session's own authoritative
    /// world). Raised from the end of <see cref="Update"/>, on the main
    /// thread, after the client's networking state has been torn down.
    /// </summary>
    public event Action<string>? ServerDisconnected;

    /// <summary>
    /// Raised from the session's <see cref="Update"/> poll when a NAT punch
    /// attempt on the client or server transport succeeds or fails (transport
    /// <see cref="LiteNetLibTransport.NatPunchResult"/> forwarded through the
    /// session so game code does not need to reach into the transport). A
    /// failed punch leaves the session without a peer; callers should detach
    /// asynchronously (deferred, not inside the event callback) like any other
    /// disconnect. Never raised on transports without NAT punch support.
    /// </summary>
    public event Action<NatPunchResult>? PunchResult;

    /// <summary>
    /// Client role: the peer id the server assigned this client (its ownership
    /// identity, from the PeerAssignment packet), or null before it arrived.
    /// Not the client's locally-assigned transport id — transports assign
    /// connection ids locally per endpoint, so the client cannot derive this
    /// itself.
    /// </summary>
    public int? AssignedPeerId { get; private set; }

    // ====================================================
    // Static factory entry points (thin constructors only)
    // ====================================================

    /// <summary>
    /// Creates a session registered on <paramref name="host"/>'s
    /// <see cref="GameRuntime"/> and starts hosting on
    /// <paramref name="port"/>. See the class doc comment for usage.
    /// </summary>
    public static NetworkSession Host(GameHost host, int port, string? connectionKey = null)
    {
        var session = new NetworkSession(host);
        host.Runtime.Register(session);
        session.Host(port, connectionKey);
        return session;
    }

    /// <summary>
    /// Creates a session registered on <paramref name="host"/>'s
    /// <see cref="GameRuntime"/> and connects it to
    /// <paramref name="address"/>:<paramref name="port"/>. See the class doc
    /// comment for usage.
    /// </summary>
    public static NetworkSession Connect(GameHost host, string address, int port, string? connectionKey = null)
    {
        var session = new NetworkSession(host);
        host.Runtime.Register(session);
        session.Connect(address, port, connectionKey);
        return session;
    }

    // ====================================================
    // Session start / stop
    // ====================================================

    /// <summary>
    /// Starts a listen server on <paramref name="port"/>: creates a
    /// <see cref="LiteNetLibTransport"/> and starts it, configures the
    /// replication system as Server, binds the scenes, then connects the
    /// host's own player as a normal loopback client so the server has exactly
    /// one connection path. Returns false when the session is already running.
    /// </summary>
    public bool Host(int port, string? connectionKey = null)
    {
        if(_serverTransport != null || _clientTransport != null)
            return false; // already running

        EnsureManagersRegistered();
        BindScenes();

        var serverTransport = new LiteNetLibTransport { TimeoutSeconds = TimeoutSeconds };
        serverTransport.StartHost(port, connectionKey);
        _serverTransport = serverTransport;
        WireServerTransport(serverTransport);
        _replication!.Configure(serverTransport, NetworkRole.Server);
        _rpc!.Configure(serverTransport, NetworkRole.Server);

        // Scene-authored entities (Networking-Plan gap 6a) become RPC targets
        // immediately: ids are assigned through the regular NetworkIdManager
        // path before any client connects, instead of waiting for the first
        // replication sweep's lazy assignment. They already replicate like any
        // spawned object; this only front-loads the id table.
        _replication.RegisterSceneAuthoredNetworkIds();

        // The host's own player is a normal client over loopback: the server
        // announces it like any other peer (AddConnection + spawn packets) and
        // its snapshots flow back through the regular client apply path.
        var clientTransport = new LiteNetLibTransport { TimeoutSeconds = TimeoutSeconds };
        clientTransport.Connect(LoopbackAddress, port, connectionKey);
        _clientTransport = clientTransport;
        WireClientTransport(clientTransport);

        return true;
    }

    /// <summary>
    /// Connects to a host at <paramref name="address"/>:<paramref name="port"/>
    /// as a client: creates a <see cref="LiteNetLibTransport"/>, connects it,
    /// and configures the replication system as Client with the same scene
    /// binding. Returns false when the session is already running.
    /// </summary>
    public bool Connect(string address, int port, string? connectionKey = null)
    {
        if(_serverTransport != null || _clientTransport != null)
            return false; // already running

        EnsureManagersRegistered();
        BindScenes();

        var clientTransport = new LiteNetLibTransport { TimeoutSeconds = TimeoutSeconds };
        clientTransport.Connect(address, port, connectionKey);
        _clientTransport = clientTransport;
        WireClientTransport(clientTransport);
        _replication!.Configure(clientTransport, NetworkRole.Client);
        _rpc!.Configure(clientTransport, NetworkRole.Client);

        return true;
    }

    /// <summary>
    /// Connects as a client using a caller-constructed transport — for callers
    /// that need transport features <see cref="Connect"/> does not configure
    /// (the NAT punch flow builds a transport already mid-<c>ConnectWithNatPunch</c>).
    /// Applies the same wiring as <see cref="Connect"/>: scene binding, client
    /// transport events, Client-role replication and RPC configuration. Returns
    /// false when the session is already running. The caller-built transport
    /// owns its own <c>TimeoutSeconds</c> (this session's value is not applied).
    /// </summary>
    public bool ConnectWithTransport(ITransport transport)
    {
        if(_serverTransport != null || _clientTransport != null)
            return false; // already running

        EnsureManagersRegistered();
        BindScenes();

        _clientTransport = transport;
        WireClientTransport(transport);
        _replication!.Configure(transport, NetworkRole.Client);
        _rpc!.Configure(transport, NetworkRole.Client);

        return true;
    }

    /// <summary>
    /// Overrides the automatic scene binding: the scenes returned by
    /// <paramref name="sceneSource"/> are replicated from (server) / applied
    /// into (client). Pass null to fall back to the GameHost's active scenes.
    /// </summary>
    public void SetSceneSource(Func<IEnumerable<GameScene>>? sceneSource)
    {
        _sceneSource = sceneSource;
        if(_replication != null)
            _replication.SetSceneSource(_sceneSource);
    }

    /// <summary>
    /// Server: grants ownership of <paramref name="entity"/> to the client
    /// behind <paramref name="connection"/> — stamps
    /// <see cref="NetworkComponent.Ownership"/> = PlayerOwner and
    /// <see cref="NetworkComponent.OwnerPeerId"/> = the connection's
    /// server-side id on the object's NetworkComponent, then re-announces the
    /// object so clients that already received its spawn learn the new owner
    /// (the SpawnObject packet carries the owner peer id). Returns false (and
    /// logs) when the session is not hosting or the object carries no
    /// <see cref="NetworkComponent"/>; the connection id is not otherwise
    /// validated here — the server validates it on every ClientSync anyway.
    /// </summary>
    public bool SetObjectOwner(GameObject entity, TransportConnectionId connection)
    {
        if(!IsHosting)
        {
            Engine.Core.Utilities.Log.Warning(
                "[NetworkSession] SetObjectOwner ignored: the session is not hosting.");
            return false;
        }

        if(entity == null
           || !entity.Components.TryGetValue(typeof(NetworkComponent), out var raw)
           || raw is not NetworkComponent networkComponent)
        {
            Engine.Core.Utilities.Log.Warning(
                "[NetworkSession] SetObjectOwner ignored: the object carries no NetworkComponent.");
            return false;
        }

        networkComponent.Ownership = NetworkComponent.NetworkOwnership.PlayerOwner;
        networkComponent.OwnerPeerId = connection.Value;
        _replication!.ReannounceObject(entity);
        return true;
    }

    /// <summary>
    /// Raised on a client when the server announces a scene switch
    /// (<see cref="SwitchAllPeers"/>): carries the target scene name, and fires
    /// before the session applies the switch through its host's
    /// <c>GameHost.TrySwitchScene</c>, so games can observe (or log) the
    /// transition. Never raised on the host itself — the host switches its own
    /// world inside <see cref="SwitchAllPeers"/> and its loopback echo of the
    /// control packet is ignored like every other server-to-client packet.
    /// Raised from <see cref="Update"/>'s Poll, so subscribers run on the main
    /// thread.
    /// </summary>
    public event Action<string>? SceneSwitchRequested;

    /// <summary>
    /// Host-initiated scene switch (Networking-Plan gap 6b): tells every
    /// connected peer to load <paramref name="sceneName"/> and switches the
    /// host's own world through <c>GameHost.TrySwitchScene</c> — the listen
    /// server's own player is a normal peer, so "all peers" includes it.
    /// Callable only while hosting (clients cannot steer the server's scenes;
    /// the method returns false and logs otherwise).
    ///
    /// Before switching, the current scenes' networked objects are
    /// despawn-broadcast (<see cref="NetworkComponentSystem.PrepareSceneSwitch"/>),
    /// so clients tear their replicas down in wire order instead of leaking
    /// them when their own scene unloads (or when they have no such scene).
    /// The post-switch scene's objects are then announced as fresh spawns by
    /// the regular replication sweep.
    /// The client-side apply path is the existing
    /// <c>GameHost.TrySwitchScene</c>; subscribe to
    /// <see cref="SceneSwitchRequested"/> to observe it. A scene name no peer
    /// can resolve is reported by the host's own switch attempt (and logged on
    /// the client side by TrySwitchScene); the control message itself always
    /// goes out. Returns false when the session is not hosting or the scene
    /// name is empty.
    /// </summary>
    public bool SwitchAllPeers(string sceneName)
    {
        if(!IsHosting)
        {
            Engine.Core.Utilities.Log.Warning(
                "[NetworkSession] SwitchAllPeers ignored: only the host may switch scenes.");
            return false;
        }

        if(string.IsNullOrWhiteSpace(sceneName))
        {
            Engine.Core.Utilities.Log.Warning(
                "[NetworkSession] SwitchAllPeers ignored: the scene name is empty.");
            return false;
        }

        // Wire-order teardown of the outgoing scenes' networked objects (see
        // PrepareSceneSwitch), then the host's own switch, then the control
        // message to every admitted peer (the loopback client included — its
        // copy is ignored on receipt by the hosting guard in RouteReceived).
        _replication?.PrepareSceneSwitch();
        _host?.TrySwitchScene(sceneName);

        var writer = new SnapshotWriter();
        writer.WriteByte((byte)ReplicationPacketType.SceneSwitch);
        writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        writer.WriteString(sceneName);
        var payload = writer.ToArray();
        foreach(var peerValue in _admittedServerPeers)
            _serverTransport!.Send(new TransportConnectionId(peerValue), payload, DeliveryMode.ReliableOrdered);

        return true;
    }

    /// <summary>
    /// Lag-compensation query pass-through (Networking-Plan gap 7): where the
    /// object with <paramref name="networkId"/> was <paramref name="secondsAgo"/>
    /// seconds ago on the server's replication clock. Server-side only (a
    /// client holds no observed-state history). Gameplay reaches the same ring
    /// buffer through <see cref="Replication"/> or
    /// <c>host.Runtime.GetManager&lt;NetworkComponentSystem&gt;()</c>.
    /// </summary>
    public bool TryGetHistoricalPosition(ushort networkId, float secondsAgo, out Microsoft.Xna.Framework.Vector2 position) =>
        Replication.TryGetHistoricalPosition(networkId, secondsAgo, out position);

    /// <summary>
    /// Tears the session down: stops and releases both transports, clears the
    /// replication configuration (connections, send state, announced spawns)
    /// and the network id table. The session stays registered and can host or
    /// connect again afterwards.
    /// </summary>
    public void DisconnectAll()
    {
        _replication?.ClearConfiguration();
        _ids?.Clear();
        _rpc?.ClearConfiguration();
        _clientPeer = null;
        AssignedPeerId = null;

        _clientTransport?.Shutdown();
        _clientTransport = null;
        IsClientConnected = false;

        _serverTransport?.Shutdown();
        _serverTransport = null;

        _admittedServerPeers.Clear();
        _droppedInboundPackets = 0;
        _pendingClientReset = false; // an intentional teardown is not a server loss

        // Hosting services (LAN beacon + UPnP mapping lease): stop the lease
        // via a deferred worker task so the router DELETE and beacon shutdown
        // never block the game-thread Update snapshot iteration.
        var hosting = Hosting;
        Hosting = null;
        hosting?.Stop();
    }

    // ====================================================
    // GlobalManager lifecycle
    // ====================================================

    /// <summary>
    /// Makes sure the replication and id managers exist on the runtime this
    /// session is registered on (reusing existing ones), so a game only needs
    /// to construct the session.
    /// </summary>
    public override void Initialize()
    {
        EnsureManagersRegistered();
        BindScenes();
    }
    /// <summary>
    /// The main-thread pump: drains both transports (each raises its pending
    /// events here, on the game thread) so the handlers below — connection
    /// tracking, spawn packet sends, snapshot applies — never run off-thread.
    /// </summary>
    public override void Update(float deltaTime)
    {
        _serverTransport?.Poll();
        _clientTransport?.Poll();
        ApplyPendingClientReset();
    }

    /// <summary>
    /// Lifecycle shutdown: full teardown. The session is unregistered by the
    /// caller (<see cref="GameRuntime.Unregister"/> or host shutdown) — the
    /// runtime drives this hook, so it only releases resources.
    /// </summary>
    public override void Shutdown()
    {
        DisconnectAll();
    }

    // ====================================================
    // Wiring
    // ====================================================

    /// <summary>
    /// Resolves (or registers) the replication and id managers on the runtime.
    /// <see cref="GameRuntime"/> initializes newly registered managers lazily
    /// on its next update, so no manual Initialize call is needed here.
    /// </summary>
    private void EnsureManagersRegistered()
    {
        if(_replication != null && _ids != null && _rpc != null)
            return;

        var runtime = Runtime;
        if(runtime == null)
            throw new InvalidOperationException(
                "NetworkSession must be registered on a GameRuntime before hosting or connecting (Runtime is set by GameRuntime.Register).");

        _replication = runtime.GetManager<NetworkComponentSystem>();
        if(_replication == null)
        {
            _replication = new NetworkComponentSystem();
            runtime.Register(_replication);
        }

        _ids = runtime.GetManager<NetworkIdManager>();
        if(_ids == null)
        {
            _ids = new NetworkIdManager();
            runtime.Register(_ids);
        }

        _rpc = runtime.GetManager<RpcSystem>();
        if(_rpc == null)
        {
            _rpc = new RpcSystem();
            runtime.Register(_rpc);
        }
    }

    private void BindScenes()
    {
        if(_replication == null)
            return;

        if(_sceneSource != null)
        {
            _replication.SetSceneSource(_sceneSource);
            _rpc?.SetSceneSource(_sceneSource);
            return;
        }

        var host = _host;
        if(host != null)
        {
            _replication.SetSceneSource(() => host.Scenes.GetActiveScenes());
            _rpc?.SetSceneSource(() => host.Scenes.GetActiveScenes());
        }
    }

    private void WireServerTransport(ITransport transport)
    {
        if (transport is LiteNetLibTransport serverPunchTransport)
            serverPunchTransport.NatPunchResult += result => PunchResult?.Invoke(result);

        transport.PeerConnected += connection =>
        {
            if(_replication!.Role != NetworkRole.Server)
                return;
            // The MaxPlayers cap is checked before any per-peer bookkeeping:
            // over-capacity peers are disconnected on arrival and never receive
            // a peer assignment or spawn packets.
            if(!AdmitServerPeer(transport, connection))
                return;
            // Tell the client which peer id the server assigned it (its
            // ownership identity) BEFORE the spawn packets: ownership-filtered
            // clients cannot decide which objects are theirs without it.
            SendPeerAssignment(connection);
            _replication.AddConnection(connection);
            _replication.SendSpawnPackets(connection);
            _rpc!.AddConnection(connection);
        };

        transport.PeerDisconnected += (connection, reason) =>
        {
            // Server side: drop the peer from the scatter list. Objects are
            // world state, not per-peer state, so nothing is despawned; the
            // peer's late-join needs are covered by SendSpawnPackets.
            // Peers the MaxPlayers cap rejected were never admitted; skip the
            // replication bookkeeping (and negative accounting) for them.
            if(!_admittedServerPeers.Remove(connection.Value))
                return;
            _replication!.RemoveConnection(connection);
            _rpc!.RemoveConnection(connection);

            // Disconnect policy (Phase 3 item 18): objects the leaving peer
            // owned either die with it (default — despawn broadcast to the
            // remaining peers, ids released) or are reclaimed by the server
            // (reannounced so clients see the new server ownership). Both run
            // after RemoveConnection, so the leaving peer receives nothing.
            if(DespawnOwnedObjectsOnDisconnect)
                _replication.DespawnOwnedObjects(connection.Value);
            else
                ReclaimOwnedObjects(connection.Value);
        };

        transport.DataReceived += (connection, mode, data) =>
        {
            // Clients send exactly two packet kinds: RpcRequest (a [ServerRpc]
            // invocation) and ClientSync (locally-owned [Sync] values, which
            // the replication system validates against the object's owner).
            // Route those; every other inbound byte is dropped so a hostile
            // peer cannot inject spawn/snapshot packets into this world.
            if(data != null && data.Length > 0 && data[0] == (byte)ReplicationPacketType.RpcRequest)
            {
                _rpc!.HandleServerInbound(connection, data);
                return;
            }

            if(data != null && data.Length > 0 && data[0] == (byte)ReplicationPacketType.ClientSync)
            {
                _replication!.HandleClientSyncBytes(connection, data);
                return;
            }

            _droppedInboundPackets++;
            if(_droppedInboundPackets <= 5)
                Engine.Core.Utilities.Log.Warning(
                    $"[NetworkSession] Dropped {data?.Length ?? 0} inbound bytes from connection {connection.Value}: clients only send RpcRequest and ClientSync packets.");
        };
    }

    /// <summary>
    /// Server: applies the <see cref="MaxPlayers"/> cap to a freshly connected
    /// peer. Returns true when the peer is admitted (and recorded in the
    /// admitted set); false when the session is at capacity — the peer is then
    /// disconnected on the spot and receives no peer assignment or spawns.
    /// </summary>
    private bool AdmitServerPeer(ITransport transport, TransportConnectionId connection)
    {
        if(MaxPlayers > 0
           && !_admittedServerPeers.Contains(connection.Value)
           && _admittedServerPeers.Count >= MaxPlayers)
        {
            transport.Disconnect(connection);
            Engine.Core.Utilities.Log.Warning(
                $"[NetworkSession] Connection {connection.Value} rejected: the session is at MaxPlayers ({MaxPlayers}).");
            return false;
        }

        _admittedServerPeers.Add(connection.Value);
        return true;
    }

    private void WireClientTransport(ITransport transport)
    {
        if (transport is LiteNetLibTransport clientPunchTransport)
            clientPunchTransport.NatPunchResult += result => PunchResult?.Invoke(result);

        transport.PeerConnected += connection =>
        {
            IsClientConnected = true;
            _clientPeer = connection;
            _rpc?.SetClientPeer(connection);
            _replication?.SetClientPeer(connection); // ClientSync send target
            ClientConnected?.Invoke();
        };
        transport.PeerDisconnected += (_, reason) =>
        {
            IsClientConnected = false;
            _clientPeer = null;
            AssignedPeerId = null;
            _rpc?.ClearClientPeer();
            _replication?.ClearClientPeer();
            _replication?.SetLocalPeerId(null);

            // Server loss (Phase 3 item 18). While hosting the loopback
            // client's "server" is this session's own authoritative world —
            // a loopback drop must not raise the event or wipe the world.
            // Otherwise the peer is gone (remote close, timeout, or our own
            // disconnect); defer the teardown to the end of Update so it
            // never runs re-entrantly inside the transport's Poll.
            if(_serverTransport != null)
                return;
            _pendingClientReset = true;
            _lastServerLossReason = reason;
        };
        transport.DataReceived += (_, _, data) => RouteReceived(data);
    }

    // ====================================================
    // Server-loss handling (client side, Phase 3 item 18)
    // ====================================================

    /// <summary>
    /// Applies the deferred server-loss teardown (flagged by the client
    /// transport's PeerDisconnected handler, which runs inside
    /// <see cref="ITransport.Poll"/>): raises
    /// <see cref="ServerDisconnected"/>, optionally despawns every networked
    /// replica (<see cref="ClearReplicasOnServerLost"/>) and resets the
    /// networking lifecycle so the same session instance can host or connect
    /// again. Runs on the main thread at the end of <see cref="Update"/> —
    /// deliberately outside the transport's event pump.
    /// </summary>
    private void ApplyPendingClientReset()
    {
        if(!_pendingClientReset)
            return;
        _pendingClientReset = false;

        // Guarded by the handler (hosting sessions never flag); re-check here
        // so a Host() racing between flag and apply cannot wipe the world.
        if(_serverTransport != null)
            return;

        ServerDisconnected?.Invoke(DescribeDisconnect(_lastServerLossReason));

        if(ClearReplicasOnServerLost)
            DestroyAllReplicas();

        // Lifecycle reset (both policy settings): replication configuration
        // (connections, ClientSync baselines, spawn-announced set, prediction
        // states, interest state, transform history), the id table and the
        // RPC wiring all die with the connection; the transports are shut
        // down and released so Connect/Host pass their "already running"
        // guard again.
        _replication?.ClearConfiguration();
        _ids?.Clear();
        _rpc?.ClearConfiguration();
        _clientTransport?.Shutdown();
        _clientTransport = null;
        _droppedInboundPackets = 0;
        _admittedServerPeers.Clear();
    }

    /// <summary>
    /// Destroys every networked replica in the bound scenes: an object that
    /// carries a <see cref="NetworkComponent"/> and a registered wire id (the
    /// client-side id table is spawn-driven, so a registered id means the
    /// object arrived — or was adopted — through replication). Mirrors the
    /// despawn handler's teardown: destroy the object, release its id.
    /// </summary>
    private void DestroyAllReplicas()
    {
        var ids = _ids;
        if(ids == null)
            return;

        foreach(var scene in GetBoundScenes())
        {
            if(scene?.Entities == null)
                continue;

            // Snapshot first: destroying entities below mutates the walk.
            List<GameObject>? targets = null;
            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity != null && ids.TryGetId(entity.Id, out _))
                    (targets ??= new List<GameObject>()).Add(entity);
            }

            if(targets == null)
                continue;

            foreach(var entity in targets)
            {
                entity.Destroy();
                ids.Release(entity.Id);
            }
        }
    }

    /// <summary>Scenes this session replicates from / applies into (the same source <see cref="NetworkComponentSystem"/> was given).</summary>
    private IEnumerable<GameScene?> GetBoundScenes()
    {
        if(_sceneSource != null)
            return _sceneSource.Invoke();
        if(_host != null)
            return _host.Scenes.GetActiveScenes();
        return Array.Empty<GameScene?>();
    }

    /// <summary>
    /// Server-side disconnect policy, <see cref="DespawnOwnedObjectsOnDisconnect"/>
    /// = <see langword="false"/> branch: the leaving peer's objects stay
    /// server-side (they exist here — the server is authoritative) and are
    /// reclaimed: Ownership back to Server, OwnerPeerId cleared, then the
    /// existing <see cref="NetworkComponentSystem.ReannounceObject"/> path
    /// re-announces each object so the remaining clients see the ownership
    /// change.
    /// </summary>
    private void ReclaimOwnedObjects(int ownerPeerId)
    {
        foreach(var scene in GetBoundScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null
                   || !entity.Components.TryGetValue(typeof(NetworkComponent), out var raw)
                   || raw is not NetworkComponent networkComponent
                   || networkComponent.OwnerPeerId != ownerPeerId)
                    continue;

                networkComponent.Ownership = NetworkComponent.NetworkOwnership.Server;
                networkComponent.OwnerPeerId = null;
                _replication!.ReannounceObject(entity);
            }
        }
    }

    /// <summary>Human-readable server-loss reason for <see cref="ServerDisconnected"/>.</summary>
    private static string DescribeDisconnect(TransportDisconnectReason reason) => reason switch
    {
        TransportDisconnectReason.ClosedByRemote => "closed by the server",
        TransportDisconnectReason.ClosedByLocal => "closed locally (client disconnect)",
        TransportDisconnectReason.Timeout => "timed out (no traffic within the timeout window)",
        TransportDisconnectReason.ConnectionFailed => "connection failed",
        TransportDisconnectReason.HostUnreachable => "host unreachable",
        TransportDisconnectReason.NetworkUnreachable => "network unreachable",
        TransportDisconnectReason.Rejected => "connection rejected by the server",
        TransportDisconnectReason.InvalidProtocol => "protocol version mismatch",
        _ => "unknown transport reason",
    };

    /// <summary>
    /// Client: reads the server's PeerAssignment packet and records the peer
    /// id it assigned us (our ownership identity, used to match
    /// <see cref="NetworkComponent.OwnerPeerId"/> on locally-owned objects).
    /// Malformed or outdated-version packets are ignored.
    /// </summary>
    private void HandlePeerAssignment(byte[] data)
    {
        var reader = new SnapshotReader(data);
        if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.PeerAssignment)
            return;
        if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
            return;
        if(!reader.TryReadVarint(out uint assigned) || assigned > int.MaxValue)
            return;

        AssignedPeerId = (int)assigned;
        _replication!.SetLocalPeerId(AssignedPeerId);
    }

    /// <summary>
    /// Client: applies the host's scene-switch announcement
    /// (<see cref="SwitchAllPeers"/>): raises
    /// <see cref="SceneSwitchRequested"/> with the target scene name, then
    /// switches through the existing <c>GameHost.TrySwitchScene</c> path (the
    /// same scene-name resolution — manifest, registered scenes, scenes
    /// folder — the host uses locally). A session constructed without a host
    /// has nothing to switch; the packet is then logged and dropped. Malformed
    /// or outdated-version packets are ignored.
    /// </summary>
    private void HandleSceneSwitchBytes(byte[] data)
    {
        var reader = new SnapshotReader(data);
        if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.SceneSwitch)
            return;
        if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
            return;
        if(!reader.TryReadString(out var sceneName) || string.IsNullOrWhiteSpace(sceneName))
            return;

        SceneSwitchRequested?.Invoke(sceneName);

        if(_host == null)
        {
            Engine.Core.Utilities.Log.Warning(
                $"[NetworkSession] Scene switch to '{sceneName}' received but the session has no host bound; nothing to switch.");
            return;
        }

        _host.TrySwitchScene(sceneName);
    }

    /// <summary>
    /// Routes one received payload by its first byte: Snapshot packets go to
    /// <see cref="NetworkComponentSystem.HandleSnapshotBytes"/>, SpawnObject /
    /// DespawnObject to their handlers, PeerAssignment to the session's
    /// client-identity tracking, SceneSwitch to
    /// <see cref="HandleSceneSwitchBytes"/>, RpcRequest to
    /// <see cref="RpcSystem.HandleClientInbound"/>. Everything runs on the main
    /// thread because transport events are only raised from Poll.
    /// </summary>
    private void RouteReceived(byte[] data)
    {
        if(data == null || data.Length == 0)
            return;

        switch((ReplicationPacketType)data[0])
        {
            case ReplicationPacketType.Snapshot:
                // While hosting, packets on our own loopback client transport are
                // echoes of this session's authoritative state (the server scene
                // is the source they were encoded from). Re-applying them is
                // redundant in steady state and actively harmful when the host
                // mutated world state between encode and echo: the stale values
                // would regress the authoritative scene, and the replication
                // dirty-compare would then never report a change again. Measured
                // failure: a ~40ms-late spawn echo reverted a host-side
                // transform move, so the client never converged.
                if(IsHosting)
                    break;
                _replication!.HandleSnapshotBytes(default, data);
                break;
            case ReplicationPacketType.SpawnObject:
                if(IsHosting)
                    break; // same echo reasoning as the Snapshot case above
                _replication!.HandleSpawnBytes(default, data);
                break;
            case ReplicationPacketType.DespawnObject:
                // HandleDespawnBytes is Client-role gated: on a listen server
                // the host's world is authoritative and despawn echoes (loopback)
                // or foreign announces (clients only ever get one world) are ignored.
                _replication!.HandleDespawnBytes(default, data);
                break;
            case ReplicationPacketType.PeerAssignment:
                HandlePeerAssignment(data);
                break;
            case ReplicationPacketType.SceneSwitch:
                // Hosting guard: the host's loopback client receives the echo of
                // its own SwitchAllPeers broadcast (it is an admitted peer) but
                // has already applied the switch — same echo reasoning as the
                // Snapshot/SpawnObject cases above.
                if(IsHosting)
                    break;
                HandleSceneSwitchBytes(data);
                break;
            case ReplicationPacketType.RpcRequest:
                _rpc!.HandleClientInbound(_clientPeer ?? default, data);
                break;
        }
    }

    /// <summary>
    /// Server: sends the PeerAssignment packet to a freshly connected client
    /// — the peer id the server assigned it (its server-side transport
    /// connection id), which becomes the client's ownership identity. Sent
    /// before the spawn packets so ownership-aware clients are ready.
    /// </summary>
    private void SendPeerAssignment(TransportConnectionId connection)
    {
        var writer = new SnapshotWriter();
        writer.WriteByte((byte)ReplicationPacketType.PeerAssignment);
        writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        writer.WriteVarint((uint)connection.Value);
        _serverTransport!.Send(connection, writer.ToArray(), DeliveryMode.ReliableOrdered);
    }
}
