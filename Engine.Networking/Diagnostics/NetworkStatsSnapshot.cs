using System;

namespace Engine.Networking.Diagnostics;

/// <summary>
/// Per-connection readout inside a <see cref="NetworkStatsSnapshot"/>. Plain data,
/// copied out of the collector at snapshot time — renderers and panels never touch
/// the collector's live state.
/// </summary>
public readonly struct NetworkConnectionStats
{
    /// <summary>Transport-assigned connection id (see <c>TransportConnectionId</c>).</summary>
    public int ConnectionId { get; init; }

    /// <summary>
    /// Round-trip time in milliseconds (smoothed over recent app-level ping/pongs).
    /// <see cref="NetworkStatsSnapshot.UnknownPingMs"/> when no pong has come back yet
    /// (connection too new, or the remote peer runs no collector to echo pongs).
    /// </summary>
    public double PingMs { get; init; }

    /// <summary>
    /// Estimated packet loss percent over the rolling loss window (see
    /// <see cref="NetworkStatsCollector.LossWindowSeconds"/>), from the collector's own
    /// ping/pong counters. 0 with no ping samples yet.
    /// </summary>
    public double PacketLossPercent { get; init; }

    /// <summary>Payload bytes per second sent to this connection (1 s window, updated per tick).</summary>
    public double BytesPerSecondUp { get; init; }

    /// <summary>Payload bytes per second received from this connection (1 s window, updated per tick).</summary>
    public double BytesPerSecondDown { get; init; }

    /// <summary>Payload packets per second sent to this connection (1 s window, updated per tick).</summary>
    public double PacketsPerSecondUp { get; init; }

    /// <summary>Payload packets per second received from this connection (1 s window, updated per tick).</summary>
    public double PacketsPerSecondDown { get; init; }

    /// <summary>How long the connection has been tracked, in seconds.</summary>
    public double ConnectedSeconds { get; init; }
}

/// <summary>
/// Immutable netgraph readout for renderers/panels, from
/// <see cref="NetworkStatsCollector.GetSnapshot"/>. A struct referencing the
/// collector's reused snapshot buffer — reading it is allocation-free, but it is
/// only valid until the next <see cref="NetworkStatsCollector.GetSnapshot"/> call
/// (both run on the game's main thread, like the transport events themselves).
/// </summary>
public readonly struct NetworkStatsSnapshot
{
    /// <summary>Sentinel <see cref="NetworkConnectionStats.PingMs"/> value when no RTT sample exists.</summary>
    public const double UnknownPingMs = -1.0;

    /// <summary>Payload bytes per second across all connections, uplink (1 s window).</summary>
    public double BytesPerSecondUp { get; init; }

    /// <summary>Payload bytes per second across all connections, downlink (1 s window).</summary>
    public double BytesPerSecondDown { get; init; }

    /// <summary>Payload packets per second across all connections, uplink (1 s window).</summary>
    public double PacketsPerSecondUp { get; init; }

    /// <summary>Payload packets per second across all connections, downlink (1 s window).</summary>
    public double PacketsPerSecondDown { get; init; }

    /// <summary>
    /// Estimated packet loss percent across all connections over the rolling loss
    /// window, from the collector's own ping/pong counters. Counts loss in either
    /// direction (a lost ping and a lost pong both register). 0 with no samples yet.
    /// </summary>
    public double PacketLossPercent { get; init; }

    /// <summary>Average <see cref="NetworkConnectionStats.PingMs"/> over connections that have samples; <see cref="UnknownPingMs"/> when none do.</summary>
    public double AvgPingMs { get; init; }

    /// <summary>Live connections being tracked at snapshot time.</summary>
    public int ConnectionCount { get; init; }

    private readonly NetworkConnectionStats[] _connections;

    internal NetworkStatsSnapshot(NetworkConnectionStats[] connections, int count)
    {
        _connections = connections;
        ConnectionCount = count;
    }

    /// <summary>
    /// Per-connection readouts, oldest connection first. A slice of the collector's
    /// reused buffer: do not hold the span across frames — call
    /// <see cref="NetworkStatsCollector.GetSnapshot"/> again instead.
    /// </summary>
    public ReadOnlySpan<NetworkConnectionStats> Connections => _connections.AsSpan(0, ConnectionCount);
}
