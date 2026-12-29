using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Engine.Core.Utilities;
using Engine.Networking.Discovery;
using Engine.Networking.Upnp;

namespace Engine.Networking.Session;

/// <summary>
/// Plain-language outcome of the automatic hosting pre-step (UPnP/IGD router
/// mapping). Hosting never waits on this: the session starts listening first
/// and this state advances in the background.
/// </summary>
public enum HostingReachability
{
    /// <summary>The router mapping attempt is still running.</summary>
    CheckingRouter,

    /// <summary>The game port is mapped and a routable external address is known.</summary>
    Routable,

    /// <summary>No usable router mapping (UPnP unavailable/refused); manual port forward or LAN play.</summary>
    RouterBlocked,

    /// <summary>The external address is shared/CGNAT or could not be verified; direct hosting cannot work.</summary>
    IspBlocksHosting,
}

/// <summary>
/// Status and lifetime services attached to a hosted session created by
/// <see cref="MultiplayerLauncher.Host"/>: the background UPNP mapping attempt
/// (short-leased, renewed, deleted on shutdown) and the LAN discovery beacon.
/// Game code polls <see cref="Reachability"/> / <see cref="StatusMessage"/>
/// (or subscribes to <see cref="StatusChanged"/>) to update the lobby status
/// line and room-code display.
/// </summary>
public sealed class HostingInfo
{
    /// <summary>Bounded UPnP mapping lease (seconds); renewed at half the lease while hosting.</summary>
    public const int DefaultLeaseSeconds = 300;

    private readonly object _gate = new();
    private HostingReachability _reachability = HostingReachability.CheckingRouter;
    private string _statusMessage = "Hosting — checking your router…";
    private string? _externalAddress;
    private string? _lastExternalIp;
    private DiscoveryBeacon? _beacon;
    private CancellationTokenSource? _setupCts;
    private Task? _setupTask;
    private UpnpMapLease? _lease;
    private UpnpGatewayClient? _client;
    private bool _ownsClient;
    private bool _stopped;
    private int _stopScheduled;

    internal HostingInfo(int port, string localAddress)
    {
        Port = port;
        LocalAddress = string.IsNullOrWhiteSpace(localAddress) ? IPAddress.Loopback.ToString() : localAddress;
    }

    /// <summary>UDP game port hosted and (when mapped) forwarded.</summary>
    public int Port { get; }

    /// <summary>This machine's LAN IPv4 address (always joinable on the local network).</summary>
    public string LocalAddress { get; }

    /// <summary>Current background router-mapping outcome.</summary>
    public HostingReachability Reachability
    {
        get { lock (_gate) return _reachability; }
    }

    /// <summary>Plain-language status line for the lobby (no network vocabulary).</summary>
    public string StatusMessage
    {
        get { lock (_gate) return _statusMessage; }
    }

    /// <summary>Routable external IPv4 address when mapped; null otherwise.</summary>
    public string? ExternalAddress
    {
        get { lock (_gate) return _externalAddress; }
    }

    /// <summary>True once the router mapping succeeded and a routable endpoint is known.</summary>
    public bool IsRoutable => Reachability == HostingReachability.Routable;

    /// <summary>
    /// Address to encode in a room code: the external address when mapped,
    /// otherwise the LAN address (usable on the local network / manual forward).
    /// </summary>
    public string JoinAddress
    {
        get
        {
            lock (_gate)
                return _reachability == HostingReachability.Routable && !string.IsNullOrWhiteSpace(_externalAddress)
                    ? _externalAddress!
                    : LocalAddress;
        }
    }

    /// <summary>Raised when <see cref="Reachability"/>/<see cref="StatusMessage"/> change (may run off the game thread).</summary>
    public event Action<HostingInfo>? StatusChanged;

    /// <summary>
    /// Updates the LAN discovery announce (host player name and player count).
    /// Safe to call every frame from the lobby; no-op when discovery is off.
    /// </summary>
    public void UpdateBeacon(string? hostPlayerName, int playerCount)
    {
        DiscoveryBeacon? beacon;
        lock (_gate)
            beacon = _beacon;

        if (beacon == null)
            return;

        try
        {
            beacon.HostPlayerName = hostPlayerName ?? string.Empty;
            beacon.PlayerCount = Math.Max(0, playerCount);
        }
        catch (ObjectDisposedException)
        {
            // Beacon shut down concurrently with a lobby refresh; ignore.
        }
    }

    /// <summary>Cancels an in-flight router mapping attempt (hosting stays up on LAN).</summary>
    public void CancelRouterSetup()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            cts = _setupCts;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Parses an IPv4 address and reports whether it lies in the shared
    /// carrier-grade-NAT range 100.64.0.0/10 (100.64.0.0–100.127.255.255).
    /// </summary>
    public static bool IsCarrierGradeNat(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return false;
        if (!IPAddress.TryParse(address.Trim(), out var ip))
            return false;
        if (ip.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var bytes = ip.GetAddressBytes();
        return bytes[0] == 100 && bytes[1] >= 64 && bytes[1] <= 127;
    }

    // ====================================================
    // Internal lifecycle (driven by MultiplayerLauncher / NetworkSession)
    // ====================================================

    internal void StartDiscovery(
        string gameName,
        string? hostPlayerName,
        int discoveryPort,
        TimeSpan? interval,
        IPAddress? targetAddress)
    {
        if (discoveryPort is < 1 or > ushort.MaxValue)
            return;

        try
        {
            var beacon = new DiscoveryBeacon(
                gameName,
                hostPlayerName ?? "Host",
                1,
                Port,
                discoveryPort,
                interval,
                targetAddress);
            lock (_gate)
            {
                if (_stopped)
                {
                    beacon.Dispose();
                    return;
                }
                _beacon = beacon;
            }
        }
        catch (Exception exception)
        {
            Log.Warning($"[Hosting] LAN discovery beacon could not start: {exception.Message}");
        }
    }

    internal void StartRouterSetup(UpnpGatewayClient client, bool ownsClient, int leaseSeconds)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (leaseSeconds <= 0)
            leaseSeconds = DefaultLeaseSeconds;

        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            if (_stopped)
            {
                cts.Dispose();
                if (ownsClient) client.Dispose();
                return;
            }

            _client = client;
            _ownsClient = ownsClient;
            _setupCts = cts;
            _setupTask = Task.Run(() => RunRouterSetupAsync(client, leaseSeconds, cts.Token));
        }
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref _stopScheduled, 1) != 0)
            return;

        CancellationTokenSource? cts;
        Task? setupTask;
        UpnpMapLease? lease;
        DiscoveryBeacon? beacon;
        UpnpGatewayClient? client;
        bool ownsClient;

        lock (_gate)
        {
            _stopped = true;
            cts = _setupCts;
            _setupCts = null;
            setupTask = _setupTask;
            _setupTask = null;
            lease = _lease;
            _lease = null;
            beacon = _beacon;
            _beacon = null;
            client = _client;
            _client = null;
            ownsClient = _ownsClient;
            _ownsClient = false;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        // Deferred outside Update: beacon dispose and the router DELETE run on
        // a worker task so session shutdown never blocks the game-thread
        // snapshot iteration or transport teardown.
        _ = Task.Run(async () =>
        {
            if (setupTask != null)
            {
                try { await setupTask.ConfigureAwait(false); }
                catch { /* setup swallows its own errors */ }
            }

            if (lease != null)
            {
                try { await lease.StopAsync().ConfigureAwait(false); }
                catch { /* best-effort cleanup */ }
            }

            try { beacon?.Dispose(); }
            catch { /* best-effort cleanup */ }

            try
            {
                if (ownsClient)
                    client?.Dispose();
            }
            catch { /* best-effort cleanup */ }

            cts?.Dispose();
        });
    }

    private async Task RunRouterSetupAsync(UpnpGatewayClient client, int leaseSeconds, CancellationToken cancellationToken)
    {
        try
        {
            var gateways = await client.Discover(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return;

            if (gateways == null || gateways.Count == 0)
            {
                SetBlocked();
                return;
            }

            var externalIp = await client.GetExternalIPAddress(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
                return;

            externalIp = externalIp?.Trim();
            if (!string.IsNullOrWhiteSpace(externalIp) && IsCarrierGradeNat(externalIp))
            {
                SetIspPreventsHosting();
                return;
            }

            var lease = new UpnpMapLease(client, Port, leaseSeconds);
            bool discardLease;
            lock (_gate)
            {
                discardLease = _stopped;
                if (!discardLease)
                {
                    _lease = lease;
                    lease.RenewalFailed += OnRenewalFailed;
                    lease.RenewalRecovered += OnRenewalRecovered;
                }
            }

            if (discardLease)
                return;

            bool mapped;
            try
            {
                mapped = await lease.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await lease.StopAsync().ConfigureAwait(false);
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                await lease.StopAsync().ConfigureAwait(false);
                return;
            }

            if (!mapped)
            {
                ClearLease(lease);
                SetBlocked();
                return;
            }

            if (string.IsNullOrWhiteSpace(externalIp) || !IPAddress.TryParse(externalIp, out _))
            {
                // The mapping exists but there is no verifiable public endpoint
                // to put in a room code: close the port again and report honestly.
                await lease.StopAsync().ConfigureAwait(false);
                ClearLease(lease);
                SetIspPreventsHosting();
                return;
            }

            lock (_gate)
                _lastExternalIp = externalIp;

            SetState(
                HostingReachability.Routable,
                "Hosting — share the room code",
                externalIp);
        }
        catch (OperationCanceledException)
        {
            // Caller cancellation: shutdown/leave path; cleanup is handled there.
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                Log.Warning($"[Hosting] Automatic router setup failed: {exception.Message}");
                SetBlocked();
            }
        }
    }

    private void OnRenewalFailed()
    {
        // Downgrade status without dropping the session; the lease keeps retrying.
        SetBlocked(clearExternal: true);
    }

    private void OnRenewalRecovered()
    {
        string? externalIp;
        lock (_gate)
            externalIp = _lastExternalIp;

        if (!string.IsNullOrWhiteSpace(externalIp))
        {
            SetState(
                HostingReachability.Routable,
                "Hosting — share the room code",
                externalIp);
        }
    }

    private void SetBlocked(bool clearExternal = false)
    {
        lock (_gate)
        {
            string message = $"Your router blocked automatic hosting — forward UDP {Port} once, or play on LAN";
            SetStateLocked(HostingReachability.RouterBlocked, message, clearExternal ? null : _externalAddress);
        }
        RaiseChanged();
    }

    private void SetIspPreventsHosting()
    {
        lock (_gate)
            SetStateLocked(HostingReachability.IspBlocksHosting, "Your ISP prevents direct hosting", null);
        RaiseChanged();
    }

    private void SetState(HostingReachability reachability, string message, string? externalAddress)
    {
        lock (_gate)
            SetStateLocked(reachability, message, externalAddress);
        RaiseChanged();
    }

    private void SetStateLocked(HostingReachability reachability, string message, string? externalAddress)
    {
        _reachability = reachability;
        _statusMessage = message;
        _externalAddress = externalAddress;
    }

    private void ClearLease(UpnpMapLease lease)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_lease, lease))
                _lease = null;
        }
    }

    private void RaiseChanged()
    {
        try
        {
            StatusChanged?.Invoke(this);
        }
        catch (Exception exception)
        {
            Log.Warning($"[Hosting] StatusChanged handler failed: {exception.Message}");
        }
    }
}
