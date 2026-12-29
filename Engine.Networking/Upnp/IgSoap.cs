using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Engine.Networking.Upnp;

/// <summary>
/// Error raised when an IGD SOAP action fails (UPnP fault or invalid/non-SOAP
/// response). <see cref="ErrorCode"/> is the UPnP <c>errorCode</c> when the
/// router returned a fault (for example 714 NoSuchEntryInArray,
/// 718 ConflictInMappingEntry, 725 OnlyPermanentLeasesSupported), or 0 when the
/// failure was transport/protocol level.
/// </summary>
public sealed class UpnpSoapException : Exception
{
    public UpnpSoapException(string message, int errorCode, string? errorDescription)
        : base(message)
    {
        ErrorCode = errorCode;
        ErrorDescription = errorDescription;
    }

    /// <summary>UPnP fault error code, or 0 for non-fault failures.</summary>
    public int ErrorCode { get; }

    /// <summary>UPnP fault description or HTTP reason phrase, when available.</summary>
    public string? ErrorDescription { get; }
}

/// <summary>
/// Minimal SOAP/UPnP envelope builder and parser for the IGD WAN connection
/// actions used by the engine: <c>AddPortMapping</c>, <c>DeletePortMapping</c>,
/// <c>GetExternalIPAddress</c> and <c>GetGenericPortMappingEntry</c>.
/// </summary>
public static class IgSoap
{
    /// <summary>Namespace prefix for WANIPConnection services (any version).</summary>
    public const string WanIpConnectionServicePrefix = "urn:schemas-upnp-org:service:WANIPConnection:";

    /// <summary>Namespace prefix for WANPPPConnection services (any version).</summary>
    public const string WanPppConnectionServicePrefix = "urn:schemas-upnp-org:service:WANPPPConnection:";

    /// <summary>WANIPConnection:1 service type.</summary>
    public const string WanIpConnectionService = WanIpConnectionServicePrefix + "1";

    /// <summary>WANPPPConnection:1 service type.</summary>
    public const string WanPppConnectionService = WanPppConnectionServicePrefix + "1";

    /// <summary>
    /// True when <paramref name="serviceType"/> is a WANIPConnection or
    /// WANPPPConnection service (any version).
    /// </summary>
    public static bool IsWanConnectionService(string? serviceType)
    {
        if (string.IsNullOrEmpty(serviceType)) return false;
        return serviceType.StartsWith(WanIpConnectionServicePrefix, StringComparison.OrdinalIgnoreCase)
            || serviceType.StartsWith(WanPppConnectionServicePrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Builds a SOAP envelope for one IGD action invocation.</summary>
    public static string BuildEnvelope(
        string serviceType,
        string actionName,
        IEnumerable<KeyValuePair<string, string>>? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(serviceType))
            throw new ArgumentException("Service type is required.", nameof(serviceType));
        if (string.IsNullOrWhiteSpace(actionName))
            throw new ArgumentException("Action name is required.", nameof(actionName));

        var sb = new StringBuilder(512);
        sb.Append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n");
        sb.Append("<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" ")
          .Append("s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">\r\n");
        sb.Append("  <s:Body>\r\n");
        sb.Append("    <u:").Append(actionName).Append(" xmlns:u=\"")
          .Append(SecurityElement.Escape(serviceType)).Append("\">\r\n");
        if (arguments != null)
        {
            foreach (var argument in arguments)
            {
                sb.Append("      <").Append(argument.Key).Append('>')
                  .Append(SecurityElement.Escape(argument.Value ?? string.Empty))
                  .Append("</").Append(argument.Key).Append(">\r\n");
            }
        }
        sb.Append("    </u:").Append(actionName).Append(">\r\n");
        sb.Append("  </s:Body>\r\n");
        sb.Append("</s:Envelope>");
        return sb.ToString();
    }

    /// <summary>Builds an <c>AddPortMapping</c> SOAP envelope.</summary>
    public static string BuildAddPortMapping(
        string serviceType,
        int externalPort,
        string protocol,
        int internalPort,
        string internalClient,
        string description,
        int leaseSeconds)
    {
        return BuildEnvelope(serviceType, "AddPortMapping", new[]
        {
            new KeyValuePair<string, string>("NewRemoteHost", string.Empty),
            new KeyValuePair<string, string>("NewExternalPort", externalPort.ToString()),
            new KeyValuePair<string, string>("NewProtocol", protocol),
            new KeyValuePair<string, string>("NewInternalPort", internalPort.ToString()),
            new KeyValuePair<string, string>("NewInternalClient", internalClient),
            new KeyValuePair<string, string>("NewEnabled", "1"),
            new KeyValuePair<string, string>("NewPortMappingDescription", description),
            new KeyValuePair<string, string>("NewLeaseDuration", leaseSeconds.ToString()),
        });
    }

    /// <summary>Builds a <c>DeletePortMapping</c> SOAP envelope.</summary>
    public static string BuildDeletePortMapping(
        string serviceType,
        int externalPort,
        string protocol,
        string remoteHost = "")
    {
        return BuildEnvelope(serviceType, "DeletePortMapping", new[]
        {
            new KeyValuePair<string, string>("NewRemoteHost", remoteHost),
            new KeyValuePair<string, string>("NewExternalPort", externalPort.ToString()),
            new KeyValuePair<string, string>("NewProtocol", protocol),
        });
    }

    /// <summary>Builds a <c>GetExternalIPAddress</c> SOAP envelope.</summary>
    public static string BuildGetExternalIPAddress(string serviceType)
    {
        return BuildEnvelope(serviceType, "GetExternalIPAddress");
    }

    /// <summary>Builds a <c>GetGenericPortMappingEntry</c> SOAP envelope.</summary>
    public static string BuildGetGenericPortMappingEntry(string serviceType, int portMappingIndex)
    {
        return BuildEnvelope(serviceType, "GetGenericPortMappingEntry", new[]
        {
            new KeyValuePair<string, string>("NewPortMappingIndex", portMappingIndex.ToString()),
        });
    }

    /// <summary>
    /// Sends a prepared SOAP envelope to <paramref name="controlUrl"/> and returns
    /// the response action's output arguments keyed by element local name.
    /// </summary>
    /// <exception cref="UpnpSoapException">
    /// The router returned a UPnP fault, a non-success HTTP status, or a
    /// non-SOAP response.
    /// </exception>
    public static async Task<IReadOnlyDictionary<string, string>> InvokeAsync(
        HttpClient client,
        Uri controlUrl,
        string serviceType,
        string actionName,
        string envelope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(controlUrl);
        if (string.IsNullOrWhiteSpace(serviceType))
            throw new ArgumentException("Service type is required.", nameof(serviceType));
        if (string.IsNullOrWhiteSpace(actionName))
            throw new ArgumentException("Action name is required.", nameof(actionName));

        using var request = new HttpRequestMessage(HttpMethod.Post, controlUrl);
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{serviceType}#{actionName}\"");
        request.Content = new StringContent(envelope, Encoding.UTF8, "text/xml");

        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlyDictionary<string, string> values;
        try
        {
            values = ParseResponse(body);
        }
        catch (UpnpSoapException ex) when (ex.ErrorCode == 0 && !response.IsSuccessStatusCode)
        {
            // Non-success status without a parseable UPnP fault: report the HTTP failure.
            throw new UpnpSoapException(
                $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase}) from {controlUrl}",
                0,
                response.ReasonPhrase);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new UpnpSoapException(
                $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase}) from {controlUrl}",
                0,
                response.ReasonPhrase);
        }

        return values;
    }

    /// <summary>
    /// Parses a SOAP response envelope. Returns the action output arguments keyed
    /// by local element name; throws <see cref="UpnpSoapException"/> on a SOAP
    /// fault (including the UPnP <c>errorCode</c>/<c>errorDescription</c>) or on
    /// malformed XML.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseResponse(string xml)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml ?? string.Empty);
        }
        catch (XmlException ex)
        {
            throw new UpnpSoapException("Invalid SOAP response XML.", 0, ex.Message);
        }

        var fault = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
        if (fault != null)
        {
            var codeText = fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "errorCode")?.Value?.Trim();
            var errorDescription = fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "errorDescription")?.Value?.Trim();
            var faultString = fault.Elements().FirstOrDefault(e => e.Name.LocalName == "faultstring")?.Value?.Trim();
            _ = int.TryParse(codeText, out var errorCode);
            var description = !string.IsNullOrEmpty(errorDescription)
                ? errorDescription
                : !string.IsNullOrEmpty(faultString) ? faultString : "UPnP error";
            throw new UpnpSoapException(
                $"UPnP action failed ({errorCode}): {description}",
                errorCode,
                description);
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var body = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "Body");
        if (body != null)
        {
            foreach (var responseElement in body.Elements())
            {
                foreach (var argument in responseElement.Elements())
                    values[argument.Name.LocalName] = argument.Value.Trim();
            }
        }
        return values;
    }
}
