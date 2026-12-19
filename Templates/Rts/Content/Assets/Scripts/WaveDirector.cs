#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Scripted enemy wave director driven by Waves.database. Spawns composition
/// groups from prefabs on a timer/interval and orders each wave through one
/// shared flow field toward the player Command Center (Tier 3 showcase).
/// </summary>
public class WaveDirector : ScriptComponent
{
    public string DatabaseName = "Waves";
    public float SpawnSpread = 7f;

    public IReadOnlyList<RtsWaveDataComponent> Waves => _waves;
    public int CurrentWaveIndex { get; private set; } = -1;
    public int WavesStartedCount => _wavesStarted;
    public int SpawnedCount { get; private set; }
    public float NextWaveTimer => _nextWaveTimer;
    public bool IsSpawningWave => _spawnQueue.Count > 0;
    public bool AllWavesSpawned => _wavesStarted >= _waves.Count && _spawnQueue.Count == 0;
    public string ActiveWaveName => CurrentWaveIndex >= 0 && CurrentWaveIndex < _waves.Count ? _waves[CurrentWaveIndex].DisplayName : string.Empty;
    public int ActiveEnemyCount { get; private set; }
    public GameObject? LastSpawnedEntity { get; private set; }
    public bool FlowFieldOrderIssued { get; private set; }

    private readonly List<RtsWaveDataComponent> _waves = new();
    private readonly Queue<string> _spawnQueue = new();
    private int _wavesStarted;
    private float _nextWaveTimer;
    private float _spawnTimer;
    private RtsWaveDataComponent? _activeWave;
    private bool _initialized;
    private int _spawnSerial;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        var scene = gameObject?.ContextScene;
        RtsRuntime.Ensure(scene);
        Initialize(scene);
    }

    private void Initialize(GameScene? scene)
    {
        if (_initialized) return;
        _initialized = true;
        _waves.Clear();
        var database = RtsRuntimeUtil.FindDatabase(scene, DatabaseName);
        if (database != null)
        {
            foreach (var row in database.ComponentDatabase.Values)
            {
                if (row is RtsWaveDataComponent wave)
                    _waves.Add(wave);
            }
            _waves.Sort((a, b) => RtsNameComparer.Compare(a.DisplayName, b.DisplayName));
        }
        _nextWaveTimer = _waves.Count > 0 ? MathF.Max(0.1f, _waves[0].DelayBeforeStart) : float.MaxValue;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        if (RtsRuntimeUtil.IsPaused(scene)) return; // shell pause gates the wave director
        var runtime = RtsRuntime.Ensure(scene);
        if (runtime == null) return;
        Initialize(scene);
        if (_waves.Count == 0 || runtime.Phase != RtsPhase.Playing) return;

        CountActiveEnemies(scene);
        TickSpawnQueue(scene);

        if (_wavesStarted < _waves.Count)
        {
            _nextWaveTimer -= FrameDt;
            if (_nextWaveTimer <= 0f)
                StartNextWave(scene);
        }
    }

    private float FrameDt => DeltaTime;

    /// <summary>Test/cheat hook: start the next scheduled wave immediately.</summary>
    public void TriggerNextWaveNow()
    {
        var scene = gameObject?.ContextScene;
        if (scene == null || _waves.Count == 0 || _wavesStarted >= _waves.Count) return;
        StartNextWave(scene);
    }

    private void StartNextWave(GameScene scene)
    {
        if (_wavesStarted >= _waves.Count) return;
        var wave = _waves[_wavesStarted];
        _wavesStarted++;
        CurrentWaveIndex = _wavesStarted - 1;
        _activeWave = wave;
        var runtime = RtsRuntime.Ensure(scene);
        if (runtime != null)
            runtime.WavesStarted = Math.Max(runtime.WavesStarted, _wavesStarted);
        ActiveWaveName.ToString();

        _spawnQueue.Clear();
        var names = wave.UnitNames ?? new List<string>();
        var counts = wave.UnitCounts ?? new List<int>();
        for (var i = 0; i < names.Count; i++)
        {
            var count = i < counts.Count ? Math.Max(0, counts[i]) : 1;
            for (var n = 0; n < count; n++)
                _spawnQueue.Enqueue(names[i]);
        }
        _spawnTimer = 0f;

        // Timer for the next wave is measured from this wave's start.
        if (_wavesStarted < _waves.Count)
            _nextWaveTimer = MathF.Max(0.1f, _waves[_wavesStarted].DelayBeforeStart);
        else
            _nextWaveTimer = float.MaxValue;

        RtsRuntimeUtil.PlaySfx(scene, "SfxWaveHorn");
        RtsRuntimeUtil.ShowMessage(scene, $"{wave.DisplayName} incoming!", 2.5f);
    }

    private void TickSpawnQueue(GameScene scene)
    {
        if (_spawnQueue.Count == 0) return;
        _spawnTimer -= FrameDt;
        if (_spawnTimer > 0f) return;
        var interval = MathF.Max(0.05f, _activeWave?.SpawnInterval ?? 0.5f);
        _spawnTimer = interval;
        var unitName = _spawnQueue.Dequeue();
        SpawnWaveUnit(scene, unitName);
    }

    private void SpawnWaveUnit(GameScene scene, string unitName)
    {
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null) return;
        Vector2 spawnWorld;
        var spawnPoint = RtsRuntimeUtil.FindEntity(scene, "EnemySpawn");
        if (spawnPoint?.GetComponent<TransformComponent>() is { } spawnTransform)
            spawnWorld = spawnTransform.WorldPosition;
        else if (_activeWave != null)
            spawnWorld = RtsRuntimeUtil.CellCenter(map, _activeWave.SpawnCellX, _activeWave.SpawnCellY);
        else
            spawnWorld = RtsRuntimeUtil.CellCenter(map, 56, 11);

        // Deterministic small ring scatter so units do not stack at the camp gate.
        var angle = (_spawnSerial * 2.39996f);
        var radius = SpawnSpread * (0.4f + 0.6f * ((_spawnSerial % 5) / 5f));
        spawnWorld += new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius;
        _spawnSerial++;

        var prefabName = string.IsNullOrWhiteSpace(unitName) ? "Raider" : unitName;
        var unitGo = RtsRuntimeUtil.SpawnPrefab(scene, prefabName, spawnWorld);
        if (unitGo == null) return;
        var unitTransform = unitGo.GetComponent<TransformComponent>();
        if (unitTransform != null)
            unitTransform.WorldPosition = spawnWorld;
        var unit = unitGo.GetComponent<UnitController>();
        if (unit != null)
        {
            var target = FindWaveTarget(scene);
            if (target != null)
            {
                var targetTransform = target.GetComponent<TransformComponent>();
                if (targetTransform != null)
                {
                    unit.OrderMove(targetTransform.WorldPosition, useFlowField: true);
                    FlowFieldOrderIssued = true;
                }
            }
        }

        LastSpawnedEntity = unitGo;
        SpawnedCount++;
    }

    private static GameObject? FindWaveTarget(GameScene scene)
    {
        var cc = RtsRuntimeUtil.FindEntity(scene, "CommandCenter");
        if (cc != null && cc.GetComponent<Producer>() is { IsDestroyed: false })
            return cc;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive) continue;
            if (entity.GetComponent<UnitController>() is { IsPlayer: true, IsDead: false })
                return entity;
            if (entity.GetComponent<Producer>() is { IsPlayer: true, IsDestroyed: false, UnderConstruction: false })
                return entity;
        }
        return null;
    }

    private void CountActiveEnemies(GameScene scene)
    {
        var count = 0;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive) continue;
            var unit = entity.GetComponent<UnitController>();
            if (unit != null && unit.Faction == "Red" && !unit.IsDead)
                count++;
        }
        ActiveEnemyCount = count;
    }
}
