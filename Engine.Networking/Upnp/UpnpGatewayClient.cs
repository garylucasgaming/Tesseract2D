using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Engine.Networking.Upnp;

/// <summary>
/// One port-mapping entry reported by <c>GetGenericPortMappingEntry</c>.
/// </summary>
public sealed record UpnpPortMappingInfo(
    int ExternalPort,
    string Protocol,
    int InternalPort,
    string InternalClient,
    bool Enabled,
    string Description,
    int LeaseDurationSeconds,
    string RemoteHost)
{
    internal static UpnpPortMappingInfo? FromSoap(IReadOnlyDictionary<string, string> values)
    {
        if (!values.TryGetValue("NewExternalPort", out var externalText)
            || !int.TryParse(externalText, out var externalPort))
            return null;

        var protocol = Get(values, "NewProtocol");
        if (string.IsNullOrEmpty(protocol)) return null;

        _ = int.TryParse(Get(values, "NewInternalPort"), out var internalPort);
        _ = int.TryParse(Get(values, "NewLeaseDuration"), out var leaseSeconds);
        var enabledText = Get(values, "NewEnabled");
        var enabled = enabledText == "1"
            || enabledText.Equals("true", StringComparison.OrdinalIgnoreCase)
            || enabledText.Equals("yes", StringComparison.OrdinalIgnoreCase);

        return new UpnpPortMappingInfo(
            externalPort,
            protocol,
            internalPort,
            Get(values, "NewInternalClient"),
            enabled,
            Get(values, "NewPortMappingDescription"),
            leaseSeconds,
            Get(values, "NewRemoteHost"));
    }

    private static string Get(IReadOnlyDictionary<string, string> values, string key)
        => values.TryGetValue(key, out var value) ? value : string.Empty;
}

/// <summary>
/// Opportunistic UPnP/IGD client for the engine's host port mapping: discovers
/// gateways via SSDP (short timeout), queries the router's external IP, adds a
/// bounded UDP mapping for the game port and deletes it on shutdown. Only the
/// requested port is ever touched; failures return false/null with details in
/// <see cref="LastError"/> instead of throwing (caller cancellation still
/// propagates).
/// </summary>
public sealed class UpnpGatewayClient : IDisposable
{
    public const string DefaultMappingDescription = "Tesseract2D";

    /// <summary>Per-SOAP-request timeout.</summary>
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Upper bound on entries scanned by <see cref="TryGetMappingInfo"/>.</summary>
    public const int MaxPortMappingScanEntries = 512;

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SsdpDiscovery _discovery;
    private readonly TimeSpan _requestTimeout;
    private readonly List<UpnpGateway> _gateways = new();
    private UpnpGateway? _activeGateway;
    private bool _discoverAttempted;
    private bool _disposed;

    /// <summary>
    /// Creates a client. When <paramref name="discovery"/> is null, a default
    /// SSDP discovery (using <paramref name="httpClient"/> when supplied) is used.
    /// </summary>
    public UpnpGatewayClient(
        SsdpDiscovery? discovery = null,
        HttpClient? httpClient = null,
        TimeSpan? requestTimeout = null)
    {
        _httpClient = httpClient ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _ownsHttpClient = httpClient is null;
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
        if (_requestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), "Request timeout must be positive.");
        _discovery = discovery ?? new SsdpDiscovery(httpClient: httpClient);
    }

    /// <summary>Gateways found by the last successful discovery, in preference order.</summary>
    public IReadOnlyList<UpnpGateway> Gateways => _gateways;

    /// <summary>Gateway currently used for SOAP calls, or null before discovery succeeds.</summary>
    public UpnpGateway? ActiveGateway => _activeGateway;

    /// <summary>Error from the most recent failed operation, when any.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>
    /// Runs SSDP discovery (at most the discovery timeout, default 2 s) and
    /// resolves the WAN connection control URLs. Returns an empty list if no
    /// gateway answers.
    /// </summary>
    public async Task<IReadOnlyList<UpnpGateway>> Discover(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        LastError = null;
        var found = await _discovery.DiscoverAsync(cancellationToken).ConfigureAwait(false);
        _discoverAttempted = true;
        _gateways.Clear();
        _gateways.AddRange(found);
        _activeGateway = _gateways.FirstOrDefault();
        return found;
    }

    /// <summary>
    /// Queries the router's external IP address. Returns null on failure; the
    /// exception is stored in <see cref="LastError"/>.
    /// </summary>
    public async Task<string?> GetExternalIPAddress(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        LastError = null;
        var result = await TryInvokeAsync(
            "GetExternalIPAddress",
            gateway => IgSoap.BuildGetExternalIPAddress(gateway.ServiceType),
            cancellationToken).ConfigureAwait(false);

        if (result.Gateway != null
            && result.Values != null
            && result.Values.TryGetValue("NewExternalIPAddress", out var ip)
            && !string.IsNullOrWhiteSpace(ip))
        {
            return ip.Trim();
        }

        LastError = result.Error;
        return null;
    }

    /// <summary>
    /// Adds (or refreshes) a UDP port mapping on the router for
    /// <paramref name="port"/> with a positive lease of
    /// <paramref name="leaseSeconds"/>. Internal port and client are filled in
    /// automatically (the local address facing the gateway).
    /// </summary>
    public async Task<bool> AddUdpMapping(int port, int leaseSeconds, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidatePort(port);
        if (leaseSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseSeconds),
                leaseSeconds,
                "Lease seconds must be positive so mappings always expire.");
        }

        LastError = null;
        var result = await TryInvokeAsync(
            "AddPortMapping",
            gateway =>
            {
                var localIp = ResolveLocalIPv4(gateway.DescriptionUri);
                return IgSoap.BuildAddPortMapping(
                    gateway.ServiceType,
                    port,
                    "UDP",
                    port,
                    localIp,
                    DefaultMappingDescription,
                    leaseSeconds);
            },
            cancellationToken).ConfigureAwait(false);

        if (result.Gateway != null && result.Values != null)
            return true;

        LastError = result.Error;
        return false;
    }

    /// <summary>
    /// Deletes the UDP mapping for <paramref name="port"/>. Succeeds when the
    /// mapping was removed or the router reports that it does not exist (714),
    /// making cleanup safely idempotent.
    /// </summary>
    public async Task<bool> DeleteUdpMapping(int port, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidatePort(port);
        LastError = null;
        var result = await TryInvokeAsync(
            "DeletePortMapping",
            gateway => IgSoap.BuildDeletePortMapping(gateway.ServiceType, port, "UDP"),
            cancellationToken).ConfigureAwait(false);

        if (result.Gateway != null && result.Values != null)
            return true;
        if (result.Error is UpnpSoapException { ErrorCode: 714 })
            return true;

        LastError = result.Error;
        return false;
    }

    /// <summary>
    /// Scans the router's generic port mapping table and returns the UDP entry
    /// for <paramref name="port"/>, or null if absent/unavailable. Entries for
    /// other ports are never returned or modified.
    /// </summary>
    public async Task<UpnpPortMappingInfo?> TryGetMappingInfo(int port, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidatePort(port);
        LastError = null;

        if (!await EnsureGatewayAsync(cancellationToken).ConfigureAwait(false))
            return null;

        for (var index = 0; index < MaxPortMappingScanEntries; index++)
        {
            var result = await TryInvokeAsync(
                "GetGenericPortMappingEntry",
                gateway => IgSoap.BuildGetGenericPortMappingEntry(gateway.ServiceType, index),
                cancellationToken).ConfigureAwait(false);

            if (result.Gateway == null || result.Values == null)
            {
                // 714 (NoSuchEntryInArray) marks the end of the table.
                if (result.Error is not UpnpSoapException { ErrorCode: 714 })
                    LastError = result.Error;
                break;
            }

            var info = UpnpPortMappingInfo.FromSoap(result.Values);
            if (info != null
                && info.ExternalPort == port
                && info.Protocol.Equals("UDP", StringComparison.OrdinalIgnoreCase))
            {
                return info;
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _httpClient.Dispose();
    }

    private async Task<bool> EnsureGatewayAsync(CancellationToken cancellationToken)
    {
        if (_activeGateway != null) return true;
        if (!_discoverAttempted)
            await Discover(cancellationToken).ConfigureAwait(false);
        return _activeGateway != null;
    }

    private async Task<(UpnpGateway? Gateway, IReadOnlyDictionary<string, string>? Values, Exception? Error)> TryInvokeAsync(
        string actionName,
        Func<UpnpGateway, string> buildEnvelope,
        CancellationToken cancellationToken)
    {
        if (!await EnsureGatewayAsync(cancellationToken).ConfigureAwait(false))
            return (null, null, LastError);

        var candidates = new List<UpnpGateway>(_gateways.Count + 1);
        if (_activeGateway != null) candidates.Add(_activeGateway);
        foreach (var gateway in _gateways)
        {
            if (!ReferenceEquals(gateway, _activeGateway))
                candidates.Add(gateway);
        }

        Exception? lastError = null;
        foreach (var gateway in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_requestTimeout);
            try
            {
                var envelope = buildEnvelope(gateway);
                var values = await IgSoap
                    .InvokeAsync(
                        _httpClient,
                        gateway.ControlUri,
                        gateway.ServiceType,
                        actionName,
                        envelope,
                        timeoutCts.Token)
                    .ConfigureAwait(false);
                _activeGateway = gateway;
                return (gateway, values, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                lastError = new TimeoutException(
                    $"UPnP {actionName} timed out after {_requestTimeout.TotalSeconds:0.#} s.", ex);
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        return (null, null, lastError);
    }

    private static void ValidatePort(int port)
    {
        if (port < 1 || port > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");
    }

    private static string ResolveLocalIPv4(Uri gatewayUri)
    {
        IPAddress? target = null;
        if (IPAddress.TryParse(gatewayUri.Host, out var parsed))
        {
            if (parsed.AddressFamily == AddressFamily.InterNetwork)
                target = parsed;
        }
        else
        {
            try
            {
                target = Dns.GetHostAddresses(gatewayUri.Host)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            }
            catch (SocketException)
            {
            }
        }

        if (target != null)
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                // Connect on a UDP socket selects the outbound interface without sending packets.
                socket.Connect(target, 1900);
                if (socket.LocalEndPoint is IPEndPoint local
                    && local.Address.AddressFamily == AddressFamily.InterNetwork)
                {
                    return local.Address.ToString();
                }
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork
                        && !IPAddress.IsLoopback(unicast.Address))
                        return unicast.Address.ToString();
                }
            }
        }
        catch (NetworkInformationException)
        {
        }

        return IPAddress.Loopback.ToString();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UpnpGatewayClient));
    }
}
