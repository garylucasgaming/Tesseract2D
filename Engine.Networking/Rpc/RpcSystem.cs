using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Networking.Id;
using Engine.Networking.Replication;
using Engine.Networking.Transport;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Networking.Rpc;

/// <summary>Which RPC attribute a registered method carries.</summary>
public enum RpcKind : byte
{
    /// <summary><c>[ServerRpc]</c> — only the server executes the body.</summary>
    ServerRpc,
    /// <summary><c>[ClientRpc]</c> — only the server broadcasts; every client executes.</summary>
    ClientRpc,
    /// <summary><c>[TargetRpc]</c> — server-origin only; one connection executes.</summary>
    TargetRpc,
}

/// <summary>
/// The input handed to the server-side validation hook before a
/// <c>[ServerRpc]</c> body executes. Games override
/// <see cref="RpcSystem.ServerRpcValidator"/> to check ownership (e.g. the
/// sender connection must own the target object); the default is allow.
/// </summary>
public sealed class RpcValidationContext
{
    /// <summary>Connection the request arrived from. For a local (host-side) invocation this is <c>default</c> and <see cref="IsLocal"/> is true.</summary>
    public required TransportConnectionId Sender { get; init; }

    /// <summary>True when the host itself invoked the RPC through the server-side wrapper (no network hop).</summary>
    public required bool IsLocal { get; init; }

    /// <summary>The networked object the RPC targets.</summary>
    public required GameObject Target { get; init; }

    /// <summary>The method about to execute.</summary>
    public required MethodInfo Method { get; init; }
}

/// <summary>
/// One RPC method discovered by the startup reflection pass: wire id, argument
/// encodings and a compiled invocation delegate. Built once, never per frame.
/// </summary>
public sealed class RpcMethodSchema
{
    public required MethodInfo Method { get; init; }
    public required RpcKind Kind { get; init; }

    /// <summary>FNV-1a 32-bit id of the full method signature (see ReplicationProtocol).</summary>
    public required uint WireId { get; init; }

    /// <summary>Wire encoding per parameter, in declaration order.</summary>
    public required SyncPropertyWireType[] ParameterWireTypes { get; init; }

    /// <summary>Compiled <c>(component, args) => method(...)</c>; non-void returns are dropped.</summary>
    public required Action<GameComponent, object?[]> Invoker { get; init; }

    public Type DeclaringType => Method.DeclaringType!;

    public string DisplayName => $"{Method.DeclaringType?.Name}.{Method.Name}";
}

/// <summary>
/// Reflection RPC dispatch (Networking-Plan Phase 2 item 9). Registered on the
/// host-owned <see cref="GameRuntime"/> (GlobalManager seam) next to
/// <see cref="NetworkComponentSystem"/>; configured exactly the same way
/// (<see cref="Configure"/>(ITransport, NetworkRole) — the transport is
/// injected, this system never creates transports).
/// <list type="bullet">
///   <item><b>Schema:</b> one startup pass scans every loaded assembly for
///   <see cref="GameComponent"/>-derived types carrying methods tagged
///   <c>[ServerRpc]</c> / <c>[ClientRpc]</c> / <c>[TargetRpc]</c> and compiles
///   an invocation delegate per method (never reflection per frame). A method's
///   wire id is FNV-1a 32 of its full signature — the same helper family the
///   replication layer uses — so both peers agree without a handshake.
///   Argument types use the same whitelist as <c>[Sync]</c> values (bool, byte,
///   int, float, double, string, Vector2/3/4, Color); a method with an
///   unsupported parameter is skipped with a one-time diagnostic — never a
///   per-frame throw.</item>
///   <item><b>Dispatch (server-authoritative by construction):</b> a client
///   invoking a <c>[ServerRpc]</c> encodes an <c>RpcRequest</c> to the server;
///   the server validates (see <see cref="ServerRpcValidator"/>) and executes
///   the body locally. A server invoking a <c>[ClientRpc]</c> broadcasts the
///   request to every connection and each client executes locally; a client
///   invoking one is rejected with a diagnostic, no send. A
///   <c>[TargetRpc]</c> is sent to exactly one connection (the API takes the
///   <see cref="TransportConnectionId"/>); clients cannot target anyone and are
///   rejected. A <c>[ServerRpc]</c> body that calls another RPC flows through
///   this same system — broadcasting a <c>[ClientRpc]</c> is the method's own
///   concern.</item>
///   <item><b>Local invocation:</b> the host calling its own
///   <c>[ServerRpc]</c> executes it in-process through the same dispatch core
///   (validation included, <see cref="RpcValidationContext.IsLocal"/> set), and
///   a client executing a received <c>[ClientRpc]</c>/<c>[TargetRpc]</c> packet
///   uses the same core.</item>
/// </list>
/// Everything runs on the main thread (transport events are raised from Poll),
/// so no locking is needed. Malformed packets are dropped with a bounded
/// diagnostic, never thrown per frame.
/// </summary>
public sealed class RpcSystem : GlobalManager
{
    private const int MaxMalformedDiagnostics = 5;

    /// <summary>One-time warnings and malformed-packet reports for diagnostics.</summary>
    public event Action<string>? DiagnosticRaised;

    /// <summary>
    /// Server-side validation hook, invoked before any <c>[ServerRpc]</c> body
    /// executes (remote requests and local host invocations alike). Return
    /// false to deny; when null (the default) every request is allowed. Games
    /// override this to check ownership — e.g. the sender connection must own
    /// the target object — because by wire construction the server cannot know
    /// whether a client was "supposed" to send a given RPC.
    /// </summary>
    public Func<RpcValidationContext, bool>? ServerRpcValidator { get; set; }

    /// <summary>Delivery mode for RpcRequest packets. ReliableOrdered so a dropped request is retransmitted rather than lost.</summary>
    public DeliveryMode RpcDeliveryMode { get; set; } = DeliveryMode.ReliableOrdered;

    private readonly Dictionary<uint, RpcMethodSchema> _methodsByWireId = new();
    private readonly Dictionary<string, List<RpcMethodSchema>> _methodsByName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly List<TransportConnectionId> _connections = new();
    private readonly SnapshotWriter _writer = new();
    private int _malformedPacketCount;

    private ITransport? _transport;
    private NetworkRole _role = NetworkRole.None;
    private GameScene? _boundScene;
    private Func<IEnumerable<GameScene>>? _sceneSource;
    private TransportConnectionId? _clientPeer;
    private NetworkIdManager? _idManager;
    private bool _warnedNoIdManager;
    private bool _schemaBuilt;

    /// <summary>Configured role, or <see cref="NetworkRole.None"/> before Configure.</summary>
    public NetworkRole Role => _role;

    /// <summary>The injected transport, or null before Configure.</summary>
    public ITransport? Transport => _transport;

    /// <summary>Methods found by the startup reflection pass (diagnostic).</summary>
    public IReadOnlyCollection<RpcMethodSchema> Methods => _methodsByWireId.Values;

    /// <summary>Connections broadcast/target sends go to (server role only).</summary>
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
    }

    /// <summary>Drops the transport, role and connection list.</summary>
    public void ClearConfiguration()
    {
        _transport = null;
        _role = NetworkRole.None;
        _connections.Clear();
        _clientPeer = null;
    }

    /// <summary>Binds a single scene to resolve RPC target objects in (simplest wiring).</summary>
    public void BindScene(GameScene scene)
    {
        _boundScene = scene ?? throw new ArgumentNullException(nameof(scene));
    }

    /// <summary>Removes the single bound scene.</summary>
    public void UnbindScene() => _boundScene = null;

    /// <summary>
    /// Supplies the scenes to resolve RPC target objects in for multi-scene
    /// hosts; takes precedence over <see cref="BindScene"/> while set.
    /// </summary>
    public void SetSceneSource(Func<IEnumerable<GameScene>>? sceneSource)
    {
        _sceneSource = sceneSource;
    }

    /// <summary>Registers a connection for broadcasts and targeted sends.</summary>
    public void AddConnection(TransportConnectionId connection)
    {
        if(!_connections.Contains(connection))
            _connections.Add(connection);
    }

    /// <summary>Removes a connection (disconnect).</summary>
    public void RemoveConnection(TransportConnectionId connection)
    {
        _connections.Remove(connection);
    }

    /// <summary>
    /// Records the client-side peer connection (set by the session when the
    /// client transport's PeerConnected fires) so client invocations know where
    /// to send their <c>RpcRequest</c>.
    /// </summary>
    public void SetClientPeer(TransportConnectionId connection) => _clientPeer = connection;

    /// <summary>Clears the client-side peer connection (disconnect).</summary>
    public void ClearClientPeer() => _clientPeer = null;

    // ====================================================
    // GlobalManager lifecycle
    // ====================================================

    public override void Initialize()
    {
        // The reflection pass: built once at startup, never per frame.
        BuildSchema();
    }

    /// <summary>Nothing to tick — RPC dispatch is purely event-driven.</summary>
    public override void Update(float deltaTime)
    {
    }

    public override void Shutdown()
    {
        ServerRpcValidator = null;
        ClearConfiguration();
        _boundScene = null;
        _sceneSource = null;
        _idManager = null;
    }

    // ====================================================
    // Schema: the one-time reflection pass
    // ====================================================

    /// <summary>
    /// Scans every loaded assembly once for <see cref="GameComponent"/>-derived
    /// types carrying methods tagged with the three RPC attributes and
    /// registers them with compiled invokers. Idempotent; also called lazily
    /// from the invoke paths so a manually-registered system never dispatches
    /// against an empty schema.
    /// </summary>
    public void BuildSchema()
    {
        if(_schemaBuilt)
            return;
        _schemaBuilt = true;

        foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if(assembly.IsDynamic)
                continue;

            Type[] types;
            try
            {
                types = assembly.GetExportedTypes();
            }
            catch
            {
                // Assemblies with unloadable dependencies are simply not
                // scanned; their RPC methods are absent from dispatch instead
                // of crashing the schema build.
                continue;
            }

            foreach(var type in types)
            {
                if(!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition)
                    continue;
                if(!typeof(GameComponent).IsAssignableFrom(type))
                    continue;

                foreach(var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    TryRegisterMethod(method);
            }
        }
    }

    private void TryRegisterMethod(MethodInfo method)
    {
        if(method.ContainsGenericParameters)
            return; // not an RPC anyway; no warning for every generic helper

        var server = method.GetCustomAttribute<ServerRpcAttribute>(inherit: true);
        var client = method.GetCustomAttribute<ClientRpcAttribute>(inherit: true);
        var target = method.GetCustomAttribute<TargetRpcAttribute>(inherit: true);
        if(server == null && client == null && target == null)
            return;

        var declaringType = method.DeclaringType;
        if(declaringType == null || declaringType.FullName == null)
            return;

        RpcKind kind;
        if(server != null && client == null && target == null)
            kind = RpcKind.ServerRpc;
        else if(server == null && client != null && target == null)
            kind = RpcKind.ClientRpc;
        else if(server == null && client == null && target != null)
            kind = RpcKind.TargetRpc;
        else
        {
            WarnOnce($"RPC method '{declaringType.Name}.{method.Name}' carries more than one RPC attribute; it is skipped.");
            return;
        }

        var parameters = method.GetParameters();
        var wireTypes = new SyncPropertyWireType[parameters.Length];
        for(int i = 0; i < parameters.Length; i++)
        {
            if(parameters[i].ParameterType.IsByRef || parameters[i].IsOut)
            {
                WarnOnce($"RPC method '{declaringType.Name}.{method.Name}' has an out/ref parameter; it is skipped.");
                return;
            }

            if(!ReplicationSchemaRegistry.TryMapWireType(parameters[i].ParameterType, out var wireType))
            {
                // One-time diagnostic, method skipped — never a per-frame throw.
                WarnOnce($"RPC method '{declaringType.Name}.{method.Name}' has an unsupported parameter type " +
                         $"'{parameters[i].ParameterType.Name}' and is skipped.");
                return;
            }

            wireTypes[i] = wireType;
        }

        // Stable wire id: FNV-1a 32 over the full signature string — the same
        // helper family the replication layer uses for component type ids.
        uint wireId = ReplicationProtocol.ComputeComponentWireTypeId(BuildSignature(method, parameters));
        if(_methodsByWireId.TryGetValue(wireId, out var existing))
        {
            WarnOnce($"RPC methods '{existing.DisplayName}' and '{declaringType.FullName}.{method.Name}' hash to the same wire id; " +
                     "the second is skipped.");
            return;
        }

        var entry = new RpcMethodSchema
        {
            Method = method,
            Kind = kind,
            WireId = wireId,
            ParameterWireTypes = wireTypes,
            Invoker = CompileInvoker(method),
        };
        _methodsByWireId[wireId] = entry;

        if(!_methodsByName.TryGetValue(method.Name, out var list))
            _methodsByName[method.Name] = list = new List<RpcMethodSchema>();
        list.Add(entry);
    }

    private static string BuildSignature(MethodInfo method, ParameterInfo[] parameters)
    {
        var signature = new System.Text.StringBuilder();
        signature.Append(method.DeclaringType!.FullName).Append('.').Append(method.Name).Append('(');
        for(int i = 0; i < parameters.Length; i++)
        {
            if(i > 0)
                signature.Append(',');
            signature.Append(parameters[i].ParameterType.FullName ?? parameters[i].ParameterType.Name);
        }
        signature.Append(')');
        return signature.ToString();
    }

    /// <summary>
    /// Compiles <c>(component, args) => method(...)</c> once per method:
    /// instance cast to the declaring type, each argument unboxed to its
    /// parameter type. Virtual methods dispatch virtually (a derived override
    /// runs); non-void returns are simply dropped.
    /// </summary>
    private static Action<GameComponent, object?[]> CompileInvoker(MethodInfo method)
    {
        var instance = Expression.Parameter(typeof(GameComponent), "instance");
        var args = Expression.Parameter(typeof(object?[]), "args");

        var parameters = method.GetParameters();
        var argExpressions = new Expression[parameters.Length];
        for(int i = 0; i < parameters.Length; i++)
            argExpressions[i] = Expression.Convert(
                Expression.ArrayIndex(args, Expression.Constant(i)),
                parameters[i].ParameterType);

        var call = Expression.Call(
            method.IsStatic ? null : Expression.Convert(instance, method.DeclaringType!),
            method,
            argExpressions);

        return Expression.Lambda<Action<GameComponent, object?[]>>(call, instance, args).Compile();
    }

    // ====================================================
    // Invoke API (games call these; the session role picks the path)
    // ====================================================

    /// <summary>
    /// Invokes a <c>[ServerRpc]</c>-marked method. On the server (listen host)
    /// it executes locally through the dispatch core — the server-side
    /// wrapper — running the validation hook with <see cref="RpcValidationContext.IsLocal"/>=true.
    /// On a client it encodes an <c>RpcRequest</c> to the server; the server
    /// validates and executes. Returns false (with a diagnostic) when the
    /// method/object/args do not resolve or the system is not configured.
    /// </summary>
    public bool InvokeServerRpc(GameObject target, string methodName, params object?[] args)
    {
        if(!TryBeginInvoke(target, methodName, args, out var entry, out var component))
            return false;

        if(_role == NetworkRole.Server)
            return ExecuteServerRpc(entry, component, target, isLocal: true, sender: default, args);

        return SendRpcRequest(target, entry, args);
    }

    /// <summary>
    /// Broadcasts a <c>[ClientRpc]</c>-marked method to every connection; each
    /// client (including the host's loopback client) executes the body
    /// locally. Server-only: a client invoking one is rejected with a
    /// diagnostic and nothing is sent.
    /// </summary>
    public bool InvokeClientRpc(GameObject target, string methodName, params object?[] args)
    {
        if(_role != NetworkRole.Server)
        {
            WarnOnce($"[ClientRpc] '{methodName}' was invoked on the {_role} role; only the server may broadcast client RPCs. Rejected, nothing sent.");
            return false;
        }

        if(!TryBeginInvoke(target, methodName, args, out var entry, out _))
            return false;

        var ids = ResolveIdManager();
        if(ids == null)
            return false;

        WriteAndSend(singleTarget: null, ids.AssignOrGet(target.Id), entry, args);
        return true;
    }

    /// <summary>
    /// Sends a <c>[TargetRpc]</c>-marked method to exactly one connection; only
    /// that client executes the body. Server-origin only — clients have no one
    /// to target and are rejected with a diagnostic.
    /// </summary>
    public bool InvokeTargetRpc(GameObject target, TransportConnectionId connection, string methodName, params object?[] args)
    {
        if(_role != NetworkRole.Server)
        {
            WarnOnce($"[TargetRpc] '{methodName}' was invoked on the {_role} role; targeted RPCs are server-origin only. Rejected, nothing sent.");
            return false;
        }

        if(!TryBeginInvoke(target, methodName, args, out var entry, out _))
            return false;

        var ids = ResolveIdManager();
        if(ids == null)
            return false;

        WriteAndSend(connection, ids.AssignOrGet(target.Id), entry, args);
        return true;
    }

    private bool TryBeginInvoke(GameObject target, string methodName, object?[] args,
        out RpcMethodSchema entry, out GameComponent component)
    {
        entry = null!;
        component = null!;

        if(_role == NetworkRole.None)
        {
            WarnOnce($"RPC '{methodName}' was invoked but the RpcSystem is not configured (no session); call dropped.");
            return false;
        }

        if(!_schemaBuilt)
            BuildSchema();

        if(!_methodsByName.TryGetValue(methodName, out var candidates))
        {
            WarnOnce($"RPC method '{methodName}' carries no RPC attribute on any loaded component type; call dropped.");
            return false;
        }

        foreach(var candidate in candidates)
        {
            foreach(var instance in target.Components.Values)
            {
                if(candidate.DeclaringType.IsInstanceOfType(instance))
                {
                    if(candidate.ParameterWireTypes.Length != args.Length)
                    {
                        WarnOnce($"RPC '{candidate.DisplayName}' expects {candidate.ParameterWireTypes.Length} arguments, got {args.Length}; call dropped.");
                        return false;
                    }

                    entry = candidate;
                    component = instance;
                    return true;
                }
            }
        }

        WarnOnce($"RPC method '{methodName}' is registered but object '{target.Name}' carries no component declaring it; call dropped.");
        return false;
    }

    // ====================================================
    // Send paths (encode with the shared SnapshotWriter encodings)
    // ====================================================

    private bool SendRpcRequest(GameObject target, RpcMethodSchema entry, object?[] args)
    {
        var ids = ResolveIdManager();
        if(ids == null)
            return false;

        if(_transport == null || _clientPeer == null)
        {
            WarnOnce($"[ServerRpc] '{entry.DisplayName}' was invoked but the client transport is not connected; request dropped.");
            return false;
        }

        if(!ids.TryGetId(target.Id, out ushort networkId))
        {
            WarnOnce($"[ServerRpc] '{entry.DisplayName}' targets an object with no network id yet (not spawned on this peer); request dropped.");
            return false;
        }

        WriteAndSend(_clientPeer, networkId, entry, args);
        return true;
    }

    private void WriteAndSend(TransportConnectionId? singleTarget, ushort networkId, RpcMethodSchema entry, object?[] args)
    {
        _writer.Reset();
        _writer.WriteByte((byte)ReplicationPacketType.RpcRequest);
        _writer.WriteByte(ReplicationProtocol.ProtocolVersion);
        _writer.WriteVarint(networkId);
        _writer.WriteVarint(entry.WireId);
        _writer.WriteVarint((uint)entry.ParameterWireTypes.Length);
        for(int i = 0; i < entry.ParameterWireTypes.Length; i++)
            EncodeArg(_writer, entry.ParameterWireTypes[i], args[i]!);

        var payload = _writer.Segment;
        if(singleTarget != null)
            _transport!.Send(singleTarget.Value, payload, RpcDeliveryMode);
        else
        {
            foreach(var connection in _connections)
                _transport!.Send(connection, payload, RpcDeliveryMode);
        }
    }

    private static void EncodeArg(SnapshotWriter writer, SyncPropertyWireType wireType, object value)
    {
        switch(wireType)
        {
            case SyncPropertyWireType.Bool: writer.WriteBool((bool)value); break;
            case SyncPropertyWireType.Byte: writer.WriteByte((byte)value); break;
            case SyncPropertyWireType.Int32: writer.WriteInt32((int)value); break;
            case SyncPropertyWireType.Float32: writer.WriteFloat32((float)value); break;
            case SyncPropertyWireType.Float64: writer.WriteFloat64((double)value); break;
            case SyncPropertyWireType.String: writer.WriteString((string?)value); break;
            case SyncPropertyWireType.Vector2: writer.WriteVector2((Vector2)value); break;
            case SyncPropertyWireType.Vector3: writer.WriteVector3((Vector3)value); break;
            case SyncPropertyWireType.Vector4: writer.WriteVector4((Vector4)value); break;
            case SyncPropertyWireType.ColorRgba: writer.WriteColor((Color)value); break;
            default: throw new InvalidOperationException($"Unhandled RPC argument wire type {wireType}.");
        }
    }

    private static bool TryReadArg(SnapshotReader reader, SyncPropertyWireType wireType, out object? value)
    {
        switch(wireType)
        {
            case SyncPropertyWireType.Bool:
                value = null;
                return reader.TryReadBool(out bool b) && Set(out value, b);
            case SyncPropertyWireType.Byte:
                value = null;
                return reader.TryReadByte(out byte byteValue) && Set(out value, byteValue);
            case SyncPropertyWireType.Int32:
                value = null;
                return reader.TryReadInt32(out int i) && Set(out value, i);
            case SyncPropertyWireType.Float32:
                value = null;
                return reader.TryReadFloat32(out float f) && Set(out value, f);
            case SyncPropertyWireType.Float64:
                value = null;
                return reader.TryReadFloat64(out double d) && Set(out value, d);
            case SyncPropertyWireType.String:
                value = null;
                return reader.TryReadString(out string? s) && Set(out value, s);
            case SyncPropertyWireType.Vector2:
                value = null;
                return reader.TryReadVector2(out Vector2 v2) && Set(out value, v2);
            case SyncPropertyWireType.Vector3:
                value = null;
                return reader.TryReadVector3(out Vector3 v3) && Set(out value, v3);
            case SyncPropertyWireType.Vector4:
                value = null;
                return reader.TryReadVector4(out Vector4 v4) && Set(out value, v4);
            case SyncPropertyWireType.ColorRgba:
                value = null;
                return reader.TryReadColor(out Color c) && Set(out value, c);
            default:
                value = null;
                return false;
        }

        static bool Set(out object? target, object? source)
        {
            target = source;
            return true;
        }
    }

    // ====================================================
    // Receive paths (called by the session's transport wiring)
    // ====================================================

    /// <summary>
    /// Server inbound: a client sent an <c>RpcRequest</c>. Only
    /// <c>[ServerRpc]</c> methods may be triggered this way — a request for any
    /// other kind is rejected with a diagnostic, so a hostile client cannot
    /// make the server broadcast or target others. Runs the validation hook,
    /// then executes the body locally through the dispatch core.
    /// </summary>
    public void HandleServerInbound(TransportConnectionId from, byte[] data)
    {
        if(_role != NetworkRole.Server || data == null || data.Length == 0)
            return;

        if(!TryParseRequest(data, out ushort networkId, out var entry, out var args))
            return;

        if(entry.Kind != RpcKind.ServerRpc)
        {
            RaiseMalformed($"Discarding RpcRequest from connection {from.Value}: clients may only trigger [ServerRpc] methods " +
                           $"(got '{entry.DisplayName}', {entry.Kind}).");
            return;
        }

        var (target, component) = ResolveTarget(networkId, entry);
        if(target == null || component == null)
            return;

        ExecuteServerRpc(entry, component, target, isLocal: false, sender: from, args);
    }

    /// <summary>
    /// Client inbound: the server sent an <c>RpcRequest</c> — a
    /// <c>[ClientRpc]</c> broadcast or a <c>[TargetRpc]</c> aimed at this peer —
    /// and the body executes locally through the dispatch core. The Server role
    /// runs through here too on a listen server: the host's loopback client
    /// connection delivers the host player's own copies. A server must never
    /// push a <c>[ServerRpc]</c> at a client, so those are rejected.
    /// </summary>
    public void HandleClientInbound(TransportConnectionId from, byte[] data)
    {
        if(_role == NetworkRole.None || data == null || data.Length == 0)
            return;

        if(!TryParseRequest(data, out ushort networkId, out var entry, out var args))
            return;

        if(entry.Kind == RpcKind.ServerRpc)
        {
            RaiseMalformed($"Discarding RpcRequest from connection {from.Value}: only the server executes [ServerRpc] bodies " +
                           $"(got '{entry.DisplayName}').");
            return;
        }

        var (target, component) = ResolveTarget(networkId, entry);
        if(target == null || component == null)
            return;

        InvokeLocal(entry, component, args);
    }

    private bool TryParseRequest(byte[] data, out ushort networkId, out RpcMethodSchema entry, out object?[] args)
    {
        networkId = 0;
        entry = null!;
        args = Array.Empty<object?>();

        var reader = new SnapshotReader(data);
        if(!reader.TryReadByte(out byte packetType) || packetType != (byte)ReplicationPacketType.RpcRequest)
        {
            RaiseMalformed($"Discarding malformed RpcRequest: unexpected packet type {packetType}.");
            return false;
        }

        if(!reader.TryReadByte(out byte version) || version != ReplicationProtocol.ProtocolVersion)
        {
            RaiseMalformed($"Discarding RpcRequest: unsupported protocol version {version}.");
            return false;
        }

        if(!reader.TryReadVarint(out uint rawId) || rawId > ushort.MaxValue || rawId == NetworkIdManager.InvalidId)
        {
            RaiseMalformed("Discarding RpcRequest: invalid target network id.");
            return false;
        }
        networkId = (ushort)rawId;

        if(!reader.TryReadVarint(out uint wireId) || !_methodsByWireId.TryGetValue(wireId, out entry!))
        {
            // Unknown method ids cannot be skipped (arg sizes are unknown), so
            // the whole request is dropped.
            RaiseMalformed($"Discarding RpcRequest for target {networkId}: unknown method wire id {wireId} (schema mismatch?).");
            return false;
        }

        if(!reader.TryReadVarint(out uint argCount) || argCount != (uint)entry.ParameterWireTypes.Length)
        {
            RaiseMalformed($"Discarding RpcRequest for '{entry.DisplayName}': argument count {argCount} does not match the schema ({entry.ParameterWireTypes.Length}).");
            return false;
        }

        args = new object?[entry.ParameterWireTypes.Length];
        for(int i = 0; i < args.Length; i++)
        {
            if(!TryReadArg(reader, entry.ParameterWireTypes[i], out args[i]))
            {
                RaiseMalformed($"Discarding RpcRequest for '{entry.DisplayName}': truncated argument {i}.");
                return false;
            }
        }

        if(reader.HasRemaining)
        {
            RaiseMalformed($"Discarding RpcRequest for '{entry.DisplayName}': trailing bytes after the arguments.");
            return false;
        }

        return true;
    }

    private (GameObject?, GameComponent?) ResolveTarget(ushort networkId, RpcMethodSchema entry)
    {
        var ids = ResolveIdManager();
        if(ids == null)
            return (null, null);

        if(!ids.TryGetGuid(networkId, out Guid guid))
        {
            RaiseMalformed($"Discarding RpcRequest for '{entry.DisplayName}': network id {networkId} is unknown locally.");
            return (null, null);
        }

        var target = FindEntity(guid);
        if(target == null)
        {
            // Like snapshots: an object this peer does not know yet (spawn
            // packet in flight) is skipped, not an error burst.
            RaiseMalformed($"Discarding RpcRequest for '{entry.DisplayName}': object {guid} is unknown locally.");
            return (null, null);
        }

        foreach(var component in target.Components.Values)
        {
            if(entry.DeclaringType.IsInstanceOfType(component))
                return (target, component);
        }

        RaiseMalformed($"Discarding RpcRequest for '{entry.DisplayName}': object {guid} carries no '{entry.DeclaringType.Name}'.");
        return (null, null);
    }

    // ====================================================
    // Dispatch core (shared by the local and received paths)
    // ====================================================

    /// <summary>
    /// Executes a <c>[ServerRpc]</c>: validation hook first (both the host's
    /// local wrapper and remote requests flow through here), then the compiled
    /// invoker. Returns false when the hook denied the request.
    /// </summary>
    private bool ExecuteServerRpc(RpcMethodSchema entry, GameComponent component, GameObject target,
        bool isLocal, TransportConnectionId sender, object?[] args)
    {
        var validator = ServerRpcValidator;
        if(validator != null)
        {
            bool allowed;
            try
            {
                allowed = validator(new RpcValidationContext
                {
                    Sender = sender,
                    IsLocal = isLocal,
                    Target = target,
                    Method = entry.Method,
                });
            }
            catch(Exception exception)
            {
                WarnOnce($"RPC validation hook threw while validating '{entry.DisplayName}': {exception.Message}. Request denied.");
                return false;
            }

            if(!allowed)
                return false; // the hook's decision; no diagnostic
        }

        InvokeLocal(entry, component, args);
        return true;
    }

    /// <summary>
    /// Runs the compiled invoker on the local component instance. A method that
    /// throws is reported and contained — never propagated into the game loop.
    /// </summary>
    private void InvokeLocal(RpcMethodSchema entry, GameComponent component, object?[] args)
    {
        try
        {
            entry.Invoker(component, args);
        }
        catch(Exception exception)
        {
            WarnOnce($"RPC '{entry.DisplayName}' threw on execution: {exception.Message}");
        }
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
            RaiseDiagnostic("RpcSystem needs a NetworkIdManager registered on the GameRuntime to map network ids to Guids.");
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

    private void RaiseDiagnostic(string message) => DiagnosticRaised?.Invoke(message);

    private void RaiseMalformed(string message)
    {
        _malformedPacketCount++;
        if(_malformedPacketCount <= MaxMalformedDiagnostics)
            RaiseDiagnostic(message);
    }

    private void WarnOnce(string message)
    {
        if(!_warned.Add(message))
            return;
        RaiseDiagnostic(message);
    }
}
