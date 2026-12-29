using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Engine.Networking.Discovery;
using Engine.Networking.Transport;
using Engine.Networking.Upnp;

namespace Engine.Networking.Session;

/// <summary>
/// Optional overrides for <see cref="MultiplayerLauncher.Host"/>: gateway
/// injection (tests / custom clients), UPnP lease, and LAN discovery beacon
/// settings. The defaults are the production values (automatic UPnP with a
/// 300 s lease and beacons on the default discovery port).
/// </summary>
public sealed class MultiplayerHostOptions
{
    /// <summary>Run the automatic UPnP/IGD mapping pre-step (default true).</summary>
    public bool EnableUpnp { get; init; } = true;

    /// <summary>Broadcast a LAN discovery beacon while hosting (default true).</summary>
    public bool EnableDiscovery { get; init; } = true;

    /// <summary>UPnP mapping lease in seconds (bounded, renewed at half; default 300).</summary>
    public int UpnpLeaseSeconds { get; init; } = HostingInfo.DefaultLeaseSeconds;

    /// <summary>
    /// Caller-supplied UPnP client (e.g. one pointing at a fake gateway in
    /// tests). When null the launcher creates and owns a default client.
    /// </summary>
    public UpnpGatewayClient? UpnpClient { get; init; }

    /// <summary>UDP port the LAN discovery beacon announces to (default <see cref="DiscoveryProtocol.DefaultPort"/>).</summary>
    public int DiscoveryPort { get; init; } = DiscoveryProtocol.DefaultPort;

    /// <summary>Beacon target address override (null = broadcast; loopback in tests).</summary>
    public IPAddress? DiscoveryTargetAddress { get; init; }

    /// <summary>Beacon re-announce interval override (null = default 2 s).</summary>
    public TimeSpan? DiscoveryInterval { get; init; }

    /// <summary>Game name announced on LAN (null = project manifest name).</summary>
    public string? GameName { get; init; }

    /// <summary>Initial host player name announced on LAN.</summary>
    public string? HostPlayerName { get; init; }
}

/// <summary>
/// Zero-friction multiplayer entry point for in-built games
/// (Networking-Plan Phase 2 item 13): reads the project manifest's
/// <c>Multiplayer</c> block — the same settings the editor's Multiplayer
/// settings tool persists — and drives a <see cref="NetworkSession"/> from
/// them. Static and stateless; every call builds its own session.
/// </summary>
/// <remarks>
/// <para><b>Manifest consumption:</b> the manifest is located the way
/// <see cref="GameBootstrap"/> does it — the host's engine context carries the
/// loaded project manifest (set by the platform bootstrap), falling back to
/// loading it from the context's project root. No manifest is a hard error:
/// the user must configure the project in the editor.</para>
/// <para><b>Usage:</b></para>
/// <code>
/// // Host: listens on the manifest Port, ticks replication at the manifest
/// // TickRate, caps the session at the manifest MaxPlayers, and (when the
/// // manifest enables NatPunch) registers with the configured punch server so
/// // remote peers can reach it.
/// var session = MultiplayerLauncher.Host(gameHost);
/// MultiplayerLauncher.Host(gameHost, "secret-key"); // shared connection key
///
/// // Join: a typed address connects directly to address:manifestPort;
/// // an empty address (and NatPunch enabled) runs the punch flow through the
/// // configured punch server instead — the "users type things in themselves"
/// // path: typed address = direct, empty = punch.
/// var session = MultiplayerLauncher.Join(gameHost, addressBoxText);
/// MultiplayerLauncher.Join(gameHost, null, "secret-key"); // pure punch join
/// </code>
/// <para><b>Punch wiring:</b> the punch server address ("host" or "host:port",
/// a bare host uses <see cref="DefaultPunchServerPort"/>) comes from the
/// manifest's <c>PunchServerAddress</c>, overridable per call via
/// <c>Host</c>'s <paramref name="punchServerOverride"/>. The punch "room"
/// token is derived from the connection key, so pass the same
/// <paramref name="connectionKey"/> to <c>Host</c> and <c>Join</c>; with no key
/// a fixed default token is used.</para>
/// <para><b>Join scene:</b> when the manifest sets <c>JoinScene</c>, a joining
/// client activates that scene as soon as its connection is established (the
/// session's <see cref="NetworkSession.ClientConnected"/> event, raised from
/// the main-thread Poll). The host resolves the scene through its existing
/// scene-switch API — no new scene machinery.</para>
/// </remarks>
public static class MultiplayerLauncher
{
    /// <summary>Punch server port assumed when the configured address carries no ":port".</summary>
    public const int DefaultPunchServerPort = 27016;

    /// <summary>Default bounded UPnP mapping lease (seconds).</summary>
    public const int DefaultUpnpLeaseSeconds = HostingInfo.DefaultLeaseSeconds;

    /// <summary>Punch room token used when neither side passes a connection key.</summary>
    private const string DefaultPunchToken = "tesseract2d";

    /// <summary>
    /// Starts hosting with the manifest's session settings: listens on
    /// <c>Port</c>, sets <c>Replication.TickRateHz</c> from <c>TickRate</c>,
    /// caps the session at <c>MaxPlayers</c>, starts LAN discoverability, and
    /// kicks off the automatic router-mapping pre-step in the background
    /// (status on <see cref="NetworkSession.Hosting"/>). Hosting never waits
    /// on the router: the session is listenable on LAN immediately and the
    /// mapping outcome arrives asynchronously. When <c>NatPunch</c> is true
    /// the advanced opt-in path still registers with the configured punch
    /// server. Throws when no project manifest is found or punch is enabled
    /// without a usable punch server address.
    /// </summary>
    public static NetworkSession Host(
        GameHost host,
        string? connectionKey = null,
        string? punchServerOverride = null,
        MultiplayerHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        options ??= new MultiplayerHostOptions();
        var settings = RequireMultiplayerSettings(host);
        var manifest = host.Context.CurrentProjectManifest
                       ?? LoadManifest(host.Context.CurrentProjectRoot);

        var session = NetworkSession.Host(host, settings.Port, connectionKey);
        session.Replication.TickRateHz = settings.TickRate;
        session.MaxPlayers = settings.MaxPlayers;

        AttachHostingServices(host, session, manifest, settings.Port, options);

        if(settings.NatPunch)
        {
            var (punchServerHost, punchServerPort) = ParsePunchServerAddress(
                string.IsNullOrWhiteSpace(punchServerOverride) ? settings.PunchServerAddress : punchServerOverride,
                "host side");
            var serverTransport = session.ServerTransport as LiteNetLibTransport
                ?? throw new InvalidOperationException(
                    "NAT punch requires the session's LiteNetLib server transport; the session is using a different ITransport implementation.");
            serverTransport.RegisterWithPunchServer(
                punchServerHost, punchServerPort, ResolvePunchToken(connectionKey));
            Log.Info(
                $"[MultiplayerLauncher] Host registered with the punch server {punchServerHost}:{punchServerPort}.");
        }

        return session;
    }

    /// <summary>
    /// Attaches the hosting services (LAN beacon + background UPnP mapping
    /// attempt) to a freshly hosted session. <see cref="NetworkSession.DisconnectAll"/>
    /// stops them: the mapping is deleted and the beacon goes silent.
    /// </summary>
    private static void AttachHostingServices(
        GameHost host,
        NetworkSession session,
        ProjectManifest? manifest,
        int port,
        MultiplayerHostOptions options)
    {
        var hosting = new HostingInfo(port, ResolveLocalIPv4());

        if(options.EnableDiscovery)
        {
            var gameName = options.GameName
                           ?? manifest?.ProjectName
                           ?? "Tesseract2D";
            if(string.IsNullOrWhiteSpace(gameName))
                gameName = "Tesseract2D";
            hosting.StartDiscovery(
                gameName,
                options.HostPlayerName,
                options.DiscoveryPort,
                options.DiscoveryInterval,
                options.DiscoveryTargetAddress);
        }

        session.Hosting = hosting;

        if(options.EnableUpnp)
        {
            var ownsClient = options.UpnpClient == null;
            var client = options.UpnpClient ?? new UpnpGatewayClient();
            hosting.StartRouterSetup(
                client,
                ownsClient,
                options.UpnpLeaseSeconds > 0 ? options.UpnpLeaseSeconds : DefaultUpnpLeaseSeconds);
        }
    }

    private static string ResolveLocalIPv4()
    {
        try
        {
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus != OperationalStatus.Up
                   || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                foreach(var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    var address = unicast.Address;
                    if(address.AddressFamily == AddressFamily.InterNetwork
                       && !IPAddress.IsLoopback(address)
                       && !address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        return address.ToString();
                }
            }
        }
        catch(NetworkInformationException)
        {
        }

        return IPAddress.Loopback.ToString();
    }

    /// <summary>
    /// Joins a host: a non-empty <paramref name="address"/> connects directly
    /// to <c>address:manifestPort</c>; an empty address (with the manifest's
    /// <c>NatPunch</c> on) runs the punch flow through the configured punch
    /// server — the transport opens the real connection itself once the hole
    /// is punched. Anything else is a hard error. When the manifest sets
    /// <c>JoinScene</c> and <paramref name="switchToJoinScene"/> is true, that
    /// scene is activated on this client once the connection is established;
    /// template lobbies pass false to keep pre-match peers in the lobby until
    /// the host starts the match.
    /// </summary>
    public static NetworkSession Join(
        GameHost host,
        string? address = null,
        string? connectionKey = null,
        bool switchToJoinScene = true)
    {
        ArgumentNullException.ThrowIfNull(host);
        var settings = RequireMultiplayerSettings(host);

        NetworkSession session;
        if(!string.IsNullOrWhiteSpace(address))
        {
            var target = address.Trim();
            Log.Info($"[MultiplayerLauncher] Joining {target}:{settings.Port}…");
            session = NetworkSession.Connect(host, target, settings.Port, connectionKey);
        }
        else if(settings.NatPunch)
        {
            var (punchServerHost, punchServerPort) = ParsePunchServerAddress(
                settings.PunchServerAddress, "client side");
            Log.Info(
                $"[MultiplayerLauncher] Joining via NAT punch through {punchServerHost}:{punchServerPort}…");

            // hostIp fallback null → a pure punch connect; the transport opens
            // the real connection to the punched endpoint automatically.
            var transport = new LiteNetLibTransport();
            transport.ConnectWithNatPunch(
                hostIp: null,
                hostPort: settings.Port,
                punchServerHost,
                punchServerPort,
                ResolvePunchToken(connectionKey),
                connectionKey);

            session = new NetworkSession(host);
            host.Runtime.Register(session);
            session.ConnectWithTransport(transport);
        }
        else
        {
            throw new InvalidOperationException(
                "MultiplayerLauncher.Join needs an address to connect to, or NAT punch enabled " +
                "(project Multiplayer settings: NatPunch = true with a punch server address) to " +
                "find the host automatically. Configure the project in the editor or type a host address.");
        }

        var joinScene = settings.JoinScene;
        if(switchToJoinScene && !string.IsNullOrWhiteSpace(joinScene))
        {
            session.ClientConnected += () =>
            {
                // Runs on the main thread (the event is raised from Poll).
                // TrySwitchScene logs instead of throwing when the scene is
                // not resolvable, so a bad JoinScene never kills a frame.
                host.TrySwitchScene(joinScene);
            };
        }

        return session;
    }

    // ====================================================
    // Manifest + punch helpers
    // ====================================================

    /// <summary>
    /// Reads the manifest's Multiplayer block the way <see cref="GameBootstrap"/>
    /// locates the manifest: from the host's engine context first, else loaded
    /// from the context's project root. No manifest anywhere is a hard error
    /// with editor-facing guidance.
    /// </summary>
    private static MultiplayerSettingsDto RequireMultiplayerSettings(GameHost host)
    {
        var manifest = host.Context.CurrentProjectManifest
                       ?? LoadManifest(host.Context.CurrentProjectRoot);
        if(manifest == null)
        {
            throw new InvalidOperationException(
                "MultiplayerLauncher could not find a project manifest. Built games read the " +
                "multiplayer settings the editor persists in the project manifest — open the " +
                "project in the editor and author the Multiplayer settings (or launch the game " +
                "with its project root set).");
        }

        manifest.Multiplayer ??= new MultiplayerSettingsDto();
        return manifest.Multiplayer;
    }

    private static ProjectManifest? LoadManifest(string? projectRoot)
    {
        if(string.IsNullOrWhiteSpace(projectRoot))
            return null;
        var manifestPath = ProjectLayout.GetManifestPath(projectRoot);
        return File.Exists(manifestPath) ? ProjectManifestSerializer.Load(manifestPath) : null;
    }

    /// <summary>
    /// Parses a punch server address of the form "host" or "host:port" (no
    /// format police beyond that: the punch server is wherever the user runs
    /// one). Empty input is a hard error — punch without an introducer cannot
    /// work.
    /// </summary>
    private static (string Host, int Port) ParsePunchServerAddress(string? raw, string side)
    {
        var trimmed = raw?.Trim();
        if(string.IsNullOrWhiteSpace(trimmed))
        {
            throw new InvalidOperationException(
                $"NAT punch is enabled but no punch server address is configured ({side}). " +
                "Set 'Punch server address' in the editor's Multiplayer settings as host or host:port.");
        }

        var colon = trimmed.LastIndexOf(':');
        if(colon > 0
           && colon < trimmed.Length - 1
           && int.TryParse(trimmed[(colon + 1)..], out var port)
           && port is >= 1 and <= 65535)
        {
            return (trimmed[..colon].Trim(), port);
        }

        return (trimmed, DefaultPunchServerPort);
    }

    /// <summary>
    /// The punch "room" token both sides must agree on: the shared connection
    /// key when one is given, else a fixed default. The launcher is the only
    /// token source, so Host/Join pairs stay consistent by construction.
    /// </summary>
    private static string ResolvePunchToken(string? connectionKey)
        => string.IsNullOrWhiteSpace(connectionKey) ? DefaultPunchToken : connectionKey.Trim();
}
