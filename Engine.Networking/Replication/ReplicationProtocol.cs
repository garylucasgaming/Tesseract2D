using System;
using System.Text;

namespace Engine.Networking.Replication;

/// <summary>Wire packet kinds emitted by the replication layer.</summary>
public enum ReplicationPacketType : byte
{
    /// <summary>Full-state object snapshot (deltas come in a later task).</summary>
    Snapshot = 1,
    /// <summary>
    /// Server → client: an object came into existence (or a late joiner needs a
    /// baseline). Carries the object Guid plus the full current <c>[Sync]</c>
    /// values of every replicated component.
    /// </summary>
    SpawnObject = 2,
    /// <summary>Server → client: an object was destroyed; clients remove it and release its network id.</summary>
    DespawnObject = 3,
    /// <summary>
    /// One RPC invocation aimed at one networked object. Clients send it to the
    /// server to trigger a <c>[ServerRpc]</c>; the server sends it to all
    /// connections for a <c>[ClientRpc]</c> broadcast and to one connection for
    /// a <c>[TargetRpc]</c>. Always sent <see cref="DeliveryMode.ReliableOrdered"/> —
    /// see <c>Engine.Networking.Rpc.RpcSystem</c> for the dispatch rules.
    /// </summary>
    RpcRequest = 4,
    /// <summary>
    /// Client → server: the sender's locally-written <c>[Sync]</c> values for
    /// objects it owns (<see cref="NetworkOwnership.PlayerOwner"/> with
    /// <see cref="NetworkComponent.OwnerPeerId"/> equal to the sender's own
    /// assigned peer id). The server validates ownership per entry and applies
    /// accepted values to its authoritative world; the regular snapshot
    /// rebroadcast then propagates them to every connection. Always sent
    /// <see cref="DeliveryMode.ReliableOrdered"/>.
    /// </summary>
    ClientSync = 5,
    /// <summary>
    /// Server → client: tells a freshly connected client the peer id the
    /// server assigned it (the server-side transport connection id). Needed
    /// because transports assign connection ids locally per endpoint — the
    /// client's own transport id never matches the server's id for it. The
    /// client compares this id against
    /// <see cref="NetworkComponent.OwnerPeerId"/> to decide which objects it
    /// may send <see cref="ClientSync"/> for.
    /// </summary>
    PeerAssignment = 6,
    /// <summary>
    /// Server → client: the host switched the scene and every peer must follow
    /// (<see cref="Engine.Networking.Session.NetworkSession.SwitchAllPeers"/>).
    /// Carries the target scene name as a string; the client applies it through
    /// its host's <c>GameHost.TrySwitchScene</c>. Always sent
    /// <see cref="DeliveryMode.ReliableOrdered"/>.
    /// </summary>
    SceneSwitch = 7,
}

/// <summary>
/// Wire-format constants and helpers for the replication layer. Every
/// multi-byte value is <b>little-endian</b> (written explicitly, byte by byte,
/// so the format does not depend on the platform endianness).
/// </summary>
/// <remarks>
/// <para><b>Quantization scheme (documented per the networking plan):</b></para>
/// <list type="bullet">
///   <item><description>
///   <see cref="Microsoft.Xna.Framework.Vector2"/> / <c>Vector3</c> / <c>Vector4</c>
///   properties are quantized per axis to <b>32-bit fixed point Q16.16</b>
///   (<see cref="FixedPointScale"/> = 1/65536 units per LSB, so the encodable
///   range is ±32768.0 with a resolution of ~0.0000153). 16-bit fixed point
///   was rejected: a Q8.8 encoding only covers ±128 world units, which
///   truncates typical 2D worlds, and the built-in <c>[Sync]</c> color
///   channels (SpriteComponent.Colour) live on a 0–255 scale that does not
///   fit either. Q16.16 costs the same 4 bytes per axis as a raw float but is
///   deterministic fixed point, so both peers derive bit-identical values.
///   </description></item>
///   <item><description>
///   Plain <c>float</c> / <c>double</c> properties are sent as raw IEEE-754
///   little-endian (full precision, no quantization): the built-in synced
///   floats (TransformComponent.Rotation) are angles where quantization loss
///   is user-visible, and float32 is already the compact form.
///   </description></item>
///   <item><description>
///   Integers use zigzag + LEB128 varints (1 byte for values −64..63), bools
///   are 1 byte, <see cref="Microsoft.Xna.Framework.Color"/> is 4 bytes RGBA,
///   strings are a uvarint byte length followed by UTF-8 bytes.
///   </description></item>
/// </list>
/// <para>
/// <b>Packet layout (Snapshot):</b>
/// <code>
/// byte    ReplicationPacketType.Snapshot (1)
/// byte    ReplicationProtocol.ProtocolVersion (1)
/// varint* objectCount N          (* fixed-width 2-byte padded LEB128, so
///   per object:                     the count slots can be patched in place)
///     varint  networkId (the NetworkIdManager ushort, unsigned varint)
///     varint* componentCount M
///       per component:
///         varint  componentWireTypeId (FNV-1a 32 of the type FullName)
///         varint  maskByteCount L
///         L bytes presence bitmask; bit (i % 8) of byte (i / 8) set means
///                 the property with schema index i is present below
///         values in ascending property-index order, each encoded per its
///         SyncPropertyWireType
/// </code>
/// The schema (property order and encoding per type) is built from the same
/// compiled component types on both peers, so property indices are stable
/// across the wire without sending a schema.
/// </para>
/// <para>
/// <b>Packet layout (SpawnObject):</b>
/// <code>
/// byte    ReplicationPacketType.SpawnObject (2)
/// byte    ReplicationProtocol.ProtocolVersion (1)
/// varint  networkId
/// 16 bytes object Guid (Guid.ToByteArray(), fixed width)
/// byte    ownership (the NetworkOwnership enum value; validated ≤ PlayerOwner)
/// varint  ownerPeerId + 1 (0 = no owner granted: server-owned or an
///                         ungranted PlayerOwner object; otherwise the
///                         owning client's server-side connection id)
/// varint* componentCount M
///   per component:  (same entry layout as Snapshot, always the full field set)
///     varint  componentWireTypeId
///     varint  maskByteCount L
///     L bytes presence bitmask (all properties present)
///     values in ascending property-index order
/// </code>
/// The ownership fields are additive as of protocol version 2: they let
/// clients know whose object is whose (name tags, prediction gating) and
/// which objects a client may send ClientSync for. Clients learn their own
/// peer id from the PeerAssignment packet below.
/// </para>
/// <para>
/// <b>Packet layout (DespawnObject):</b>
/// <code>
/// byte    ReplicationPacketType.DespawnObject (3)
/// byte    ReplicationProtocol.ProtocolVersion (1)
/// varint  networkId
/// </code>
/// </para>
/// <para>
/// <b>Packet layout (RpcRequest):</b>
/// <code>
/// byte    ReplicationPacketType.RpcRequest (4)
/// byte    ReplicationProtocol.ProtocolVersion (1)
/// varint  networkId of the target object
/// varint  method wire id (FNV-1a 32 of the full method signature)
/// varint  argCount N (must equal the registered method's parameter count)
///   per argument: value encoded per the parameter's wire type (the same
///                 encoding set as [Sync] values; no per-arg type tag — both
///                 peers compile the same schema, so types are known from the
///                 method id)
/// </code>
/// An unknown method id cannot be skipped (arg sizes are unknown), so the
/// whole request is dropped with a diagnostic.
/// </para>
/// <para>
/// <b>Packet layout (ClientSync):</b>
/// <code>
/// byte    ReplicationPacketType.ClientSync (5)
/// byte    ReplicationProtocol.ProtocolVersion (1)
/// varint* objectCount N          (* fixed-width 2-byte padded LEB128, so
///   per object:                     the count slots can be patched in place)
///     varint  networkId
///     varint* componentCount M
///       per component:  (same entry layout as Snapshot)
///         varint  componentWireTypeId
///         varint  maskByteCount L
///         L bytes presence bitmask
///         values in ascending property-index order
/// </code>
/// The server validates every object entry against the sending connection:
/// the object must exist, carry <see cref="NetworkOwnership.PlayerOwner"/>
/// and its <see cref="NetworkComponent.OwnerPeerId"/> must equal the
/// sender's connection id. The first invalid entry drops the whole packet
/// with a bounded diagnostic — no client trust.
/// </para>
/// <para>
/// <b>Packet layout (PeerAssignment):</b>
/// <code>
/// byte    ReplicationPacketType.PeerAssignment (6)
/// byte    ReplicationProtocol.ProtocolVersion (1)
/// varint  assignedPeerId (the server-side connection id the server
///                         assigned this client; ownership identity)
/// </code>
/// Sent by the server right after PeerConnected, before any spawn packets.
/// </para>
/// </remarks>
public static class ReplicationProtocol
{
    /// <summary>
    /// Current wire protocol version; bumped on any layout change. Version 2
    /// added the ownership fields (ownership byte + owner peer id) to the
    /// SpawnObject packet and the ClientSync / PeerAssignment packet kinds.
    /// </summary>
    public const byte ProtocolVersion = 2;

    /// <summary>packetType + protocolVersion bytes.</summary>
    public const int HeaderSize = 2;

    /// <summary>Fixed-point LSB size for quantized vector axes: 1/65536 units (Q16.16).</summary>
    public const float FixedPointScale = 65536f;

    /// <summary>Lowest value representable in the Q16.16 fixed-point encoding.</summary>
    public const float FixedPointMin = -32768f;

    /// <summary>Highest value representable in the Q16.16 fixed-point encoding.</summary>
    public const float FixedPointMax = 32767.99998f;

    /// <summary>
    /// Stable, allocation-free wire id for a component type: FNV-1a 32-bit over
    /// the UTF-8 bytes of its full type name. Both peers compute it from the
    /// same compiled types, so no registration-order handshake is needed.
    /// </summary>
    public static uint ComputeComponentWireTypeId(string componentTypeFullName)
    {
        uint hash = 2166136261u;
        foreach(byte b in Encoding.UTF8.GetBytes(componentTypeFullName))
        {
            hash ^= b;
            hash *= 16777619u;
        }
        return hash;
    }
}
