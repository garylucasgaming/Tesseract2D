using System.Net;
using System.Net.Sockets;

namespace Engine.Networking.Discovery;

/// <summary>
/// Host-side LAN discovery beacon. Broadcasts a versioned announce datagram to
/// the discovery port every <see cref="DiscoveryProtocol.DefaultBeaconInterval"/>
/// (or a custom interval) from a dedicated ephemeral UDP socket. Starts on
/// construction; call <see cref="Dispose"/> to stop announcing.
/// </summary>
public sealed class DiscoveryBeacon : IDisposable
{
    private readonly UdpClient _udp;
    private readonly IPEndPoint _target;
    private readonly TimeSpan _interval;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loopTask;
    private int _disposed;

    private volatile string _hostPlayerName;
    private int _playerCount;

    public DiscoveryBeacon(
        string gameName,
        string hostPlayerName,
        int playerCount,
        int gamePort,
        int discoveryPort = DiscoveryProtocol.DefaultPort,
        TimeSpan? interval = null,
        IPAddress? targetAddress = null)
    {
        if (string.IsNullOrWhiteSpace(gameName))
            throw new ArgumentException("Game name is required.", nameof(gameName));
        if (gamePort is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(gamePort), "Game port must be 1-65535.");
        if (discoveryPort is < 1 or > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(discoveryPort), "Discovery port must be 1-65535.");

        TimeSpan resolvedInterval = interval ?? DiscoveryProtocol.DefaultBeaconInterval;
        if (resolvedInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "Interval must be positive.");

        GameName = gameName;
        GamePort = gamePort;
        _hostPlayerName = hostPlayerName ?? string.Empty;
        _playerCount = Math.Clamp(playerCount, 0, ushort.MaxValue);
        _interval = resolvedInterval;
        _target = new IPEndPoint(targetAddress ?? IPAddress.Broadcast, discoveryPort);

        _udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        try
        {
            _udp.EnableBroadcast = true;
        }
        catch
        {
            _udp.Dispose();
            throw;
        }

        _loopTask = Task.Run(() => BroadcastLoopAsync(_cts.Token));
    }

    public string GameName { get; }

    public int GamePort { get; }

    public string HostPlayerName
    {
        get => _hostPlayerName;
        set => _hostPlayerName = value ?? string.Empty;
    }

    public int PlayerCount
    {
        get => _playerCount;
        set => _playerCount = Math.Clamp(value, 0, ushort.MaxValue);
    }

    public bool IsRunning => Volatile.Read(ref _disposed) == 0;

    private async Task BroadcastLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var announce = new DiscoveryAnnounce(
                    GameName,
                    _hostPlayerName,
                    _playerCount,
                    GamePort);
                byte[] payload = DiscoveryPacketCodec.Encode(announce);
                await _udp.SendAsync(payload, _target, token).ConfigureAwait(false);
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
                // Transient/sandboxed network failure: keep trying on the next tick.
            }

            try
            {
                await Task.Delay(_interval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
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
}
