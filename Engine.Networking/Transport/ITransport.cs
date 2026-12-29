namespace Engine.Networking.Transport;

/// <summary>
/// How a transport delivers a payload. Deliberately transport-agnostic: a future
/// SteamTransport maps these onto its own reliability primitives.
/// </summary>
public enum DeliveryMode
{
    /// <summary>Fire and forget, no ordering, no acknowledgement.</summary>
    Unreliable,
    /// <summary>Only the most recent message is interesting; older ones may be dropped.</summary>
    Sequenced,
    /// <summary>Delivered if at all possible, but ordering between messages is not guaranteed.</summary>
    ReliableUnordered,
    /// <summary>Delivered exactly once, in send order.</summary>
    ReliableOrdered,
}

/// <summary>Why a connection ended. Mapped from the underlying transport's own reasons.</summary>
public enum TransportDisconnectReason
{
    /// <summary>The remote side closed the connection.</summary>
    ClosedByRemote,
    /// <summary>We closed the connection locally.</summary>
    ClosedByLocal,
    /// <summary>No traffic (including keepalives) for the configured timeout.</summary>
    Timeout,
    /// <summary>Connecting never completed.</summary>
    ConnectionFailed,
    /// <summary>The remote host could not be reached at all.</summary>
    HostUnreachable,
    /// <summary>The network stack reported the destination network as unreachable.</summary>
    NetworkUnreachable,
    /// <summary>The remote host refused the connection request (e.g. wrong key).</summary>
    Rejected,
    /// <summary>Protocol versions are incompatible.</summary>
    InvalidProtocol,
    /// <summary>Anything the transport could not classify.</summary>
    Unknown,
}

/// <summary>
/// Identity of one connection on this transport. Plain data so Session/Replication
/// layers can key dictionaries on it without knowing anything about the transport.
/// </summary>
/// <param name="Value">Transport-assigned id, stable for the lifetime of the connection.</param>
public readonly record struct TransportConnectionId(int Value);

/// <summary>Which kind of event a <see cref="TransportEvent"/> is.</summary>
public enum TransportEventType
{
    PeerConnected,
    PeerDisconnected,
    DataReceived,

    /// <summary>
    /// A NAT punch attempt reached the remote peer (<see cref="TransportEvent.RemoteEndPoint"/>).
    /// </summary>
    NatPunchSucceeded,

    /// <summary>
    /// A NAT punch attempt did not complete before the transport's timeout
    /// (<see cref="TransportEvent.Error"/> describes why).
    /// </summary>
    NatPunchFailed,
}

/// <summary>
/// One network event surfaced by <see cref="ITransport"/>. Always a plain C# object;
/// it is only ever raised on the thread that called <see cref="ITransport.Poll"/> —
/// never on a transport's internal I/O thread.
/// </summary>
public sealed record TransportEvent
{
    /// <summary>Which kind of event this is.</summary>
    public required TransportEventType Type { get; init; }

    /// <summary>Id of the connection the event is about.</summary>
    public required TransportConnectionId Connection { get; init; }

    /// <summary>Set for <see cref="DataReceived"/>; the delivery mode the sender used.</summary>
    public DeliveryMode Mode { get; init; }

    /// <summary>Set for <see cref="PeerDisconnected"/>; why the connection ended.</summary>
    public TransportDisconnectReason Reason { get; init; }

    /// <summary>Set for <see cref="DataReceived"/>; a private copy of the payload, safe to hold.</summary>
    public byte[]? Data { get; init; }

    /// <summary>
    /// Set for <see cref="TransportEventType.NatPunchSucceeded"/>; the end point of the
    /// remote peer the punch established (formatted <c>ip:port</c>).
    /// </summary>
    public string? RemoteEndPoint { get; init; }

    /// <summary>
    /// Set for <see cref="TransportEventType.NatPunchFailed"/>; a human-readable reason
    /// the punch attempt did not complete.
    /// </summary>
    public string? Error { get; init; }
}

/// <summary>
/// Outcome of a NAT punch attempt, surfaced by transports that support NAT hole
/// punching (see <see cref="LiteNetLibTransport"/>) once per attempt from Poll.
/// </summary>
/// <param name="Success">
/// True when the punch reached the remote peer; the punch hole was opened and, for a
/// client that used a punch connect call, the actual connection has been started.
/// </param>
/// <param name="RemoteEndPoint">The punched remote peer's end point when <c>Success</c>; else null.</param>
/// <param name="Error">Human-readable reason when not <c>Success</c> (e.g. timeout); else null.</param>
public sealed record NatPunchResult(bool Success, string? RemoteEndPoint, string? Error);

/// <summary>
/// Transport abstraction for a listen-server topology: one host that listens on a
/// port, plus any number of clients that connect to it. Implementations (the LiteNetLib
/// UDP transport now, a SteamTransport later) must keep the contract below:
/// <list type="bullet">
///   <item>All network I/O may happen on any thread the implementation likes.</item>
///   <item>Events are only surfaced when the game's main thread calls <see cref="Poll"/> —
///   either as the <see cref="PeerConnected"/> / <see cref="PeerDisconnected"/> /
///   <see cref="DataReceived"/> events (and for punch-capable transports the
///   <c>NatPunchResult</c> event), or from the queue a Poll-based API exposes.</item>
/// </list>
/// </summary>
/// <remarks>
/// <para>
/// <b>NAT punch flow</b> (opt-in; see <see cref="LiteNetLibTransport"/> for the concrete
/// methods): the host listens normally and registers itself with a punch server using a
/// shared punch token; the punch server stores the host's internal/external end points.
/// The client then sends a punch request carrying the same token to the punch server.
/// The punch server introduces the two by sending each side the other's end points, both
/// sides exchange punch packets to open the NAT mapping, and the client connects to the
/// punched endpoint. From the caller's point of view nothing changes: the punch attempt
/// reports success or failure through a <c>NatPunchResult</c> raised from Poll, and once
/// the hole is open <see cref="PeerConnected"/> fires exactly as for a direct connection.
/// </para>
/// <para>
/// <b>Packet encryption</b> is also opt-in: a pre-shared key supplied to the transport
/// enables packet-level encryption on both sides. The concrete API lives on the
/// implementation type (LiteNetLib 2.1.5 injects its packet layer via the
/// <c>NetManager</c> constructor, so the key must be known when the transport is
/// constructed); hosts and clients must be given the same key or the connection cannot
/// be established. No key means unencrypted packets, as before.
/// </para>
/// </remarks>
public interface ITransport
{
    /// <summary>Raised from <see cref="Poll"/> when a remote connection was established.</summary>
    event Action<TransportConnectionId> PeerConnected;

    /// <summary>Raised from <see cref="Poll"/> when a connection ended (locally or remotely).</summary>
    event Action<TransportConnectionId, TransportDisconnectReason> PeerDisconnected;

    /// <summary>
    /// Raised from <see cref="Poll"/> for every received payload. The <c>byte[]</c> is a
    /// private copy owned by the handler — the transport never reuses it.
    /// </summary>
    event Action<TransportConnectionId, DeliveryMode, byte[]> DataReceived;

    /// <summary>Start listening for incoming connections (listen server / host).</summary>
    void StartHost(int port, string? connectionKey = null);

    /// <summary>Connect to a host. On success a <see cref="PeerConnected"/> event follows from Poll.</summary>
    void Connect(string host, int port, string? connectionKey = null);

    /// <summary>Close one connection. Raises <see cref="PeerDisconnected"/> (ClosedByLocal) from Poll.</summary>
    void Disconnect(TransportConnectionId connection);

    /// <summary>Send raw bytes to one connection.</summary>
    void Send(TransportConnectionId connection, ReadOnlySpan<byte> data, DeliveryMode mode = DeliveryMode.ReliableOrdered);

    /// <summary>
    /// Drain the transport: poll the underlying network stack and raise the pending
    /// events on the calling thread. Call this every frame from the main thread.
    /// </summary>
    void Poll();

    /// <summary>Stop everything and release the transport's resources.</summary>
    void Shutdown();
}
