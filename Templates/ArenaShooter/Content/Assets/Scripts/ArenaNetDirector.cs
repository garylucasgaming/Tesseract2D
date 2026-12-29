#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Engine.Networking.Rpc;
using Engine.Networking.Replication;
using Engine.Networking.Session;
using Engine.Networking.Transport;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;
using TransformComponent = Engine.Core.ECS.Components.TransformComponent;

/// <summary>
/// Server-side session director for the ArenaShooter template — the listen
/// server's authority over players, the RPC target, and match flow. A
/// <see cref="GlobalManager"/> (registered on the host's
/// <see cref="GameRuntime"/> by <see cref="ArenaNetRuntime.AttachSession"/>)
/// so it survives scene switches: the template's flow is Lobby → Arena →
/// Lobby, and the session outlives every scene reload.
/// <para>
/// <b>Authority model:</b> everything the director touches runs only on the
/// host. Remote clients never see this class run: their replicas are driven by
/// snapshots (enemies/projectiles/pickups), ownership-granted ClientSync
/// writes (their own player's transform + aim), and the scene-authored
/// <see cref="ArenaNetHub"/>'s <c>[ClientRpc]</c> broadcasts (the active
/// scene's <c>GameDirector</c>/<c>LobbyController</c> entity is the target —
/// no runtime hub entity). Scene transitions use
/// <see cref="NetworkSession.SwitchAllPeers"/>. Player entities are spawned server-side per
/// connection and ownership-granted via
/// <see cref="NetworkSession.SetObjectOwner"/> (PlayerOwner), so the owning
/// client's input drives its transform and the server still applies
/// corrections. <see cref="ArenaNetDirector.Active"/> serves the
/// <see cref="RpcSystem.ServerRpcValidator"/> hook and the players'
/// <c>[ServerRpc]</c> shoot/reload requests.
/// </para>
/// </summary>
public class ArenaNetDirector : GlobalManager
{
    /// <summary>Delay after game over before the server returns everyone to the Lobby (feel constant).</summary>
    public const float ReturnToLobbyDelaySeconds = 6f;

    /// <summary>Loopback send throttle for client shoot intents (the server enforces the real cooldown).</summary>
    public const float ClientFireSendInterval = 0.12f;

    /// <summary>
    /// Lag compensation: assumed client→server→client round trip (seconds). The
    /// engine's <see cref="NetworkSession"/> exposes no per-connection RTT, so
    /// this is a documented LAN-class assumption; half of it approximates the
    /// one-way RPC/fire latency.
    /// </summary>
    public const float AssumedRoundTripSeconds = 0.05f;

    /// <summary>
    /// Lag compensation: client interpolation delay in replication snapshots
    /// (20 Hz default = 0.05 s per snapshot). Rewinds targets by
    /// <c>AssumedRoundTripSeconds / 2 + snapshots / TickRateHz</c>.
    /// </summary>
    public const float SnapshotInterpolationDelaySnapshots = 1f;

    /// <summary>Late joiner: delay before telling the new peer to enter the running Arena.</summary>
    public const float LateJoinSwitchDelaySeconds = 0.25f;

    /// <summary>Late joiner: delay before resending the current world's spawns after the switch.</summary>
    public const float LateJoinResyncDelaySeconds = 0.9f;

    private readonly GameHost _host;
    private readonly NetworkSession _session;

    private sealed class Slot
    {
        public int ConnectionId;
        public int PlayerIndex;
        public bool IsLocal;
        public GameObject? Entity;
        public PlayerController? Controller;
        public string DisplayName = string.Empty;
        public HealthComponent? Health;
        public WeaponSystem? Weapon;
        public bool Down;
        public float RespawnTimer;
        public string LastWeaponSignature = string.Empty;
        public int LastHp = -1;
    }

    private sealed class PendingLateJoin
    {
        public int ConnectionId;
        public float SwitchDelay;
        public float ResyncDelay;
        public bool SwitchSent;
    }

    private readonly Dictionary<int, Slot> _slots = new();
    private readonly List<PendingLateJoin> _pendingLateJoins = new();
    private GameObject? _rpcTarget;
    private float _fullStatePushDelay = -1f;
    private int _nextPlayerIndex;
    private float _returnToLobbyTimer = -1f;
    private ArenaGameCoordinator? _coordinator;
    private bool _warnedNoCoordinator;
    private int _lastRosterBroadcastCount = -1;

    /// <summary>
    /// The hosting director for this process (the RPC validator and the
    /// players' <c>[ServerRpc]</c> bodies route through it). Only set while
    /// hosting — never on remote clients.
    /// </summary>
    public static ArenaNetDirector? Active { get; private set; }

    public ArenaNetDirector(GameHost host, NetworkSession session)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        if(!session.IsHosting)
            throw new ArgumentException("ArenaNetDirector only runs on the hosting side of a session.", nameof(session));
    }

    public int PlayerCount => _slots.Count;
    public int MaxPlayers => Math.Max(1, _session.MaxPlayers);

    /// <summary>The host's own player slot index (the loopback slot), or -1 before it exists.</summary>
    public int LocalPlayerIndex
    {
        get
        {
            foreach(var slot in _slots.Values)
            {
                if(slot.IsLocal)
                    return slot.PlayerIndex;
            }
            return -1;
        }
    }

    public override void Initialize()
    {
        Active = this;

        // Server-side ownership validation: a [ServerRpc] is only allowed when
        // it targets an object the sending connection owns (or a local host
        // call). By wire construction the server cannot know intent, so this
        // hook is the authority check (RpcValidationContext.Sender is the
        // server-side connection id, exactly what SetObjectOwner stamps).
        _session.Rpc.ServerRpcValidator = context =>
        {
            if(context.IsLocal)
                return true;
            if(!context.Target.Components.TryGetValue(typeof(NetworkComponent), out var raw)
               || raw is not NetworkComponent networkComponent)
                return false;
            return networkComponent.Ownership == NetworkComponent.NetworkOwnership.PlayerOwner
                   && networkComponent.OwnerPeerId == context.Sender.Value;
        };

        // Connection events: NetworkSession subscribed its own handlers during
        // Host(), so by the time ours run the peer is admitted, has its peer
        // assignment, and existing spawns were already sent to it.
        var serverTransport = _session.ServerTransport;
        if(serverTransport != null)
        {
            serverTransport.PeerConnected += OnPeerConnected;
            serverTransport.PeerDisconnected += OnPeerDisconnected;
        }

        // Connections that already exist (the loopback client connects inside
        // Host(), before this director is created): seed slots for them, the
        // first being the host's own player.
        foreach(var connection in _session.Replication.Connections)
            CreateSlot(connection.Value);

        Log.Info($"[ArenaNet] Director ready: {PlayerCount} existing connection(s), max {MaxPlayers}");
    }

    public override void Shutdown()
    {
        var serverTransport = _session.ServerTransport;
        if(serverTransport != null)
        {
            serverTransport.PeerConnected -= OnPeerConnected;
            serverTransport.PeerDisconnected -= OnPeerDisconnected;
        }
        if(Active == this)
            Active = null;
        _slots.Clear();
        _pendingLateJoins.Clear();
        _rpcTarget = null;
    }

    // ====================================================
    // Per-frame pump (runs before scene updates)
    // ====================================================

    public override void Update(float deltaTime)
    {
        _coordinator = FindCoordinator();
        var matchRunning = _coordinator != null;

        if(_session.IsHosting)
        {
            RefreshRpcTarget();
            if(matchRunning)
                EnsurePlayerEntities();

            if(_fullStatePushDelay >= 0f)
            {
                _fullStatePushDelay -= deltaTime;
                if(_fullStatePushDelay <= 0f)
                {
                    _fullStatePushDelay = -1f;
                    PushFullState();
                }
            }

            TickServerWeapons(deltaTime);
            TickStatePushes();
            TickRespawn(deltaTime);
            TickRoster();
            TickLateJoins(deltaTime);
            TickReturnToLobby(deltaTime);
        }
    }

    private ArenaGameCoordinator? FindCoordinator()
    {
        foreach(var scene in _host.Scenes.GetActiveScenes())
        {
            var coordinator = ArenaRuntimeUtil.FindComponent<ArenaGameCoordinator>(scene);
            if(coordinator != null)
                return coordinator;
        }
        return null;
    }

    // ====================================================
    // Scene-authored RPC target (the networked broadcast goes through it)
    // ====================================================

    private GameObject? FindRpcTarget()
    {
        foreach(var scene in _host.Scenes.GetActiveScenes())
        {
            var hub = ArenaRuntimeUtil.FindComponent<ArenaNetHub>(scene);
            if(hub?.gameObject != null && !hub.gameObject._isDestroyed)
                return hub.gameObject;
        }
        return null;
    }

    /// <summary>
    /// Tracks the active scene's scene-authored RPC target and pushes full HUD
    /// state once when a scene generation becomes current (no runtime hub
    /// entity is spawned anymore).
    /// </summary>
    private void RefreshRpcTarget()
    {
        var target = FindRpcTarget();
        if(ReferenceEquals(target, _rpcTarget))
            return;

        _rpcTarget = target;
        if(target == null)
        {
            _fullStatePushDelay = -1f;
            return;
        }

        // The scene-authored entity carries ArenaNetHub from the scene; attach
        // NetworkComponent if the scene-start helper has not run yet (engine
        // scene deserialization cannot resolve Engine.Networking types). Then
        // front-load the session id and push state after the spawn packet has
        // been announced (next frame when we had to attach here).
        bool attachedNow = ArenaNetRuntime.EnsureRpcTarget(target);
        _session.Replication.RegisterSceneAuthoredNetworkIds();
        _lastRosterBroadcastCount = -1;
        // Always let the replication sweep announce this target's spawn packet
        // first: the client can only resolve RPCs after it has the id mapping,
        // and the spawn must precede the reliable-ordered RPCs on the wire.
        _fullStatePushDelay = 0.15f;
        Log.Info($"[ArenaNet] RPC target ready: '{target.Name}' in scene '{target.ContextScene?.SceneName}'{(attachedNow ? " (NetworkComponent attached)" : string.Empty)}");
    }

    private GameScene? PrimaryScene()
    {
        foreach(var scene in _host.Scenes.GetActiveScenes())
            return scene;
        return null;
    }

    /// <summary>Broadcasts a client RPC through the active scene's scene-authored target; false when none is live yet.</summary>
    private bool Broadcast(string methodName, params object?[] args)
    {
        var target = _rpcTarget;
        if(target == null || target._isDestroyed || _session.Rpc.Role != NetworkRole.Server)
            return false;
        return _session.Rpc.InvokeClientRpc(target, methodName, args);
    }

    // ====================================================
    // Players
    // ====================================================

    private void OnPeerConnected(TransportConnectionId connection)
    {
        var slot = CreateSlot(connection.Value);
        var matchRunning = _coordinator != null;
        if(slot != null && matchRunning)
        {
            SpawnPlayerEntity(slot);
            // Late joiner: the client stayed in the Lobby (pre-match
            // togetherness); aim the scene-authored target RPC at this peer to
            // move it into the running Arena, then resend the world spawns once
            // its scene switch has landed.
            if(!slot.IsLocal)
            {
                _pendingLateJoins.Add(new PendingLateJoin
                {
                    ConnectionId = connection.Value,
                    SwitchDelay = LateJoinSwitchDelaySeconds,
                    ResyncDelay = LateJoinResyncDelaySeconds,
                });
            }
        }
        BroadcastRoster(statusText: "Player joined");
        Log.Info($"[ArenaNet] Peer {connection.Value} joined (player index {slot?.PlayerIndex.ToString() ?? "rejected"}, {(matchRunning ? "late join" : "lobby")})");
    }

    private void OnPeerDisconnected(TransportConnectionId connection, TransportDisconnectReason reason)
    {
        _pendingLateJoins.RemoveAll(pending => pending.ConnectionId == connection.Value);
        if(!_slots.Remove(connection.Value))
            return;
        // The session's own handler (subscribed first) already despawned the
        // leaving peer's owned objects and broadcast the despawn.
        Log.Info($"[ArenaNet] Peer {connection.Value} left ({reason}); {_slots.Count} player(s) remain");
        BroadcastRoster(statusText: "Player left");
    }

    /// <summary>
    /// Drives the late-join handoff: first a targeted <c>SwitchToArenaRpc</c>
    /// on the active scene's RPC target (the peer's temporary Lobby replica
    /// carries <see cref="ArenaNetHub"/>), then a fresh spawn announcement pass
    /// plus state push once the peer's Arena scene is active.
    /// </summary>
    private void TickLateJoins(float deltaTime)
    {
        for(var i = _pendingLateJoins.Count - 1; i >= 0; i--)
        {
            var pending = _pendingLateJoins[i];
            pending.SwitchDelay -= deltaTime;
            if(!pending.SwitchSent && pending.SwitchDelay <= 0f)
            {
                var target = _rpcTarget;
                if(target != null && !target._isDestroyed
                   && _session.Rpc.InvokeTargetRpc(target, new TransportConnectionId(pending.ConnectionId), "SwitchToArenaRpc"))
                {
                    pending.SwitchSent = true;
                    Log.Info($"[ArenaNet] Late join: sent SwitchToArenaRpc to peer {pending.ConnectionId}");
                }
                else
                {
                    pending.SwitchDelay = 0.1f; // target not ready yet; retry
                }
            }

            pending.ResyncDelay -= deltaTime;
            if(pending.ResyncDelay <= 0f)
            {
                _session.Replication.SendSpawnPackets(new TransportConnectionId(pending.ConnectionId));
                PushFullState();
                Log.Info($"[ArenaNet] Late join: spawn resync sent to peer {pending.ConnectionId}");
                _pendingLateJoins.RemoveAt(i);
            }
        }
    }

    /// <summary>Creates a tracking slot per admitted connection; the first is the host's own loopback player.</summary>
    private Slot? CreateSlot(int connectionId)
    {
        if(_slots.ContainsKey(connectionId))
            return _slots[connectionId];
        if(MaxPlayers > 0 && _slots.Count >= MaxPlayers)
        {
            Log.Warning($"[ArenaNet] Connection {connectionId} not tracked: lobby full ({MaxPlayers})");
            return null;
        }

        var slot = new Slot
        {
            ConnectionId = connectionId,
            PlayerIndex = _nextPlayerIndex++,
            IsLocal = _slots.Count == 0, // Host() connects the loopback client before any remote peer can arrive
        };
        if(slot.IsLocal)
            slot.DisplayName = ArenaNetIdentity.SanitizeDisplayName(ArenaNetRuntime.LocalPlayerName, slot.PlayerIndex);
        _slots[connectionId] = slot;
        return slot;
    }

    private void EnsurePlayerEntities()
    {
        foreach(var slot in _slots.Values)
        {
            if(slot.Entity == null || slot.Entity._isDestroyed)
                SpawnPlayerEntity(slot);
        }
    }

    /// <summary>
    /// Client handshake from <see cref="ArenaGameCoordinator"/>: the client's
    /// Arena scene is live again (after the match-start or late-join scene
    /// switch), so re-push full HUD state that the client's Reset wiped.
    /// </summary>
    public void ServerClientArenaReady(PlayerController controller, string playerName)
    {
        var slot = FindSlot(controller);
        if(slot == null)
            return;
        slot.DisplayName = ArenaNetIdentity.SanitizeDisplayName(playerName, slot.PlayerIndex);
        if(slot.Entity != null && !slot.Entity._isDestroyed)
        {
            var identity = slot.Entity.GetComponent<ArenaNetIdentity>();
            if(identity != null)
                identity.DisplayName = slot.DisplayName;
        }
        if(_rpcTarget == null || _rpcTarget._isDestroyed)
            _fullStatePushDelay = 0.15f;
        else
            PushFullState();
        Log.Info($"[ArenaNet] Arena ready from player {slot.PlayerIndex} (peer {slot.ConnectionId}); full state re-pushed");
    }

    private void SpawnPlayerEntity(Slot slot)
    {
        var coordinator = _coordinator;
        var scene = PrimaryScene();
        if(coordinator == null || scene == null || (slot.Entity != null && !slot.Entity._isDestroyed))
            return;

        var spriteRef = $"players:{slot.PlayerIndex % 4}";
        var offset = SpawnOffsetFor(slot.PlayerIndex);
        var spawnPosition = new Vector2(offset.X, offset.Y);

        var entity = scene.Spawn($"NetPlayer_{slot.PlayerIndex}", spawnPosition.X, spawnPosition.Y, true);
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(ArenaVisuals.PlayerSize, ArenaVisuals.PlayerSize);
            transform.WorldPosition = spawnPosition;
        }

        ArenaNetIdentity.AttachReplication(
            entity, ArenaNetIdentity.KindPlayer, slot.PlayerIndex, 1f,
            nameof(TransformComponent), nameof(PlayerController), nameof(ArenaNetIdentity), nameof(SpriteComponent));

        if(slot.IsLocal)
            slot.DisplayName = ArenaNetIdentity.SanitizeDisplayName(ArenaNetRuntime.LocalPlayerName, slot.PlayerIndex);
        else if(string.IsNullOrEmpty(slot.DisplayName))
            slot.DisplayName = ArenaNetIdentity.SanitizeDisplayName(null, slot.PlayerIndex);
        var identity = entity.GetComponent<ArenaNetIdentity>();
        if(identity != null)
            identity.DisplayName = slot.DisplayName;

        var network = entity.GetComponent<NetworkComponent>();
        if(network != null)
            network.Ownership = NetworkComponent.NetworkOwnership.PlayerOwner;

        var health = entity.AddComponent<HealthComponent>();
        health.Configure(ArenaGameCoordinator.PlayerMaxHp, "Player");

        var controller = entity.AddComponent<PlayerController>();
        controller.PlayerId = slot.PlayerIndex;
        controller.Health = health;
        controller.IsServerGhost = !slot.IsLocal;

        var weapon = entity.AddComponent<WeaponSystem>();
        weapon.Health = health;
        weapon.EquipWeapon(coordinator.StartingWeaponRow);
        controller.Weapon = weapon;

        health.Died += _ => OnSlotDied(slot);

        EnemySpawner.BindSprite(entity, spriteRef, scene);

        // Ownership grant LAST: SetObjectOwner re-announces the object, and a
        // client builds its replica from exactly the components that spawn
        // packet carries — granting before the controller exists would bake a
        // controller-less replica on the client forever (no local movement,
        // no [ServerRpc] target).
        _session.SetObjectOwner(entity, new TransportConnectionId(slot.ConnectionId));

        slot.Entity = entity;
        slot.Controller = controller;
        slot.Health = health;
        slot.Weapon = weapon;
        slot.Down = false;
        slot.LastHp = health.CurrentHp;
        slot.LastWeaponSignature = string.Empty;

        coordinator.Players.Add(controller);
        if(slot.IsLocal)
        {
            coordinator.PrimaryPlayer = controller;
            ArenaNetClientHud.LocalPlayerIndex = slot.PlayerIndex;
            var camera = ArenaRuntimeUtil.FindComponent<GameCameraComponent>(scene);
            if(camera != null)
                camera.FollowTarget = entity;
            else
                Log.Error("[ArenaNet] No GameCameraComponent found; the host camera will not follow the player");
        }

        Log.Info($"[ArenaNet] Spawned player entity for slot {slot.PlayerIndex} (peer {slot.ConnectionId}, {(slot.IsLocal ? "host" : "remote")})");
    }

    private static Vector2 SpawnOffsetFor(int playerIndex)
    {
        // Ring the arena center so multiple players never spawn on one spot.
        return playerIndex switch
        {
            1 => new Vector2(-120f, 0f),
            2 => new Vector2(120f, 0f),
            3 => new Vector2(0f, -120f),
            _ => Vector2.Zero,
        };
    }

    private void OnSlotDied(Slot slot)
    {
        slot.Down = true;
        slot.RespawnTimer = ScoreController.RespawnDelaySeconds;

        var alive = 0;
        foreach(var other in _slots.Values)
        {
            if(other.Health != null && !other.Health.IsDead)
                alive++;
        }

        var coordinator = _coordinator;
        coordinator?.Score?.NotifyPlayerDeath(slot.PlayerIndex, alive);
        Broadcast("PlayerDownRpc", slot.PlayerIndex, alive);
        Log.Info($"[ArenaNet] Player {slot.PlayerIndex} died; {alive} alive");
    }

    private void TickRespawn(float deltaTime)
    {
        foreach(var slot in _slots.Values)
        {
            if(!slot.Down || slot.Health == null)
                continue;
            slot.RespawnTimer -= deltaTime;
            if(slot.RespawnTimer > 0f)
                continue;

            slot.Health.Revive();
            slot.Down = false;
            var transform = slot.Entity?.GetComponent<TransformComponent>();
            if(transform != null)
                transform.WorldPosition = Vector2.Zero;
            _coordinator?.Score?.NotifyPlayerRespawned(slot.PlayerIndex);
            Broadcast("PlayerRespawnedRpc", slot.PlayerIndex);
            Log.Info($"[ArenaNet] Player {slot.PlayerIndex} respawned at arena center");
        }
    }

    /// <summary>Basic server-side arena clamp for client-driven positions (anti-teleport baseline).</summary>
    private void TickClamp()
    {
        foreach(var slot in _slots.Values)
        {
            var controller = slot.Controller;
            if(controller == null || !controller.IsServerGhost)
                continue;
            var transform = slot.Entity?.GetComponent<TransformComponent>();
            if(transform == null)
                continue;
            var position = transform.WorldPosition;
            var clamped = new Vector2(
                Math.Clamp(position.X, PlayerController.ArenaMinX, PlayerController.ArenaMaxX),
                Math.Clamp(position.Y, PlayerController.ArenaMinY, PlayerController.ArenaMaxY));
            if(clamped != position)
                transform.WorldPosition = clamped;
        }
    }

    // ====================================================
    // ServerRpc entry points (from the players' [ServerRpc] methods)
    // ====================================================

    /// <summary>
    /// Validates + executes a client's shoot intent: only the owning
    /// connection's controller fires, the server-side weapon state (cooldown,
    /// magazine, reload, ammo) gates it, and the projectiles spawn here in the
    /// authoritative world. Hit checks rewind targets through
    /// <see cref="GetHitPosition"/> (lag compensation).
    /// </summary>
    public void ServerFire(PlayerController controller, Vector2 aim)
    {
        var slot = FindSlot(controller);
        if(slot == null)
        {
            Log.Warning("[ArenaNet] Shoot request from an untracked controller; rejected");
            return;
        }
        if(!controller.IsServerGhost)
            return; // the host's own player fires through the normal input path

        var weapon = slot.Weapon;
        var projectiles = _coordinator?.Projectiles;
        if(weapon == null || projectiles == null)
            return;

        var beforeReloading = weapon.IsReloading;
        var result = weapon.TryFireServer(aim, projectiles);
        if(result.Fired)
        {
            // Host-side: play directly (the RPC body skips on the host to avoid doubling).
            ArenaSounds.Play(PrimaryScene(), result.SoundKey);
            ArenaParticles.SpawnMuzzleFlash(PrimaryScene(), result.Muzzle, aim);
            Broadcast("FireRpc", slot.PlayerIndex, result.Muzzle.X, result.Muzzle.Y, aim.X, aim.Y, result.SoundKey);
        }
        if(!beforeReloading && weapon.IsReloading)
            Broadcast("SfxRpc", ArenaSounds.Reload);
        PushWeaponState(slot);
    }

    public void ServerReload(PlayerController controller)
    {
        var slot = FindSlot(controller);
        if(slot == null || slot.Weapon == null)
            return;
        var before = slot.Weapon.IsReloading;
        slot.Weapon.BeginReloadServer();
        if(!before && slot.Weapon.IsReloading)
        {
            ArenaSounds.Play(PrimaryScene(), ArenaSounds.Reload);
            Broadcast("SfxRpc", ArenaSounds.Reload);
        }
        PushWeaponState(slot);
    }

    /// <summary>Validates + executes a client's slot-switch intent: only an owned
    /// slot is accepted; switching cancels the old weapon's reload (rounds kept)
    /// and pushes the updated inventory HUD state.</summary>
    public void ServerSwitch(PlayerController controller, int slotIndex)
    {
        var slot = FindSlot(controller);
        if(slot == null || slot.Weapon == null)
            return;
        if(slot.Weapon.SwitchServer(slotIndex))
            PushWeaponState(slot);
    }

    private Slot? FindSlot(PlayerController controller)
    {
        foreach(var slot in _slots.Values)
        {
            if(ReferenceEquals(slot.Controller, controller))
                return slot;
        }
        return null;
    }

    /// <summary>Server connection id owning a player slot, or -1 when none (offline/local).</summary>
    public int ConnectionIdForPlayer(int playerIndex)
    {
        foreach(var slot in _slots.Values)
        {
            if(slot.PlayerIndex == playerIndex)
                return slot.ConnectionId;
        }
        return -1;
    }

    /// <summary>
    /// Lag-compensated hit position for <paramref name="targetEntity"/> as seen
    /// by the shooter behind <paramref name="shooterConnectionId"/>. Rewinds on
    /// the server's transform history by
    /// <c>AssumedRoundTripSeconds / 2 + SnapshotInterpolationDelaySnapshots / TickRateHz</c>
    /// (the engine exposes no per-connection RTT on NetworkSession). Local host
    /// shots, offline play, un-networked targets, and missing history fall back
    /// to the live position.
    /// </summary>
    public Vector2 GetHitPosition(GameObject? targetEntity, int shooterConnectionId)
    {
        if(targetEntity == null)
            return Vector2.Zero;

        var liveTransform = targetEntity.GetComponent<TransformComponent>();
        var livePosition = liveTransform?.WorldPosition ?? Vector2.Zero;
        if(!_session.IsHosting || liveTransform == null)
            return livePosition;

        // -1 = no connection (offline/local); host's own player sees the live world.
        if(shooterConnectionId < 0
           || !_slots.TryGetValue(shooterConnectionId, out var shooter)
           || shooter.IsLocal)
            return livePosition;

        if(!_session.Ids.TryGetId(targetEntity.Id, out var networkId))
            return livePosition;

        var tickRate = _session.Replication.TickRateHz;
        var snapshotInterval = 1f / MathF.Max(1f, tickRate);
        var viewAge = AssumedRoundTripSeconds * 0.5f + SnapshotInterpolationDelaySnapshots * snapshotInterval;
        return _session.TryGetHistoricalPosition(networkId, viewAge, out var rewound)
            ? rewound
            : livePosition;
    }

    private void TickServerWeapons(float deltaTime)
    {
        foreach(var slot in _slots.Values)
        {
            if(slot.Controller?.IsServerGhost != true || slot.Weapon == null)
                continue;
            slot.Weapon.TickServer(deltaTime);
        }
        TickClamp();
    }

    // ====================================================
    // State pushes (HUD state, roster, flow)
    // ====================================================

    private void TickStatePushes()
    {
        if(_fullStatePushDelay >= 0f)
            return; // the delayed full-state push will carry health/weapon state
        foreach(var slot in _slots.Values)
        {
            if(slot.Health == null || slot.Weapon == null)
                continue;
            if(slot.Health.CurrentHp != slot.LastHp)
                PushHealthState(slot);
            PushWeaponState(slot);
        }
    }

    private void PushHealthState(Slot slot)
    {
        if(slot.Health == null)
            return;
        slot.LastHp = slot.Health.CurrentHp;
        Broadcast("HealthRpc", slot.PlayerIndex, slot.Health.CurrentHp, slot.Health.MaxHp);
    }

    private void PushWeaponState(Slot slot, bool force = false)
    {
        var weapon = slot.Weapon;
        if(weapon == null)
            return;
        var signature = weapon.BuildStateSignature();
        if(!force && string.Equals(signature, slot.LastWeaponSignature, StringComparison.Ordinal))
            return;
        slot.LastWeaponSignature = signature;
        Broadcast("WeaponRpc", slot.PlayerIndex, weapon.CurrentWeaponName, weapon.MagazineCount,
            weapon.CurrentWeapon?.MagazineSize ?? 0, weapon.AmmoForCurrent, weapon.IsReloading,
            weapon.ActiveSlotIndex, weapon.BuildOwnedNames(), weapon.BuildOwnedMagazines(),
            weapon.BuildOwnedMagazineSizes(), weapon.BuildOwnedAmmoTypes(), weapon.BuildOwnedAmmoPools());
    }

    private void TickRoster()
    {
        if(_fullStatePushDelay >= 0f)
            return; // the delayed full-state push will carry the roster
        if(PlayerCount == _lastRosterBroadcastCount)
            return;
        BroadcastRoster(statusText: null);
    }

    private void BroadcastRoster(string? statusText)
    {
        _lastRosterBroadcastCount = PlayerCount;
        Broadcast("RosterRpc", PlayerCount, MaxPlayers, statusText ?? string.Empty);
    }

    /// <summary>Full state refresh after a scene/target change so replicas and HUDs start coherent.</summary>
    public void PushFullState()
    {
        if(_rpcTarget == null || _rpcTarget._isDestroyed)
            return;

        var score = _coordinator?.Score;
        if(score != null)
        {
            Broadcast("ScoreRpc", score.Score, score.TotalKills);
            Broadcast("WaveRpc", $"Wave {score.WaveNumber}", score.WaveNumber);
        }
        BroadcastRoster(statusText: _coordinator == null ? "Waiting for host to start the match" : string.Empty);
        foreach(var slot in _slots.Values)
        {
            PushHealthState(slot);
            PushWeaponState(slot, force: true);
        }
    }

    public void BroadcastWave(string message, int waveNumber)
    {
        Broadcast("WaveRpc", message, waveNumber);
        Broadcast("SfxRpc", ArenaSounds.Score);
    }

    public void BroadcastScore(int score, int kills) => Broadcast("ScoreRpc", score, kills);

    public void BroadcastPortals(IReadOnlyList<Vector2> points)
    {
        var encoded = string.Join(';', Array.ConvertAll(points.ToArray(), p => $"{p.X:0},{p.Y:0}"));
        Broadcast("PortalSetRpc", encoded);
    }

    public void BroadcastPortalsCleared() => Broadcast("PortalClearRpc");

    public void BroadcastPickup(int playerIndex, string message, string soundKey)
        => Broadcast("PickupRpc", playerIndex, message, soundKey);

    public void BroadcastEnemyDeath(Vector2 position, string? particleKey, string soundKey)
        => Broadcast("ExplosionRpc", position.X, position.Y, particleKey ?? string.Empty, soundKey);

    public void NotifyGameOver()
    {
        Broadcast("GameOverRpc");
        _returnToLobbyTimer = ReturnToLobbyDelaySeconds;
        Log.Info($"[ArenaNet] Game over; returning to the lobby in {ReturnToLobbyDelaySeconds:0}s");
    }

    private void TickReturnToLobby(float deltaTime)
    {
        if(_returnToLobbyTimer < 0f)
            return;
        _returnToLobbyTimer -= deltaTime;
        if(_returnToLobbyTimer > 0f)
            return;
        _returnToLobbyTimer = -1f;

        if(_session.SwitchAllPeers("Lobby"))
            Log.Info("[ArenaNet] SwitchAllPeers sent: returning every peer to Lobby");
        else
            Log.Warning("[ArenaNet] Failed to switch all peers back to Lobby");
    }
}
