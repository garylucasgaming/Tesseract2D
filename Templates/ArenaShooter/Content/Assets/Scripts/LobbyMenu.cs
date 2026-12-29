#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Networking.Discovery;
using Engine.Networking.Session;

/// <summary>
/// The Lobby scene's controller (scene-authored ScriptComponent on the
/// LobbyController entity): hosts, joins, shows the room code/IP, keeps the
/// 4-slot roster fresh, and starts the match. Buttons are authored
/// <see cref="ButtonComponent"/>s whose <c>Clicked</c> GameEvents target this
/// component's public parameterless methods (<see cref="OnHostClicked"/>,
/// <see cref="OnJoinClicked"/>) — the engine's own UIInputSystem hit-tests
/// and fires them, no script-side hit detection needed.
/// <para>
/// <b>Text entry:</b> the player-name, address, port and room-code boxes are
/// <see cref="UITextFieldComponent"/> widgets (Engine/ECS/Components/UI/
/// UITextFieldComponent.cs): click (or Tab) to focus, type, Enter submits via
/// each field's <c>Submitted</c> GameEvent (<see cref="OnPlayerNameSubmitted"/>,
/// <see cref="OnJoinSubmitted"/>). The <c>--autotest-join</c> argument fills
/// the same field programmatically and calls the same Join handler.
/// </para>
/// <para>
/// <b>Host flow:</b> <see cref="MultiplayerLauncher.Host"/> reads the
/// manifest Multiplayer block (port 27015, max 4, tick 20) and starts a
/// listen server; the host's own player then connects as a normal loopback
/// client (the engine's listen-server topology). The room code comes from
/// <see cref="JoinCode"/> (ip:port packed into a shareable code) and the
/// roster from <see cref="ArenaNetDirector"/> (one slot per admitted
/// connection, loopback included). Start Match calls
/// <see cref="NetworkSession.SwitchAllPeers"/>("Arena"): one control message
/// switches the host and every peer to the Arena scene. Joining clients stay
/// in the Lobby for pre-match togetherness (direct connect, bypassing the
/// manifest's JoinScene auto-switch) until SwitchAllPeers; a late joiner
/// arriving mid-match is moved to Arena by the server's targeted
/// <see cref="ArenaNetHub.SwitchToArenaRpc"/>.
/// </para>
/// <para>
/// <b>Player names:</b> the entered name is kept local to this process
/// (<see cref="ArenaNetRuntime.LocalPlayerName"/>) and shown in this
/// process's lobby roster / status line. The engine's networking layer has no
/// player-name field on connections or replicated entities, so remote peers
/// still identify slots by index until a name-sync channel exists.
/// </para>
/// </summary>
public class LobbyMenu : ScriptComponent
{
    /// <summary>Roster/status label refresh cadence (seconds).</summary>
    public float RefreshInterval { get; set; } = 0.4f;

    private float _refreshTimer;
    private float _autotestDelay;
    private int _autotestStage; // 0 idle, 1 host action pending, 2 start-match action pending
    private NetworkSession? _session;
    private NetworkSession? _wiredSession;
    private NetworkSession? _pendingDetachSession;
    private string? _pendingDisconnectReason;
    private bool _pendingDisconnectWasConnected;
    private bool _sessionConnected;
    private bool _activeJoinIsPunch;
    private bool _advancedPunchHosting;
    private string _lastHostingStateKey = string.Empty;
    private DiscoveryBrowser? _lanBrowser;
    private List<DiscoveryEntry> _lanEntries = new();
    private int _lanMaxPlayers = 4;
    private string _connectTarget = string.Empty;
    private static string _lastStatus = string.Empty;
    private static readonly string[] LanButtonNames = { "LanEntryButton1", "LanEntryButton2", "LanEntryButton3" };
    private static readonly string[] LanLabelNames = { "LanEntryLabel1", "LanEntryLabel2", "LanEntryLabel3" };
    private static string? _cachedPublicIp;
    private static DateTime _publicIpAttemptUtc = DateTime.MinValue;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;

        var host = gameObject?.ContextScene?.Session?.Host;
        ArenaNetRuntime.EnsureRpcTarget(gameObject);
        _session = ArenaNetRuntime.SessionOf(gameObject?.ContextScene);
        WireSessionEvents(_session);

        if(host == null)
            Log.Error("[Lobby] No GameHost on SessionGlobals.Host; hosting/joining is unavailable");

        _lanMaxPlayers = Math.Max(2, host?.Context.CurrentProjectManifest?.Multiplayer?.MaxPlayers ?? 4);
        StartLanBrowser(host);

        // Smoke-test drivers: the autotest flags exercise the same button
        // code paths a user clicks, so the two-instance loopback test runs
        // through the real lobby flow. Host: host first, then (stage 2) the
        // same button routes to Start Match once the joiner is in.
        if(ArenaNetRuntime.AutotestHost)
        {
            _autotestDelay = 1.5f;
            _autotestStage = 1;
            Log.Info("[Lobby] Autotest: host requested");
        }
        else if(!string.IsNullOrWhiteSpace(ArenaNetRuntime.AutotestJoinAddress))
        {
            _autotestDelay = 3.0f;
            _autotestStage = 0;
            Log.Info($"[Lobby] Autotest: join requested ({ArenaNetRuntime.AutotestJoinAddress})");
        }

        if(!string.IsNullOrWhiteSpace(ArenaNetRuntime.AutotestPlayerName))
        {
            var nameField = Field(gameObject?.ContextScene, "PlayerNameValue");
            nameField?.SetValue(ArenaNetRuntime.AutotestPlayerName!);
            UpdateLocalPlayerName();
            Log.Info($"[Lobby] Autotest: player name set to '{ArenaNetRuntime.LocalPlayerName}'");
        }

        Log.Info("[Lobby] Lobby menu ready");
    }

    private void StartLanBrowser(GameHost? host)
    {
        try
        {
            var gameName = host?.Context.CurrentProjectManifest?.ProjectName;
            _lanBrowser = new DiscoveryBrowser(
                gameFilter: string.IsNullOrWhiteSpace(gameName) ? null : gameName);
            Log.Info("[Lobby] LAN discovery browser started");
        }
        catch(Exception exception)
        {
            _lanBrowser = null;
            Log.Warning($"[Lobby] LAN discovery browser unavailable: {exception.Message}");
        }
    }

    public override void OnDestroy()
    {
        try
        {
            _lanBrowser?.Dispose();
        }
        catch(Exception exception)
        {
            Log.Warning($"[Lobby] LAN discovery browser shutdown failed: {exception.Message}");
        }
        _lanBrowser = null;
        UnwireSessionEvents();
        if(_pendingDetachSession != null)
        {
            var host = ArenaNetRuntime.HostOf(gameObject?.ContextScene);
            TryDetach(host, _pendingDetachSession);
            _pendingDetachSession = null;
            _pendingDisconnectReason = null;
        }
        base.OnDestroy();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;

        ProcessPendingSessionDetach();

        // Autotest driver (runs on the game thread, through the real handlers).
        if(_autotestDelay > 0f)
        {
            _autotestDelay -= DeltaTime;
            if(_autotestDelay <= 0f)
            {
                if(_autotestStage == 1)
                {
                    _autotestStage = 2;
                    _autotestDelay = 8f; // give the joiner time to land before the match starts
                    OnHostClicked();
                }
                else if(_autotestStage == 2)
                {
                    _autotestStage = 0;
                    OnHostClicked(); // hosting: this press is Start Match
                }
                else
                {
                    try
                    {
                        AutotestJoin();
                    }
                    catch(Exception exception)
                    {
                        SetStatus("Join failed — see log for details");
                        Log.Error($"[Lobby] Autotest join failed: {exception}");
                    }
                }
            }
        }

        _refreshTimer -= DeltaTime;
        if(_refreshTimer > 0f)
            return;
        _refreshTimer = MathF.Max(0.2f, RefreshInterval);

        UpdateLocalPlayerName();
        RefreshHostButtonLabel();
        RefreshRoster(scene);
        RefreshHostingState(scene);
        RefreshLanList(scene);
        if(!string.IsNullOrWhiteSpace(_lastStatus))
            SetLabel(scene, "JoinStatusLabel", _lastStatus);
    }

    // ====================================================
    // Button handlers (GameEvent targets — public parameterless void)
    // ====================================================

    /// <summary>Host button: first press hosts, then it becomes the Start Match button.</summary>
    public void OnHostClicked()
    {
        ProcessPendingSessionDetach();
        var host = gameObject?.ContextScene?.Session?.Host;
        var scene = gameObject?.ContextScene;
        if(host == null || scene == null)
        {
            SetStatus("Host unavailable (SessionGlobals.Host is not wired)");
            return;
        }

        if(_session != null)
        {
            if(_session.IsHosting)
            {
                try
                {
                    StartMatch();
                }
                catch(Exception exception)
                {
                    SetStatus("Start match failed — see log for details");
                    Log.Error($"[Lobby] Start match failed: {exception}");
                }
                return;
            }
            SetStatus("Already connected to a host");
            return;
        }

        UpdateLocalPlayerName();
        _activeJoinIsPunch = false;
        var multiplayer = host.Context.CurrentProjectManifest?.Multiplayer;
        var manifestPort = multiplayer?.Port ?? 27015;
        var natPunchEnabled = multiplayer?.NatPunch == true;
        _advancedPunchHosting = natPunchEnabled;

        // Advanced opt-in path only: manifest NatPunch + a running punch tool.
        string? connectionKey = null;
        string? punchServerOverride = null;
        if(natPunchEnabled)
        {
            connectionKey = string.IsNullOrWhiteSpace(ArenaNetRuntime.AutotestPunchKey)
                ? JoinCode.GeneratePunchKey()
                : ArenaNetRuntime.AutotestPunchKey!.Trim().ToUpperInvariant();
            punchServerOverride = ResolveLocalPunchServerOverride(multiplayer?.PunchServerAddress);
        }

        NetworkSession? newSession = null;
        try
        {
            var hostOptions = new MultiplayerHostOptions
            {
                HostPlayerName = ArenaNetRuntime.LocalPlayerName,
                GameName = host.Context.CurrentProjectManifest?.ProjectName,
            };
            newSession = MultiplayerLauncher.Host(host, connectionKey, punchServerOverride, hostOptions);
            _session = newSession;
            ArenaNetRuntime.AttachSession(host, _session);
            WireSessionEvents(_session);
        }
        catch(Exception exception)
        {
            _session = null;
            UnwireSessionEvents();
            // NetworkSession.Host registers the session before the transport can
            // fail (e.g. port in use); drop the half-built registration so a
            // retry does not hit "already registered".
            TryDetach(host, newSession ?? host.Runtime.GetManager<NetworkSession>());
            SetStatus(DescribeHostFailure(exception, manifestPort));
            Log.Error($"[Lobby] Hosting failed: {exception}");
            return;
        }

        try
        {
            var port = manifestPort;
            if(natPunchEnabled && connectionKey != null)
            {
                var code = JoinCode.EncodePunch(connectionKey);
                var punchAddress = punchServerOverride ?? multiplayer?.PunchServerAddress ?? string.Empty;
                SetLabel(scene, "HostCodeValue", code);
                SetLabel(scene, "HostIpValue", punchAddress);
                SetStatus("Hosting — share the room code");
                Log.Info($"[Lobby] Hosting started (room code service {punchAddress}): code {code}");
            }
            else
            {
                _lastHostingStateKey = string.Empty;
                RefreshHostingState(scene, force: true);
                if(_session?.Hosting == null)
                {
                    var localAddress = JoinCode.ResolveLocalAddress();
                    var code = JoinCode.Encode(localAddress, port);
                    SetLabel(scene, "HostCodeValue", code);
                    SetLabel(scene, "HostIpValue", $"{localAddress} : {port}");
                    SetStatus("Hosting — share the room code");
                    Log.Info($"[Lobby] Hosting started: code {code} ({localAddress}:{port})");
                }
            }
        }
        catch(Exception exception)
        {
            SetStatus("Hosted, but showing the code failed — see log");
            Log.Error($"[Lobby] Host lobby display failed: {exception}");
        }
    }

    /// <summary>
    /// Host-side punch-server override: when the manifest's punch server is this
    /// machine's own public IP (host and punch server share a LAN, so punching
    /// the public hairpin often fails), return the LAN address/port to register
    /// with instead. Otherwise null (use the manifest address as-is).
    /// </summary>
    private static string? ResolveLocalPunchServerOverride(string? configuredAddress)
    {
        var trimmed = configuredAddress?.Trim();
        if(string.IsNullOrWhiteSpace(trimmed))
            return null;

        var hostPart = trimmed;
        var port = MultiplayerLauncher.DefaultPunchServerPort;
        var colon = trimmed.LastIndexOf(':');
        if(colon > 0 && int.TryParse(trimmed[(colon + 1)..], out var parsedPort) && parsedPort is >= 1 and <= 65535)
        {
            hostPart = trimmed[..colon].Trim();
            port = parsedPort;
        }

        if(string.Equals(hostPart, "localhost", StringComparison.OrdinalIgnoreCase))
            return null;

        IPAddress? punchIp = null;
        if(IPAddress.TryParse(hostPart, out var parsedIp))
            punchIp = parsedIp;
        else
        {
            try
            {
                punchIp = Dns.GetHostAddresses(hostPart)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            }
            catch(Exception)
            {
                // Unresolvable punch host: let the launcher surface it.
            }
        }
        if(punchIp == null)
            return null;

        var localAddress = JoinCode.ResolveLocalAddress();
        if(IPAddress.IsLoopback(punchIp)
           || punchIp.ToString() == localAddress
           || IsLocalMachineAddress(punchIp))
            return null;

        var publicIp = TryGetPublicIpAddress();
        if(publicIp != null && string.Equals(punchIp.ToString(), publicIp, StringComparison.Ordinal))
        {
            var overrideAddress = $"{localAddress}:{port}";
            Log.Info($"[Lobby] Punch server {trimmed} is this machine's public IP — registering via LAN {overrideAddress}");
            return overrideAddress;
        }

        return null;
    }

    private static bool IsLocalMachineAddress(IPAddress address)
    {
        try
        {
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if(nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                foreach(var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if(unicast.Address.AddressFamily == AddressFamily.InterNetwork
                       && unicast.Address.Equals(address))
                        return true;
                }
            }
        }
        catch(Exception)
        {
            // best effort
        }
        return false;
    }

    /// <summary>Short-timeout public IP lookup (cached on success) for same-machine punch-server detection.</summary>
    private static string? TryGetPublicIpAddress()
    {
        if(_cachedPublicIp != null)
            return _cachedPublicIp;
        if(DateTime.UtcNow - _publicIpAttemptUtc < TimeSpan.FromSeconds(30))
            return null;
        _publicIpAttemptUtc = DateTime.UtcNow;
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1500) };
            var text = client.GetStringAsync("https://api.ipify.org").GetAwaiter().GetResult().Trim();
            if(IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                _cachedPublicIp = ip.ToString();
                return _cachedPublicIp;
            }
        }
        catch(Exception exception)
        {
            Log.Warning($"[Lobby] Public IP lookup failed for punch-server LAN detection: {exception.Message}");
        }
        return null;
    }

    /// <summary>Join button: joins the address/code typed into the text fields.</summary>
    public void OnJoinClicked()
    {
        ProcessPendingSessionDetach();
        var host = gameObject?.ContextScene?.Session?.Host;
        var scene = gameObject?.ContextScene;
        if(host == null || scene == null)
        {
            SetStatus("Join unavailable (SessionGlobals.Host is not wired)");
            return;
        }

        if(_session != null)
        {
            SetStatus(_session.IsHosting ? "Already hosting" : "Still connecting — wait for the result");
            return;
        }

        JoinTarget? target;
        try
        {
            var address = FieldValue(scene, "JoinAddressValue");
            var portText = FieldValue(scene, "JoinPortValue");
            var codeText = FieldValue(scene, "JoinCodeValue");
            target = ResolveJoinTarget(host, address, portText, codeText);
        }
        catch(Exception exception)
        {
            SetStatus("Join failed — could not read the join fields (see log)");
            Log.Error($"[Lobby] Join field read failed: {exception}");
            return;
        }
        if(target == null)
            return; // ResolveJoinTarget already set the status line

        var resolved = target.Value;
        if(resolved.IsPunch)
        {
            // Advanced opt-in room-code path (manifest NatPunch + running punch tool).
            _activeJoinIsPunch = true;
            _connectTarget = "room code";
            _sessionConnected = false;
            SetStatus("Joining via room code…");
            NetworkSession? punchSession = null;
            try
            {
                // Pure punch join: no address, connection key from the room code,
                // and no JoinScene auto-switch (stay in Lobby until the host starts).
                punchSession = MultiplayerLauncher.Join(host, address: null, connectionKey: resolved.ConnectionKey, switchToJoinScene: false);
                _session = punchSession;
                ArenaNetRuntime.AttachSession(host, _session);
                WireSessionEvents(_session);
                Log.Info($"[Lobby] Room-code join requested (key {resolved.ConnectionKey})");
            }
            catch(Exception exception)
            {
                _session = null;
                UnwireSessionEvents();
                TryDetach(host, punchSession ?? host.Runtime.GetManager<NetworkSession>());
                SetStatus($"Join failed — {ShortMessage(FirstLine(exception.Message))}");
                Log.Error($"[Lobby] Room-code join failed: {exception}");
            }
            return;
        }

        BeginDirectConnect(host, resolved.Address, resolved.Port);
    }

    /// <summary>Shared direct-connect path for typed addresses/codes and LAN-list joins.</summary>
    private void BeginDirectConnect(GameHost host, string address, int port)
    {
        _activeJoinIsPunch = false;
        _connectTarget = $"{address}:{port}";
        _sessionConnected = false;
        // Resolve hostnames here (and reject unknown ones) before handing the
        // address to LiteNetLib: its failed-DNS callback delivers a null peer,
        // which the engine transport dereferences. Raw IPs skip DNS entirely.
        if(!TryResolveConnectAddress(address, out var connectAddress, out var resolveError))
        {
            SetStatus(resolveError);
            Log.Warning($"[Lobby] Join address rejected ({_connectTarget}): {resolveError}");
            return;
        }
        SetStatus($"Joining {_connectTarget}…");
        NetworkSession? newSession = null;
        try
        {
            // Direct connect (same address path as MultiplayerLauncher.Join)
            // WITHOUT its manifest JoinScene auto-switch: pre-match joiners
            // must stay in the Lobby for roster/menu togetherness. The server
            // moves late joiners into a running Arena with a targeted RPC.
            // NetworkSession.Connect is non-blocking: the transport reports
            // success/failure later through the session events polled below.
            newSession = NetworkSession.Connect(host, connectAddress, port);
            _session = newSession;
            ArenaNetRuntime.AttachSession(host, _session);
            WireSessionEvents(_session);
            Log.Info($"[Lobby] Join requested: {_connectTarget}");
        }
        catch(Exception exception)
        {
            _session = null;
            UnwireSessionEvents();
            TryDetach(host, newSession ?? host.Runtime.GetManager<NetworkSession>());
            SetStatus(DescribeJoinFailure(exception, _connectTarget));
            Log.Error($"[Lobby] Join failed: {exception}");
        }
    }

    // LAN games list: one-click joins, no room code needed.
    public void OnLanEntry1Clicked() => JoinLanEntry(0);
    public void OnLanEntry2Clicked() => JoinLanEntry(1);
    public void OnLanEntry3Clicked() => JoinLanEntry(2);

    private void JoinLanEntry(int index)
    {
        ProcessPendingSessionDetach();
        var host = gameObject?.ContextScene?.Session?.Host;
        var scene = gameObject?.ContextScene;
        if(host == null || scene == null)
        {
            SetStatus("Join unavailable (SessionGlobals.Host is not wired)");
            return;
        }
        if(index < 0 || index >= _lanEntries.Count)
            return;
        if(_session != null)
        {
            SetStatus(_session.IsHosting ? "Already hosting" : "Still connecting — wait for the result");
            return;
        }

        var entry = _lanEntries[index];
        var address = entry.Endpoint.Address.ToString();
        if(address.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase))
            address = address["::ffff:".Length..];
        Log.Info($"[Lobby] LAN join selected: {entry.HostPlayerName} at {address}:{entry.GamePort}");
        BeginDirectConnect(host, address, entry.GamePort);
    }

    /// <summary>Enter in the player-name field: latch the local display name.</summary>
    public void OnPlayerNameSubmitted()
    {
        try
        {
            UpdateLocalPlayerName();
            SetStatus($"Player name: {ArenaNetRuntime.LocalPlayerName}");
        }
        catch(Exception exception)
        {
            SetStatus("Could not set the player name (see log)");
            Log.Error($"[Lobby] Player name submit failed: {exception}");
        }
    }

    /// <summary>Enter in any join field: same path as clicking Join.</summary>
    public void OnJoinSubmitted() => OnJoinClicked();

    /// <summary>Copy Code button: puts the host's current room code on the clipboard.</summary>
    public void OnCopyCodeClicked()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;

        if(_session?.IsHosting != true)
        {
            SetStatus("Host a match first to copy the room code");
            return;
        }

        var code = (ArenaRuntimeUtil.FindEntity(scene, "HostCodeValue")
            ?.GetComponent<LabelComponent>()?.Text ?? string.Empty).Trim();
        if(code.Length == 0)
        {
            SetStatus("Room code is not ready yet");
            return;
        }

        if(Clipboard.TrySetText(code))
        {
            SetStatus("Room code copied — send it to your friends");
            Log.Info($"[Lobby] Room code copied to clipboard: {code}");
        }
        else
        {
            SetStatus("Clipboard unavailable — copy the room code by hand");
            Log.Warning("[Lobby] Clipboard unavailable while copying the room code");
        }
    }

    private readonly record struct JoinTarget(string Address, int Port, bool IsPunch = false, string? ConnectionKey = null);

    /// <summary>
    /// Resolves the typed address / port / room-code fields into a direct
    /// connect target. The room-code field wins when filled; otherwise the
    /// address field accepts either an ARENA code or a plain ip / ip:port /
    /// host. The port field (digits only) overrides the code/address/manifest
    /// port when non-empty. Returns null (with a status line) on invalid input
    /// or empty fields.
    /// </summary>
    private JoinTarget? ResolveJoinTarget(GameHost host, string address, string portText, string codeText)
    {
        var manifestPort = host.Context.CurrentProjectManifest?.Multiplayer?.Port ?? 27015;

        int? explicitPort = null;
        if(portText.Length > 0)
        {
            if(int.TryParse(portText, out var typedPort) && typedPort is >= 1 and <= 65535)
                explicitPort = typedPort;
            else
            {
                SetStatus("Port must be a number from 1 to 65535");
                return null;
            }
        }

        if(codeText.Length > 0)
        {
            if(!JoinCode.TryDecode(codeText, out var decodedCode, out var codeError))
            {
                SetCodeDecodeFailure(codeError);
                return null;
            }
            return FromDecoded(decodedCode, explicitPort, manifestPort);
        }

        if(address.Length == 0)
        {
            SetStatus("Enter the host's IP or room code to join");
            return null;
        }

        var decoded = JoinCode.Decode(address);
        if(decoded != null)
            return FromDecoded(decoded.Value, explicitPort, manifestPort);

        // Plain address: host, ip:port, or host:port (IPv4/hostname only).
        var colon = address.LastIndexOf(':');
        if(colon > 0)
        {
            if(address.IndexOf(':') != colon
               || !IsPlausibleHost(address[..colon])
               || !int.TryParse(address[(colon + 1)..], out var addressPort)
               || addressPort is < 1 or > 65535)
            {
                SetStatus("Address must be an IP/host (optionally ip:port) or a room code");
                return null;
            }
            SetStatus($"Joining {address}…");
            return new JoinTarget(address[..colon], explicitPort ?? addressPort);
        }

        if(!IsPlausibleHost(address))
        {
            SetStatus("Address must be an IP/host (optionally ip:port) or a room code");
            return null;
        }

        return new JoinTarget(address, explicitPort ?? manifestPort);
    }

    private static bool IsPlausibleHost(string host)
    {
        if(string.IsNullOrWhiteSpace(host))
            return false;
        if(IPAddress.TryParse(host, out _))
            return true;
        if(host.Length > 253 || host.StartsWith('-') || host.StartsWith('.')
           || host.EndsWith('-') || host.EndsWith('.') || host.Contains("..", StringComparison.Ordinal))
            return false;
        foreach(var c in host)
        {
            if(char.IsLetterOrDigit(c) || c == '-' || c == '.')
                continue;
            return false;
        }
        return true;
    }

    /// <summary>Resolves a hostname to an IP before connect; raw IPs pass through.</summary>
    private static bool TryResolveConnectAddress(string address, out string connectAddress, out string error)
    {
        connectAddress = address;
        error = string.Empty;
        if(IPAddress.TryParse(address, out var parsed))
        {
            connectAddress = parsed.ToString();
            return true;
        }

        try
        {
            var addresses = Dns.GetHostAddresses(address);
            var chosen = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                         ?? addresses.FirstOrDefault();
            if(chosen != null)
            {
                connectAddress = chosen.ToString();
                return true;
            }
        }
        catch(Exception exception)
        {
            Log.Warning($"[Lobby] Host lookup failed for '{address}': {exception.Message}");
        }

        error = $"Couldn't reach {address} — host name not found";
        return false;
    }

    private JoinTarget? FromDecoded(JoinCode.DecodedCode decoded, int? explicitPort, int manifestPort)
    {
        if(decoded.IsPunch)
        {
            if(!decoded.ChecksumOk)
            {
                SetCodeDecodeFailure(JoinCode.DecodeError.ChecksumMismatch);
                return null;
            }
            if(string.IsNullOrWhiteSpace(decoded.ConnectionKey))
            {
                SetStatus("Room code is missing its connection key — re-copy from the host lobby");
                return null;
            }
            SetStatus("Decoded room code — connecting to the host…");
            return new JoinTarget(string.Empty, manifestPort, IsPunch: true, ConnectionKey: decoded.ConnectionKey);
        }

        // Check the key-locked case before the checksum: a key-tagged code's
        // checksum includes the key, so it cannot be verified without it.
        if(decoded.HasKeyTag)
        {
            SetStatus("This room is key-locked; join by its IP:port instead (codes cannot carry the key)");
            return null;
        }
        if(!decoded.ChecksumOk)
        {
            SetCodeDecodeFailure(JoinCode.DecodeError.ChecksumMismatch);
            return null;
        }

        var port = explicitPort ?? (decoded.Port is >= 1 and <= 65535 ? decoded.Port : manifestPort);
        SetStatus($"Decoded room code → {decoded.Address}:{port}");
        return new JoinTarget(decoded.Address, port);
    }

    /// <summary>Actionable status for a room-code field that did not decode (single line, fits the lobby).</summary>
    private static void SetCodeDecodeFailure(JoinCode.DecodeError error)
    {
        switch(error)
        {
            case JoinCode.DecodeError.TooShort:
                SetStatus("Room code too short — copy the whole code from the host lobby");
                break;
            case JoinCode.DecodeError.TooLong:
                SetStatus("Room code has extra characters — copy just the code from the host lobby");
                break;
            case JoinCode.DecodeError.InvalidCharacters:
                SetStatus("Room code has invalid characters — copy it again from the host lobby");
                break;
            case JoinCode.DecodeError.ChecksumMismatch:
                SetStatus("Room code checksum mismatch — one char off; re-copy from host lobby");
                break;
            case JoinCode.DecodeError.InvalidPort:
            case JoinCode.DecodeError.Empty:
            default:
                SetStatus("Room code garbled — copy the whole code from the host lobby");
                break;
        }
    }

    // ====================================================
    // Match flow
    // ====================================================

    /// <summary>Start Match (host-only): one engine control message switches every peer to the Arena scene.</summary>
    private void StartMatch()
    {
        if(_session == null || !_session.IsHosting)
            return;

        if(!_session.SwitchAllPeers("Arena"))
        {
            SetStatus("Could not switch peers to the arena");
            return;
        }

        SetStatus("Match starting — switching to the arena");
        Log.Info("[Lobby] Start match: SwitchAllPeers('Arena') sent");
    }

    // ====================================================
    // Status / roster refresh
    // ====================================================

    private void WireSessionEvents(NetworkSession? session)
    {
        if(session == null || ReferenceEquals(_wiredSession, session))
            return;
        UnwireSessionEvents();
        _wiredSession = session;
        session.ClientConnected += OnSessionClientConnected;
        session.ServerDisconnected += OnSessionServerDisconnected;
        session.PunchResult += OnSessionPunchResult;
    }

    private void UnwireSessionEvents()
    {
        if(_wiredSession == null)
            return;
        _wiredSession.ClientConnected -= OnSessionClientConnected;
        _wiredSession.ServerDisconnected -= OnSessionServerDisconnected;
        _wiredSession.PunchResult -= OnSessionPunchResult;
        _wiredSession = null;
    }

    private void OnSessionClientConnected()
    {
        try
        {
            _sessionConnected = true;
            SetStatus(_wiredSession?.IsHosting == true
                ? "Client connected over loopback (host player ready)"
                : "Connected — waiting for the host to start the match");
        }
        catch(Exception exception)
        {
            Log.Error($"[Lobby] Connect handler failed: {exception}");
        }
    }

    private void OnSessionServerDisconnected(string reason)
    {
        try
        {
            var session = _wiredSession ?? _session;
            _session = null;
            UnwireSessionEvents();
            // This callback runs from NetworkSession.Update inside
            // GameRuntime.Update's foreach over global managers. Unregistering
            // the session here mutates that list mid-enumeration and crashes
            // the frame, so defer DetachSession to our next Update/input call.
            _pendingDetachSession = session;
            _pendingDisconnectReason = reason ?? string.Empty;
            _pendingDisconnectWasConnected = _sessionConnected;
            _sessionConnected = false;
        }
        catch(Exception exception)
        {
            Log.Error($"[Lobby] Disconnect handler failed: {exception}");
            SetStatus("Disconnected from host — see log for details");
        }
    }

    /// <summary>
    /// NAT punch result callback (runs inside the session's Poll/Update): keep
    /// it exception-safe and never unregister the session here — failures queue
    /// a deferred detach that <see cref="ProcessPendingSessionDetach"/> finishes
    /// on the next Update.
    /// </summary>
    private void OnSessionPunchResult(Engine.Networking.Transport.NatPunchResult result)
    {
        try
        {
            var session = _wiredSession ?? _session;
            var hosting = session?.IsHosting == true;
            if(result.Success)
            {
                Log.Info($"[Lobby] Room-code connection succeeded ({(hosting ? "host" : "client")}, remote {result.RemoteEndPoint ?? "?"})");
                SetStatus(hosting
                    ? "Hosting — share the room code"
                    : "Joining the host…");
                return;
            }

            var error = string.IsNullOrWhiteSpace(result.Error) ? "unknown error" : result.Error!;
            Log.Warning($"[Lobby] Room-code connection failed ({(hosting ? "host" : "client")}): {error}");
            if(hosting)
            {
                SetStatus("Hosting — share the room code");
                return;
            }

            _session = null;
            UnwireSessionEvents();
            _pendingDetachSession = session;
            _pendingDisconnectReason = "punch:" + error;
            _pendingDisconnectWasConnected = false;
            _sessionConnected = false;
        }
        catch(Exception exception)
        {
            Log.Error($"[Lobby] Connection result handler failed: {exception}");
            SetStatus("Join failed — see log for details");
        }
    }

    /// <summary>Finishes a session teardown outside any engine event callback.</summary>
    private void ProcessPendingSessionDetach()
    {
        if(_pendingDetachSession == null && _pendingDisconnectReason == null)
            return;

        var session = _pendingDetachSession;
        var reason = _pendingDisconnectReason ?? string.Empty;
        var wasConnected = _pendingDisconnectWasConnected;
        var wasPunchJoin = _activeJoinIsPunch;
        _pendingDetachSession = null;
        _pendingDisconnectReason = null;
        _pendingDisconnectWasConnected = false;
        _activeJoinIsPunch = false;
        _advancedPunchHosting = false;
        _lastHostingStateKey = string.Empty;

        var host = ArenaNetRuntime.HostOf(gameObject?.ContextScene);
        TryDetach(host, session);

        if(wasConnected)
        {
            SetStatus($"Disconnected from host ({reason})");
            return;
        }

        if(reason.StartsWith("punch:", StringComparison.Ordinal) || wasPunchJoin)
        {
            var detail = reason.StartsWith("punch:", StringComparison.Ordinal)
                ? reason["punch:".Length..].Trim()
                : reason;
            Log.Warning($"[Lobby] Room-code join failed: {detail}");
            SetStatus("Join failed — couldn't reach the host");
            return;
        }

        var target = string.IsNullOrWhiteSpace(_connectTarget) ? "the host" : _connectTarget;
        Log.Warning($"[Lobby] Couldn't reach {target}: {reason}");
        if(reason.Contains("rejected", StringComparison.OrdinalIgnoreCase))
            SetStatus($"Join rejected by {target} — check the room key or code");
        else if(reason.Contains("protocol", StringComparison.OrdinalIgnoreCase))
            SetStatus($"Protocol mismatch with {target} — both players need the same build");
        else
            SetStatus($"Couldn't reach {target} — check the host is up and reachable");
    }

    private static void TryDetach(GameHost? host, NetworkSession? session)
    {
        try
        {
            ArenaNetRuntime.DetachSession(host, session);
        }
        catch(Exception exception)
        {
            Log.Warning($"[Lobby] Session cleanup failed: {exception.Message}");
        }
    }

    private static string DescribeHostFailure(Exception exception, int port)
    {
        var message = FirstLine(exception.Message);
        if(message.Contains("could not start host on port", StringComparison.OrdinalIgnoreCase))
            return $"Host failed — port {port} is already in use";
        if(message.Contains("punch", StringComparison.OrdinalIgnoreCase))
            return "Host failed — room-code service unavailable (see log)";
        return $"Host failed: {ShortMessage(message)}";
    }

    private static string DescribeJoinFailure(Exception exception, string target)
    {
        var message = FirstLine(exception.Message);
        if(message.Contains("could not start", StringComparison.OrdinalIgnoreCase))
            return $"Couldn't reach {target} — check the host is up and reachable";
        return $"Join failed: {ShortMessage(message)}";
    }

    private static string FirstLine(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        var newline = text.IndexOfAny(new[] { '\r', '\n' });
        return newline >= 0 ? text[..newline].Trim() : text;
    }

    private static string ShortMessage(string message)
    {
        message = (message ?? string.Empty).Trim();
        if(message.Length <= 48)
            return message;
        return message[..45].TrimEnd() + "...";
    }

    private void UpdateLocalPlayerName()
    {
        var scene = gameObject?.ContextScene;
        var typed = FieldValue(scene, "PlayerNameValue");
        var name = typed.Length > 0 ? typed : "Player 1";
        if(ArenaNetRuntime.LocalPlayerName != name)
        {
            ArenaNetRuntime.LocalPlayerName = name;
            Log.Info($"[Lobby] Local player name: '{name}'");
        }
    }

    private void RefreshHostButtonLabel()
    {
        var scene = gameObject?.ContextScene;
        var label = ArenaRuntimeUtil.FindEntity(scene, "HostButtonLabel")?.GetComponent<LabelComponent>();
        if(label == null)
            return;
        var hosting = _session?.IsHosting == true;
        var text = hosting ? "START MATCH" : "HOST";
        if(label.Text != text)
            label.Text = text;
    }

    /// <summary>
    /// Applies the background hosting status (UPnP mapping outcome) to the lobby
    /// labels: room code/address follow the routable endpoint once mapped, and
    /// the status line stays plain language for blocked/ISP cases.
    /// </summary>
    private void RefreshHostingState(GameScene scene, bool force = false)
    {
        if(_session?.IsHosting != true)
        {
            _lastHostingStateKey = string.Empty;
            _advancedPunchHosting = false;
            return;
        }

        var hosting = _session.Hosting;
        if(hosting == null)
            return;

        var director = ArenaNetRuntime.DirectorOf(scene);
        hosting.UpdateBeacon(ArenaNetRuntime.LocalPlayerName, director?.PlayerCount ?? 1);

        if(_advancedPunchHosting)
            return;

        var key = $"{hosting.Reachability}|{hosting.ExternalAddress}|{hosting.StatusMessage}|{hosting.JoinAddress}";
        if(!force && key == _lastHostingStateKey)
            return;
        _lastHostingStateKey = key;

        var port = hosting.Port;
        var address = hosting.JoinAddress;
        try
        {
            var code = JoinCode.Encode(address, port);
            SetLabel(scene, "HostCodeValue", code);
            SetLabel(scene, "HostIpValue", $"{address} : {port}");
            Log.Info($"[Lobby] Hosting display: code {code} ({address}:{port}) — {hosting.StatusMessage}");
        }
        catch(Exception exception)
        {
            Log.Warning($"[Lobby] Host code update failed for {address}:{port}: {exception.Message}");
        }

        SetStatus(hosting.StatusMessage);
    }

    /// <summary>Refreshes the three-button LAN games list from the discovery browser.</summary>
    private void RefreshLanList(GameScene scene)
    {
        IReadOnlyList<DiscoveryEntry> snapshot;
        try
        {
            snapshot = _lanBrowser?.GetEntries() ?? Array.Empty<DiscoveryEntry>();
        }
        catch(Exception exception)
        {
            Log.Warning($"[Lobby] LAN discovery refresh failed: {exception.Message}");
            snapshot = Array.Empty<DiscoveryEntry>();
        }

        var ownPort = _session?.IsHosting == true ? _session.Hosting?.Port : null;
        _lanEntries = snapshot
            .Where(entry => !(ownPort.HasValue
                              && entry.GamePort == ownPort.Value
                              && IsLocalMachineAddress(entry.Endpoint.Address)))
            .Take(LanButtonNames.Length)
            .ToList();

        for(var i = 0; i < LanButtonNames.Length; i++)
        {
            var active = i < _lanEntries.Count;
            var button = ArenaRuntimeUtil.FindEntity(scene, LanButtonNames[i])?.GetComponent<ButtonComponent>();
            if(button != null)
                button.IsActive = active;

            var label = ArenaRuntimeUtil.FindEntity(scene, LanLabelNames[i])?.GetComponent<LabelComponent>();
            if(label == null)
                continue;

            if(active)
            {
                var entry = _lanEntries[i];
                var name = string.IsNullOrWhiteSpace(entry.HostPlayerName) ? "Host" : entry.HostPlayerName.Trim();
                if(name.Length > 14)
                    name = name[..14];
                label.Text = $"{name}  {entry.PlayerCount}/{_lanMaxPlayers}";
            }
            else
            {
                label.Text = i == 0 ? "No LAN games found" : string.Empty;
            }
        }
    }

    private void RefreshRoster(GameScene scene)
    {
        var director = ArenaNetRuntime.DirectorOf(scene);
        var isClient = _session != null && !_session.IsHosting;
        var count = director?.PlayerCount
            ?? (isClient && ArenaNetClientHud.ConnectedPlayers > 0 ? ArenaNetClientHud.ConnectedPlayers : 1);
        var max = director?.MaxPlayers ?? 4;

        var caption = ArenaRuntimeUtil.FindEntity(scene, "RosterCaption")?.GetComponent<LabelComponent>();
        if(caption != null)
            caption.Text = $"ROSTER   {count}/{max}";

        // Names are local-only (no engine sync field): the host names slot 1,
        // a connected client names its own slot 2; remote slots stay indexed.
        var localName = RosterName(ArenaNetRuntime.LocalPlayerName);
        for(var slot = 1; slot <= 4; slot++)
        {
            var label = ArenaRuntimeUtil.FindEntity(scene, $"RosterSlot{slot}")?.GetComponent<LabelComponent>();
            if(label == null)
                continue;

            string text;
            var colour = label.TextColor;
            if(slot <= count)
            {
                var isLocalSlot = (slot == 1 && !isClient) || (slot == 2 && isClient);
                var name = isLocalSlot ? localName : $"PLAYER {slot}";
                var suffix = slot == 1 ? "(HOST)" : "(READY)";
                text = $"{slot}  {name}  {suffix}";
                colour = new Microsoft.Xna.Framework.Vector3(1f, 0.86f, 0.45f);
            }
            else
            {
                text = $"{slot}  OPEN";
                colour = new Microsoft.Xna.Framework.Vector3(0.58f, 0.64f, 0.78f);
            }

            if(label.Text != text)
                label.Text = text;
            label.TextColor = colour;
        }
    }

    /// <summary>Fits a name into a 250px roster slot (the label is single-line without ellipsis).</summary>
    private static string RosterName(string name)
    {
        var clean = (name ?? string.Empty).Trim();
        if(clean.Length == 0)
            clean = "PLAYER 1";
        clean = clean.ToUpperInvariant();
        return clean.Length <= 10 ? clean : clean[..10];
    }

    /// <summary>Autotest join: fill the address (or code) field from the arg, then click Join.</summary>
    private void AutotestJoin()
    {
        var scene = gameObject?.ContextScene;
        var address = ArenaNetRuntime.AutotestJoinAddress ?? "127.0.0.1";
        if(JoinCode.Decode(address) != null)
        {
            var codeField = Field(scene, "JoinCodeValue");
            codeField?.SetValue(address);
            Log.Info($"[Lobby] Autotest: room-code field set to '{codeField?.Value}'");
        }
        else
        {
            var addressField = Field(scene, "JoinAddressValue");
            addressField?.SetValue(address);
            Log.Info($"[Lobby] Autotest: address field set to '{addressField?.Value}'");
        }
        OnJoinClicked();
    }

    private static UITextFieldComponent? Field(GameScene? scene, string entityName)
        => ArenaRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<UITextFieldComponent>();

    private static string FieldValue(GameScene? scene, string entityName)
        => (Field(scene, entityName)?.Value ?? string.Empty).Trim();

    private static void SetStatus(string text)
    {
        _lastStatus = text;
        Log.Info($"[Lobby] Status: {text}");
    }

    private static void SetLabel(GameScene? scene, string entityName, string text)
    {
        var label = ArenaRuntimeUtil.FindEntity(scene, entityName)?.GetComponent<LabelComponent>();
        if(label != null)
            label.Text = text ?? string.Empty;
    }
}
