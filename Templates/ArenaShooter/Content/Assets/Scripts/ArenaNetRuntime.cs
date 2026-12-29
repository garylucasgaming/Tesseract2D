#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Networking.Replication;
using Engine.Networking.Session;

/// <summary>
/// Template-side session/director lookup for the ArenaShooter multiplayer
/// phase. The host is reached through the engine's session seam
/// (<see cref="SessionGlobals.Host"/> via <see cref="GameScene.Session"/>) and
/// the active <see cref="NetworkSession"/> / <see cref="ArenaNetDirector"/> are
/// resolved from that host's <see cref="GameRuntime"/> global-manager registry.
/// There is no composition-root host bridge: the Desktop host only points the
/// session at itself, and <c>Program.cs</c> only assigns the --autotest-* flags
/// below.
/// </summary>
public static class ArenaNetRuntime
{
    // --- Autotest flags (parsed in Program.cs from --autotest-* args) ---
    /// <summary>--autotest-host: the lobby auto-hosts, then auto-starts the match.</summary>
    public static bool AutotestHost { get; set; }

    /// <summary>--autotest-join[=address]: the lobby auto-joins this address (default loopback).</summary>
    public static string? AutotestJoinAddress { get; set; }

    /// <summary>--autotest-exit-seconds=N: quit N seconds after boot (smoke-test harness).</summary>
    public static int AutotestExitSeconds { get; set; }

    /// <summary>--autotest-name=NAME: fill the lobby player-name field programmatically.</summary>
    public static string? AutotestPlayerName { get; set; }

    /// <summary>
    /// --autotest-punch-key=KEY: deterministic 12-char punch connection key for
    /// an automated host run (normally a random key is generated per session,
    /// so a scripted client could not know the room code in advance).
    /// </summary>
    public static string? AutotestPunchKey { get; set; }

    /// <summary>
    /// The local player's display name typed in the lobby (default "Player 1").
    /// Process-local only: the engine network session has no player-name field,
    /// so remote peers cannot see it and keep identifying players by slot index.
    /// </summary>
    public static string LocalPlayerName { get; set; } = "Player 1";

    /// <summary>The host wired by the engine onto this session's <see cref="SessionGlobals"/>.</summary>
    public static GameHost? HostOf(GameScene? scene)
        => scene?.Session?.Host;

    /// <summary>
    /// The active multiplayer session for this process, or null offline / after
    /// a disconnect (a stale session that is neither hosting nor connected is
    /// treated as offline).
    /// </summary>
    public static NetworkSession? SessionOf(GameScene? scene)
    {
        var host = HostOf(scene);
        if(host == null)
            return null;
        var session = host.Runtime.GetManager<NetworkSession>();
        if(session == null)
            return null;
        return session.IsHosting || session.IsClientConnected ? session : null;
    }

    /// <summary>The server-side session director (only registered while hosting).</summary>
    public static ArenaNetDirector? DirectorOf(GameScene? scene)
    {
        var host = HostOf(scene);
        return host?.Runtime.GetManager<ArenaNetDirector>();
    }

    /// <summary>
    /// True when a session exists and this process is the listen-server
    /// (host). Offline play (no session) also counts as server-authoritative:
    /// the coordinator's IsServer gate is "hosting OR no session".
    /// </summary>
    public static bool IsServerAuthority(GameScene? scene)
    {
        var session = SessionOf(scene);
        return session == null || session.IsHosting;
    }

    /// <summary>True when the active session is the listen-server host.</summary>
    public static bool IsHosting(GameScene? scene)
        => SessionOf(scene) is { IsHosting: true };

    /// <summary>
    /// Ensures a scene-authored RPC target entity carries <see cref="ArenaNetHub"/>
    /// and a <see cref="NetworkComponent"/> listing it as the only synced
    /// component. The scene file cannot carry NetworkComponent today: the
    /// engine's <c>TypeResolver</c> preferred-assembly scan only covers the
    /// gameplay assembly + Engine.Core, so Engine.Networking types are skipped
    /// during scene deserialization ("Skipped component: NetworkComponent").
    /// Attaching it when the scene starts keeps the entity scene-authored while
    /// giving RegisterSceneAuthoredNetworkIds / replication a real
    /// NetworkComponent before the first sweep. Returns true when it attached
    /// anything (callers delay the first RPC push one tick so the spawn packet
    /// still precedes the RPCs on the reliable-ordered channel).
    /// </summary>
    public static bool EnsureRpcTarget(GameObject? entity)
    {
        if(entity == null || entity._isDestroyed)
            return false;

        bool changed = false;
        if(entity.GetComponent<ArenaNetHub>() == null)
        {
            entity.AddComponent<ArenaNetHub>();
            changed = true;
        }

        if(entity.GetComponent<NetworkComponent>() == null)
        {
            entity.AddComponent(new NetworkComponent
            {
                SyncedComponentTypeNames = new List<string> { nameof(ArenaNetHub) },
            });
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Subscribes replication/RPC diagnostics and (when hosting) registers the
    /// server director on the host runtime. Called by the lobby menu right after
    /// MultiplayerLauncher.Host / a direct connect.
    /// </summary>
    public static void AttachSession(GameHost host, NetworkSession session)
    {
        if(host == null)
            throw new ArgumentNullException(nameof(host));
        if(session == null)
            throw new ArgumentNullException(nameof(session));

        // Replication/RPC diagnostics are otherwise silent in production (only
        // Engine.Tests subscribes): surface malformed packets and rejects in
        // the desktop log so a failed spawn is explainable.
        session.Replication.DiagnosticRaised += message => Log.Warning($"[ArenaNet/repl] {message}");
        session.Rpc.DiagnosticRaised += message => Log.Warning($"[ArenaNet/rpc] {message}");
        // Observe the engine's host-driven scene switch path (never raised on
        // the host itself; clients log it before TrySwitchScene runs).
        session.SceneSwitchRequested += sceneName =>
            Log.Info($"[ArenaNet] Scene switch requested by host: '{sceneName}'");

        if(session.IsHosting && host.Runtime.GetManager<ArenaNetDirector>() == null)
        {
            var director = new ArenaNetDirector(host, session);
            host.Runtime.Register(director);
            Log.Info("[ArenaNet] Server director registered on the host runtime");
        }
    }

    /// <summary>Tears the session down and releases the director (leave path).</summary>
    public static void DetachSession(GameHost? host, NetworkSession? session)
    {
        if(host == null)
            return;

        var director = host.Runtime.GetManager<ArenaNetDirector>();
        if(director != null)
        {
            try { host.Runtime.Unregister(director); } catch { /* best effort */ }
        }

        if(session != null)
        {
            try { host.Runtime.Unregister(session); } catch { /* best effort */ }
        }
    }
}
