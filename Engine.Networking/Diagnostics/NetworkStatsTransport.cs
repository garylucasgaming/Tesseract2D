using System;
using System.Diagnostics;
using Engine.Networking.Transport;

namespace Engine.Networking.Diagnostics;

/// <summary>
/// Counting/pinging <see cref="ITransport"/> wrapper created by
/// <see cref="NetworkStatsCollector.Wrap"/>. The game passes this wrapper everywhere it
/// would pass the real transport: NetworkSession, direct sends, and the game loop's
/// <c>Poll</c> call (which also drives the collector's rate windows and ping pump).
/// </summary>
/// <remarks>
/// The wrapper counts every <see cref="Send"/> (payload bytes/packets, uplink) and every
/// received payload, and it owns the netgraph ping protocol: incoming
/// <see cref="NetworkStatsProtocol"/> pings are echoed as pongs and both kinds are
/// <b>swallowed</b> — outer <see cref="DataReceived"/> subscribers (the session, game
/// code) never see them, so game payloads need no reserved channel. Sends count the
/// caller's payload bytes only (UDP/IP header overhead is not included).
/// </remarks>
public sealed class NetworkStatsTransport : ITransport
{
    private readonly ITransport _inner;
    private readonly NetworkStatsCollector _collector;

    internal NetworkStatsTransport(ITransport inner, NetworkStatsCollector collector)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));

        _inner.PeerConnected += OnInnerPeerConnected;
        _inner.PeerDisconnected += OnInnerPeerDisconnected;
        _inner.DataReceived += OnInnerDataReceived;
    }

    /// <summary>The wrapped transport (for advanced use, e.g. transport-specific APIs).</summary>
    public ITransport Inner => _inner;

    /// <inheritdoc />
    public event Action<TransportConnectionId>? PeerConnected;

    /// <inheritdoc />
    public event Action<TransportConnectionId, TransportDisconnectReason>? PeerDisconnected;

    /// <inheritdoc />
    public event Action<TransportConnectionId, DeliveryMode, byte[]>? DataReceived;

    /// <summary>
    /// NAT punch results. Only raised when the wrapped transport is a
    /// <see cref="LiteNetLibTransport"/> (punch events live on the concrete type, not
    /// <see cref="ITransport"/>, and the stats collector wires them through).
    /// </summary>
    public event Action<NatPunchResult>? NatPunchResult;

    internal void RaiseNatPunch(NatPunchResult result) => NatPunchResult?.Invoke(result);

    /// <inheritdoc />
    public void StartHost(int port, string? connectionKey = null) => _inner.StartHost(port, connectionKey);

    /// <inheritdoc />
    public void Connect(string host, int port, string? connectionKey = null) => _inner.Connect(host, port, connectionKey);

    /// <inheritdoc />
    public void Disconnect(TransportConnectionId connection) => _inner.Disconnect(connection);

    /// <inheritdoc />
    public void Send(TransportConnectionId connection, ReadOnlySpan<byte> data, DeliveryMode mode = DeliveryMode.ReliableOrdered)
    {
        _inner.Send(connection, data, mode);
        _collector.OnBytesSent(connection, data.Length);
    }

    /// <inheritdoc />
    /// <remarks>Also runs the collector's rate-window rollover and ping pump.</remarks>
    public void Poll()
    {
        _inner.Poll();
        _collector.TickAndPump(this, Stopwatch.GetTimestamp());
    }

    /// <inheritdoc />
    public void Shutdown() => _inner.Shutdown();

    private void OnInnerPeerConnected(TransportConnectionId connection)
    {
        _collector.OnPeerConnected(connection);
        PeerConnected?.Invoke(connection);
    }

    private void OnInnerPeerDisconnected(TransportConnectionId connection, TransportDisconnectReason reason)
    {
        _collector.OnPeerDisconnected(connection);
        PeerDisconnected?.Invoke(connection, reason);
    }

    private void OnInnerDataReceived(TransportConnectionId connection, DeliveryMode mode, byte[] data)
    {
        // Ping/pong traffic is counted as received bytes (it is real overhead) and then
        // handled or swallowed before anything reaches game code.
        _collector.OnBytesReceived(connection, data.Length);

        if(NetworkStatsProtocol.HasMagic(data.AsSpan()))
        {
            var kind = data[4];
            if(kind == NetworkStatsProtocol.KindPing)
            {
                // Echo the sender's timestamp straight back; the RTT is theirs to measure.
                Span<byte> pong = stackalloc byte[NetworkStatsProtocol.PacketLength];
                pong[0] = NetworkStatsProtocol.Magic0;
                pong[1] = NetworkStatsProtocol.Magic1;
                pong[2] = NetworkStatsProtocol.Magic2;
                pong[3] = NetworkStatsProtocol.Magic3;
                pong[4] = NetworkStatsProtocol.KindPong;
                data.AsSpan(5, 8).CopyTo(pong.Slice(5));

                _inner.Send(connection, pong, DeliveryMode.Unreliable);
                return;
            }

            if(kind == NetworkStatsProtocol.KindPong)
            {
                _collector.OnPongReceived(connection, BitConverter.ToInt64(data, 5));
                return;
            }
        }

        DataReceived?.Invoke(connection, mode, data);
    }
}
