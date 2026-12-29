#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;

/// <summary>
/// Server-ready wave director for the ArenaShooter template (the RaidDirector
/// analog). Reads <c>Waves.database</c> rows in order, escalates spawn points
/// via <see cref="ArenaWaveDataComponent.SpawnerCount"/>, dribbles enemies out
/// at <see cref="ArenaWaveDataComponent.SpawnInterval"/>, and advances on
/// wave-complete (all wave enemies dead) after a short intermission. Wave
/// announcements are exposed as a plain event/callback — phase 2.5's HUD
/// consumes it without any UI dependency here.
/// <para>
/// Attached scene-authored (like Survival's RaidDirector) so the script system
/// ticks it; everything it creates at runtime is ticked manually from Update.
/// <b>Networking phase:</b> the whole director is server-side — it early-outs
/// on a joined client (the <see cref="ArenaGameCoordinator.IsServer"/> gate),
/// and every announcement is mirrored to clients through the
/// <see cref="ArenaNetDirector"/> hub (wave text, score, spawn portals).
/// Clients receive enemy spawns via replication, not from this class.
/// </para>
/// </summary>
public class WaveDirector : ScriptComponent
{
    public string DatabaseName { get; set; } = "Waves";
    public string SpawnPointPrefix { get; set; } = "SpawnPoint_";

    /// <summary>Seconds before the first wave starts (feel constant).</summary>
    public float FirstWaveDelay { get; set; } = 2.5f;

    /// <summary>Intermission between waves in seconds (feel constant).</summary>
    public float IntermissionSeconds { get; set; } = 4f;

    public int CurrentWaveNumber { get; private set; }
    public string CurrentWaveName { get; private set; } = string.Empty;
    public int AliveWaveEnemies { get; private set; }
    public bool WaveInProgress { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    /// <summary>HUD hook (no UI dependency): message + wave number.</summary>
    public event Action<string, int>? WaveAnnounced;

    private enum WaveState { WaitingToStart, Spawning, Fighting, Intermission, Exhausted }

    private WaveState _state = WaveState.WaitingToStart;
    private float _stateTimer;
    private List<ArenaWaveDataComponent> _waveRows = new();
    private int _waveIndex;
    private List<ArenaEnemyDataComponent>? _enemyRows;
    private Queue<string> _spawnQueue = new();
    private List<Vector2> _spawnPoints = new();
    private int _spawnPointCursor;
    private float _spawnTimer;
    private EnemySpawner? _spawner;
    private ArenaGameCoordinator? _coordinator;

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        RefreshRows();
        EnsureSpawner();
        _state = WaveState.WaitingToStart;
        _stateTimer = FirstWaveDelay;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene == null || !ArenaRuntimeUtil.IsPlaying(scene) || ArenaRuntimeUtil.IsPaused(scene))
            return;

        // Authority gate: waves/enemies exist only in the server world. On a
        // joined client this director stays inert (its scene-authored Start
        // still ran, but nothing advances past WaitingToStart).
        var coordinator = Coordinator;
        if(coordinator != null && !coordinator.IsServer)
            return;

        EnsureSpawner();
        if(_spawner == null)
            return;

        // Hub references can come up after this director's Start (script start
        // order is not guaranteed), so refresh them every tick — cheap sets.
        _spawner.Players = coordinator?.Players;
        _spawner.Score = coordinator?.Score;
        _spawner.Pickups = coordinator?.PickupSpawner;

        var deltaTime = DeltaTime;

        switch(_state)
        {
            case WaveState.WaitingToStart:
                _stateTimer -= deltaTime;
                if(_stateTimer <= 0f)
                    BeginNextWave();
                break;

            case WaveState.Spawning:
                TickSpawning(deltaTime);
                break;

            case WaveState.Fighting:
                if(AliveWaveEnemies <= 0)
                    CompleteWave();
                break;

            case WaveState.Intermission:
                _stateTimer -= deltaTime;
                if(_stateTimer <= 0f)
                    BeginNextWave();
                break;

            case WaveState.Exhausted:
                // All wave rows done: stay on the last wave until networking
                // phase adds victory/loop handling. Keep the wave alive.
                break;
        }

        TickEnemies(deltaTime);
    }

    /// <summary>Called by <see cref="EnemySpawner"/> when a brain dies.</summary>
    public void OnEnemyDied(ArenaEnemyBrain brain, bool scoreAwarded)
    {
        AliveWaveEnemies = Math.Max(0, AliveWaveEnemies - 1);
        if(!scoreAwarded)
            return;

        var row = brain.Row;
        var coordinator = _coordinator ??= FindCoordinator();
        if(row != null)
        {
            coordinator?.Score?.RegisterKill(row);
            ArenaSounds.Play(gameObject?.ContextScene, ArenaSounds.Score);
            // Network mirror: the shared score chase on every client's HUD.
            var score = coordinator?.Score;
            if(score != null)
                ArenaNetRuntime.DirectorOf(gameObject?.ContextScene)?.BroadcastScore(score.Score, score.TotalKills);
        }
        coordinator?.PickupSpawner?.MaybeSpawnDrop(brain.Position);
    }

    public IReadOnlyList<Vector2> SpawnPoints => _spawnPoints;

    /// <summary>All live enemies across the current wave (coordinator reads this
    /// for projectile collision).</summary>
    public IReadOnlyList<ArenaEnemyBrain> SpawnerEnemies
        => _spawner?.ActiveEnemies ?? (IReadOnlyList<ArenaEnemyBrain>)Array.Empty<ArenaEnemyBrain>();

    private void RefreshRows()
    {
        var scene = gameObject?.ContextScene;
        _waveRows = ArenaRuntimeUtil.AllRows<ArenaWaveDataComponent>(scene, DatabaseName)
            .OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _enemyRows = ArenaRuntimeUtil.AllRows<ArenaEnemyDataComponent>(scene, "Enemies");
        if(_waveRows.Count == 0)
            Log.Error("[Arena] WaveDirector: no Waves rows found");
    }

    private void EnsureSpawner()
    {
        if(_spawner != null && gameObject != null && !gameObject._isDestroyed)
            return;
        if(gameObject == null || gameObject._isDestroyed)
            return;

        _spawner = gameObject.GetComponent<EnemySpawner>();
        if(_spawner == null)
        {
            _spawner = gameObject.AddComponent<EnemySpawner>();
            _spawner.Director = this;
            _spawner.Players = Coordinator?.Players;
            _spawner.Score = Coordinator?.Score;
            _spawner.Pickups = Coordinator?.PickupSpawner;
        }
    }

    private ArenaGameCoordinator? Coordinator => _coordinator ??= FindCoordinator();

    private ArenaGameCoordinator? FindCoordinator()
    {
        var scene = gameObject?.ContextScene;
        var coordinator = ArenaRuntimeUtil.FindComponent<ArenaGameCoordinator>(scene);
        _coordinator = coordinator;
        return coordinator;
    }

    private void BeginNextWave()
    {
        if(_waveRows.Count == 0)
            RefreshRows();
        if(_waveRows.Count == 0)
        {
            _state = WaveState.Exhausted;
            return;
        }

        if(_waveIndex >= _waveRows.Count)
        {
            // Loop back to wave 1 with everything still alive (victory screen
            // is deferred to the networking phase).
            _waveIndex = 0;
        }

        var wave = _waveRows[_waveIndex];
        _waveIndex++;
        CurrentWaveNumber++;
        CurrentWaveName = wave.DisplayName ?? $"Wave{CurrentWaveNumber}";

        BuildSpawnQueue(wave);
        ChooseSpawnPoints(wave.SpawnerCount);
        // Portal showpiece: pulse the ACTIVE spawn point set for this wave
        // (detached again on wave complete / when the set changes next wave).
        ArenaParticles.SyncSpawnPortals(gameObject?.ContextScene, _spawnPoints);

        AliveWaveEnemies = _spawnQueue.Count;
        _spawnTimer = 0f;
        WaveInProgress = true;
        _state = WaveState.Spawning;

        LastMessage = $"Wave {CurrentWaveNumber} started ({AliveWaveEnemies} enemies)";
        Log.Info($"[Arena] {LastMessage} across {Math.Max(1, _spawnPoints.Count)} spawn points");
        WaveAnnounced?.Invoke($"Wave {CurrentWaveNumber}", CurrentWaveNumber);
        // Network mirror: wave banner + the active portal set on every client.
        ArenaNetRuntime.DirectorOf(gameObject?.ContextScene)?.BroadcastWave(LastMessage, CurrentWaveNumber);
        ArenaNetRuntime.DirectorOf(gameObject?.ContextScene)?.BroadcastPortals(_spawnPoints);
    }

    private void BuildSpawnQueue(ArenaWaveDataComponent wave)
    {
        _spawnQueue = new Queue<string>();
        AppendCount(_spawnQueue, "Crawler", wave.CrawlerCount);
        AppendCount(_spawnQueue, "Skitterer", wave.SkittererCount);
        AppendCount(_spawnQueue, "Bruiser", wave.BruiserCount);
        AppendCount(_spawnQueue, "Bomber", wave.BomberCount);

        // Shuffle for variety.
        var queue = _spawnQueue.ToList();
        var random = new Random();
        for(var i = queue.Count - 1; i > 0; i--)
        {
            var swap = random.Next(i + 1);
            (queue[i], queue[swap]) = (queue[swap], queue[i]);
        }
        _spawnQueue = new Queue<string>(queue);
    }

    private void AppendCount(Queue<string> queue, string rowName, int count)
    {
        for(var i = 0; i < count; i++)
            queue.Enqueue(rowName);
    }

    /// <summary>Picks N random distinct SpawnPoint_* entities for this wave.</summary>
    private void ChooseSpawnPoints(int spawnerCount)
    {
        var scene = gameObject?.ContextScene;
        var candidates = new List<Vector2>();
        if(scene?.Entities != null)
        {
            foreach(var entity in scene.Entities.GetSerializableEntities())
            {
                if(entity == null || entity._isDestroyed)
                    continue;
                if(entity.Name == null || !entity.Name.StartsWith(SpawnPointPrefix, StringComparison.Ordinal))
                    continue;
                var transform = entity.GetComponent<TransformComponent>();
                if(transform == null)
                    continue;
                candidates.Add(transform.WorldPosition);
            }
        }

        if(candidates.Count == 0)
        {
            Log.Error("[Arena] WaveDirector: no SpawnPoint_* entities found; falling back to arena center");
            candidates.Add(Vector2.Zero);
        }

        // Wave 01 pacing (LevelDesign.md §5.2): open deterministically from the
        // south portal (SpawnPoint_S) so the tutorial wave enters up-screen.
        // Later waves keep the uniform random pick below.
        if(CurrentWaveNumber == 1 && candidates.Remove(new Vector2(0f, 712f)))
        {
            candidates.Clear();
            candidates.Add(new Vector2(0f, 712f));
        }

        var random = new Random();
        var wanted = Math.Clamp(spawnerCount, 1, candidates.Count);
        var chosen = new List<Vector2>(wanted);
        for(var i = 0; i < wanted; i++)
        {
            var pick = random.Next(candidates.Count);
            chosen.Add(candidates[pick]);
            candidates.RemoveAt(pick);
        }

        _spawnPoints = chosen;
        _spawnPointCursor = 0;
    }

    private void TickSpawning(float deltaTime)
    {
        var wave = _waveIndex > 0 && _waveIndex <= _waveRows.Count ? _waveRows[_waveIndex - 1] : null;
        if(wave == null)
        {
            _state = WaveState.Fighting;
            return;
        }

        _spawnTimer -= deltaTime;
        if(_spawnTimer > 0f || _spawnQueue.Count == 0)
        {
            if(_spawnQueue.Count == 0)
                _state = WaveState.Fighting;
            return;
        }

        var spawner = _spawner;
        if(spawner == null)
            return;

        var rowName = _spawnQueue.Dequeue();
        var point = NextSpawnPoint();
        var brain = spawner.SpawnEnemy(rowName, point);
        if(brain == null)
            AliveWaveEnemies = Math.Max(0, AliveWaveEnemies - 1);

        _spawnTimer = MathF.Max(0.05f, wave.SpawnInterval);
    }

    private Vector2 NextSpawnPoint()
    {
        if(_spawnPoints.Count == 0)
            return Vector2.Zero;
        var point = _spawnPoints[_spawnPointCursor % _spawnPoints.Count];
        _spawnPointCursor++;
        return point;
    }

    private void CompleteWave()
    {
        WaveInProgress = false;
        LastMessage = $"Wave {CurrentWaveNumber} complete";
        Log.Info($"[Arena] {LastMessage}; intermission {IntermissionSeconds:0.0}s");
        ArenaSounds.Play(gameObject?.ContextScene, ArenaSounds.Score);
        ArenaParticles.ClearSpawnPortals(gameObject?.ContextScene);
        WaveAnnounced?.Invoke($"Wave {CurrentWaveNumber} cleared", CurrentWaveNumber);
        ArenaNetRuntime.DirectorOf(gameObject?.ContextScene)?.BroadcastWave(LastMessage, CurrentWaveNumber);
        ArenaNetRuntime.DirectorOf(gameObject?.ContextScene)?.BroadcastPortalsCleared();
        _state = WaveState.Intermission;
        _stateTimer = IntermissionSeconds;
    }

    private void TickEnemies(float deltaTime)
    {
        var spawner = _spawner;
        if(spawner == null)
            return;
        spawner.Tick(deltaTime);
        var players = Coordinator?.Players ?? (IReadOnlyList<PlayerController>)Array.Empty<PlayerController>();
        foreach(var brain in spawner.ActiveEnemies.ToList())
        {
            if(brain == null || brain.IsDead || brain.gameObject == null || brain.gameObject._isDestroyed)
                continue;
            brain.Tick(deltaTime, players);
        }
    }
}
