using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Engine.Networking.Discovery;

/// <summary>
/// Client-side LAN discovery listener. Collects versioned announce datagrams,
/// dedupes by beacon source endpoint, and drops entries that have not been
/// refreshed within the entry lifetime (default 6 s). Starts listening on
/// construction; call <see cref="GetEntries"/> once per UI frame and
/// <see cref="Dispose"/> to stop.
/// </summary>
public sealed class DiscoveryBrowser : IDisposable
{
    private readonly UdpClient _udp;
    private readonly string? _gameFilter;
    private readonly int? _gamePortFilter;
    private readonly TimeSpan _entryLifetime;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loopTask;
    private int _disposed;

    private readonly object _gate = new();
    private readonly Dictionary<IPEndPoint, EntryState> _entries = new();

    public DiscoveryBrowser(
        int listenPort = DiscoveryProtocol.DefaultPort,
        string? gameFilter = null,
        int? gamePortFilter = null,
        TimeSpan? entryLifetime = null)
    {
        if (listenPort is < 0 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(listenPort), "Listen port must be 0-65535.");
        if (gamePortFilter is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(gamePortFilter), "Game port filter must be 1-65535.");

        TimeSpan resolvedLifetime = entryLifetime ?? DiscoveryProtocol.DefaultEntryLifetime;
        if (resolvedLifetime <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(entryLifetime), "Entry lifetime must be positive.");

        _gameFilter = gameFilter;
        _gamePortFilter = gamePortFilter;
        _entryLifetime = resolvedLifetime;

        ListenPort = listenPort;
        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, listenPort));
        ListenPort = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

        _loopTask = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    /// <summary>Actual bound UDP port (useful when constructed with port 0).</summary>
    public int ListenPort { get; }

    public bool IsRunning => Volatile.Read(ref _disposed) == 0;

    /// <summary>
    /// Returns a snapshot of the currently live hosts, pruning expired entries.
    /// Safe to call every frame from the UI thread.
    /// </summary>
    public IReadOnlyList<DiscoveryEntry> GetEntries()
    {
        long now = Stopwatch.GetTimestamp();
        var snapshot = new List<DiscoveryEntry>();

        lock (_gate)
        {
            if (_entries.Count == 0)
                return Array.Empty<DiscoveryEntry>();

            List<IPEndPoint>? expired = null;
            foreach (var pair in _entries)
            {
                if (Stopwatch.GetElapsedTime(pair.Value.LastSeenTicks, now) > _entryLifetime)
                    (expired ??= new List<IPEndPoint>()).Add(pair.Key);
                else
                    snapshot.Add(pair.Value.ToEntry(pair.Key));
            }

            if (expired != null)
            {
                foreach (var endpoint in expired)
                    _entries.Remove(endpoint);
            }
        }

        snapshot.Sort(static (a, b) =>
        {
            int addressCompare = string.CompareOrdinal(a.Endpoint.Address.ToString(), b.Endpoint.Address.ToString());
            if (addressCompare != 0) return addressCompare;
            int portCompare = a.Endpoint.Port.CompareTo(b.Endpoint.Port);
            return portCompare != 0 ? portCompare : a.GamePort.CompareTo(b.GamePort);
        });

        return snapshot;
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _udp.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                    break;
                continue;
            }

            HandleDatagram(result.Buffer, result.RemoteEndPoint);
        }
    }

    private void HandleDatagram(byte[] buffer, IPEndPoint remote)
    {
        if (!DiscoveryPacketCodec.TryDecode(buffer, out DiscoveryAnnounce announce))
            return;
        if (_gameFilter != null && !string.Equals(announce.GameName, _gameFilter, StringComparison.Ordinal))
            return;
        if (_gamePortFilter.HasValue && announce.GamePort != _gamePortFilter.Value)
            return;

        var state = new EntryState(announce, Stopwatch.GetTimestamp(), DateTime.UtcNow);
        lock (_gate)
        {
            _entries[remote] = state;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _cts.Cancel();
        try
        {
            _udp.Dispose();
        }
        catch
        {
            // Best effort on shutdown.
        }

        try
        {
            _loopTask.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Loop is already cancelled; ignore racing exceptions.
        }

        _cts.Dispose();
    }

    private readonly record struct EntryState(
        DiscoveryAnnounce Announce,
        long LastSeenTicks,
        DateTime LastSeenUtc)
    {
        public DiscoveryEntry ToEntry(IPEndPoint endpoint) => new(
            endpoint,
            Announce.GameName,
            Announce.HostPlayerName,
            Announce.PlayerCount,
            Announce.GamePort,
            LastSeenUtc);
    }
}
