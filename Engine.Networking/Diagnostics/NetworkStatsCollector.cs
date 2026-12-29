using System;
using System.Collections.Generic;
using System.Diagnostics;
using Engine.Networking.Transport;

namespace Engine.Networking.Diagnostics;

/// <summary>
/// Wire format for the collector's app-level ping. A 4-byte ASCII magic ("T2DN")
/// keeps false positives on real payloads effectively impossible; a false positive
/// would cost the peer a 13-byte reply and one dropped packet, nothing more.
/// Carried as <see cref="DeliveryMode.Unreliable"/> so a dropped ping is real loss.
/// </summary>
internal static class NetworkStatsProtocol
{
    /// <summary>ASCII "T2DN" — Tesseract2D Netgraph.</summary>
    public const byte Magic0 = (byte)'T';
    public const byte Magic1 = (byte)'2';
    public const byte Magic2 = (byte)'D';
    public const byte Magic3 = (byte)'N';

    public const byte KindPing = 1;
    public const byte KindPong = 2;

    /// <summary>magic(4) + kind(1) + Stopwatch timestamp(8).</summary>
    public const int PacketLength = 13;

    public static bool HasMagic(ReadOnlySpan<byte> data)
    {
        return data.Length == PacketLength
            && data[0] == Magic0 && data[1] == Magic1 && data[2] == Magic2 && data[3] == Magic3;
    }
}

/// <summary>
/// Opt-in netgraph statistics for one transport instance. Counters cover payload
/// bytes/packets per second up and down, a packet-loss estimate, connection count,
/// and a per-connection ping/RTT measured with a lightweight app-level ping
/// (~1 Hz, 13-byte packets on <see cref="DeliveryMode.Unreliable"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why an app-level ping instead of LiteNetLib's own RTT/statistics.</b>
/// LiteNetLib 2.1.5 does expose <c>NetManager.Statistics</c>/<c>NetPeer.Statistics</c>
/// (<c>NetStatistics</c>: bytes, packets, loss) and <c>NetPeer.RoundTripTime</c> — but
/// only when <c>NetManager.EnableStatistics</c> was set before connections form, and
/// this repo's <c>LiteNetLibTransport</c> keeps its <c>NetManager</c> private and never
/// enables them. Rather than editing the transport for a diagnostics feature, the
/// collector derives everything from its own counters: ping packets are echoed by the
/// remote side's wrapper, RTT is the round trip of those packets, and loss is
/// pings-sent minus pongs-received over a rolling window (which counts loss in either
/// direction, like a real netgraph does).
/// </para>
/// <para>
/// <b>Wiring (composition, zero engine changes).</b> Construct a collector, wrap the
/// real transport with <see cref="Wrap"/>, and pass the wrapper everywhere the game
/// would have passed the transport (NetworkSession, direct sends, and the game loop's
/// <c>Poll</c> call — the collector's windowing and ping pump run inside the wrapper's
/// <c>Poll</c>). Peers that do not run a collector cannot echo pongs (their connections
/// show <see cref="NetworkStatsSnapshot.UnknownPingMs"/>) and will receive the small
/// ping payloads as normal <c>DataReceived</c> events, so run a collector on every peer
/// that wants accurate RTT/loss.
/// </para>
/// <para>
/// <b>Cost when unused:</b> zero. Nothing here is referenced by any engine path — a
/// game that never constructs a collector never allocates one, sends no pings, and
/// changes no behavior. The wrapper also swallows the ping/pong packets so game code
/// never sees them.
/// </para>
/// </remarks>
public sealed class NetworkStatsCollector
{
    /// <summary>How often rates (bytes/packets per second) are recomputed, in seconds.</summary>
    public const double DefaultTickIntervalSeconds = 1.0;

    /// <summary>App-level ping cadence per connection, in seconds.</summary>
    public const double DefaultPingIntervalSeconds = 1.0;

    /// <summary>How many rate ticks the rolling packet-loss window spans (per connection and global).</summary>
    public const int LossWindowTicks = 16;

    private readonly double _tickInterval;
    private readonly double _pingInterval;

    private readonly List<ConnectionState> _connections = new();
    private readonly Dictionary<TransportConnectionId, ConnectionState> _connectionMap = new();

    private NetworkConnectionStats[] _snapshotBuffer = Array.Empty<NetworkConnectionStats>();

    // Cross-thread totals: Send may be called from any thread the game likes, so all
    // shared counters move through Interlocked. The windowing itself (tick, ping pump,
    // GetSnapshot) runs on the Poll thread only.
    private long _sentBytes;
    private long _sentPackets;
    private long _receivedBytes;
    private long _receivedPackets;
    private long _pingsSent;
    private long _pongsReceived;

    private (long PingsSent, long PongsReceived)[] _lossRing = new (long, long)[LossWindowTicks];
    private int _lossRingIndex;

    private long _lastTickTimestamp;

    private double _bpsUp;
    private double _bpsDown;
    private double _ppsUp;
    private double _ppsDown;

    /// <param name="tickIntervalSeconds">Rate-window length (see <see cref="DefaultTickIntervalSeconds"/>).</param>
    /// <param name="pingIntervalSeconds">App-level ping cadence (see <see cref="DefaultPingIntervalSeconds"/>).</param>
    public NetworkStatsCollector(double tickIntervalSeconds = DefaultTickIntervalSeconds, double pingIntervalSeconds = DefaultPingIntervalSeconds)
    {
        _tickInterval = Math.Max(0.05, tickIntervalSeconds);
        _pingInterval = Math.Max(0.05, pingIntervalSeconds);
    }

    /// <summary>Length of the rolling packet-loss window in seconds (ticks × <see cref="LossWindowTicks"/>).</summary>
    public double LossWindowSeconds => LossWindowTicks * _tickInterval;

    /// <summary>
    /// Wraps <paramref name="inner"/> with the counting/pinging transport the game
    /// should use in place of it (pass the wrapper to NetworkSession, direct sends,
    /// and the game loop's Poll call). The collector attaches to the wrapper — this
    /// is the composition point; NetworkSession itself never learns about stats.
    /// </summary>
    public NetworkStatsTransport Wrap(ITransport inner)
    {
        return new NetworkStatsTransport(inner, this);
    }

    /// <summary>
    /// Wraps a <see cref="LiteNetLibTransport"/> like <see cref="Wrap"/> and additionally
    /// forwards its NAT punch results (which live on the concrete type, not
    /// <see cref="ITransport"/>) through the wrapper's <see cref="NetworkStatsTransport.NatPunchResult"/> event.
    /// </summary>
    public NetworkStatsTransport Wrap(LiteNetLibTransport inner)
    {
        var wrapper = new NetworkStatsTransport(inner, this);
        inner.NatPunchResult += result => wrapper.RaiseNatPunch(result);
        return wrapper;
    }

    /// <summary>
    /// One immutable readout for renderers/panels. Allocation-free in steady state
    /// (per-connection values are copied into a reused buffer) but the result is only
    /// valid until the next call; call this on the game's main thread, after Poll.
    /// </summary>
    public NetworkStatsSnapshot GetSnapshot()
    {
        var now = Stopwatch.GetTimestamp();
        if(_snapshotBuffer.Length < _connections.Count)
            _snapshotBuffer = new NetworkConnectionStats[Math.Max(4, _connections.Count * 2)];

        double pingSum = 0.0;
        var pingCount = 0;
        for(var i = 0; i < _connections.Count; i++)
        {
            var state = _connections[i];
            if(state.PingMs >= 0.0)
            {
                pingSum += state.PingMs;
                pingCount++;
            }

            _snapshotBuffer[i] = new NetworkConnectionStats
            {
                ConnectionId = state.Id.Value,
                PingMs = state.PingMs,
                PacketLossPercent = ComputeLoss(state.LossRing),
                BytesPerSecondUp = state.BpsUp,
                BytesPerSecondDown = state.BpsDown,
                PacketsPerSecondUp = state.PpsUp,
                PacketsPerSecondDown = state.PpsDown,
                ConnectedSeconds = (now - state.ConnectedAtTimestamp) / (double)Stopwatch.Frequency,
            };
        }

        return new NetworkStatsSnapshot(_snapshotBuffer, _connections.Count)
        {
            BytesPerSecondUp = _bpsUp,
            BytesPerSecondDown = _bpsDown,
            PacketsPerSecondUp = _ppsUp,
            PacketsPerSecondDown = _ppsDown,
            PacketLossPercent = ComputeLoss(_lossRing),
            AvgPingMs = pingCount > 0 ? pingSum / pingCount : NetworkStatsSnapshot.UnknownPingMs,
        };
    }

    // ---- hooks called by NetworkStatsTransport (Poll thread unless noted) ----

    internal void OnPeerConnected(TransportConnectionId connection)
    {
        var state = new ConnectionState
        {
            Id = connection,
            ConnectedAtTimestamp = Stopwatch.GetTimestamp(),
            NextPingTimestamp = Stopwatch.GetTimestamp() + TimestampsFromSeconds(_pingInterval),
            PingMs = NetworkStatsSnapshot.UnknownPingMs,
        };
        _connections.Add(state);
        _connectionMap[connection] = state;
    }

    internal void OnPeerDisconnected(TransportConnectionId connection)
    {
        if(_connectionMap.Remove(connection, out var state))
            _connections.Remove(state);
    }

    /// <summary>Counts one received payload (called from Poll via the wrapper's DataReceived path).</summary>
    internal void OnBytesReceived(TransportConnectionId connection, int byteCount)
    {
        Interlocked.Add(ref _receivedBytes, byteCount);
        Interlocked.Increment(ref _receivedPackets);
        if(_connectionMap.TryGetValue(connection, out var state))
        {
            Interlocked.Add(ref state.DownBytesAccum, byteCount);
            Interlocked.Increment(ref state.DownPacketsAccum);
        }
    }

    /// <summary>Counts one sent payload. May be called from any thread the game sends from.</summary>
    internal void OnBytesSent(TransportConnectionId connection, int byteCount)
    {
        Interlocked.Add(ref _sentBytes, byteCount);
        Interlocked.Increment(ref _sentPackets);
        if(_connectionMap.TryGetValue(connection, out var state))
        {
            Interlocked.Add(ref state.UpBytesAccum, byteCount);
            Interlocked.Increment(ref state.UpPacketsAccum);
        }
    }

    internal void OnPingSent(TransportConnectionId connection)
    {
        Interlocked.Increment(ref _pingsSent);
        if(_connectionMap.TryGetValue(connection, out var state))
            Interlocked.Increment(ref state.PingsSentAccum);
    }

    internal void OnPongReceived(TransportConnectionId connection, long sentTimestamp)
    {
        Interlocked.Increment(ref _pongsReceived);
        if(!_connectionMap.TryGetValue(connection, out var state))
            return;

        Interlocked.Increment(ref state.PongsReceivedAccum);

        var sampleMs = (Stopwatch.GetTimestamp() - sentTimestamp) * 1000.0 / Stopwatch.Frequency;
        if(sampleMs < 0.0)
            sampleMs = 0.0;

        // Exponential smoothing keeps the readout stable without buffering samples.
        state.PingMs = state.PingMs < 0.0
            ? sampleMs
            : state.PingMs * 0.8 + sampleMs * 0.2;
    }

    /// <summary>
    /// Runs the rate window rollover and the ping pump. Called once per wrapper Poll
    /// (main thread); does nothing until the first tick interval has elapsed.
    /// </summary>
    internal void TickAndPump(NetworkStatsTransport owner, long nowTimestamp)
    {
        if(_lastTickTimestamp == 0)
            _lastTickTimestamp = nowTimestamp;

        var elapsed = (nowTimestamp - _lastTickTimestamp) / (double)Stopwatch.Frequency;
        if(elapsed >= _tickInterval)
        {
            _lastTickTimestamp = nowTimestamp;
            TickWindow(elapsed);
        }

        PumpPings(owner, nowTimestamp);
    }

    private void TickWindow(double elapsedSeconds)
    {
        long sentBytes = Interlocked.Exchange(ref _sentBytes, 0);
        long sentPackets = Interlocked.Exchange(ref _sentPackets, 0);
        long receivedBytes = Interlocked.Exchange(ref _receivedBytes, 0);
        long receivedPackets = Interlocked.Exchange(ref _receivedPackets, 0);
        long pingsSent = Interlocked.Exchange(ref _pingsSent, 0);
        long pongsReceived = Interlocked.Exchange(ref _pongsReceived, 0);

        _bpsUp = sentBytes / elapsedSeconds;
        _bpsDown = receivedBytes / elapsedSeconds;
        _ppsUp = sentPackets / elapsedSeconds;
        _ppsDown = receivedPackets / elapsedSeconds;

        PushLoss(ref _lossRing, ref _lossRingIndex, pingsSent, pongsReceived);

        for(var i = 0; i < _connections.Count; i++)
        {
            var state = _connections[i];
            long upBytes = Interlocked.Exchange(ref state.UpBytesAccum, 0);
            long upPackets = Interlocked.Exchange(ref state.UpPacketsAccum, 0);
            long downBytes = Interlocked.Exchange(ref state.DownBytesAccum, 0);
            long downPackets = Interlocked.Exchange(ref state.DownPacketsAccum, 0);
            long pings = Interlocked.Exchange(ref state.PingsSentAccum, 0);
            long pongs = Interlocked.Exchange(ref state.PongsReceivedAccum, 0);

            state.BpsUp = upBytes / elapsedSeconds;
            state.BpsDown = downBytes / elapsedSeconds;
            state.PpsUp = upPackets / elapsedSeconds;
            state.PpsDown = downPackets / elapsedSeconds;
            PushLoss(ref state.LossRing, ref state.LossRingIndex, pings, pongs);
        }
    }

    private void PumpPings(NetworkStatsTransport owner, long nowTimestamp)
    {
        Span<byte> ping = stackalloc byte[NetworkStatsProtocol.PacketLength];
        for(var i = _connections.Count - 1; i >= 0; i--)
        {
            var state = _connections[i];
            if(nowTimestamp < state.NextPingTimestamp)
                continue;

            state.NextPingTimestamp = nowTimestamp + TimestampsFromSeconds(_pingInterval);

            ping[0] = NetworkStatsProtocol.Magic0;
            ping[1] = NetworkStatsProtocol.Magic1;
            ping[2] = NetworkStatsProtocol.Magic2;
            ping[3] = NetworkStatsProtocol.Magic3;
            ping[4] = NetworkStatsProtocol.KindPing;
            BitConverter.TryWriteBytes(ping.Slice(5), nowTimestamp);

            // The state list only holds connected peers (removal happens on the same
            // thread, inside Poll), so the send target is always live here.
            owner.Inner.Send(state.Id, ping, DeliveryMode.Unreliable);
            OnPingSent(state.Id);
        }
    }

    private static void PushLoss(ref (long PingsSent, long PongsReceived)[] ring, ref int ringIndex, long pingsSent, long pongsReceived)
    {
        ring[ringIndex] = (pingsSent, pongsReceived);
        ringIndex = (ringIndex + 1) % ring.Length;
    }

    private static double ComputeLoss((long PingsSent, long PongsReceived)[] ring)
    {
        long sent = 0;
        long received = 0;
        for(var i = 0; i < ring.Length; i++)
        {
            sent += ring[i].PingsSent;
            received += ring[i].PongsReceived;
        }

        if(sent <= 0)
            return 0.0;

        // A pong can straddle a window shift (counted in the newer entry than its ping),
        // so received may slightly exceed sent; clamp instead of showing negative loss.
        var loss = 100.0 * (sent - received) / sent;
        return loss < 0.0 ? 0.0 : Math.Min(100.0, loss);
    }

    private static long TimestampsFromSeconds(double seconds)
    {
        return (long)(seconds * Stopwatch.Frequency);
    }

    /// <summary>Live per-connection tracking state; Poll-thread only (except the Interlocked accumulators).</summary>
    private sealed class ConnectionState
    {
        public TransportConnectionId Id;
        public long ConnectedAtTimestamp;
        public long NextPingTimestamp;
        public double PingMs;

        public long UpBytesAccum;
        public long UpPacketsAccum;
        public long DownBytesAccum;
        public long DownPacketsAccum;
        public long PingsSentAccum;
        public long PongsReceivedAccum;

        public double BpsUp;
        public double BpsDown;
        public double PpsUp;
        public double PpsDown;

        public (long PingsSent, long PongsReceived)[] LossRing = new (long, long)[LossWindowTicks];
        public int LossRingIndex;
    }
}
