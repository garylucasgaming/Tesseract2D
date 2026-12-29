using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Engine.Networking.Upnp;

/// <summary>
/// A discovered IGD WAN connection service endpoint. One gateway description can
/// expose more than one WAN service (for example both WANIPConnection and
/// WANPPPConnection); each service is represented separately so callers can try
/// them in order.
/// </summary>
public sealed record UpnpGateway(
    string Location,
    Uri DescriptionUri,
    Uri ControlUri,
    string ServiceType,
    string? FriendlyName,
    string? Udn);

/// <summary>
/// SSDP M-SEARCH discovery for IGD root devices
/// (<c>urn:schemas-upnp-org:device:InternetGatewayDevice</c>) over
/// <see cref="UdpClient"/> (default multicast 239.255.255.250:1900), followed by
/// fetching the device description XML to resolve the WANIPConnection /
/// WANPPPConnection control URL. Async and cancellable; the default timeout is
/// 2 seconds and the call returns an empty list rather than throwing when no
/// gateway answers.
/// </summary>
public sealed class SsdpDiscovery
{
    public const string SearchTarget = "urn:schemas-upnp-org:device:InternetGatewayDevice";
    public const string DefaultMulticastAddress = "239.255.255.250";
    public const int DefaultMulticastPort = 1900;

    /// <summary>Default overall discovery budget (SSDP search + description fetch).</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    private static readonly HttpClient SharedHttpClient = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    private readonly TimeSpan _timeout;
    private readonly IPEndPoint _mSearchTarget;
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Creates a discovery client.
    /// </summary>
    /// <param name="timeout">Overall discovery timeout (default 2 s).</param>
    /// <param name="mSearchTarget">
    /// Destination for the M-SEARCH datagram. Defaults to the SSDP multicast
    /// endpoint 239.255.255.250:1900; tests point this at a loopback responder.
    /// </param>
    /// <param name="httpClient">HTTP client used to fetch device descriptions.</param>
    public SsdpDiscovery(
        TimeSpan? timeout = null,
        IPEndPoint? mSearchTarget = null,
        HttpClient? httpClient = null)
    {
        _timeout = timeout ?? DefaultTimeout;
        if (_timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "Discovery timeout must be positive.");
        _mSearchTarget = mSearchTarget ?? new IPEndPoint(IPAddress.Parse(DefaultMulticastAddress), DefaultMulticastPort);
        _httpClient = httpClient ?? SharedHttpClient;
    }

    /// <summary>Overall discovery timeout.</summary>
    public TimeSpan Timeout => _timeout;

    /// <summary>
    /// Sends an SSDP M-SEARCH and returns the WAN services resolved from the
    /// first gateway description that answers. Never throws for timeout, socket
    /// errors or malformed descriptions; only caller cancellation propagates as
    /// <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<IReadOnlyList<UpnpGateway>> DiscoverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        var token = timeoutCts.Token;

        var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gateways = new List<UpnpGateway>();

        UdpClient? udp = null;
        try
        {
            udp = new UdpClient(AddressFamily.InterNetwork);
            var request = Encoding.ASCII.GetBytes(BuildMSearchRequest());
            await udp.SendAsync(request.AsMemory(), _mSearchTarget, token).ConfigureAwait(false);

            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult result;
                try
                {
                    result = await udp.ReceiveAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (cancellationToken.IsCancellationRequested)
                        throw;
                    break;
                }
                catch (SocketException)
                {
                    break;
                }

                var location = ParseLocation(Encoding.ASCII.GetString(result.Buffer));
                if (location == null || !locations.Add(location))
                    continue;

                List<UpnpGateway> fetched;
                try
                {
                    fetched = await FetchGatewaysAsync(location, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                if (fetched.Count > 0)
                {
                    gateways.AddRange(fetched);
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Overall timeout reached: return whatever was resolved.
        }
        catch (SocketException)
        {
            // Network unavailable / multicast unsupported: opportunistic empty result.
        }
        finally
        {
            udp?.Dispose();
        }

        return gateways;
    }

    private string BuildMSearchRequest()
    {
        var host = _mSearchTarget.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{_mSearchTarget.Address}]:{_mSearchTarget.Port}"
            : $"{_mSearchTarget.Address}:{_mSearchTarget.Port}";
        return "M-SEARCH * HTTP/1.1\r\n" +
               $"HOST: {host}\r\n" +
               "MAN: \"ssdp:discover\"\r\n" +
               "MX: 1\r\n" +
               $"ST: {SearchTarget}\r\n" +
               "\r\n";
    }

    private static string? ParseLocation(string response)
    {
        if (string.IsNullOrEmpty(response)) return null;
        var lines = response.Split('\n');
        if (lines.Length == 0 || !lines[0].Trim().EndsWith("200 OK", StringComparison.OrdinalIgnoreCase))
            return null;

        string? location = null;
        string? st = null;
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("LOCATION", StringComparison.OrdinalIgnoreCase))
                location = value;
            else if (name.Equals("ST", StringComparison.OrdinalIgnoreCase))
                st = value;
        }

        if (string.IsNullOrEmpty(location)) return null;
        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (!string.IsNullOrEmpty(st)
            && !st.Contains("InternetGatewayDevice", StringComparison.OrdinalIgnoreCase)
            && !st.Equals("upnp:rootdevice", StringComparison.OrdinalIgnoreCase)
            && !st.Equals("ssdp:all", StringComparison.OrdinalIgnoreCase))
            return null;
        return uri.AbsoluteUri;
    }

    private async Task<List<UpnpGateway>> FetchGatewaysAsync(string location, CancellationToken cancellationToken)
    {
        var result = new List<UpnpGateway>();
        if (!Uri.TryCreate(location, UriKind.Absolute, out var locationUri)) return result;

        string xml;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, locationUri);
            request.Headers.TryAddWithoutValidation("User-Agent", "Tesseract2D/1.0 UPnP/1.1");
            using var response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            xml = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return result;
        }
        catch (OperationCanceledException)
        {
            return result;
        }

        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (XmlException)
        {
            return result;
        }

        return ParseGateways(location, locationUri, document);
    }

    private static List<UpnpGateway> ParseGateways(string location, Uri locationUri, XDocument document)
    {
        var baseUri = locationUri;
        var urlBase = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value?.Trim();
        if (!string.IsNullOrEmpty(urlBase) && Uri.TryCreate(urlBase, UriKind.Absolute, out var parsedBase))
            baseUri = parsedBase;

        var friendlyName = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value?.Trim();
        var udn = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "UDN")?.Value?.Trim();

        var candidates = new List<(int Priority, int Order, UpnpGateway Gateway)>();
        var order = 0;
        foreach (var service in document.Descendants().Where(e => e.Name.LocalName == "service"))
        {
            var serviceType = service.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value?.Trim();
            var controlUrl = service.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value?.Trim();
            if (string.IsNullOrEmpty(serviceType) || string.IsNullOrEmpty(controlUrl))
                continue;
            if (!IgSoap.IsWanConnectionService(serviceType))
                continue;
            if (!Uri.TryCreate(baseUri, controlUrl, out var controlUri))
                continue;
            if (controlUri.Scheme != Uri.UriSchemeHttp && controlUri.Scheme != Uri.UriSchemeHttps)
                continue;

            var priority = serviceType!.StartsWith(IgSoap.WanIpConnectionServicePrefix, StringComparison.OrdinalIgnoreCase)
                ? 0
                : 1;
            candidates.Add((priority, order++, new UpnpGateway(
                location,
                locationUri,
                controlUri,
                serviceType,
                string.IsNullOrEmpty(friendlyName) ? null : friendlyName,
                string.IsNullOrEmpty(udn) ? null : udn)));
        }

        return candidates
            .OrderBy(c => c.Priority)
            .ThenBy(c => c.Order)
            .Select(c => c.Gateway)
            .ToList();
    }
}
