#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

/// <summary>
/// Top-level glue for the arena layer. Scene-authored ScriptComponent (like
/// Survival's WorldGen): its Start creates the local player entity at the
/// arena center, wires the camera follow target, and builds the runtime hub
/// (ProjectileSystem, PickupSpawner, ScoreController); its Update ticks every
/// runtime gameplay component.
/// <para>
/// <b>Authority gate (networking phase):</b> every spawning/damage/wave/pickup
/// system lives behind <see cref="IsServer"/> — "hosting a session, or no
/// session at all". Three modes:
/// <list type="bullet">
/// <item><b>Offline</b> (no session): exactly the pre-networking behavior —
/// one local player, local spawn/damage/score, respawn placeholder, no
/// NetworkComponents anywhere.</item>
/// <item><b>Host</b> (session hosting): the runtime hub is created but
/// players come from <see cref="ArenaNetDirector"/> (one per connection,
/// ownership PlayerOwner); remote players' weapons are advanced server-side
/// and their shoot/reload intents arrive as <c>[ServerRpc]</c>s. Client
/// transforms arrive via ClientSync writes and are clamped server-side.</item>
/// <item><b>Client</b> (session joined): nothing here spawns. The coordinator
/// finds its locally-owned replica each tick (OwnerPeerId == its assigned
/// peer id), moves/aims it locally (client prediction, server-corrected),
/// dresses networked replicas from their <see cref="ArenaNetIdentity"/>,
/// and routes shoot/reload to the server via RPCs. HUD state comes from the
/// hub's <c>[ClientRpc]</c> broadcasts through <see cref="ArenaNetClientHud"/>.</item>
/// </list>
/// </para>
/// <para>
/// Why manual ticking: runtime-spawned entities carrying plain GameComponents
/// are not driven by the script system's query set (Survival documents the
/// same constraint in WorldGen.Update — that's why it ticks EnemyBrain there).
/// </para>
/// </summary>
public class ArenaGameCoordinator : ScriptComponent
{
    /// <summary>Player base HP (feel constant; a stats row is a phase-3 candidate).</summary>
    public const int PlayerMaxHp = 100;

    public string PlayerEntityName { get; set; } = "Player";
    public string StartingWeaponRow { get; set; } = "Pistol";

    /// <summary>Sprite ref for the local player (<c>sheet:slice</c> into the
    /// players sheet; the slot index colors networked players 0–3).</summary>
    public string PlayerSpriteRef { get; set; } = "players:0";

    public List<PlayerController> Players { get; } = new();
    public PlayerController? PrimaryPlayer { get; set; }
    public ProjectileSystem? Projectiles { get; private set; }
    public PickupSpawner? PickupSpawner { get; private set; }
    public ScoreController? Score { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    /// <summary>True when a network session exists (host or client).</summary>
    public bool IsNetworked { get; private set; }

    /// <summary>
    /// The authority gate: hosting, or no session at all. Wave/enemy/projectile/
    /// pickup logic runs only on the server side; on a client everything in
    /// this class is inert except the local-replica tick and RPC intents.
    /// </summary>
    public bool IsServer { get; private set; } = true;

    private ArenaNetDirector? Net => ArenaNetRuntime.DirectorOf(gameObject?.ContextScene);

    /// <summary>Client-path state (null on servers/offline).</summary>
    private PlayerController? _localReplica;
    private int _localReplicaIndex = -1;
    private float _fireSendTimer;
    private float _dressTimer;
    private bool _arenaReadyNotified;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;

        var scene = gameObject?.ContextScene;
        if(scene == null)
            return;

        ArenaNetRuntime.EnsureRpcTarget(gameObject);
        var session = ArenaNetRuntime.SessionOf(scene);
        IsNetworked = session != null;
        IsServer = ArenaNetRuntime.IsServerAuthority(scene);
        if(IsNetworked)
        {
            ArenaNetClientHud.Reset();
            if(IsServer)
                ArenaNetClientHud.LocalPlayerIndex = Net?.LocalPlayerIndex ?? -1;
        }

        if(IsServer)
        {
            // Offline: the classic single local player. Networked host: the
            // director owns player creation (one entity per connection, the
            // host's own loopback client included).
            if(!IsNetworked && PrimaryPlayer == null)
                CreateLocalPlayer(scene);

            Projectiles ??= gameObject!.AddComponent<ProjectileSystem>();
            Score ??= gameObject!.AddComponent<ScoreController>();
            // Networked lives are real: game over when every player is dead.
            // The director schedules the return to the lobby on game over.
            if(IsNetworked)
            {
                Score.GameOverEnabled = true;
                Score.GameOverReached += OnGameOverReached;
            }
            PickupSpawner ??= gameObject!.AddComponent<PickupSpawner>();
        }

        HookWaveDirector(scene);
        // Dressing gate (BindSprite convention): scene-authored dressing sprites
        // would retry their sheet texture load every frame while the tiles XNB
        // is unbuilt, so strip them until the editor builds content once.
        if(!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", ArenaVisuals.TileSheet))
            StripDressingSprites(scene);
        Log.Info($"[Arena] Coordinator ready: mode {(IsNetworked ? (IsServer ? "host" : "client") : "offline")}, weapon '{StartingWeaponRow}'");
    }

    private void OnGameOverReached()
    {
        Log.Info("[Arena] Game over: all players dead");
        Net?.NotifyGameOver();
    }

    /// <summary>
    /// Removes the SpriteComponents from Dress_*/Decor_* entities when the
    /// tiles sheet is not built yet (same rule as EnemySpawner.BindSprite:
    /// an unbuilt project stays invisible instead of spamming per-frame asset
    /// load errors from the render system's retry pass).
    /// </summary>
    private void StripDressingSprites(GameScene scene)
    {
        var stripped = 0;
        if(scene.Entities == null)
            return;
        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var name = entity.Name ?? string.Empty;
            if(!name.StartsWith("Dress_", StringComparison.Ordinal) &&
               !name.StartsWith("Decor_", StringComparison.Ordinal))
                continue;
            if(entity.GetComponent<SpriteComponent>() == null)
                continue;
            entity.RemoveComponent<SpriteComponent>();
            stripped++;
        }
        if(stripped > 0)
            Log.Info($"[Arena] Dressing sprites stripped on {stripped} entities (tiles sheet not built yet)");
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null || !ArenaRuntimeUtil.IsPlaying(scene) || ArenaRuntimeUtil.IsPaused(scene))
            return;

        var deltaTime = DeltaTime;

        if(!IsServer)
        {
            TickClient(deltaTime, scene);
            return;
        }

        // --- Server-authoritative tick (offline or host) ---
        if(Projectiles == null)
            return;


        // Player + weapon state (movement, aim, shooting). Server ghosts (a
        // remote client's player) are client-driven: their transforms arrive
        // via ClientSync, their weapon cooldowns advance in the director.
        foreach(var player in Players)
        {
            if(player == null)
                continue;
            if(player.gameObject == null || player.gameObject._isDestroyed)
            {
                ArenaGunVisual.Remove(player);
                ArenaNameTags.Remove(player);
                continue;
            }
            if(player.IsServerGhost)
            {
                // Remote players' transforms/aim arrive from their owning client;
                // the server-side avatar still shows a held weapon at that aim.
                ArenaGunVisual.UpdateFor(player);
                ArenaNameTags.UpdateFor(player);
                continue;
            }
            player.Tick(deltaTime);
            player.Weapon?.Tick(deltaTime, Projectiles);
            ArenaNameTags.UpdateFor(player);
        }

        Projectiles.Tick(deltaTime, WaveEnemies());
        PickupSpawner?.Tick(deltaTime, Players);
        ArenaCrosshair.Update(scene, PrimaryPlayer);

        if(IsNetworked)
            TickRespawnPlaceholder(deltaTime); // no-op; respawns are director-owned when networked
        else
            HandleRespawnTimer(deltaTime);
        TickStatusLog(deltaTime);
    }

    // ====================================================
    // Client path (joined session; runs nothing authoritative)
    // ====================================================

    private void TickClient(float deltaTime, GameScene scene)
    {
        var session = ArenaNetRuntime.SessionOf(scene);
        if(session == null)
            return;

        FindLocalReplica(scene, session);
        NotifyArenaReady(session);

        // Locally-owned replica: client-predicted movement/aim (the owning
        // client writes it; snapshots correct it). Remote replicas are
        // server-driven and never ticked here.
        if(_localReplica != null && _localReplica.gameObject != null && !_localReplica.gameObject._isDestroyed)
            _localReplica.Tick(deltaTime);
        ArenaNameTags.UpdateFor(_localReplica);

        // Aim crosshair follows the local replica's aim source (mouse / right stick).
        ArenaCrosshair.Update(scene, _localReplica);

        // Remote player replicas: keep their held weapon sprite glued to the
        // replicated transform + synced aim (weapon sprite ref rides ArenaNetIdentity).
        for(var i = _remoteReplicas.Count - 1; i >= 0; i--)
        {
            var replica = _remoteReplicas[i];
            if(replica == null || replica.gameObject == null || replica.gameObject._isDestroyed)
            {
                ArenaGunVisual.Remove(replica);
                ArenaNameTags.Remove(replica);
                _remoteReplicas.RemoveAt(i);
                continue;
            }
            ArenaGunVisual.UpdateFor(replica);
            ArenaNameTags.UpdateFor(replica);
        }

        // Replica layout pass: sprites (sheet/slice) now arrive synced on
        // SpriteComponent, but draw-order band + body size are template layout
        // rules still applied from ArenaNetIdentity.
        _dressTimer -= deltaTime;
        if(_dressTimer <= 0f)
        {
            _dressTimer = 0.25f;
            DressReplicas(scene);
        }

        TickFireIntent(deltaTime, session);
    }

    /// <summary>
    /// Client scene-ready handshake: once the local replica exists the client
    /// can resolve RPCs in this Arena generation, so ask the host for a full HUD
    /// state push (the host's one-shot match-start push can land before Start's
    /// Reset).
    /// </summary>
    private void NotifyArenaReady(Engine.Networking.Session.NetworkSession session)
    {
        if(_arenaReadyNotified || _localReplica == null
           || _localReplica.gameObject == null || _localReplica.gameObject._isDestroyed)
            return;
        if(session.Rpc.InvokeServerRpc(_localReplica.gameObject, "NotifyArenaReadyRpc", ArenaNetRuntime.LocalPlayerName ?? string.Empty))
            _arenaReadyNotified = true;
    }

    private void FindLocalReplica(GameScene scene, Engine.Networking.Session.NetworkSession session)
    {
        if(_localReplica != null && _localReplica.gameObject != null && !_localReplica.gameObject._isDestroyed)
            return;

        var assigned = session.AssignedPeerId;
        if(assigned == null)
        {
            LogReplicaProbe("waiting for the peer assignment");
            return;
        }
        _assignedProbe = assigned.Value;

        if(_localReplica != null)
            ArenaNameTags.Remove(_localReplica);
        _localReplica = null;
        _localReplicaIndex = -1;
        if(scene.Entities == null)
            return;

        var scanned = 0;
        var playerReplicas = 0;
        foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(Engine.Networking.Replication.NetworkComponent)))
        {
            if(entity == null || entity._isDestroyed)
                continue;
            scanned++;
            if(!entity.Components.TryGetValue(typeof(Engine.Networking.Replication.NetworkComponent), out var raw)
               || raw is not Engine.Networking.Replication.NetworkComponent network)
                continue;
            var identity = entity.GetComponent<ArenaNetIdentity>();
            if(identity == null || identity.NetKind != ArenaNetIdentity.KindPlayer)
                continue;
            playerReplicas++;
            LogReplicaProbeOnce(entity.Name ?? "?", network.Ownership.ToString(), network.OwnerPeerId?.ToString() ?? "none");
            if(network.Ownership != Engine.Networking.Replication.NetworkComponent.NetworkOwnership.PlayerOwner
               || network.OwnerPeerId != assigned.Value)
                continue;

            _localReplica = entity.GetComponent<PlayerController>();
            if(_localReplica == null)
                continue;

            _localReplicaIndex = identity.PlayerIndex;
            ArenaNetClientHud.LocalPlayerIndex = identity.PlayerIndex;

            var camera = ArenaRuntimeUtil.FindComponent<GameCameraComponent>(scene);
            if(camera != null)
                camera.FollowTarget = entity;
            else
                Log.Error("[Arena] No GameCameraComponent found; camera will not follow the local replica");

            Log.Info($"[Arena] Local player replica found: slot {identity.PlayerIndex} entity '{entity.Name}'");
            return;
        }

        LogReplicaProbe($"no owned replica yet (networked {scanned}, player replicas {playerReplicas}, my peer {assigned.Value})");
    }

    /// <summary>Slow-drip probe log so a missing replica is diagnosable without spam.</summary>
    private void LogReplicaProbe(string reason)
    {
        _replicaProbeTimer -= DeltaTime;
        if(_replicaProbeTimer > 0f)
            return;
        _replicaProbeTimer = 2f;
        Log.Info($"[Arena] Local replica probe: {reason}");
    }

    /// <summary>One-time-per-entity ownership detail for the replica probe.</summary>
    private void LogReplicaProbeOnce(string entityName, string ownership, string ownerPeerId)
    {
        var key = $"{entityName}|{ownership}|{ownerPeerId}";
        if(!_replicaProbeLogged.Add(key))
            return;
        Log.Info($"[Arena] Replica detail: '{entityName}' ownership {ownership}, owner peer {ownerPeerId} (my peer {_assignedProbe})");
    }

    private readonly HashSet<string> _replicaProbeLogged = new();
    private int _assignedProbe;

    private float _replicaProbeTimer;

    /// <summary>Remote player replicas tracked for per-tick held-weapon updates.</summary>
    private readonly List<PlayerController> _remoteReplicas = new();

    /// <summary>
    /// Layout pass for server-spawned replicas (idempotent): tracks remote
    /// players for held-weapon updates, binds the template draw-order bands on
    /// the synced SpriteComponent, and sets the replica body size/origin from
    /// <see cref="ArenaNetIdentity.ReplicaBodySize"/>. The sprite sheet/slice
    /// itself is replicated by the engine's SpriteComponent sync.
    /// </summary>
    private void DressReplicas(GameScene scene)
    {
        if(scene.Entities == null)
            return;

        foreach(var entity in scene.Entities.GetEntitiesWithComponent(typeof(Engine.Networking.Replication.NetworkComponent)))
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var identity = entity.GetComponent<ArenaNetIdentity>();
            if(identity == null)
                continue;

            if(identity.NetKind == ArenaNetIdentity.KindPlayer)
            {
                // Track non-local player replicas once so their gun sprite follows
                // the replicated transform every tick.
                var controller = entity.GetComponent<PlayerController>();
                if(controller != null && !ReferenceEquals(controller, _localReplica) && !_remoteReplicas.Contains(controller))
                    _remoteReplicas.Add(controller);
            }

            // Same draw-order bands as the server-side bindings.
            var sprite = entity.GetComponent<SpriteComponent>();
            if(sprite != null)
            {
                sprite.SortingLayer = DrawLayer.Background;
                sprite.LayerDepth = identity.NetKind switch
                {
                    ArenaNetIdentity.KindPlayer => ArenaVisuals.DepthPlayer,
                    ArenaNetIdentity.KindEnemy => ArenaVisuals.DepthEnemy,
                    ArenaNetIdentity.KindPickup => ArenaVisuals.DepthPickup,
                    ArenaNetIdentity.KindProjectile => ArenaVisuals.DepthProjectile,
                    _ => 0f,
                };
            }

            var size = identity.ReplicaBodySize;
            var transform = entity.GetComponent<TransformComponent>();
            if(transform != null && size > 0f)
            {
                transform.Origin = TransformComponent.TransformOrigin.Center;
                transform.Scale = Vector2.One;
                transform.Size = new Vector2(size, size);
            }
        }
    }

    /// <summary>Shoot/reload intents: input is read only for the locally-owned
    /// replica; the authoritative fire check runs server-side (SendRpcRequest
    /// is a reliable request, the server validates cooldown/magazine/ammo).
    /// Autotest join mode additionally drives a slow orbit + rotating fire so
    /// the two-instance smoke test exercises the PlayerOwner ClientSync write
    /// path and the [ServerRpc] fire path without a human at the keyboard.</summary>
    private void TickFireIntent(float deltaTime, Engine.Networking.Session.NetworkSession session)
    {
        // Weapon-slot keys are edge-triggered, so poll them before the fire-send
        // throttle early-out (a press during the throttle window must not drop).
        // Mouse wheel uses the same switch intent: derive next/prev slot from the
        // cached HUD inventory (the server still validates the target slot).
        if(_localReplica != null && _localReplica.gameObject != null)
        {
            var switched = false;
            var switchSlot = ReadSwitchSlot();
            if(switchSlot >= 0)
            {
                session.Rpc.InvokeServerRpc(_localReplica.gameObject, "RequestSwitchRpc", switchSlot);
                switched = true;
            }

            var scroll = Input.ScrollDelta;
            if(!switched && scroll != 0
               && ArenaNetClientHud.TryGetLocalInventory(out var activeSlot, out var ownedCount)
               && ownedCount > 1)
            {
                var step = scroll > 0 ? 1 : -1;
                var targetSlot = ((activeSlot + step) % ownedCount + ownedCount) % ownedCount;
                session.Rpc.InvokeServerRpc(_localReplica.gameObject, "RequestSwitchRpc", targetSlot);
            }
        }

        _fireSendTimer -= deltaTime;
        if(_fireSendTimer > 0f)
            return;

        if(ArenaNetRuntime.AutotestJoinAddress != null && _localReplica != null)
        {
            _autotestOrbitAngle += 0.35f;
            var orbit = new Vector2(MathF.Cos(_autotestOrbitAngle), MathF.Sin(_autotestOrbitAngle)) * 150f;
            var transform = _localReplica.gameObject?.GetComponent<TransformComponent>();
            if(transform != null && !_localReplica.IsDead)
            {
                // Fresh local writes on the locally-owned object: the
                // replication system sends them up as ClientSync and the
                // server's authoritative copy follows.
                transform.WorldPosition = orbit;
            }
            var aim = new Vector2(MathF.Cos(_autotestOrbitAngle * 2f), MathF.Sin(_autotestOrbitAngle * 2f));
            if(session.Rpc.InvokeServerRpc(_localReplica.gameObject!, "RequestShootRpc", aim.X, aim.Y))
                _fireSendTimer = 0.6f;
            return;
        }

        if(Input.IsDown("Shoot") && _localReplica != null)
        {
            var aim = _localReplica.AimDirection;
            if(session.Rpc.InvokeServerRpc(_localReplica.gameObject!, "RequestShootRpc", aim.X, aim.Y))
                _fireSendTimer = ArenaNetDirector.ClientFireSendInterval;
            return;
        }

        if(Input.WasPressed("Reload") && _localReplica != null)
        {
            session.Rpc.InvokeServerRpc(_localReplica.gameObject!, "RequestReloadRpc");
            _fireSendTimer = ArenaNetDirector.ClientFireSendInterval;
        }
    }

    private static int ReadSwitchSlot()
    {
        if(Input.WasPressed(Keys.D1) || Input.WasPressed(Keys.NumPad1))
            return 0;
        if(Input.WasPressed(Keys.D2) || Input.WasPressed(Keys.NumPad2))
            return 1;
        if(Input.WasPressed(Keys.D3) || Input.WasPressed(Keys.NumPad3))
            return 2;
        return -1;
    }

    private float _autotestOrbitAngle;

    // ====================================================
    // Offline/shared glue
    // ====================================================

    /// <summary>Lightweight headless-verification ticker: one status line every
    /// few seconds with entity counts (also consumed by phase 2.5 debugging).</summary>
    private void TickStatusLog(float deltaTime)
    {
        _statusLogTimer -= deltaTime;
        if(_statusLogTimer > 0f)
            return;
        _statusLogTimer = 5f;

        var enemies = WaveEnemies();
        var player = PrimaryPlayer;
        var playerInfo = player == null || player.gameObject == null || player.gameObject._isDestroyed
            ? "none"
            : $"id{player.PlayerId} hp{player.Health?.CurrentHp ?? 0}/{player.Health?.MaxHp ?? 0} @({player.Position.X:0},{player.Position.Y:0})";
        var pickups = PickupSpawner?.LivePickupCount ?? 0;
        Log.Info($"[Arena] status: mode {(IsNetworked ? (IsServer ? "host" : "client") : "offline")} wave {Score?.WaveNumber ?? 0} alive-enemies {enemies.Count} projectiles {Projectiles?.LiveCount ?? 0} pickups {pickups} players {Players.Count} [{playerInfo}]");
    }

    private float _statusLogTimer = 5f;

    private void CreateLocalPlayer(GameScene scene)
    {
        var player = scene.Spawn(PlayerEntityName, 0f, 0f, true);
        var transform = player.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            transform.Size = new Vector2(ArenaVisuals.PlayerSize, ArenaVisuals.PlayerSize);
            transform.WorldPosition = Vector2.Zero;
        }

        var health = player.AddComponent<HealthComponent>();
        health.Configure(PlayerMaxHp, PlayerEntityName);
        health.Died += OnPlayerHealthDepleted;

        var controller = player.AddComponent<PlayerController>();
        controller.PlayerId = 0; // offline single player
        controller.Health = health;

        var weapon = player.AddComponent<WeaponSystem>();
        weapon.Health = health;
        weapon.EquipWeapon(StartingWeaponRow);
        controller.Weapon = weapon;

        EnemySpawner.BindSprite(player, PlayerSpriteRef, scene, DrawLayer.Background, ArenaVisuals.DepthPlayer);

        Players.Add(controller);
        PrimaryPlayer = controller;

        // Camera follow (GameCameraComponent.FollowTarget, engine CameraSystem).
        var camera = ArenaRuntimeUtil.FindComponent<GameCameraComponent>(scene);
        if(camera != null)
            camera.FollowTarget = player;
        else
            Log.Error("[Arena] No GameCameraComponent found; camera will not follow the player");
    }

    private void HookWaveDirector(GameScene scene)
    {
        var director = ArenaRuntimeUtil.FindComponent<WaveDirector>(scene);
        if(director == null)
        {
            Log.Error("[Arena] No WaveDirector found on the Arena scene");
            return;
        }
        director.WaveAnnounced += OnWaveAnnounced;
        _director = director;
    }

    private WaveDirector? _director;

    private void OnWaveAnnounced(string message, int waveNumber)
    {
        // Server-side: mirror into the score/wave HUD state. Clients get the
        // same announcement through the hub (WaveDirector broadcasts it).
        if(IsServer)
        {
            Score?.SetWaveNumber(waveNumber);
            LastMessage = message;
            Log.Info($"[Arena] Wave announcement: {message} (wave {waveNumber})");
        }
    }

    private void OnPlayerHealthDepleted(HealthComponent health)
    {
        var alive = 0;
        foreach(var player in Players)
        {
            if(player == null || player.Health == null || player.Health.IsDead)
                continue;
            alive++;
        }

        Score?.NotifyPlayerDeath(0, alive);
        // Offline: the player respawns after ScoreController's delay.
    }

    /// <summary>Networked respawns are director-owned (all slots uniformly), so
    /// the coordinator's local respawn timer stays offline-only.</summary>
    private void TickRespawnPlaceholder(float deltaTime)
    {
        // Intentionally empty: placeholder name kept so the offline call site
        // reads clearly next to HandleRespawnTimer.
    }

    private void HandleRespawnTimer(float deltaTime)
    {
        var score = Score;
        if(score == null || !score.Tick(deltaTime))
            return;

        var player = PrimaryPlayer;
        if(player?.Health == null)
            return;

        player.Health.Revive();
        var transform = player.gameObject?.GetComponent<TransformComponent>();
        if(transform != null)
            transform.WorldPosition = Vector2.Zero;
        score.NotifyPlayerRespawned(player.PlayerId);
        Log.Info($"[Arena] Player {player.PlayerId} respawned at arena center");
    }

    private IReadOnlyList<ArenaEnemyBrain> WaveEnemies()
        => _director?.SpawnerEnemies ?? (IReadOnlyList<ArenaEnemyBrain>)Array.Empty<ArenaEnemyBrain>();
}
