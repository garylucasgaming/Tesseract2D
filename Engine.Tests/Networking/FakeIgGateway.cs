using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Engine.Networking.Upnp;

namespace Engine.Tests.Networking;

/// <summary>Mapping stored by the fake IGD.</summary>
public sealed record FakeIgMapping(
    int ExternalPort,
    string Protocol,
    int InternalPort,
    string InternalClient,
    bool Enabled,
    string Description,
    int LeaseSeconds,
    string RemoteHost);

/// <summary>
/// Loopback fake IGD used by the UPnP tests: a raw <see cref="TcpListener"/>
/// serves a device description XML and a minimal SOAP control endpoint, and a
/// <see cref="UdpClient"/> answers SSDP M-SEARCH datagrams on loopback. No
/// external network access, no admin URL ACLs, and every socket is torn down on
/// dispose.
/// </summary>
public sealed class FakeIgGateway : IDisposable
{
    private readonly TcpListener _httpListener;
    private readonly UdpClient _ssdpSocket;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _httpLoop;
    private readonly Task _ssdpLoop;
    private readonly object _sync = new();
    private readonly List<FakeIgMapping> _mappings = new();
    private int _disposed;

    private int _descriptionRequestCount;
    private int _ssdpRequestCount;
    private int _controlRequestCount;
    private int _addRequestCount;
    private int _deleteRequestCount;
    private int _getExternalIpRequestCount;
    private int _getGenericRequestCount;
    private volatile bool _failAddMapping;
    private volatile string _externalIpAddress = "203.0.113.42";

    public FakeIgGateway(string wanServiceType = IgSoap.WanPppConnectionService)
    {
        WanServiceType = wanServiceType;

        _httpListener = new TcpListener(IPAddress.Loopback, 0);
        _httpListener.Start();
        HttpPort = ((IPEndPoint)_httpListener.LocalEndpoint).Port;

        _ssdpSocket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        SsdpPort = ((IPEndPoint)_ssdpSocket.Client.LocalEndPoint!).Port;

        DescriptionUri = new Uri($"http://127.0.0.1:{HttpPort}/description.xml");
        ControlUri = new Uri($"http://127.0.0.1:{HttpPort}/ctl/IPConn");

        _httpLoop = Task.Run(() => HttpLoopAsync(_cts.Token));
        _ssdpLoop = Task.Run(() => SsdpLoopAsync(_cts.Token));
    }

    public string WanServiceType { get; }
    public int HttpPort { get; }
    public int SsdpPort { get; }
    public IPEndPoint SsdpEndPoint => new(IPAddress.Loopback, SsdpPort);
    public Uri DescriptionUri { get; }
    public Uri ControlUri { get; }

    public int DescriptionRequestCount => Volatile.Read(ref _descriptionRequestCount);
    public int SsdpRequestCount => Volatile.Read(ref _ssdpRequestCount);
    public int ControlRequestCount => Volatile.Read(ref _controlRequestCount);
    public int AddRequestCount => Volatile.Read(ref _addRequestCount);
    public int DeleteRequestCount => Volatile.Read(ref _deleteRequestCount);
    public int GetExternalIpRequestCount => Volatile.Read(ref _getExternalIpRequestCount);
    public int GetGenericRequestCount => Volatile.Read(ref _getGenericRequestCount);

    public string ExternalIpAddress
    {
        get => _externalIpAddress;
        set => _externalIpAddress = value;
    }

    /// <summary>When set, AddPortMapping returns UPnP fault 718.</summary>
    public bool FailAddMapping
    {
        get => _failAddMapping;
        set => _failAddMapping = value;
    }

    /// <summary>Adds a mapping directly (as if another app created it).</summary>
    public void SeedMapping(
        int externalPort,
        string protocol = "UDP",
        int internalPort = 0,
        string internalClient = "127.0.0.1",
        string description = "seed",
        int leaseSeconds = 3600)
    {
        if (internalPort == 0) internalPort = externalPort;
        lock (_sync)
        {
            _mappings.RemoveAll(m => m.ExternalPort == externalPort
                && m.Protocol.Equals(protocol, StringComparison.OrdinalIgnoreCase));
            _mappings.Add(new FakeIgMapping(
                externalPort,
                protocol.ToUpperInvariant(),
                internalPort,
                internalClient,
                true,
                description,
                leaseSeconds,
                string.Empty));
        }
    }

    public bool HasMapping(int externalPort, string protocol = "UDP")
    {
        lock (_sync)
        {
            return _mappings.Any(m => m.ExternalPort == externalPort
                && m.Protocol.Equals(protocol, StringComparison.OrdinalIgnoreCase));
        }
    }

    public FakeIgMapping? GetMapping(int externalPort, string protocol = "UDP")
    {
        lock (_sync)
        {
            return _mappings.FirstOrDefault(m => m.ExternalPort == externalPort
                && m.Protocol.Equals(protocol, StringComparison.OrdinalIgnoreCase));
        }
    }

    public IReadOnlyList<FakeIgMapping> SnapshotMappings()
    {
        lock (_sync)
        {
            return _mappings.ToArray();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { _cts.Cancel(); } catch { }
        try { _httpListener.Stop(); } catch { }
        try { _httpListener.Server.Dispose(); } catch { }
        try { _ssdpSocket.Dispose(); } catch { }
        try { Task.WaitAll(new[] { _httpLoop, _ssdpLoop }, TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }

    private async Task HttpLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _httpListener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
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
                if (cancellationToken.IsCancellationRequested) break;
                continue;
            }

            _ = Task.Run(() => HandleHttpConnectionAsync(client, cancellationToken));
        }
    }

    private async Task HandleHttpConnectionAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                var request = await ReadHttpRequestAsync(stream, cancellationToken).ConfigureAwait(false);
                if (request == null) return;
                var path = request.Path.Split('?')[0];

                if (request.Method == "GET" && path.Equals("/description.xml", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _descriptionRequestCount);
                    await WriteResponseAsync(
                        stream,
                        200,
                        "OK",
                        "text/xml; charset=\"utf-8\"",
                        BuildDescriptionXml(),
                        cancellationToken).ConfigureAwait(false);
                }
                else if (request.Method == "POST" && path.Equals("/ctl/IPConn", StringComparison.OrdinalIgnoreCase))
                {
                    Interlocked.Increment(ref _controlRequestCount);
                    await HandleSoapAsync(stream, request, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await WriteResponseAsync(
                        stream,
                        404,
                        "Not Found",
                        "text/plain; charset=utf-8",
                        "not found",
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SocketException)
        {
        }
        catch (IOException)
        {
        }
    }

    private async Task HandleSoapAsync(NetworkStream stream, FakeHttpRequest request, CancellationToken cancellationToken)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(request.Body);
        }
        catch (Exception)
        {
            await WriteSoapFaultAsync(stream, 401, "Invalid Action", cancellationToken).ConfigureAwait(false);
            return;
        }

        var body = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Body");
        var actionElement = body?.Elements().FirstOrDefault();
        if (actionElement == null)
        {
            await WriteSoapFaultAsync(stream, 401, "Invalid Action", cancellationToken).ConfigureAwait(false);
            return;
        }

        var actionName = actionElement.Name.LocalName;
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in actionElement.Elements())
            args[element.Name.LocalName] = element.Value.Trim();

        if (!request.Headers.TryGetValue("SOAPAction", out var soapAction)
            || !soapAction.Contains("#" + actionName, StringComparison.Ordinal))
        {
            await WriteSoapFaultAsync(stream, 401, "Invalid Action", cancellationToken).ConfigureAwait(false);
            return;
        }

        string responseXml;
        var isFault = false;
        lock (_sync)
        {
            switch (actionName)
            {
                case "GetExternalIPAddress":
                    Interlocked.Increment(ref _getExternalIpRequestCount);
                    responseXml = BuildActionResponse(
                        actionName,
                        $"      <NewExternalIPAddress>{SecurityElement.Escape(ExternalIpAddress)}</NewExternalIPAddress>");
                    break;

                case "AddPortMapping":
                    Interlocked.Increment(ref _addRequestCount);
                    if (FailAddMapping)
                    {
                        responseXml = BuildFaultEnvelope(718, "ConflictInMappingEntry");
                        isFault = true;
                        break;
                    }
                    if (!args.TryGetValue("NewExternalPort", out var externalText)
                        || !int.TryParse(externalText, out var externalPort)
                        || !args.TryGetValue("NewInternalPort", out var internalText)
                        || !int.TryParse(internalText, out var internalPort)
                        || !args.TryGetValue("NewProtocol", out var protocol)
                        || string.IsNullOrEmpty(protocol)
                        || !args.TryGetValue("NewInternalClient", out var internalClient)
                        || string.IsNullOrEmpty(internalClient))
                    {
                        responseXml = BuildFaultEnvelope(402, "Invalid Args");
                        isFault = true;
                        break;
                    }
                    var enabled = !args.TryGetValue("NewEnabled", out var enabledText)
                        || enabledText == "1"
                        || enabledText.Equals("true", StringComparison.OrdinalIgnoreCase);
                    var description = args.TryGetValue("NewPortMappingDescription", out var desc) ? desc : string.Empty;
                    var leaseText = args.TryGetValue("NewLeaseDuration", out var lt) ? lt : "0";
                    _ = int.TryParse(leaseText, out var leaseSeconds);
                    var remoteHost = args.TryGetValue("NewRemoteHost", out var rh) ? rh : string.Empty;
                    var normalizedProtocol = protocol.ToUpperInvariant();
                    _mappings.RemoveAll(m => m.ExternalPort == externalPort
                        && m.Protocol.Equals(normalizedProtocol, StringComparison.OrdinalIgnoreCase));
                    _mappings.Add(new FakeIgMapping(
                        externalPort,
                        normalizedProtocol,
                        internalPort,
                        internalClient,
                        enabled,
                        description,
                        leaseSeconds,
                        remoteHost));
                    responseXml = BuildActionResponse(actionName);
                    break;

                case "DeletePortMapping":
                    Interlocked.Increment(ref _deleteRequestCount);
                    if (!args.TryGetValue("NewExternalPort", out var deleteExternalText)
                        || !int.TryParse(deleteExternalText, out var deleteExternalPort)
                        || !args.TryGetValue("NewProtocol", out var deleteProtocol)
                        || string.IsNullOrEmpty(deleteProtocol))
                    {
                        responseXml = BuildFaultEnvelope(402, "Invalid Args");
                        isFault = true;
                        break;
                    }
                    var removed = _mappings.RemoveAll(m => m.ExternalPort == deleteExternalPort
                        && m.Protocol.Equals(deleteProtocol, StringComparison.OrdinalIgnoreCase));
                    if (removed == 0)
                    {
                        responseXml = BuildFaultEnvelope(714, "NoSuchEntryInArray");
                        isFault = true;
                        break;
                    }
                    responseXml = BuildActionResponse(actionName);
                    break;

                case "GetGenericPortMappingEntry":
                    Interlocked.Increment(ref _getGenericRequestCount);
                    if (!args.TryGetValue("NewPortMappingIndex", out var indexText)
                        || !int.TryParse(indexText, out var index)
                        || index < 0
                        || index >= _mappings.Count)
                    {
                        responseXml = BuildFaultEnvelope(714, "NoSuchEntryInArray");
                        isFault = true;
                        break;
                    }
                    var mapping = _mappings[index];
                    responseXml = BuildActionResponse(
                        actionName,
                        $"      <NewInternalPort>{mapping.InternalPort}</NewInternalPort>\n" +
                        $"      <NewInternalClient>{SecurityElement.Escape(mapping.InternalClient)}</NewInternalClient>\n" +
                        $"      <NewExternalPort>{mapping.ExternalPort}</NewExternalPort>\n" +
                        $"      <NewProtocol>{SecurityElement.Escape(mapping.Protocol)}</NewProtocol>\n" +
                        $"      <NewRemoteHost>{SecurityElement.Escape(mapping.RemoteHost)}</NewRemoteHost>\n" +
                        $"      <NewEnabled>{(mapping.Enabled ? "1" : "0")}</NewEnabled>\n" +
                        $"      <NewPortMappingDescription>{SecurityElement.Escape(mapping.Description)}</NewPortMappingDescription>\n" +
                        $"      <NewLeaseDuration>{mapping.LeaseSeconds}</NewLeaseDuration>");
                    break;

                default:
                    responseXml = BuildFaultEnvelope(401, "Invalid Action");
                    isFault = true;
                    break;
            }
        }

        if (isFault)
        {
            await WriteResponseAsync(
                stream,
                500,
                "Internal Server Error",
                "text/xml; charset=\"utf-8\"",
                responseXml,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteResponseAsync(
                stream,
                200,
                "OK",
                "text/xml; charset=\"utf-8\"",
                responseXml,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SsdpLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _ssdpSocket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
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
                if (cancellationToken.IsCancellationRequested) break;
                continue;
            }

            string text;
            try
            {
                text = Encoding.ASCII.GetString(result.Buffer);
            }
            catch (Exception)
            {
                continue;
            }

            if (!text.StartsWith("M-SEARCH", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!text.Contains(SsdpDiscovery.SearchTarget, StringComparison.OrdinalIgnoreCase))
                continue;

            Interlocked.Increment(ref _ssdpRequestCount);
            var response =
                "HTTP/1.1 200 OK\r\n" +
                "CACHE-CONTROL: max-age=120\r\n" +
                "EXT:\r\n" +
                "SERVER: FakeIGD/1.0 UPnP/1.1 Tesseract2DTest/1.0\r\n" +
                $"ST: {SsdpDiscovery.SearchTarget}:1\r\n" +
                $"USN: uuid:fake-igd-0001::{SsdpDiscovery.SearchTarget}:1\r\n" +
                $"LOCATION: {DescriptionUri.AbsoluteUri}\r\n" +
                "\r\n";
            var bytes = Encoding.ASCII.GetBytes(response);
            try
            {
                await _ssdpSocket
                    .SendAsync(bytes.AsMemory(), result.RemoteEndPoint, cancellationToken)
                    .ConfigureAwait(false);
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
            }
        }
    }

    private string BuildDescriptionXml()
    {
        return $"""
<?xml version="1.0" encoding="utf-8"?>
<root xmlns="urn:schemas-upnp-org:device-1-0">
  <specVersion><major>1</major><minor>0</minor></specVersion>
  <URLBase>http://127.0.0.1:{HttpPort}/</URLBase>
  <device>
    <deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType>
    <friendlyName>Fake IGD</friendlyName>
    <manufacturer>Fake</manufacturer>
    <modelName>FakeIgGateway</modelName>
    <UDN>uuid:fake-igd-0001</UDN>
    <deviceList>
      <device>
        <deviceType>urn:schemas-upnp-org:device:WANDevice:1</deviceType>
        <deviceList>
          <device>
            <deviceType>urn:schemas-upnp-org:device:WANConnectionDevice:1</deviceType>
            <serviceList>
              <service>
                <serviceType>urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1</serviceType>
                <serviceId>urn:upnp-org:serviceId:WANCommonIFC1</serviceId>
                <controlURL>/ctl/CmnIfCfg</controlURL>
                <eventSubURL>/evt/CmnIfCfg</eventSubURL>
                <SCPDURL>/scpd.xml</SCPDURL>
              </service>
              <service>
                <serviceType>{WanServiceType}</serviceType>
                <serviceId>urn:upnp-org:serviceId:WANConn1</serviceId>
                <controlURL>/ctl/IPConn</controlURL>
                <eventSubURL>/evt/IPConn</eventSubURL>
                <SCPDURL>/scpd.xml</SCPDURL>
              </service>
            </serviceList>
          </device>
        </deviceList>
      </device>
    </deviceList>
  </device>
</root>
""";
    }

    private string BuildActionResponse(string actionName, string? fields = null)
    {
        var fieldBlock = string.IsNullOrEmpty(fields) ? string.Empty : "\n" + fields + "\n    ";
        return $"""
<?xml version="1.0" encoding="utf-8"?>
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
  <s:Body>
    <u:{actionName}Response xmlns:u="{WanServiceType}">{fieldBlock}</u:{actionName}Response>
  </s:Body>
</s:Envelope>
""";
    }

    private static string BuildFaultEnvelope(int code, string description)
    {
        return $"""
<?xml version="1.0" encoding="utf-8"?>
<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/">
  <s:Body>
    <s:Fault>
      <faultcode>s:Client</faultcode>
      <faultstring>UPnPError</faultstring>
      <detail>
        <UPnPError xmlns="urn:schemas-upnp-org:control-1-0">
          <errorCode>{code}</errorCode>
          <errorDescription>{SecurityElement.Escape(description)}</errorDescription>
        </UPnPError>
      </detail>
    </s:Fault>
  </s:Body>
</s:Envelope>
""";
    }

    private async Task WriteSoapFaultAsync(
        NetworkStream stream,
        int code,
        string description,
        CancellationToken cancellationToken)
    {
        await WriteResponseAsync(
            stream,
            500,
            "Internal Server Error",
            "text/xml; charset=\"utf-8\"",
            BuildFaultEnvelope(code, description),
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int statusCode,
        string reason,
        string contentType,
        string body,
        CancellationToken cancellationToken)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {bodyBytes.Length}\r\n" +
            "Connection: close\r\n" +
            "\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bodyBytes.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<FakeHttpRequest?> ReadHttpRequestAsync(
        NetworkStream stream,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[8192];
        using var received = new MemoryStream();
        var headerEnd = -1;
        while (headerEnd < 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) return null;
            received.Write(buffer, 0, read);
            if (received.Length > 64 * 1024) return null;
            headerEnd = FindHeaderEnd(received.GetBuffer(), (int)received.Length);
        }

        var raw = received.ToArray();
        var headerText = Encoding.ASCII.GetString(raw, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 2) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Length == 0) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
        }

        var contentLength = 0;
        if (headers.TryGetValue("Content-Length", out var contentLengthText))
            _ = int.TryParse(contentLengthText, out contentLength);
        if (contentLength < 0) contentLength = 0;

        var bodyStart = headerEnd + 4;
        using var body = new MemoryStream();
        var already = raw.Length - bodyStart;
        if (already > 0 && contentLength > 0)
            body.Write(raw, bodyStart, Math.Min(already, contentLength));

        while (body.Length < contentLength)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) break;
            var remaining = contentLength - body.Length;
            body.Write(buffer, 0, (int)Math.Min(read, remaining));
        }

        return new FakeHttpRequest(
            requestLine[0],
            requestLine[1],
            headers,
            Encoding.UTF8.GetString(body.ToArray()));
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (var i = 0; i <= length - 4; i++)
        {
            if (buffer[i] == 13 && buffer[i + 1] == 10 && buffer[i + 2] == 13 && buffer[i + 3] == 10)
                return i;
        }
        return -1;
    }

    private sealed record FakeHttpRequest(
        string Method,
        string Path,
        Dictionary<string, string> Headers,
        string Body);
}
