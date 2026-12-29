using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Networking.Id;
using Engine.Networking.Transport;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Networking.Replication;

/// <summary>Which side of the session this system currently acts as.</summary>
public enum NetworkRole
{
    /// <summary>Not configured; the system idles.</summary>
    None,
    /// <summary>Encodes local state and scatters snapshots to every connection.</summary>
    Server,
    /// <summary>Applies snapshots received from the server to local objects.</summary>
    Client,
}

/// <summary>
/// The replication tick driver (Networking-Plan item 4b). Registered on the
/// host-owned <see cref="GameRuntime"/> (GlobalManager seam — the hard-coded
/// SystemsManager constructor is deliberately not touched). Runs its own
/// fixed-tick accumulator (mirroring the <c>SystemUpdatePolicy.TickUpdate</c>
/// fixed-step pattern) at <see cref="TickRateHz"/> (default 20 Hz), decoupled
/// from the 60 Hz simulation.
/// <list type="bullet">
///   <item><b>Server:</b> every replication tick it walks all spawned objects
///   carrying a <see cref="NetworkComponent"/>, resolves each listed component
///   type on the object, compares every <c>[Sync]</c> property against the
///   last-sent value (schema-aware, exact value comparison), and encodes the
///   changed fields into one binary snapshot packet scattered to every
///   connection. An object's <see cref="NetworkComponent.SyncIntervalOverride"/>
///   slows its tick down; a first send always carries the full field set so a
///   late-joining peer starts from complete state.</item>
///   <item><b>Client:</b> applies received snapshots via
///   <see cref="HandleSnapshotBytes"/> (the session layer calls it from the
///   transport's <c>DataReceived</c> event) onto local objects, writing only
///   <c>[Sync]</c> properties. Snapshots are applied to <b>every</b> object,
///   including locally-owned PlayerOwner ones: local writes are the
///   prediction, incoming server values are the correction, and the server
///   always wins (see <see cref="HandleSnapshotBytes"/>). On its own tick
///   the client also encodes the <c>[Sync]</c> values it wrote on objects it
///   owns (PlayerOwner with OwnerPeerId equal to its assigned peer id) into
///   a ClientSync packet (see <see cref="RunClientSyncTick"/>); the server
///   validates ownership before applying anything.</item>
///   <item><b>Server, inbound:</b> ClientSync packets are validated and
///   applied through <see cref="HandleClientSyncBytes"/>; nothing else a
///   client sends touches the authoritative world.</item>
/// </list>
/// The transport itself is injected — this system never creates transports.
/// Everything runs on the main thread (transport events are raised from Poll,
/// the system ticks from Update), so no locking is needed.
/// </summary>
public sealed class NetworkComponentSystem : GlobalManager
{
    /// <summary>Default replication tick rate (Networking-Plan: 20 Hz).</summary>
    public const float DefaultTickRateHz = 20f;

    /// <summary>Upper bound on replication ticks per frame (spiral-of-death guard).</summary>
    private const int MaxTicksPerUpdate = 4;

    /// <summary>
    /// How many "client wrote a field without OwnerWritable" diagnostics are
    /// raised before the counter goes quiet (a hostile client cannot spam the
    /// diagnostic channel; the write is still ignored every time).
    /// </summary>
    private const int IgnoredClientSyncFieldDiagnosticLimit = 5;

    /// <summary>Fixed varint width reserved for the object and component counts.</summary>
    private const int CountVarintWidth = 2; // encodes 0..16383

    /// <summary>One-time warnings and malformed-packet reports for diagnostics.</summary>
    public event Action<string>? DiagnosticRaised;

    private readonly ReplicationSchemaRegistry _schemas = new();
    private readonly SnapshotWriter _writer = new();
    private readonly SnapshotWriter _spawnWriter = new();
    private readonly SnapshotWriter _clientSyncWriter = new();
    private readonly SnapshotWriter _perConnectionWriter = new();
    private readonly Dictionary<GameObject, ObjectSendState> _sendStates = new();
    private readonly Dictionary<GameObject, ObjectSendState> _clientSendStates = new();
    private readonly List<TransportConnectionId> _connections = new();
    private readonly HashSet<GameObject> _seenThisTick = new();
    private readonly HashSet<GameObject> _clientSyncSeen = new();
    private readonly HashSet<Guid> _spawnAnnounced = new();
    private readonly Dictionary<TransportConnectionId, ConnectionInterestState> _interestStates = new();

    private ITransport? _transport;
    private NetworkRole _role = NetworkRole.None;
    private GameScene? _boundScene;
    private Func<IEnumerable<GameScene>>? _sceneSource;
    private NetworkIdManager? _idManager;
    private TransportConnectionId? _serverPeer;
    private int? _localPeerId;
    private float _tickAccumulator;
    private float _elapsedSeconds;
    private long _tickIndex;
    private bool _warnedNoIdManager;
    private bool _warnedNoSpawnScene;
    private int _malformedPacketCount;
    private int _rejectedClientSyncCount;
    private int _ignoredClientSyncFieldCount;
    private int _nextSpawnOrder;

    /// <summary>The schema registry: reflection pass built once, never per frame.</summary>
    public ReplicationSchemaRegistry Schemas => _schemas;

    /// <summary>Configured role, or <see cref="NetworkRole.None"/> before Configure.</summary>
    public NetworkRole Role => _role;

    /// <summary>The injected transport, or null before Configure.</summary>
    public ITransport? Transport => _transport;

    /// <summary>Replication tick rate in Hz (default 20).</summary>
    public float TickRateHz { get; set; } = DefaultTickRateHz;

    /// <summary>
    /// Delivery mode used for snapshot packets. ReliableOrdered by default so a
    /// dropped snapshot cannot leave dirty state marked as sent.
    /// </summary>
    public DeliveryMode SnapshotDeliveryMode { get; set; } = DeliveryMode.ReliableOrdered;

    /// <summary>
    /// Delivery mode used for spawn/despawn packets. ReliableOrdered is
    /// mandatory in practice: a lost spawn makes every later snapshot entry for
    /// that object unresolvable, and a lost despawn leaks the object locally.
    /// Exposed for tests.
    /// </summary>
    public DeliveryMode SpawnDeliveryMode { get; set; } = DeliveryMode.ReliableOrdered;

    /// <summary>
    /// Interest management (Networking-Plan Phase 3 item 16): server-side
    /// spatial relevance culling, <b>opt-in and off by default</b> so existing
    /// games and their tests see zero behavior change. When enabled, each
    /// connection's anchor is the world position of its most recently spawned
    /// owned object (see <see cref="ConnectionInterestState"/>); objects
    /// farther than <see cref="RelevanceRadius"/> (with hysteresis, see
    /// <see cref="InterestRules"/>) are culled per connection: they receive
    /// no snapshot entries, no spawns, and a DespawnObject when they leave
    /// relevance (the network id stays assigned globally; a fresh SpawnObject
    /// is sent when the object re-enters). A connection that owns nothing
    /// spatial has no anchor and receives everything. Client-side code needs
    /// no changes: culling only shrinks and reorders what the server sends.
    /// </summary>
    public bool InterestCullingEnabled { get; set; }

    /// <summary>
    /// Interest management: the nominal relevance radius in world units,
    /// measured from each connection's anchor to the object's world position
    /// (hysteresis widens it outward and narrows re-entry — see
    /// <see cref="InterestRules"/>). Default 2000.
    /// </summary>
    public float RelevanceRadius { get; set; } = 2000f;

    /// <summary>
    /// Interest management: the hysteresis margin as a fraction of
    /// <see cref="RelevanceRadius"/>. A visible object stays relevant until
    /// <c>radius × (1 + margin)</c>; a culled object re-enters within
    /// <c>radius × (1 − margin / 2)</c>. Default 0.2.
    /// </summary>
    public float CullHysteresisMargin { get; set; } = 0.2f;

    /// <summary>
    /// Client-side prediction (Phase 3 item 14): the per-property divergence
    /// tolerance for locally-owned PlayerOwner objects. A server snapshot value
    /// within this distance of the locally-predicted value leaves the
    /// prediction standing; a larger divergence corrects (snap, or lerp when
    /// the property set <c>[Sync(Interpolate = true)]</c>). Must exceed the
    /// wire's quantization error (~1.5e-5 per unit for Q16.16 vectors) so an
    /// echoed value never counts as a correction; the 0.05 default is far
    /// above that. Server-owned objects ignore this entirely (server value
    /// always applies).
    /// </summary>
    public float CorrectionEpsilon { get; set; } = 0.05f;

    /// <summary>
    /// Client-side prediction: duration in seconds over which a correction on a
    /// <c>[Sync(Interpolate = true)]</c> property lerps toward the server value
    /// while local writes continue. 0 snaps instantly; a property without
    /// Interpolate always snaps regardless of this window (movement-critical
    /// floats the author did not opt into smoothing). A fresh local write
    /// supersedes an in-flight correction: it cancels the lerp and the
    /// prediction stands until the server diverges again.
    /// </summary>
    public float CorrectionLerpSeconds { get; set; } = 0.1f;

    /// <summary>
    /// Lag compensation (Networking-Plan Phase 3 item 15): how many seconds of
    /// server-side transform history are kept per networked object for hit
    /// checks (<see cref="TryGetHistoricalTransform(Guid,float,out HistoricalTransform)"/>).
    /// The per-object ring buffer is sized from this and the tick rate (one
    /// entry per replication tick plus slack), so changing it re-sizes the
    /// buffers on the next tick. Default 1.0 s.
    /// </summary>
    public float HistorySeconds
    {
        get => _transformHistory.RetentionSeconds;
        set => _transformHistory.RetentionSeconds = value;
    }

    /// <summary>
    /// Remote-entity snapshot interpolation (client role): when enabled
    /// (default), snapshots for replicated entities the local session does NOT
    /// own buffer their <c>TransformComponent.WorldPosition</c>/<c>Rotation</c>
    /// on receipt and the live transform is driven from that buffered timeline
    /// each <see cref="Update"/> instead of snapping directly to the latest
    /// packet. Locally-owned PlayerOwner objects keep the prediction path
    /// untouched; server role/lag-comp history is unaffected. Set false to
    /// restore direct snapshot writes for remote transforms.
    /// </summary>
    public bool RemoteTransformInterpolationEnabled { get; set; } = true;

    /// <summary>
    /// Remote transform interpolation: sampling delay in seconds. Negative
    /// (default) selects two replication intervals automatically — using the
    /// object's <see cref="NetworkComponent.SyncIntervalOverride"/> when set,
    /// otherwise <c>1 / TickRateHz</c> — so the render timeline sits two
    /// snapshots behind arrival and has a bracketing pair to interpolate.
    /// </summary>
    public float RemoteInterpolationDelaySeconds { get; set; } = -1f;

    /// <summary>
    /// Remote transform interpolation: a received position farther than this
    /// many world units from the newest buffered position is treated as a
    /// teleport and snaps immediately (clears the buffer and seeds it with the
    /// new sample). Default 512.
    /// </summary>
    public float RemoteInterpolationSnapDistance { get; set; } = 512f;

    /// <summary>Remote transforms currently tracked for snapshot interpolation (diagnostic).</summary>
    public int RemoteInterpolationTrackedCount => _remoteInterpolation.Count;

    /// <summary>Objects currently tracked for dirty comparison (diagnostic).</summary>
    public int TrackedObjectCount => _sendStates.Count;

    /// <summary>
    /// Per-object client-side prediction state (Networking-Plan Phase 3 item
    /// 14), keyed by object. Client role only; server and Server-owned applies
    /// never touch it.
    /// </summary>
    private readonly Dictionary<GameObject, ObjectPredictionState> _predictionStates = new();

    /// <summary>Locally-owned objects seen during the latest prediction prune walk.</summary>
    private readonly HashSet<GameObject> _predictionSeen = new();

    /// <summary>Elapsed seconds at which the prediction state is pruned next.</summary>
    private float _nextPredictionPruneAt;

    /// <summary>
    /// Client role: per-remote-object receive-timestamped transform sample
    /// rings driving snapshot interpolation. Locally-owned objects never enter
    /// this map (their prediction state governs them).
    /// </summary>
    private readonly Dictionary<GameObject, RemoteTransformInterpolationBuffer> _remoteInterpolation = new();

    /// <summary>Remote objects seen during the latest interpolation prune walk.</summary>
    private readonly HashSet<GameObject> _interpolationSeen = new();

    /// <summary>Elapsed seconds at which remote interpolation state is pruned next.</summary>
    private float _nextInterpolationPruneAt;

    /// <summary>
    /// Server-side per-object transform history used for lag compensation
    /// (Networking-Plan Phase 3 item 15), filled by the replication sweep
    /// before any dirty-compare runs. The client role never records and its
    /// lookups always fail.
    /// </summary>
    private readonly TransformHistory _transformHistory = new();

    /// <summary>
    /// Client role: the connection id of this client's server connection, as
    /// the client's own transport assigned it — the send target for
    /// ClientSync packets. Set by the session on PeerConnected. Note this is
    /// <b>not</b> the ownership identity (see <see cref="SetLocalPeerId"/>);
    /// transports assign connection ids locally per endpoint.
    /// </summary>
    public TransportConnectionId? ServerPeer => _serverPeer;

    /// <summary>
    /// Client role: the peer id the server assigned this client (its
    /// ownership identity), or null before the PeerAssignment packet arrived.
    /// Locally-owned PlayerOwner objects are matched against this id.
    /// </summary>
    public int? LocalPeerId => _localPeerId;

    /// <summary>Connections snapshots are scattered to (server role only).</summary>
    public IReadOnlyList<TransportConnectionId> Connections => _connections;

    // ====================================================
    // Configuration (the session layer drives all of this)
    // ====================================================

    /// <summary>
    /// Injects the transport and selects the role. Call once per session;
    /// call <see cref="ClearConfiguration"/> on session teardown.
    /// </summary>
    public void Configure(ITransport transport, NetworkRole role)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        if(role == NetworkRole.None)
            throw new ArgumentException("Use ClearConfiguration instead of configuring the None role.", nameof(role));
        _role = role;
        _tickAccumulator = 0f;
        _elapsedSeconds = 0f;
        _tickIndex = 0;
        _remoteInterpolation.Clear();
        _interpolationSeen.Clear();
        _nextInterpolationPruneAt = 0f;
    }

    /// <summary>Drops the transport, role, connections and per-object send state.</summary>
    public void ClearConfiguration()
    {
        _transport = null;
        _role = NetworkRole.None;
        _connections.Clear();
        _sendStates.Clear();
        _spawnAnnounced.Clear();
        _interestStates.Clear();
        _nextSpawnOrder = 0;
        _clientSendStates.Clear();
        _clientSyncSeen.Clear();
        _predictionStates.Clear();
        _remoteInterpolation.Clear();
        _interpolationSeen.Clear();
        _nextInterpolationPruneAt = 0f;
        _serverPeer = null;
        _localPeerId = null;
        _tickAccumulator = 0f;
        _tickIndex = 0;
        _transformHistory.Clear(); // lag-comp history belongs to one configured session
        _ignoredClientSyncFieldCount = 0;
    }

    // ====================================================
    // Client identity (ownership + send target)
    // ====================================================

    /// <summary>
    /// Client role: records this client's server connection (its ClientSync
    /// send target). The session calls this from the transport's PeerConnected
    /// event, mirroring <see cref="Engine.Networking.Rpc.RpcSystem.SetClientPeer"/>.
    /// </summary>
    public void SetClientPeer(TransportConnectionId connection) => _serverPeer = connection;

    /// <summary>Forgets the server connection (disconnect). See <see cref="SetClientPeer"/>.</summary>
    public void ClearClientPeer() => _serverPeer = null;

    /// <summary>
    /// Client role: records the peer id the server assigned this client via
    /// the PeerAssignment packet. This is the <b>ownership identity</b> — the
    /// server-side connection id the server stamps into
    /// <see cref="NetworkComponent.OwnerPeerId"/> — and deliberately not the
    /// client's locally-assigned transport id, which the server cannot know.
    /// Pass null to forget it (disconnect).
    /// </summary>
    public void SetLocalPeerId(int? assignedPeerId) => _localPeerId = assignedPeerId;

    /// <summary>Binds a single scene to replicate from / apply into (simplest wiring).</summary>
    public void BindScene(GameScene scene)
    {
        _boundScene = scene ?? throw new ArgumentNullException(nameof(scene));
    }

    /// <summary>Removes the single bound scene.</summary>
    public void UnbindScene() => _boundScene = null;

    /// <summary>
    /// Supplies the scenes to replicate from / apply into for multi-scene
    /// hosts; takes precedence over <see cref="BindScene"/> while set.
    /// </summary>
    public void SetSceneSource(Func<IEnumerable<GameScene>>? sceneSource)
    {
        _sceneSource = sceneSource;
    }

    /// <summary>Registers a connection for the server snapshot scatter.</summary>
    public void AddConnection(TransportConnectionId connection)
    {
        if(!_connections.Contains(connection))
            _connections.Add(connection);
    }

    /// <summary>Removes a connection from the scatter list (disconnect).</summary>
    public void RemoveConnection(TransportConnectionId connection)
    {
        _connections.Remove(connection);
        _interestStates.Remove(connection);
    }

    // ====================================================
    // GlobalManager lifecycle
    // ====================================================

    public override void Initialize()
    {
        // The reflection schema pass: the type index (and any schemas built
        // from it on demand) is prepared once here, never per frame.
        _schemas.BuildTypeIndex();
        _schemas.WarningRaised += RaiseDiagnostic;
    }

    public override void Update(float deltaTime)
    {
        if(_role == NetworkRole.None || _transport == null)
            return;

        _elapsedSeconds += deltaTime;

        // Fixed-tick accumulator (TickUpdate pattern): frame time piles into
        // the accumulator and the tick fires on a locked step, decoupled from
        // the frame rate and the 60 Hz simulation. Both roles tick on this
        // accumulator: the server encodes/scatters snapshots, the client
        // encodes/sends ClientSync for its locally-owned objects.
        float interval = TickRateHz > 0f ? 1f / TickRateHz : 1f / DefaultTickRateHz;
        _tickAccumulator += deltaTime;

        int ticksRun = 0;
        while(_tickAccumulator >= interval && ticksRun < MaxTicksPerUpdate)
        {
            _tickAccumulator -= interval;
            ticksRun++;
            _tickIndex++;
            if(_role == NetworkRole.Server)
                RunReplicationTick(interval);
            else
                RunClientSyncTick(interval);
        }

        if(_tickAccumulator > interval * MaxTicksPerUpdate)
            _tickAccumulator = 0f; // fell far behind: drop the backlog instead of bursting

        // Per-frame prediction upkeep (client only): advance correction lerps
        // written since the last update, then re-observe every locally-owned
        // property so the next apply can tell a fresh local write from the
        // prediction system's own writes. Runs after the tick loop, so values
        // this frame's snapshots corrected are observed, not flagged as user
        // writes.
        UpdateClientPrediction();

        // Remote-entity interpolation (client only): drive every non-owned
        // replicated transform from its receive-timestamped sample ring at
        // now - 2 x sync interval, so render motion stays smooth between the
        // replication ticks without touching the owner prediction path.
        UpdateRemoteTransformInterpolation();
    }

    public override void Shutdown()
    {
        _schemas.WarningRaised -= RaiseDiagnostic;
        ClearConfiguration();
        _boundScene = null;
        _sceneSource = null;
        _idManager = null;
        _seenThisTick.Clear();
    }

    private void RaiseDiagnostic(string message) => DiagnosticRaised?.Invoke(message);

    // ====================================================
    // Lag compensation: server transform history (Phase 3 item 15)
    // ====================================================

    /// <summary>
    /// The replication clock: seconds accumulated by this system's
    /// <see cref="Update"/>. History entries are timestamped on this clock, so
    /// a hit check on the server asks for
    /// <c>TryGetHistoricalTransform(guid, ElapsedSeconds - targetTime)</c> or,
    /// for the common "where was it a moment ago" case, passes the age
    /// directly. Read-only: the clock only advances through Update.
    /// </summary>
    public float ElapsedSeconds => _elapsedSeconds;

    /// <summary>
    /// Lag compensation (Networking-Plan Phase 3 item 15): the observed
    /// transform of a networked object <paramref name="secondsAgo"/> seconds
    /// ago on the replication clock, interpolated between the two bracketing
    /// history entries the server's replication sweep recorded. Requests older
    /// than the retained window (<see cref="HistorySeconds"/>) clamp to the
    /// oldest kept entry; requests newer than the newest entry return it.
    ///
    /// History is recorded from the true local component values before this
    /// tick's dirty-compare touches any send state, and it is server-side
    /// only: a client has no authoritative observed-state history (it only
    /// receives quantized snapshots), so calling this on a client — or before
    /// <see cref="Configure"/> / for an unknown object — returns false.
    /// Objects without a TransformComponent are never recorded and also fail.
    /// </summary>
    public bool TryGetHistoricalTransform(Guid guid, float secondsAgo, out HistoricalTransform transform)
    {
        transform = default;
        if(_role != NetworkRole.Server || secondsAgo < 0f)
            return false;
        return _transformHistory.TrySample(guid, _elapsedSeconds - secondsAgo, out transform);
    }

    /// <summary>Same as <see cref="TryGetHistoricalTransform(Guid,float,out HistoricalTransform)"/> keyed by network id.</summary>
    public bool TryGetHistoricalTransform(ushort networkId, float secondsAgo, out HistoricalTransform transform)
    {
        transform = default;
        if(_role != NetworkRole.Server || secondsAgo < 0f)
            return false;
        return _transformHistory.TrySample(networkId, _elapsedSeconds - secondsAgo, out transform);
    }

    /// <summary>
    /// Lag-compensation convenience for hit checks: where the object with
    /// <paramref name="networkId"/> was <paramref name="secondsAgo"/> seconds
    /// ago on the replication clock, position only. Same ring buffer and
    /// clamping rules as <see cref="TryGetHistoricalTransform(ushort,float,out
    /// HistoricalTransform)"/> — server-side only, fails for unknown ids,
    /// objects without a TransformComponent, or the client role.
    ///
    /// Gameplay reaches this system through the GameRuntime global-manager
    /// seam: <c>host.Runtime.GetManager&lt;NetworkComponentSystem&gt;()</c>, or
    /// <c>session.Replication</c> / <c>session.TryGetHistoricalPosition</c>
    /// when it holds the <see cref="Engine.Networking.Session.NetworkSession"/>.
    /// </summary>
    public bool TryGetHistoricalPosition(ushort networkId, float secondsAgo, out Vector2 position)
    {
        position = default;
        if(!TryGetHistoricalTransform(networkId, secondsAgo, out var transform))
            return false;
        position = transform.Position;
        return true;
    }

    /// <summary>Same as <see cref="TryGetHistoricalPosition(ushort,float,out Vector2)"/> keyed by world Guid.</summary>
    public bool TryGetHistoricalPosition(Guid guid, float secondsAgo, out Vector2 position)
    {
        position = default;
        if(!TryGetHistoricalTransform(guid, secondsAgo, out var transform))
            return false;
        position = transform.Position;
        return true;
    }

    // ====================================================
    // Server: encode + scatter
    // ====================================================

    private void RunReplicationTick(float defaultInterval)
    {
        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        if(_connections.Count == 0)
        {
            // Nothing is connected: drop all baselines so a fresh connection
            // receives full state again on its first snapshot, and forget the
            // announced spawns so the next joiner is sent spawn packets again.
            _sendStates.Clear();
            _spawnAnnounced.Clear();
            _interestStates.Clear();
            _nextSpawnOrder = 0;
            return;
        }

        bool culling = InterestCullingEnabled;

        // Interest management (Phase 3 item 16): resolve each connection's
        // anchor (its most recently spawned owned object's position) before
        // the sweep, so relevance is judged against this tick's pre-mutation
        // positions; anchor movement alone drives enter/leave.
        if(culling)
        {
            foreach(var interest in _interestStates.Values)
                interest.RelevantThisTick.Clear();
            UpdateConnectionAnchors();
        }

        _seenThisTick.Clear();
        _writer.Reset();
        _writer.WriteByte((byte)ReplicationPacketType.Snapshot);
        _writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        int objectCountPatchIndex = _writer.Length;
        _writer.WriteVarintFixed(0, CountVarintWidth);

        int objectCount = 0;

        // Interest management: byte spans of each encoded object entry, so
        // the per-connection scatter can copy exactly the relevant entries
        // out of the global buffer.
        List<(Guid Guid, int Start, int End)>? entrySpans = culling ? new List<(Guid, int, int)>() : null;

        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null || !_seenThisTick.Add(entity))
                    continue;

                if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
                   || rawNetworkComponent is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                    continue;

                // Lag compensation (Phase 3 item 15): capture the object's true
                // observed transform BEFORE this tick's spawn/throttle/dirty-
                // compare path runs, so history is pre-mutation state. Every
                // swept object is recorded each tick (history is observation,
                // not send scheduling), and only once it has an assigned
                // network id — the spawn packet assigns one this tick or the
                // next, and recording starts then. No allocation per entry.
                // Interest management deliberately does NOT filter this:
                // history is the server's own authoritative observation, and
                // a lag-comp rewind for an object culled from one connection
                // must still resolve (hit checks run in the server world, not
                // per connection) — recording only "relevant" objects would
                // blind the rewind exactly when a culled object re-enters
                // relevance and becomes hittable again.
                if(entity.Components.TryGetValue(typeof(TransformComponent), out var rawObservedTransform)
                   && rawObservedTransform is TransformComponent observedTransform
                   && idManager.TryGetId(entity.Id, out ushort observedId))
                {
                    _transformHistory.TickRateHz = TickRateHz;
                    _transformHistory.Record(entity.Id, observedId, _elapsedSeconds,
                        observedTransform.WorldPosition, observedTransform.Rotation, observedTransform.Scale);
                }

                var state = GetOrCreateState(entity);
                bool firstAnnouncement = !_spawnAnnounced.Contains(entity.Id);
                if(firstAnnouncement && state.SpawnOrder == 0)
                    state.SpawnOrder = ++_nextSpawnOrder;

                if(culling)
                {
                    // Per-connection bookkeeping: entering relevance sends
                    // that connection a fresh SpawnObject (a first appearance
                    // is therefore announced only to the connections it is
                    // relevant to), leaving relevance sends a DespawnObject.
                    UpdateInterestForEntity(idManager, entity, networkComponent);
                    if(firstAnnouncement)
                        _spawnAnnounced.Add(entity.Id);
                }
                else if(firstAnnouncement)
                {
                    // First time this object is announced on the wire: every
                    // connected peer needs a SpawnObject packet (Guid + full
                    // current values) before its snapshot entries can resolve.
                    WriteSpawnPacket(idManager, entity, networkComponent);
                    var spawnPayload = _spawnWriter.Segment;
                    foreach(var connection in _connections)
                        _transport!.Send(connection, spawnPayload, SpawnDeliveryMode);
                    _spawnAnnounced.Add(entity.Id);
                }

                if(_tickIndex < state.NextSendTick)
                    continue; // SyncIntervalOverride still throttling this object

                int entryStart = _writer.Length;
                if(!TryEncodeObject(idManager, entity, networkComponent, state, defaultInterval, _writer))
                    continue; // nothing changed and a baseline already exists

                objectCount++;
                entrySpans?.Add((entity.Id, entryStart, _writer.Length));
            }
        }

        PruneStatesNotSeen(idManager);

        if(objectCount == 0)
            return;

        _writer.PatchVarintFixed(objectCountPatchIndex, (uint)objectCount, CountVarintWidth);

        if(!culling)
        {
            var payload = _writer.Segment;
            foreach(var connection in _connections)
                _transport!.Send(connection, payload, SnapshotDeliveryMode);
        }
        else
        {
            ScatterCulledSnapshots(entrySpans!);
        }
    }

    // ====================================================
    // Interest management: per-connection relevance (Phase 3 item 16)
    // ====================================================

    private ConnectionInterestState GetOrCreateInterestState(TransportConnectionId connection)
    {
        if(!_interestStates.TryGetValue(connection, out var interest))
        {
            interest = new ConnectionInterestState();
            _interestStates[connection] = interest;
        }
        return interest;
    }

    /// <summary>
    /// Interest culling: resolves every connection's anchor — the world
    /// position of its most recently spawned owned object (a PlayerOwner
    /// <see cref="NetworkComponent"/> whose <see cref="NetworkComponent.OwnerPeerId"/>
    /// equals the connection, with a TransformComponent). Among multiple
    /// owned objects the highest <see cref="ObjectSendState.SpawnOrder"/>
    /// stamp wins (stamped monotonically at first wire announcement; ties
    /// fall back to sweep enumeration order). A connection owning nothing
    /// spatial keeps <see cref="ConnectionInterestState.HasAnchor"/> false:
    /// everything is relevant to it, because culling is meaningless without
    /// a spatial reference point.
    /// </summary>
    private void UpdateConnectionAnchors()
    {
        foreach(var interest in _interestStates.Values)
            interest.HasAnchor = false;

        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null)
                    continue;

                if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
                   || rawNetworkComponent is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                    continue;

                if(networkComponent.Ownership != NetworkComponent.NetworkOwnership.PlayerOwner
                   || networkComponent.OwnerPeerId == null)
                    continue;

                var connection = FindConnection(networkComponent.OwnerPeerId.Value);
                if(connection == null)
                    continue; // ownership stamped for a peer that is not connected

                if(!entity.Components.TryGetValue(typeof(TransformComponent), out var rawTransform)
                   || rawTransform is not TransformComponent transform)
                    continue;

                var interest = GetOrCreateInterestState(connection.Value);
                int spawnOrder = _sendStates.TryGetValue(entity, out var sendState) ? sendState.SpawnOrder : 0;
                if(interest.HasAnchor && spawnOrder < interest.AnchorSpawnOrder)
                    continue;

                interest.HasAnchor = true;
                interest.AnchorSpawnOrder = spawnOrder;
                interest.AnchorPosition = transform.WorldPosition;
            }
        }
    }

    private TransportConnectionId? FindConnection(int peerId)
    {
        foreach(var connection in _connections)
        {
            if(connection.Value == peerId)
                return connection;
        }
        return null;
    }

    /// <summary>
    /// Interest culling: judges one swept object's relevance per connection
    /// and keeps each connection's visibility bookkeeping in step.
    /// <list type="bullet">
    ///   <item>Entering relevance → that connection receives a fresh
    ///   SpawnObject (full values) and the object joins its
    ///   <see cref="ConnectionInterestState.Visible"/> set; a first
    ///   appearance is therefore announced only to the connections it is
    ///   relevant to, not broadcast.</item>
    ///   <item>Leaving relevance → that connection receives a DespawnObject
    ///   so its replica disappears, but the network id is <b>not</b> released
    ///   and the object stays fully alive server-side; when it re-enters the
    ///   fresh SpawnObject re-creates it (client-side spawn handling is
    ///   idempotent and re-applies current values).</item>
    /// </list>
    /// The per-connection <see cref="ConnectionInterestState.Visible"/> set
    /// is the hysteresis memory (<see cref="InterestRules.IsRelevant"/>), so
    /// enter/leave cycles cannot pop at the radius boundary.
    /// </summary>
    private void UpdateInterestForEntity(NetworkIdManager idManager, GameObject entity, NetworkComponent networkComponent)
    {
        var guid = entity.Id;

        // An object without a TransformComponent has no spatial extent: it
        // cannot be distance-judged and stays relevant to every connection.
        if(!entity.Components.TryGetValue(typeof(TransformComponent), out var rawTransform)
           || rawTransform is not TransformComponent transform)
        {
            foreach(var connection in _connections)
            {
                var interest = GetOrCreateInterestState(connection);
                interest.RelevantThisTick.Add(guid);
                if(interest.Visible.Contains(guid))
                    continue;
                WriteSpawnPacket(idManager, entity, networkComponent);
                _transport!.Send(connection, _spawnWriter.Segment, SpawnDeliveryMode);
                interest.Visible.Add(guid);
            }
            return;
        }

        foreach(var connection in _connections)
        {
            var interest = GetOrCreateInterestState(connection);
            bool currentlyVisible = interest.Visible.Contains(guid);

            bool relevant = !interest.HasAnchor
                ? true // no anchor: culling is meaningless, everything relevant
                : InterestRules.IsRelevant(
                    Vector2.Distance(transform.WorldPosition, interest.AnchorPosition),
                    RelevanceRadius, CullHysteresisMargin, currentlyVisible);

            if(relevant)
                interest.RelevantThisTick.Add(guid);

            if(relevant == currentlyVisible)
                continue;

            if(relevant)
            {
                WriteSpawnPacket(idManager, entity, networkComponent);
                _transport!.Send(connection, _spawnWriter.Segment, SpawnDeliveryMode);
                interest.Visible.Add(guid);
            }
            else
            {
                if(!idManager.TryGetId(guid, out ushort networkId))
                    continue; // never announced: the connection cannot hold a replica
                WriteDespawnPacket(networkId);
                _transport!.Send(connection, _spawnWriter.Segment, SpawnDeliveryMode);
                interest.Visible.Remove(guid);
            }
        }
    }

    /// <summary>
    /// Interest culling: scatters this tick's snapshot per connection — each
    /// connection receives only the encoded object entries judged relevant
    /// to it this tick (<see cref="ConnectionInterestState.RelevantThisTick"/>).
    /// The dirty-encode ran exactly once globally (send state is per object,
    /// not per connection), so each per-connection packet is assembled by
    /// copying the relevant entry byte ranges out of the global buffer; a
    /// connection that may see every entry just re-sends the global packet
    /// untouched.
    /// </summary>
    private void ScatterCulledSnapshots(List<(Guid Guid, int Start, int End)> entrySpans)
    {
        var globalPayload = _writer.Segment;
        foreach(var connection in _connections)
        {
            var interest = GetOrCreateInterestState(connection);

            int relevantCount = 0;
            foreach(var entry in entrySpans)
            {
                if(interest.RelevantThisTick.Contains(entry.Guid))
                    relevantCount++;
            }

            if(relevantCount == entrySpans.Count)
            {
                _transport!.Send(connection, globalPayload, SnapshotDeliveryMode);
                continue;
            }

            if(relevantCount == 0)
                continue; // nothing this tick is relevant to this connection

            _perConnectionWriter.Reset();
            _perConnectionWriter.WriteByte((byte)ReplicationPacketType.Snapshot);
            _perConnectionWriter.WriteByte(ReplicationProtocol.ProtocolVersion);
            int patchIndex = _perConnectionWriter.Length;
            _perConnectionWriter.WriteVarintFixed(0, CountVarintWidth);

            foreach(var entry in entrySpans)
            {
                if(!interest.RelevantThisTick.Contains(entry.Guid))
                    continue;
                for(int i = entry.Start; i < entry.End; i++)
                    _perConnectionWriter.WriteByte(globalPayload[i]);
            }

            _perConnectionWriter.PatchVarintFixed(patchIndex, (uint)relevantCount, CountVarintWidth);
            _transport!.Send(connection, _perConnectionWriter.Segment, SnapshotDeliveryMode);
        }
    }

    /// <summary>
    /// Interest culling variant of the late-joiner spawn walk: a connection
    /// with no anchor receives everything (as before); with an anchor it only
    /// receives the objects currently relevant to it, and its visibility set
    /// is seeded accordingly. Objects skipped here join that connection's
    /// replica set through the per-tick bookkeeping when they enter
    /// relevance.
    /// </summary>
    private bool IsRelevantToConnection(TransportConnectionId connection, ConnectionInterestState interest, GameObject entity)
    {
        if(!interest.HasAnchor)
            return true;
        if(!entity.Components.TryGetValue(typeof(TransformComponent), out var rawTransform)
           || rawTransform is not TransformComponent transform)
            return true; // no spatial extent: always relevant
        float distance = Vector2.Distance(transform.WorldPosition, interest.AnchorPosition);
        return InterestRules.IsRelevant(distance, RelevanceRadius, CullHysteresisMargin, interest.Visible.Contains(entity.Id));
    }

    /// <summary>
    /// Encodes one object entry into <paramref name="writer"/>. Returns false
    /// (and rewinds the writer) when the object has a sent baseline and
    /// nothing changed since. Used by both the server snapshot path
    /// (<see cref="RunReplicationTick"/>) and the client ClientSync path
    /// (<see cref="RunClientSyncTick"/>), each with its own per-object
    /// baseline state, so the two directions never share dirty flags.
    /// </summary>
    private bool TryEncodeObject(NetworkIdManager idManager, GameObject entity, NetworkComponent networkComponent,
        ObjectSendState state, float defaultInterval, SnapshotWriter writer,
        ObjectPredictionState? prediction = null,
        bool ownerWritableOnly = false)
    {
        int objectEntryStart = writer.Length;
        writer.WriteVarint(idManager.AssignOrGet(entity.Id));
        // The component-count slot must start AFTER the object-id varint: the
        // id's width varies (1–5 bytes), so capturing the patch index before
        // writing it would patch the id byte instead (this produced malformed
        // snapshots where the reader parsed componentCount = 0).
        int componentCountPatchIndex = writer.Length;
        writer.WriteVarintFixed(0, CountVarintWidth); // component count, patched below

        int componentsWritten = 0;
        foreach(var (schema, instance) in ResolveSyncedComponents(entity, networkComponent.SyncedComponentTypeNames))
        {
            var componentState = state.GetOrCreateComponent(schema.ComponentType);
            // Client only: prediction state drives lerp suppression + the
            // echo ring fed below. The server path passes null.
            var predictionState = prediction?.GetOrCreate(schema.ComponentType);
            if(!EncodeComponent(schema, instance, componentState, predictionState,
                   out var valuesToSend, out var maskBytes, ownerWritableOnly))
                continue;

            componentsWritten++;
            writer.WriteVarint(schema.WireTypeId);
            writer.WriteVarint((uint)maskBytes.Length);
            for(int i = 0; i < maskBytes.Length; i++)
                writer.WriteByte(maskBytes[i]);

            for(int propIndex = 0; propIndex < schema.Properties.Count; propIndex++)
            {
                if(((maskBytes[propIndex >> 3] >> (propIndex & 7)) & 1) == 0)
                    continue;
                WritePropertyValue(writer, schema.Properties[propIndex].WireType, valuesToSend[propIndex]!);
            }
        }

        if(componentsWritten == 0)
        {
            // Everything matched the last snapshot: rewind the (empty) object
            // entry out of the packet.
            writer.RewindTo(objectEntryStart);
            return false;
        }

        writer.PatchVarintFixed(componentCountPatchIndex, (uint)componentsWritten, CountVarintWidth);
        // Tick-count-based cadence: schedule in replication ticks, not the
        // frame clock. Comparing _elapsedSeconds against elapsed + interval
        // skipped whole send ticks whenever float drift left the frame-clock
        // gap a hair under the interval (60 fps / 20 Hz sent at ~10 Hz with
        // irregular 50/100 ms gaps). One interval = one tick (or the ceiling
        // of the override's ratio to the default interval), robust to any
        // TickRateHz.
        state.NextSendTick = _tickIndex + ComputeSendIntervalTicks(networkComponent.SyncIntervalOverride, defaultInterval);
        return true;
    }

    /// <summary>
    /// Converts a per-object send interval (default replication interval, or
    /// <see cref="NetworkComponent.SyncIntervalOverride"/> when set) into a
    /// whole number of replication ticks (at least 1). The small bias keeps an
    /// override equal to the default interval at exactly one tick despite
    /// float division noise.
    /// </summary>
    private static int ComputeSendIntervalTicks(float? overrideSeconds, float defaultIntervalSeconds)
    {
        if(!overrideSeconds.HasValue || defaultIntervalSeconds <= 0f)
            return 1;

        float ratio = overrideSeconds.Value / defaultIntervalSeconds;
        if(ratio <= 1f)
            return 1;

        int ticks = (int)MathF.Ceiling(ratio - 1e-3f);
        return ticks < 1 ? 1 : ticks;
    }

    /// <summary>
    /// Dirty comparison for one component: reads every <c>[Sync]</c> property
    /// through the compiled getter, includes fields whose boxed value differs
    /// from the last-sent one (all fields when no baseline exists yet), and
    /// updates the stored baseline. Cheap type-based comparison via
    /// <see cref="object.Equals(object?, object?)"/> (structs compare by value).
    /// When <paramref name="prediction"/> is non-null (the client's ClientSync
    /// path) properties with a correction lerp in flight are held out of the
    /// send — the mid-lerp value must not be adopted by the server, which
    /// would fight the correction toward the target — and every included value
    /// is recorded into the echo ring so the apply path can recognize the
    /// server echoing our own words back.
    /// When <paramref name="ownerWritableOnly"/> is set (the ClientSync send
    /// path), fields without <see cref="SyncAttribute.OwnerWritable"/> are held
    /// out of the send entirely: the server ignores them on receipt anyway
    /// (server-authoritative fields), so sending them would only burn bytes
    /// and trip the server's ignored-field diagnostics.
    /// </summary>
    private static bool EncodeComponent(ComponentSchema schema, GameComponent instance,
        ComponentSendState componentState, ComponentPredictionState? prediction,
        out object?[] valuesToSend, out byte[] maskBytes,
        bool ownerWritableOnly = false)
    {
        var properties = schema.Properties;
        int propertyCount = properties.Count;
        maskBytes = new byte[(propertyCount + 7) >> 3];

        valuesToSend = componentState.HasBaseline ? componentState.LastValues : new object?[propertyCount];

        bool anyIncluded = false;
        for(int i = 0; i < propertyCount; i++)
        {
            if(ownerWritableOnly && !properties[i].OwnerWritable)
            {
                // Never sent; keep the slot filled so the baseline array stays
                // dense, but never set the mask bit and never record it as a
                // prediction send.
                valuesToSend[i] = componentState.HasBaseline ? componentState.LastValues[i] : properties[i].Getter(instance);
                continue;
            }

            object? current = properties[i].Getter(instance);

            bool include = !componentState.HasBaseline || !Equals(current, componentState.LastValues[i]);
            if(include && prediction != null && prediction.IsLerpActive(i))
            {
                // Correction lerp in flight: hold this property out of the
                // send (keep the old baseline so the settled value is sent
                // once the lerp completes).
                valuesToSend[i] = componentState.HasBaseline ? componentState.LastValues[i] : current;
                continue;
            }
            if(!include)
            {
                valuesToSend[i] = componentState.LastValues[i];
                continue;
            }

            maskBytes[i >> 3] |= (byte)(1 << (i & 7));
            valuesToSend[i] = current;
            anyIncluded = true;
            prediction?.RecordSentValue(i, current);
        }

        if(anyIncluded)
        {
            componentState.HasBaseline = true;
            componentState.LastValues = valuesToSend;
        }

        return anyIncluded;
    }

    private static void WritePropertyValue(SnapshotWriter writer, SyncPropertyWireType wireType, object value)
    {
        switch(wireType)
        {
            case SyncPropertyWireType.Bool: writer.WriteBool((bool)value); break;
            case SyncPropertyWireType.Byte: writer.WriteByte((byte)value); break;
            case SyncPropertyWireType.Int32: writer.WriteInt32((int)value); break;
            case SyncPropertyWireType.Float32: writer.WriteFloat32((float)value); break;
            case SyncPropertyWireType.Float64: writer.WriteFloat64((double)value); break;
            case SyncPropertyWireType.String: writer.WriteString((string)value); break;
            case SyncPropertyWireType.Vector2: writer.WriteVector2((Vector2)value); break;
            case SyncPropertyWireType.Vector3: writer.WriteVector3((Vector3)value); break;
            case SyncPropertyWireType.Vector4: writer.WriteVector4((Vector4)value); break;
            case SyncPropertyWireType.ColorRgba: writer.WriteColor((Color)value); break;
            default:
                throw new InvalidOperationException($"Unhandled wire type {wireType}.");
        }
    }

    private static bool TryReadPropertyValue(SnapshotReader reader, SyncPropertyWireType wireType, out object? value)
    {
        switch(wireType)
        {
            case SyncPropertyWireType.Bool:
                value = null;
                return reader.TryReadBool(out bool boolValue) && Assign(out value, boolValue);
            case SyncPropertyWireType.Byte:
                value = null;
                return reader.TryReadByte(out byte byteValue) && Assign(out value, byteValue);
            case SyncPropertyWireType.Int32:
                value = null;
                return reader.TryReadInt32(out int intValue) && Assign(out value, intValue);
            case SyncPropertyWireType.Float32:
                value = null;
                return reader.TryReadFloat32(out float floatValue) && Assign(out value, floatValue);
            case SyncPropertyWireType.Float64:
                value = null;
                return reader.TryReadFloat64(out double doubleValue) && Assign(out value, doubleValue);
            case SyncPropertyWireType.String:
                value = null;
                return reader.TryReadString(out string? stringValue) && Assign(out value, stringValue);
            case SyncPropertyWireType.Vector2:
                value = null;
                return reader.TryReadVector2(out Vector2 vector2Value) && Assign(out value, vector2Value);
            case SyncPropertyWireType.Vector3:
                value = null;
                return reader.TryReadVector3(out Vector3 vector3Value) && Assign(out value, vector3Value);
            case SyncPropertyWireType.Vector4:
                value = null;
                return reader.TryReadVector4(out Vector4 vector4Value) && Assign(out value, vector4Value);
            case SyncPropertyWireType.ColorRgba:
                value = null;
                return reader.TryReadColor(out Color colorValue) && Assign(out value, colorValue);
            default:
                value = null;
                return false;
        }
    }

    private static bool Assign(out object? target, object? source)
    {
        target = source;
        return true;
    }

    /// <summary>
    /// Resolves every synced component type name against the object's actual
    /// components, yielding (schema, live instance) pairs.
    /// </summary>
    private IEnumerable<(ComponentSchema Schema, GameComponent Instance)> ResolveSyncedComponents(
        GameObject entity, List<string> syncedTypeNames)
    {
        foreach(var typeName in syncedTypeNames)
        {
            var schema = _schemas.ResolveByName(typeName);
            if(schema == null)
                continue;

            if(!entity.Components.TryGetValue(schema.ComponentType, out var raw) || raw == null)
                continue; // the object does not carry this component type

            yield return (schema, raw);
        }
    }

    private ObjectSendState GetOrCreateState(GameObject entity)
    {
        if(!_sendStates.TryGetValue(entity, out var state))
        {
            state = new ObjectSendState();
            _sendStates[entity] = state;
        }
        return state;
    }

    /// <summary>
    /// Drops send state for objects that no longer exist in the swept scenes
    /// (despawn). An object that is truly gone is additionally announced to the
    /// peers with a DespawnObject packet and its network id is released; an
    /// object merely skipped this tick (disabled component, throttled interval)
    /// keeps existing and is not despawned.
    /// </summary>
    private void PruneStatesNotSeen(NetworkIdManager? idManager)
    {
        if(_sendStates.Count == 0)
            return;

        List<GameObject>? stale = null;
        foreach(var key in _sendStates.Keys)
        {
            if(!_seenThisTick.Contains(key))
                (stale ??= new List<GameObject>()).Add(key);
        }

        if(stale == null)
            return;
        foreach(var key in stale)
        {
            _sendStates.Remove(key);
            if(idManager != null && FindEntity(key.Id) == null)
            {
                BroadcastDespawn(idManager, key);
                // Lag compensation (Phase 3 item 15): the object is gone, so
                // its observed-state history dies with it — a hit check must
                // not hit a despawned object's stale trail.
                _transformHistory.Remove(key.Id);
            }
        }
    }

    // ====================================================
    // Spawn / despawn replication
    // ====================================================

    /// <summary>
    /// Server: assigns session network ids to every scene-authored entity
    /// carrying an enabled <see cref="NetworkComponent"/> in the bound scenes.
    /// The session calls this once while hosting, so such entities are valid
    /// RPC targets (<see cref="Engine.Networking.Rpc.RpcSystem"/> resolves
    /// targets through the Guid ↔ ushort id map) the moment the session is up
    /// — without waiting for the first replication sweep to lazily assign ids.
    ///
    /// Scene-authored entities already participate in spawn/despawn
    /// replication like any runtime-spawned object: the regular sweep
    /// announces them (full <c>[Sync]</c> state) to every connection including
    /// late joiners, and their ids flow to clients through those spawn
    /// packets. This method only front-loads the id assignment; entities added
    /// to the scenes after hosting starts get their ids lazily from the sweep.
    /// Returns the number of ids newly assigned.
    /// </summary>
    public int RegisterSceneAuthoredNetworkIds()
    {
        if(_role != NetworkRole.Server)
            return 0;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return 0;

        int assigned = 0;
        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null
                   || !entity.Components.TryGetValue(typeof(NetworkComponent), out var raw)
                   || raw is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                    continue;

                if(idManager.TryGetId(entity.Id, out _))
                    continue;

                idManager.AssignOrGet(entity.Id);
                assigned++;
            }
        }

        return assigned;
    }

    /// <summary>
    /// Server: tears the replication state for the currently bound scenes down
    /// in wire order before a host-driven scene switch — every networked
    /// object with an assigned id is despawn-broadcast (clients destroy their
    /// replicas and release the ids), the server releases the ids and forgets
    /// per-object send/history/prediction state, and the spawn-announce set is
    /// cleared so the post-switch scene's objects are announced as fresh
    /// spawns. The authoritative objects themselves are left alive: the
    /// host's own scene unload destroys them.
    /// The session calls this from <c>SwitchAllPeers</c> before switching; on
    /// its own it is a no-op on the client role.
    /// </summary>
    public void PrepareSceneSwitch()
    {
        if(_role != NetworkRole.Server || _transport == null)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            // Snapshot first: the broadcast below does not mutate the walk,
            // but the caller may switch scenes inside the same call.
            List<GameObject>? targets = null;
            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null
                   || !entity.Components.TryGetValue(typeof(NetworkComponent), out var raw)
                   || raw is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled
                   || !idManager.TryGetId(entity.Id, out _))
                    continue;
                (targets ??= new List<GameObject>()).Add(entity);
            }

            if(targets == null)
                continue;

            foreach(var entity in targets)
            {
                _clientSendStates.Remove(entity);
                _sendStates.Remove(entity);
                _predictionStates.Remove(entity);
                _remoteInterpolation.Remove(entity);
                _interpolationSeen.Remove(entity);
                _transformHistory.Remove(entity.Id);
                BroadcastDespawn(idManager, entity);
            }
        }
    }

    /// <summary>
    /// Server: sends a SpawnObject packet for every current networked object to
    /// one freshly connected peer (late joiners). The session calls this from
    /// the transport's PeerConnected event, right after
    /// <see cref="AddConnection"/>. Receiving a duplicate spawn is safe: the
    /// client-side handler is idempotent. With interest culling enabled the
    /// walk is relevance-filtered: a connection with no anchor receives
    /// everything; an anchored one only the currently relevant objects (its
    /// visibility set is seeded, and skipped objects arrive via the per-tick
    /// bookkeeping when they enter relevance).
    /// </summary>
    public void SendSpawnPackets(TransportConnectionId connection)
    {
        if(_role != NetworkRole.Server || _transport == null)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        bool culling = InterestCullingEnabled;
        ConnectionInterestState? interest = null;
        if(culling)
        {
            UpdateConnectionAnchors(); // resolve the joiner's anchor (if it owns anything already)
            interest = GetOrCreateInterestState(connection);
        }

        _seenThisTick.Clear(); // reused here purely as a per-call dedupe set
        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null || !_seenThisTick.Add(entity))
                    continue;

                if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
                   || rawNetworkComponent is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                    continue;

                if(culling && !IsRelevantToConnection(connection, interest!, entity))
                    continue; // culled for this joiner: it gets the spawn when the object enters relevance

                WriteSpawnPacket(idManager, entity, networkComponent);
                var payload = _spawnWriter.Segment;
                _transport.Send(connection, payload, SpawnDeliveryMode);
                _spawnAnnounced.Add(entity.Id);
                interest?.Visible.Add(entity.Id);
            }
        }
    }

    /// <summary>
    /// Server: re-sends one object's SpawnObject packet to every connected
    /// peer. The session calls this from <c>SetObjectOwner</c> after an
    /// ownership grant, so peers that already received the object's spawn
    /// (whose packets carried the old — possibly null — owner) learn the new
    /// owner; the client-side spawn handler is idempotent and updates the
    /// ownership fields on existing replicas. Harmless to call for an object
    /// that was never announced: the packet carries full state either way.
    /// With interest culling enabled only connections currently holding the
    /// object in their visibility set receive it; a culled connection gets a
    /// fresh spawn (carrying the new owner) when the object re-enters
    /// relevance.
    /// </summary>
    public void ReannounceObject(GameObject entity)
    {
        if(_role != NetworkRole.Server || _transport == null)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
           || rawNetworkComponent is not NetworkComponent networkComponent
           || !networkComponent.isEnabled)
            return;

        WriteSpawnPacket(idManager, entity, networkComponent);
        var payload = _spawnWriter.Segment;
        if(InterestCullingEnabled)
        {
            foreach(var connection in _connections)
            {
                if(!GetOrCreateInterestState(connection).Visible.Contains(entity.Id))
                    continue; // culled for this connection
                _transport.Send(connection, payload, SpawnDeliveryMode);
            }
        }
        else
        {
            foreach(var connection in _connections)
                _transport.Send(connection, payload, SpawnDeliveryMode);
        }
        _spawnAnnounced.Add(entity.Id);
    }

    /// <summary>
    /// Server: encodes one SpawnObject packet into <see cref="_spawnWriter"/>:
    /// networkId, 16-byte object Guid, the ownership byte and owner peer id
    /// (see <see cref="ReplicationProtocol"/>), then one full-values component
    /// entry per replicated component (same entry layout as Snapshot, every
    /// field present).
    /// </summary>
    private void WriteSpawnPacket(NetworkIdManager idManager, GameObject entity, NetworkComponent networkComponent)
    {
        _spawnWriter.Reset();
        _spawnWriter.WriteByte((byte)ReplicationPacketType.SpawnObject);
        _spawnWriter.WriteByte(ReplicationProtocol.ProtocolVersion);
        _spawnWriter.WriteVarint(idManager.AssignOrGet(entity.Id));
        WriteGuid(_spawnWriter, entity.Id);
        _spawnWriter.WriteByte((byte)networkComponent.Ownership);
        // +1 bias so "no owner" is representable as a single 0 varint byte.
        _spawnWriter.WriteVarint((uint)((networkComponent.OwnerPeerId ?? -1) + 1));

        var synced = new List<(ComponentSchema Schema, GameComponent Instance)>();
        foreach(var (schema, instance) in ResolveSyncedComponents(entity, networkComponent.SyncedComponentTypeNames))
            synced.Add((schema, instance));

        int componentCountPatchIndex = _spawnWriter.Length;
        _spawnWriter.WriteVarintFixed(0, CountVarintWidth);

        foreach(var (schema, instance) in synced)
            WriteFullComponentEntry(_spawnWriter, schema, instance);

        _spawnWriter.PatchVarintFixed(componentCountPatchIndex, (uint)synced.Count, CountVarintWidth);
    }

    /// <summary>
    /// Server: announces one destroyed object to every connected peer and
    /// releases its network id. The Guid is resolvable through the id manager
    /// because despawned objects were assigned one.
    /// </summary>
    private void BroadcastDespawn(NetworkIdManager idManager, GameObject entity)
    {
        _spawnAnnounced.Remove(entity.Id);

        if(!idManager.TryGetId(entity.Id, out ushort id))
            return;

        if(_transport != null && _connections.Count > 0)
        {
            WriteDespawnPacket(id);
            var payload = _spawnWriter.Segment;
            foreach(var connection in _connections)
                _transport.Send(connection, payload, SpawnDeliveryMode);
        }

        // Interest culling: the object is truly gone, so every connection's
        // visibility set forgets it (the per-connection despawn above covers
        // the replicas; a connection that had it culled never saw it).
        foreach(var interest in _interestStates.Values)
            interest.Visible.Remove(entity.Id);

        idManager.Release(entity.Id);
    }

    /// <summary>
    /// Encodes one DespawnObject packet into <see cref="_spawnWriter"/>
    /// (network id only — the client resolves it through its local id table).
    /// Used both by the true-despawn broadcast and by interest culling when
    /// an object leaves one connection's relevance.
    /// </summary>
    private void WriteDespawnPacket(ushort networkId)
    {
        _spawnWriter.Reset();
        _spawnWriter.WriteByte((byte)ReplicationPacketType.DespawnObject);
        _spawnWriter.WriteByte(ReplicationProtocol.ProtocolVersion);
        _spawnWriter.WriteVarint(networkId);
    }

    /// <summary>
    /// Server: destroys every networked object owned by
    /// <paramref name="ownerPeerId"/> — the disconnect policy path
    /// (Networking-Plan Phase 3 item 18). Each object goes through the regular
    /// despawn broadcast (<see cref="BroadcastDespawn"/>: DespawnObject packet
    /// to the remaining connections, per-connection interest visibility
    /// cleared, network id released), its lag-comp history and prediction
    /// state are dropped, and the local (authoritative) object is destroyed.
    /// Objects that were never announced to a peer are handled the same way —
    /// <see cref="BroadcastDespawn"/> tolerates peers that never saw them.
    /// </summary>
    /// <returns>The number of objects destroyed.</returns>
    public int DespawnOwnedObjects(int ownerPeerId)
    {
        if(_role != NetworkRole.Server || _transport == null)
            return 0;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return 0;

        int destroyed = 0;
        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            // Snapshot first: destroying entities below mutates the walk.
            List<GameObject>? targets = null;
            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null
                   || !entity.Components.TryGetValue(typeof(NetworkComponent), out var raw)
                   || raw is not NetworkComponent networkComponent
                   || networkComponent.Ownership != NetworkComponent.NetworkOwnership.PlayerOwner
                   || networkComponent.OwnerPeerId != ownerPeerId)
                    continue;
                (targets ??= new List<GameObject>()).Add(entity);
            }

            if(targets == null)
                continue;

            foreach(var entity in targets)
            {
                _clientSendStates.Remove(entity);  // no ClientSync for a dead object
                _sendStates.Remove(entity);        // the tick prune must not re-announce it
                _predictionStates.Remove(entity);  // prediction state dies with the object
                _remoteInterpolation.Remove(entity);
                _interpolationSeen.Remove(entity);
                _transformHistory.Remove(entity.Id);
                BroadcastDespawn(idManager, entity);
                entity.Destroy();
                destroyed++;
            }
        }

        return destroyed;
    }

    /// <summary>Writes a Guid as its fixed 16-byte little-endian byte array form.</summary>
    private static void WriteGuid(SnapshotWriter writer, Guid guid)
    {
        byte[] bytes = guid.ToByteArray();
        for(int i = 0; i < 16; i++)
            writer.WriteByte(bytes[i]);
    }

    private static bool TryReadGuid(SnapshotReader reader, out Guid guid)
    {
        guid = Guid.Empty;
        var bytes = new byte[16];
        for(int i = 0; i < 16; i++)
        {
            if(!reader.TryReadByte(out bytes[i]))
                return false;
        }
        guid = new Guid(bytes);
        return true;
    }

    /// <summary>
    /// Writes one component entry carrying the complete current field set (no
    /// dirty comparison — spawns always carry full state).
    /// </summary>
    private static void WriteFullComponentEntry(SnapshotWriter writer, ComponentSchema schema, GameComponent instance)
    {
        int propertyCount = schema.Properties.Count;
        var mask = new byte[(propertyCount + 7) >> 3];
        for(int i = 0; i < propertyCount; i++)
            mask[i >> 3] |= (byte)(1 << (i & 7));

        writer.WriteVarint(schema.WireTypeId);
        writer.WriteVarint((uint)mask.Length);
        for(int i = 0; i < mask.Length; i++)
            writer.WriteByte(mask[i]);

        for(int i = 0; i < propertyCount; i++)
            WritePropertyValue(writer, schema.Properties[i].WireType, schema.Properties[i].Getter(instance)!);
    }

    /// <summary>
    /// Client: applies one received SpawnObject packet. Creates the GameObject
    /// (with the server's Guid, so later snapshots resolve), a
    /// <see cref="NetworkComponent"/>, and every listed component
    /// (default-initialized), then applies the carried <c>[Sync]</c> values and
    /// binds the server-assigned network id in the <see cref="NetworkIdManager"/>.
    /// Idempotent: an object that already exists locally (duplicate spawn, or
    /// the listen-server host receiving its own announcements over loopback) is
    /// not recreated — only its values are applied.
    /// </summary>
    public void HandleSpawnBytes(TransportConnectionId from, byte[] data)
    {
        if(_role == NetworkRole.None)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        var reader = new SnapshotReader(data);
        try
        {
            if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.SpawnObject)
                throw new FormatException($"Unexpected packet type {packetType} for a spawn packet.");
            if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
                throw new FormatException($"Unsupported protocol version {version}.");
            if(!reader.TryReadVarint(out uint rawId) || rawId == NetworkIdManager.InvalidId || rawId > ushort.MaxValue)
                throw new FormatException("Invalid spawn network id.");
            var networkId = (ushort)rawId;
            if(!TryReadGuid(reader, out Guid guid))
                throw new FormatException("Truncated spawn Guid.");
            if(!reader.TryReadByte(out byte ownershipValue)
               || ownershipValue > (byte)NetworkComponent.NetworkOwnership.PlayerOwner)
                throw new FormatException("Invalid spawn ownership value.");
            var ownership = (NetworkComponent.NetworkOwnership)ownershipValue;
            if(!reader.TryReadVarint(out uint ownerPeerIdPlusOne) || ownerPeerIdPlusOne > int.MaxValue)
                throw new FormatException("Invalid spawn owner peer id.");
            int? ownerPeerId = ownerPeerIdPlusOne == 0 ? null : (int)(ownerPeerIdPlusOne - 1);

            if(!idManager.Register(guid, networkId))
            {
                RaiseDiagnostic($"Spawn for {guid} conflicts with the local id table (id {networkId} in use); packet dropped.");
                return;
            }

            bool created = false;
            GameObject? entity = FindEntity(guid);
            if(entity == null)
            {
                var scene = ResolveSpawnScene();
                if(scene?.Entities == null)
                {
                    if(!_warnedNoSpawnScene)
                    {
                        _warnedNoSpawnScene = true;
                        RaiseDiagnostic("Spawn packet received but no scene is bound (BindScene/SetSceneSource); object not created.");
                    }
                    return;
                }

                entity = new GameObject
                {
                    Name = $"Net {networkId}",
                    ContextScene = scene,
                    IsRuntimeCreated = true,
                    Id = guid,
                };
                entity.AddComponent(new NetworkComponent
                {
                    Ownership = ownership,
                    OwnerPeerId = ownerPeerId,
                });
                scene.Entities.AddEntity(entity);
                created = true;
            }

            if(!reader.TryReadVarint(out uint componentCount) || componentCount > ushort.MaxValue)
                throw new FormatException("Invalid spawn component count.");

            entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent);
            var syncedNames = created && rawNetworkComponent is NetworkComponent
                ? new List<string>()
                : null;

            // The ownership fields are authoritative server state like the
            // [Sync] values: update them on existing replicas too, so an
            // ownership granted after the first spawn (SetObjectOwner
            // re-announces the object) reaches clients that already have the
            // object. On a listen server the host's loopback client applies
            // into the shared server scene, where the values are identical.
            if(rawNetworkComponent is NetworkComponent existingNetworkComponent)
            {
                existingNetworkComponent.Ownership = ownership;
                existingNetworkComponent.OwnerPeerId = ownerPeerId;
            }

            for(uint componentIndex = 0; componentIndex < componentCount; componentIndex++)
            {
                if(!reader.TryReadVarint(out uint wireTypeId))
                    throw new FormatException("Truncated component id.");
                if(!_schemas.TryGetSchemaByWireId(wireTypeId, out var schema) || schema == null)
                    throw new FormatException($"Spawn references unknown component wire id {wireTypeId}.");

                var mask = ReadComponentMask(reader, schema!);

                if(!entity.Components.TryGetValue(schema.ComponentType, out var rawComponent) || rawComponent == null)
                {
                    var createdComponent = (GameComponent)Activator.CreateInstance(schema.ComponentType)!;
                    entity.AddComponent(createdComponent);
                    rawComponent = createdComponent;
                }

                // The packet's component list is exactly what the server
                // replicates, so for a freshly created replica it becomes the
                // SyncedComponentTypeNames regardless of whether the component
                // existed before the entry: AddEntity auto-adds a
                // TransformComponent to every new object, which used to leave
                // the list empty and silently excluded the object from
                // ClientSync (the send side resolves components by name).
                syncedNames?.Add(schema.DisplayName);

                ApplyMaskedValues(reader, schema!, mask, rawComponent);
            }

            if(reader.HasRemaining)
                throw new FormatException("Trailing bytes after spawn packet.");

            // Spawn (fresh or idempotent re-announce) carries authoritative full
            // values applied directly above; drop any buffered remote-transform
            // timeline so the next snapshot seeds from the spawn state (snaps,
            // never interpolates from a stale pre-spawn timeline).
            _remoteInterpolation.Remove(entity);
            _interpolationSeen.Remove(entity);

            if(syncedNames != null && rawNetworkComponent is NetworkComponent networkComponent)
                networkComponent.SyncedComponentTypeNames = syncedNames;
        }
        catch(Exception exception) when(exception is FormatException or InvalidOperationException)
        {
            _malformedPacketCount++;
            if(_malformedPacketCount <= 5)
                RaiseDiagnostic($"Discarding malformed spawn packet from connection {from.Value}: {exception.Message}");
        }
    }

    /// <summary>
    /// Client: applies one received DespawnObject packet — destroys the local
    /// object and releases its network id. Only the Client role executes this:
    /// on a listen server the host's own world is authoritative, so its own
    /// despawn announcements arriving over loopback must not destroy it.
    /// Unknown ids (already gone, joined mid-flight) are ignored.
    /// </summary>
    public void HandleDespawnBytes(TransportConnectionId from, byte[] data)
    {
        if(_role != NetworkRole.Client)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        var reader = new SnapshotReader(data);
        try
        {
            if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.DespawnObject)
                throw new FormatException($"Unexpected packet type {packetType} for a despawn packet.");
            if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
                throw new FormatException($"Unsupported protocol version {version}.");
            if(!reader.TryReadVarint(out uint rawId) || rawId == NetworkIdManager.InvalidId || rawId > ushort.MaxValue)
                throw new FormatException("Invalid despawn network id.");

            if(!idManager.TryGetGuid((ushort)rawId, out Guid guid))
                return; // never knew (or already removed) this object

            var entity = FindEntity(guid);
            if(entity != null)
            {
                _clientSendStates.Remove(entity); // no more ClientSync for a dead object
                _remoteInterpolation.Remove(entity);
                _interpolationSeen.Remove(entity);
                entity.Destroy();
            }
            idManager.Release(guid);
        }
        catch(Exception exception) when(exception is FormatException or InvalidOperationException)
        {
            _malformedPacketCount++;
            if(_malformedPacketCount <= 5)
                RaiseDiagnostic($"Discarding malformed despawn packet from connection {from.Value}: {exception.Message}");
        }
    }

    // ====================================================
    // Client: decode + apply
    // ====================================================

    /// <summary>
    /// Applies one received snapshot packet. The session layer calls this from
    /// the transport's <c>DataReceived</c> event (main thread). The Server role
    /// accepts them too: on a listen server the host's own player is a normal
    /// loopback client (Networking-Plan "Hosting"), so its inbound snapshots go
    /// through the same apply path — the values it applies were read from its
    /// own authoritative world, so applying is a no-op round trip. Entries
    /// whose object the local world does not know yet (id not assigned, object
    /// not spawned, component absent) are skipped — spawn/despawn packets
    /// carry them (see <see cref="HandleSpawnBytes"/>).
    /// </summary>
    /// <remarks>
    /// <para><b>Ownership correction semantics (Networking-Plan: "server
    /// correction"; Phase 3 item 14 prediction):</b> server-owned objects and
    /// the server role apply every masked value unconditionally — the server
    /// value always wins. Locally-owned PlayerOwner objects (client role,
    /// <see cref="NetworkComponent.Ownership"/> PlayerOwner with
    /// <see cref="NetworkComponent.OwnerPeerId"/> equal to the assigned peer
    /// id) take the prediction path instead
    /// (<see cref="ApplyMaskedValuesWithPrediction"/>): the local value is the
    /// user's prediction, so a snapshot value within
    /// <see cref="CorrectionEpsilon"/> of it leaves the prediction standing, a
    /// value matching something the client recently sent in a ClientSync is
    /// treated as the server's echo (no correction), and only a genuine
    /// divergence corrects — instantly, or lerped over
    /// <see cref="CorrectionLerpSeconds"/> when the property opted into
    /// <c>[Sync(Interpolate = true)]</c>. The corrected value flows back to
    /// the server through the owner's next ClientSync, so the loop converges
    /// instead of ping-ponging. Input-replay rewind (timestamped command
    /// history replayed on correction) remains out of scope: the engine has no
    /// input-abstraction layer to replay from.</para>
    /// </remarks>
    public void HandleSnapshotBytes(TransportConnectionId from, byte[] data)
    {
        if(_role == NetworkRole.None)
            return; // unconfigured: nothing to apply into

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        var reader = new SnapshotReader(data);
        try
        {
            if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.Snapshot)
                throw new FormatException($"Unknown packet type {packetType}.");
            if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
                throw new FormatException($"Unsupported protocol version {version}.");
            if(!reader.TryReadVarint(out uint objectCount) || objectCount > ushort.MaxValue)
                throw new FormatException("Invalid object count.");

            for(uint objectIndex = 0; objectIndex < objectCount; objectIndex++)
            {
                if(!reader.TryReadVarint(out uint rawId) || rawId > ushort.MaxValue)
                    throw new FormatException("Invalid object network id.");
                var networkId = (ushort)rawId;

                if(!reader.TryReadVarint(out uint componentCount) || componentCount > ushort.MaxValue)
                    throw new FormatException("Invalid component count.");

                if(!idManager.TryGetGuid(networkId, out var guid))
                {
                    SkipObjectEntries(reader, componentCount);
                    continue;
                }

                GameObject? entity = FindEntity(guid);
                if(entity == null)
                {
                    SkipObjectEntries(reader, componentCount);
                    continue;
                }

                // Ownership asymmetry: locally-owned PlayerOwner objects take
                // the prediction/reconciliation apply path (divergence-based
                // correction, echo suppression, lerped corrections);
                // everything else — Server-owned objects, the server's own
                // objects, anything on the server role — applies the server
                // values unconditionally.
                bool locallyOwned = IsLocallyOwnedPlayerObject(entity);

                for(uint componentIndex = 0; componentIndex < componentCount; componentIndex++)
                {
                    if(!reader.TryReadVarint(out uint wireTypeId))
                        throw new FormatException("Truncated component id.");
                    if(!_schemas.TryGetSchemaByWireId(wireTypeId, out var schema) || schema == null)
                        throw new FormatException($"Unknown component wire id {wireTypeId}.");

                    var mask = ReadComponentMask(reader, schema!);

                    if(!entity.Components.TryGetValue(schema.ComponentType, out var rawComponent) || rawComponent == null)
                    {
                        SkipFields(reader, schema!, mask);
                        continue;
                    }

                    if(locallyOwned)
                        ApplyMaskedValuesWithPrediction(reader, schema!, mask, rawComponent!, entity);
                    else if(ShouldInterpolateRemoteTransform(entity, schema!))
                        ApplyMaskedValuesWithRemoteInterpolation(reader, schema!, mask, rawComponent!, entity);
                    else
                        ApplyMaskedValues(reader, schema!, mask, rawComponent!);
                }
            }

            if(reader.HasRemaining)
                throw new FormatException("Trailing bytes after snapshot.");
        }
        catch(Exception exception) when(exception is FormatException or InvalidOperationException)
        {
            _malformedPacketCount++;
            if(_malformedPacketCount <= 5)
                RaiseDiagnostic($"Discarding malformed snapshot from connection {from.Value}: {exception.Message}");
        }
    }

    /// <summary>Skips one object's component entries without applying them (schema sizes are known).</summary>
    private void SkipObjectEntries(SnapshotReader reader, uint componentCount)
    {
        for(uint i = 0; i < componentCount; i++)
        {
            if(!reader.TryReadVarint(out uint wireTypeId))
                throw new FormatException("Truncated component id while skipping.");
            if(!_schemas.TryGetSchemaByWireId(wireTypeId, out var schema) || schema == null)
                throw new FormatException($"Snapshot references unknown component wire id {wireTypeId}; cannot skip.");

            var mask = ReadComponentMask(reader, schema!);
            SkipFields(reader, schema!, mask);
        }
    }

    /// <summary>Reads and validates one component presence bitmask.</summary>
    private static byte[] ReadComponentMask(SnapshotReader reader, ComponentSchema schema)
    {
        if(!reader.TryReadVarint(out uint maskByteCount) || maskByteCount == 0
           || maskByteCount > (uint)((schema.Properties.Count + 7) >> 3))
            throw new FormatException("Invalid field mask length.");

        var mask = new byte[maskByteCount];
        for(int i = 0; i < maskByteCount; i++)
        {
            if(!reader.TryReadByte(out mask[i]))
                throw new FormatException("Truncated field mask.");
        }
        return mask;
    }

    /// <summary>Reads the values selected by <paramref name="mask"/> and writes them through the schema setters.</summary>
    private static void ApplyMaskedValues(SnapshotReader reader, ComponentSchema schema, byte[] mask, GameComponent component)
    {
        for(int propIndex = 0; propIndex < schema.Properties.Count; propIndex++)
        {
            if(((mask[propIndex >> 3] >> (propIndex & 7)) & 1) == 0)
                continue;

            var property = schema.Properties[propIndex];
            if(!TryReadPropertyValue(reader, property.WireType, out var value))
                throw new FormatException($"Truncated value for '{schema.DisplayName}.{property.Name}'.");

            property.Setter(component, value);
        }
    }

    /// <summary>
    /// True when this snapshot apply should route into the remote-transform
    /// interpolation buffer: client role, interpolation enabled, and the
    /// object is not locally owned (locally-owned PlayerOwner objects keep the
    /// prediction path; the server role and server-owned objects on the server
    /// apply unconditionally). Only TransformComponent snapshots are buffered;
    /// other components apply directly.
    /// </summary>
    private bool ShouldInterpolateRemoteTransform(GameObject entity, ComponentSchema schema)
    {
        return RemoteTransformInterpolationEnabled
               && _role == NetworkRole.Client
               && schema.ComponentType == typeof(TransformComponent)
               && !IsLocallyOwnedPlayerObject(entity);
    }

    /// <summary>
    /// Remote-entity interpolation flavor of <see cref="ApplyMaskedValues"/>
    /// (client role, non-locally-owned TransformComponent): WorldPosition and
    /// Rotation are read from the snapshot but NOT written directly to the
    /// live component on every packet. Instead they are appended to the
    /// object's receive-timestamped <see cref="RemoteTransformInterpolationBuffer"/>
    /// (other fields such as Scale still apply immediately). The first sample
    /// after a spawn/seed and a sample whose jump exceeds
    /// <see cref="RemoteInterpolationSnapDistance"/> snap the live transform
    /// and reset the timeline (spawn/teleport); steady motion is presented
    /// from the buffer each Update at <c>now - delay</c> (see
    /// <see cref="UpdateRemoteTransformInterpolation"/>).
    /// </summary>
    private void ApplyMaskedValuesWithRemoteInterpolation(SnapshotReader reader, ComponentSchema schema, byte[] mask,
        GameComponent component, GameObject entity)
    {
        if(component is not TransformComponent transform)
        {
            ApplyMaskedValues(reader, schema, mask, component);
            return;
        }

        var buffer = GetOrCreateRemoteInterpolationBuffer(entity);
        float now = _elapsedSeconds;
        Vector2 position = buffer.HasSamples ? buffer.LatestPosition : transform.WorldPosition;
        float rotation = buffer.HasSamples ? buffer.LatestRotation : transform.Rotation;
        bool positionUpdated = false;
        bool rotationUpdated = false;

        for(int propIndex = 0; propIndex < schema.Properties.Count; propIndex++)
        {
            if(((mask[propIndex >> 3] >> (propIndex & 7)) & 1) == 0)
                continue;

            var property = schema.Properties[propIndex];
            if(!TryReadPropertyValue(reader, property.WireType, out var value))
                throw new FormatException($"Truncated value for '{schema.DisplayName}.{property.Name}'.");

            if(property.Name == nameof(TransformComponent.WorldPosition) && value is Vector2 newPosition)
            {
                position = newPosition;
                positionUpdated = true;
                continue;
            }

            if(property.Name == nameof(TransformComponent.Rotation) && value is float newRotation)
            {
                rotation = newRotation;
                rotationUpdated = true;
                continue;
            }

            property.Setter(component, value);
        }

        if(!positionUpdated && !rotationUpdated)
            return;

        float tickSeconds = TickRateHz > 0f ? 1f / TickRateHz : 1f / DefaultTickRateHz;
        if(entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
           && rawNetworkComponent is NetworkComponent networkComponent
           && networkComponent.SyncIntervalOverride is float overrideSeconds
           && overrideSeconds > 0f)
        {
            tickSeconds = overrideSeconds;
        }
        buffer.DelaySeconds = RemoteInterpolationDelaySeconds >= 0f
            ? RemoteInterpolationDelaySeconds
            : 2f * tickSeconds;

        // First sample after spawn/seed: snap and seed the timeline.
        if(!buffer.HasSamples)
        {
            if(positionUpdated)
                transform.WorldPosition = position;
            if(rotationUpdated)
                transform.Rotation = rotation;
            buffer.Add(now, position, rotation);
            return;
        }

        // Teleport: a large jump snaps immediately and restarts the timeline.
        if(positionUpdated && Vector2.Distance(buffer.LatestPosition, position) > RemoteInterpolationSnapDistance)
        {
            buffer.Reset();
            transform.WorldPosition = position;
            transform.Rotation = rotation;
            buffer.Add(now, position, rotation);
            return;
        }

        buffer.Add(now, position, rotation);
    }

    private RemoteTransformInterpolationBuffer GetOrCreateRemoteInterpolationBuffer(GameObject entity)
    {
        if(!_remoteInterpolation.TryGetValue(entity, out var buffer))
        {
            buffer = new RemoteTransformInterpolationBuffer();
            _remoteInterpolation[entity] = buffer;
        }
        return buffer;
    }

    /// <summary>
    /// Per-frame remote-entity interpolation (client role only): samples every
    /// tracked non-owned replicated transform at <c>now - DelaySeconds</c>
    /// (two sync intervals by default) and writes the interpolated position
    /// and rotation into the live <c>TransformComponent</c>. Clamps at the
    /// timeline ends, so a stationary object holds its latest sample. Prunes
    /// states for objects that are gone, locally owned, or lost their
    /// transform. Does nothing on the server role (server transforms and
    /// lag-comp history stay authoritative).
    /// </summary>
    private void UpdateRemoteTransformInterpolation()
    {
        if(_role != NetworkRole.Client)
            return;

        if(!RemoteTransformInterpolationEnabled)
        {
            if(_remoteInterpolation.Count > 0)
            {
                _remoteInterpolation.Clear();
                _interpolationSeen.Clear();
            }
            return;
        }

        if(_remoteInterpolation.Count == 0)
            return;

        float now = _elapsedSeconds;
        bool pruneDue = now >= _nextInterpolationPruneAt;
        if(pruneDue)
            _interpolationSeen.Clear();

        List<GameObject>? stale = null;
        foreach(var pair in _remoteInterpolation)
        {
            var entity = pair.Key;
            var buffer = pair.Value;

            if(entity == null
               || IsLocallyOwnedPlayerObject(entity)
               || !entity.Components.TryGetValue(typeof(TransformComponent), out var rawTransform)
               || rawTransform is not TransformComponent transform)
            {
                (stale ??= new List<GameObject>()).Add(entity!);
                continue;
            }

            _interpolationSeen.Add(entity);

            // DelaySeconds is stamped on every buffered apply (auto = two
            // sync intervals; 0 is a valid explicit override).
            float delay = buffer.DelaySeconds < 0f ? 0f : buffer.DelaySeconds;
            if(buffer.HasSamples)
            {
                buffer.Sample(now - delay, out var position, out var rotation);
                if(!PredictionCorrection.ValuesWithinEpsilon(transform.WorldPosition, position, 1e-5f))
                    transform.WorldPosition = position;
                if(MathF.Abs(transform.Rotation - rotation) > 1e-6f)
                    transform.Rotation = rotation;
            }
        }

        if(pruneDue)
        {
            _nextInterpolationPruneAt = now + 1f;
            foreach(var key in _remoteInterpolation.Keys)
            {
                if(!_interpolationSeen.Contains(key))
                    (stale ??= new List<GameObject>()).Add(key);
            }
        }

        if(stale != null)
        {
            foreach(var key in stale)
            {
                _remoteInterpolation.Remove(key);
                _interpolationSeen.Remove(key);
            }
        }
    }

    /// <summary>
    /// The OwnerWritable-enforcing flavor of <see cref="ApplyMaskedValues"/>
    /// (server-side ClientSync receive path): values for
    /// <see cref="SyncAttribute.OwnerWritable"/> properties are applied, while
    /// values for every other property are read — the sender wrote them, so
    /// they must be consumed to keep the packet stream aligned — and
    /// discarded. Returns how many fields were discarded and appends their
    /// "Type.Property" names to <paramref name="ignoredNames"/>, so the caller
    /// can raise its throttled "server-authoritative field ignored" diagnostic.
    /// </summary>
    private static int ApplyMaskedValuesOwnerWritable(SnapshotReader reader, ComponentSchema schema, byte[] mask,
        GameComponent component, List<string> ignoredNames)
    {
        int ignored = 0;
        for(int propIndex = 0; propIndex < schema.Properties.Count; propIndex++)
        {
            if(((mask[propIndex >> 3] >> (propIndex & 7)) & 1) == 0)
                continue;

            var property = schema.Properties[propIndex];
            if(!TryReadPropertyValue(reader, property.WireType, out var value))
                throw new FormatException($"Truncated value for '{schema.DisplayName}.{property.Name}'.");

            if(!property.OwnerWritable)
            {
                ignored++;
                ignoredNames.Add($"{schema.DisplayName}.{property.Name}");
                continue;
            }

            property.Setter(component, value);
        }

        return ignored;
    }

    /// <summary>
    /// True when this client locally owns the object's replication:
    /// client role, <see cref="NetworkComponent.Ownership"/> PlayerOwner, and
    /// <see cref="NetworkComponent.OwnerPeerId"/> equal to the assigned peer
    /// id. Only these objects take the prediction apply path.
    /// </summary>
    private bool IsLocallyOwnedPlayerObject(GameObject entity)
    {
        if(_role != NetworkRole.Client || _localPeerId == null)
            return false;
        if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var raw)
           || raw is not NetworkComponent networkComponent)
            return false;
        return networkComponent.Ownership == NetworkComponent.NetworkOwnership.PlayerOwner
               && networkComponent.OwnerPeerId == _localPeerId;
    }

    private ObjectPredictionState GetOrCreatePredictionState(GameObject entity)
    {
        if(!_predictionStates.TryGetValue(entity, out var state))
        {
            state = new ObjectPredictionState();
            _predictionStates[entity] = state;
        }
        return state;
    }

    /// <summary>
    /// The locally-owned PlayerOwner flavor of <see cref="ApplyMaskedValues"/>:
    /// per [Sync] property, the local value is the user's prediction and the
    /// snapshot value is a candidate correction, judged by three gates in
    /// order.
    /// <list type="number">
    ///   <item><b>Fresh local write</b> — the local value moved beyond
    ///   <see cref="PredictionCorrection.ObservationTolerance"/> since the last
    ///   per-frame observation: the write is newer than this (earlier-encoded)
    ///   snapshot, so it supersedes any correction; an in-flight lerp is
    ///   cancelled and nothing is applied.</item>
    ///   <item><b>Convergence / echo suppression</b> — the server value is
    ///   within <see cref="CorrectionEpsilon"/> of the local prediction, or it
    ///   matches a value this client recently sent in a ClientSync (the echo
    ///   ring): both mean the server state IS the prediction (or a stale echo
    ///   of it), so nothing is applied and the prediction stands.</item>
    ///   <item><b>Correction</b> — a genuine divergence: the property
    ///   interpolates (lerp toward the server value over
    ///   <see cref="CorrectionLerpSeconds"/>, retargeting when the server moves
    ///   again mid-flight) when it opted in via
    ///   <c>[Sync(Interpolate = true)]</c> and its wire type is lerpable;
    ///   otherwise it snaps straight to the server value.</item>
    /// </list>
    /// This asymmetric gating is what stops the 20 Hz snapshot from stomping
    /// locally-written values between ClientSync sends, while big server-side
    /// changes still reconcile. The corrected value is sent back through the
    /// normal ClientSync path, so server and client converge with no
    /// correction ping-pong (an in-flight lerp's property is additionally
    /// held out of ClientSync sends until it settles — the mid-lerp value must
    /// not be adopted server-side).
    /// </summary>
    private void ApplyMaskedValuesWithPrediction(SnapshotReader reader, ComponentSchema schema, byte[] mask,
        GameComponent component, GameObject entity)
    {
        var prediction = GetOrCreatePredictionState(entity);
        var componentPrediction = prediction.GetOrCreate(schema.ComponentType);
        float now = _elapsedSeconds;

        for(int propIndex = 0; propIndex < schema.Properties.Count; propIndex++)
        {
            if(((mask[propIndex >> 3] >> (propIndex & 7)) & 1) == 0)
                continue;

            var property = schema.Properties[propIndex];
            if(!TryReadPropertyValue(reader, property.WireType, out var serverValue))
                throw new FormatException($"Truncated value for '{schema.DisplayName}.{property.Name}'.");

            var state = componentPrediction.GetOrCreate(propIndex);
            object? current = property.Getter(component);

            // 1. A fresh local write supersedes the correction (lerp included).
            if(PredictionCorrection.IsFreshLocalWrite(current, state))
            {
                state.CancelLerp();
                continue;
            }

            // 2. In-flight lerp: keep it running toward the same target,
            //    retarget when the server moved again, and never restart from
            //    our own echo.
            if(state.LerpActive)
            {
                if(PredictionCorrection.ValuesWithinEpsilon(serverValue, state.LerpTargetValue, CorrectionEpsilon))
                    continue;
                if(componentPrediction.IsEcho(propIndex, serverValue, CorrectionEpsilon))
                    continue;
                PredictionCorrection.TryBeginLerp(state, current, serverValue, now, CorrectionLerpSeconds);
                continue;
            }

            // 3. Within epsilon: converged — the prediction stands.
            if(PredictionCorrection.ValuesWithinEpsilon(serverValue, current, CorrectionEpsilon))
                continue;

            // 4. The server echoing a recently-sent local value is not a
            //    correction: the local state is newer by definition.
            if(componentPrediction.IsEcho(propIndex, serverValue, CorrectionEpsilon))
                continue;

            // 5. Genuine divergence: lerp when the property opted into
            //    interpolation, otherwise snap.
            if(property.Interpolate && PredictionCorrection.TryBeginLerp(state, current, serverValue, now, CorrectionLerpSeconds))
                continue;
            property.Setter(component, serverValue);
        }
    }

    /// <summary>
    /// Per-frame client prediction upkeep, after the replication tick loop:
    /// advances every in-flight correction lerp (writing the lerped value
    /// through the property setter — local writes keep working between the
    /// lerp's steps), then re-observes every locally-owned [Sync] property so
    /// the next apply can tell a fresh user write from the prediction
    /// system's own writes. Also prunes prediction state for objects that are
    /// no longer locally owned (the state rebuilds lazily if ownership
    /// returns; the stale echo ring is intentionally dropped).
    /// </summary>
    private void UpdateClientPrediction()
    {
        if(_role != NetworkRole.Client || _localPeerId == null)
            return;

        float now = _elapsedSeconds;
        bool pruneDue = now >= _nextPredictionPruneAt;
        if(pruneDue)
            _predictionSeen.Clear();

        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null)
                    continue;

                if(!IsLocallyOwnedPlayerObject(entity))
                    continue;
                if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
                   || rawNetworkComponent is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                    continue;

                _predictionSeen.Add(entity);
                var prediction = GetOrCreatePredictionState(entity);

                foreach(var (schema, instance) in ResolveSyncedComponents(entity, networkComponent.SyncedComponentTypeNames))
                {
                    var componentPrediction = prediction.GetOrCreate(schema.ComponentType);
                    var properties = schema.Properties;

                    // 1. Advance in-flight correction lerps.
                    for(int i = 0; i < properties.Count; i++)
                    {
                        var state = componentPrediction.Find(i);
                        if(state == null || !state.LerpActive)
                            continue;
                        var lerped = PredictionCorrection.AdvanceLerp(state, now, CorrectionLerpSeconds);
                        if(lerped != null)
                            properties[i].Setter(instance, lerped);
                    }

                    // 2. Observe: snapshot every value AFTER the lerp wrote,
                    //    so only user writes count as fresh next apply.
                    for(int i = 0; i < properties.Count; i++)
                    {
                        var state = componentPrediction.GetOrCreate(i);
                        state.HasObservation = true;
                        state.LastObservedValue = properties[i].Getter(instance);
                    }
                }
            }
        }

        if(pruneDue)
        {
            _nextPredictionPruneAt = now + 1f;
            List<GameObject>? stale = null;
            foreach(var key in _predictionStates.Keys)
            {
                if(!_predictionSeen.Contains(key))
                    (stale ??= new List<GameObject>()).Add(key);
            }
            if(stale != null)
            {
                foreach(var key in stale)
                    _predictionStates.Remove(key);
            }
        }
    }

    /// <summary>The first bound scene spawn packets create objects in (the bound scene, or the first from the scene source).</summary>
    private GameScene? ResolveSpawnScene()
    {
        foreach(var scene in GetScenes())
        {
            if(scene != null)
                return scene;
        }
        return null;
    }

    /// <summary>Consumes the encoded values selected by <paramref name="mask"/> without applying them.</summary>
    private static void SkipFields(SnapshotReader reader, ComponentSchema schema, byte[] mask)    {
        for(int propIndex = 0; propIndex < schema.Properties.Count; propIndex++)
        {
            if(((mask[propIndex >> 3] >> (propIndex & 7)) & 1) == 0)
                continue;

            var wireType = schema.Properties[propIndex].WireType;
            bool skipped = wireType switch
            {
                SyncPropertyWireType.Bool => reader.TryReadBool(out _),
                SyncPropertyWireType.Byte => reader.TryReadByte(out _),
                SyncPropertyWireType.Int32 => reader.TryReadInt32(out _),
                SyncPropertyWireType.Float32 => reader.TryReadFloat32(out _),
                SyncPropertyWireType.Float64 => reader.TryReadFloat64(out _),
                SyncPropertyWireType.String => reader.TryReadString(out _),
                SyncPropertyWireType.Vector2 => reader.TryReadVector2(out _),
                SyncPropertyWireType.Vector3 => reader.TryReadVector3(out _),
                SyncPropertyWireType.Vector4 => reader.TryReadVector4(out _),
                SyncPropertyWireType.ColorRgba => reader.TryReadColor(out _),
                _ => false,
            };
            if(!skipped)
                throw new FormatException("Truncated value while skipping.");
        }
    }

    // ====================================================
    // Client: encode + send locally-owned state (ClientSync)
    // ====================================================

    /// <summary>
    /// Client replication tick (Networking-Plan Phase 2 ownership rules):
    /// encodes the locally-written <c>[Sync]</c> values of objects this client
    /// owns — <see cref="NetworkOwnership.PlayerOwner"/> with
    /// <see cref="NetworkComponent.OwnerPeerId"/> equal to its assigned peer
    /// id (<see cref="SetLocalPeerId"/>) — into one ClientSync packet and
    /// sends it to the server. Reuses the fixed-tick accumulator and the same
    /// per-component entry layout as the server's snapshot encoding, with its
    /// own per-object dirty baselines (<see cref="_clientSendStates"/>): the
    /// first send after a spawn carries the full field set, later sends only
    /// fields whose local value changed. Nothing is sent before the server
    /// assigned our peer id (PeerAssignment packet) — until then we cannot
    /// tell which objects are ours.
    /// </summary>
    private void RunClientSyncTick(float defaultInterval)
    {
        if(_serverPeer == null || _localPeerId == null)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        _clientSyncSeen.Clear();
        _clientSyncWriter.Reset();
        _clientSyncWriter.WriteByte((byte)ReplicationPacketType.ClientSync);
        _clientSyncWriter.WriteByte(ReplicationProtocol.ProtocolVersion);
        int objectCountPatchIndex = _clientSyncWriter.Length;
        _clientSyncWriter.WriteVarintFixed(0, CountVarintWidth);

        int objectCount = 0;
        foreach(var scene in GetScenes())
        {
            if(scene?.Entities == null)
                continue;

            foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(NetworkComponent)))
            {
                if(entity == null || !_clientSyncSeen.Add(entity))
                    continue;

                if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
                   || rawNetworkComponent is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                    continue;

                // Ownership filter: only locally-owned PlayerOwner objects are
                // claimed here. (The server re-validates every entry — this
                // filter just keeps the client from claiming foreign objects.)
                if(networkComponent.Ownership != NetworkComponent.NetworkOwnership.PlayerOwner)
                    continue;
                if(networkComponent.OwnerPeerId == null
                   || networkComponent.OwnerPeerId.Value != _localPeerId.Value)
                    continue;

                // The server has not announced this object to us yet (no wire
                // id): a ClientSync entry would be unresolvable server-side.
                if(!idManager.TryGetId(entity.Id, out _))
                    continue;

                var state = GetOrCreateClientState(entity);
                if(_tickIndex < state.NextSendTick)
                    continue; // SyncIntervalOverride still throttling this object

                // Locally-owned object: prediction state (if any) suppresses
                // in-flight correction lerps from being sent mid-flight.
                _predictionStates.TryGetValue(entity, out var predictionState);

                // OwnerWritable enforcement (send side): only fields flagged
                // [Sync(OwnerWritable = true)] may leave the client — the
                // server ignores everything else on receipt, so this filter
                // keeps legit clients from tripping its ignored-field
                // diagnostics and keeps the packets smaller.
                if(!TryEncodeObject(idManager, entity, networkComponent, state, defaultInterval, _clientSyncWriter,
                       predictionState, ownerWritableOnly: true))
                    continue; // nothing changed since our last ClientSync

                objectCount++;
            }
        }

        if(objectCount == 0)
            return;

        _clientSyncWriter.PatchVarintFixed(objectCountPatchIndex, (uint)objectCount, CountVarintWidth);
        _transport!.Send(_serverPeer.Value, _clientSyncWriter.Segment, SnapshotDeliveryMode);
    }

    private ObjectSendState GetOrCreateClientState(GameObject entity)
    {
        if(!_clientSendStates.TryGetValue(entity, out var state))
        {
            state = new ObjectSendState();
            _clientSendStates[entity] = state;
        }
        return state;
    }

    // ====================================================
    // Server: receive + validate ClientSync (no client trust)
    // ====================================================

    /// <summary>
    /// Server: validates and applies one received ClientSync packet — the
    /// sending client's locally-written <c>[Sync]</c> values for objects it
    /// claims to own. Every object entry is checked against the sender's
    /// connection id: the object must exist in the authoritative world, carry
    /// <see cref="NetworkOwnership.PlayerOwner"/>, and its
    /// <see cref="NetworkComponent.OwnerPeerId"/> must equal the sender's
    /// connection id. The first failing entry drops the whole packet with a
    /// bounded diagnostic (no client trust) — server-owned objects can never
    /// be moved this way. Entries that pass are written into the
    /// authoritative components; the server's own dirty comparison then
    /// rebroadcasts them in the next snapshot to every connection (the owner
    /// included, whose apply path treats those values as the server
    /// correction — see <see cref="HandleSnapshotBytes"/>).
    /// </summary>
    public void HandleClientSyncBytes(TransportConnectionId from, byte[] data)
    {
        if(_role != NetworkRole.Server)
            return;

        var idManager = ResolveIdManager();
        if(idManager == null)
            return;

        var reader = new SnapshotReader(data);
        try
        {
            if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.ClientSync)
                throw new FormatException($"Unexpected packet type {packetType} for a ClientSync packet.");
            if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
                throw new FormatException($"Unsupported protocol version {version}.");
            if(!reader.TryReadVarint(out uint objectCount) || objectCount > ushort.MaxValue)
                throw new FormatException("Invalid ClientSync object count.");

            for(uint objectIndex = 0; objectIndex < objectCount; objectIndex++)
            {
                if(!reader.TryReadVarint(out uint rawId) || rawId == NetworkIdManager.InvalidId || rawId > ushort.MaxValue)
                    throw new FormatException("Invalid ClientSync network id.");

                if(!reader.TryReadVarint(out uint componentCount) || componentCount > ushort.MaxValue)
                    throw new FormatException("Invalid ClientSync component count.");

                if(!idManager.TryGetGuid((ushort)rawId, out var guid))
                {
                    RejectClientSync(from, $"unknown network id {rawId}");
                    return;
                }

                var entity = FindEntity(guid);
                if(entity == null)
                {
                    RejectClientSync(from, $"object {guid} does not exist in the server world");
                    return;
                }

                if(!entity.Components.TryGetValue(typeof(NetworkComponent), out var rawNetworkComponent)
                   || rawNetworkComponent is not NetworkComponent networkComponent
                   || !networkComponent.isEnabled)
                {
                    RejectClientSync(from, $"object {guid} carries no enabled NetworkComponent");
                    return;
                }

                if(networkComponent.Ownership != NetworkComponent.NetworkOwnership.PlayerOwner)
                {
                    RejectClientSync(from, $"object {guid} is not a PlayerOwner object");
                    return;
                }

                if(networkComponent.OwnerPeerId == null || networkComponent.OwnerPeerId.Value != from.Value)
                {
                    RejectClientSync(from, $"object {guid} is owned by peer "
                        + (networkComponent.OwnerPeerId?.ToString() ?? "none") + $", not {from.Value}");
                    return;
                }

                // OwnerWritable enforcement (receive side): resolve the
                // object's own synced schemas and require at least one
                // [Sync(OwnerWritable = true)] field somewhere on it. An object
                // with none is fully server-authoritative despite its
                // PlayerOwner position sync — a client write to it is a forged
                // packet, so the whole packet is dropped.
                bool objectHasWritableField = false;
                foreach(var (schema, _) in ResolveSyncedComponents(entity, networkComponent.SyncedComponentTypeNames))
                {
                    foreach(var property in schema.Properties)
                    {
                        if(!property.OwnerWritable)
                            continue;
                        objectHasWritableField = true;
                        break;
                    }

                    if(objectHasWritableField)
                        break;
                }

                if(!objectHasWritableField)
                {
                    RejectClientSync(from, $"object {guid} exposes no OwnerWritable fields; "
                        + "its ClientSync writes are not accepted (fully server-authoritative)");
                    return;
                }

                int ignoredFieldCount = 0;
                var ignoredFieldNames = new List<string>();
                for(uint componentIndex = 0; componentIndex < componentCount; componentIndex++)
                {
                    if(!reader.TryReadVarint(out uint wireTypeId))
                        throw new FormatException("Truncated component id.");
                    if(!_schemas.TryGetSchemaByWireId(wireTypeId, out var schema) || schema == null)
                        throw new FormatException($"ClientSync references unknown component wire id {wireTypeId}.");

                    var mask = ReadComponentMask(reader, schema!);

                    if(!entity.Components.TryGetValue(schema.ComponentType, out var rawComponent) || rawComponent == null)
                    {
                        SkipFields(reader, schema!, mask);
                        continue;
                    }

                    // Per-field enforcement: only OwnerWritable fields are
                    // applied; every other field the packet carries is read
                    // (to keep the stream aligned) and discarded.
                    ignoredFieldCount += ApplyMaskedValuesOwnerWritable(reader, schema!, mask, rawComponent, ignoredFieldNames);
                }

                // Throttled diagnostic: a hostile client can send unlimited
                // packets, so this reports the first few attempts only.
                if(ignoredFieldCount > 0)
                {
                    _ignoredClientSyncFieldCount++;
                    if(_ignoredClientSyncFieldCount <= IgnoredClientSyncFieldDiagnosticLimit)
                    {
                        RaiseDiagnostic($"ClientSync from connection {from.Value} wrote {ignoredFieldCount} "
                            + $"field(s) without OwnerWritable on object {guid} ({string.Join(", ", ignoredFieldNames)}); "
                            + "ignored (server-authoritative).");
                    }
                }
            }

            if(reader.HasRemaining)
                throw new FormatException("Trailing bytes after ClientSync.");
        }
        catch(Exception exception) when(exception is FormatException or InvalidOperationException)
        {
            _malformedPacketCount++;
            if(_malformedPacketCount <= 5)
                RaiseDiagnostic($"Discarding malformed ClientSync from connection {from.Value}: {exception.Message}");
        }
    }

    /// <summary>
    /// Drops the whole ClientSync packet with a bounded diagnostic — the
    /// sender failed an ownership check, so none of the packet may be trusted.
    /// </summary>
    private void RejectClientSync(TransportConnectionId from, string reason)
    {
        _rejectedClientSyncCount++;
        if(_rejectedClientSyncCount <= 5)
            RaiseDiagnostic($"Dropped ClientSync from connection {from.Value}: {reason}.");
    }

    // ====================================================
    // Helpers
    // ====================================================

    private NetworkIdManager? ResolveIdManager()
    {
        if(_idManager != null)
            return _idManager;

        _idManager = Runtime?.GetManager<NetworkIdManager>();
        if(_idManager == null && !_warnedNoIdManager)
        {
            _warnedNoIdManager = true;
            RaiseDiagnostic("NetworkComponentSystem needs a NetworkIdManager registered on the GameRuntime to map Guids to wire ids.");
        }
        return _idManager;
    }

    private IEnumerable<GameScene?> GetScenes()
    {
        if(_sceneSource != null)
        {
            foreach(var scene in _sceneSource.Invoke())
                yield return scene;
            yield break;
        }

        if(_boundScene != null)
            yield return _boundScene;
    }

    private GameObject? FindEntity(Guid guid)
    {
        foreach(var scene in GetScenes())
        {
            var entity = scene?.Entities?.Find(guid);
            if(entity != null)
                return entity;
        }
        return null;
    }

    private sealed class ComponentSendState
    {
        public bool HasBaseline;
        public object?[] LastValues = Array.Empty<object?>();
    }

    private sealed class ObjectSendState
    {
        /// <summary>Replication tick index at which this object may send again (SyncIntervalOverride).</summary>
        public long NextSendTick;

        /// <summary>
        /// Interest management: monotonic first-announcement stamp (0 = not
        /// yet announced). Among a connection's owned objects the highest
        /// stamp wins the anchor ("most recently spawned").
        /// </summary>
        public int SpawnOrder;

        private Dictionary<Type, ComponentSendState>? _components;

        public ComponentSendState GetOrCreateComponent(Type componentType)
        {
            _components ??= new Dictionary<Type, ComponentSendState>();
            if(!_components.TryGetValue(componentType, out var state))
            {
                state = new ComponentSendState();
                _components[componentType] = state;
            }
            return state;
        }
    }
}
