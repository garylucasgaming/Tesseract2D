#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Spawns arena enemy entities from <c>Enemies.database</c> rows at chosen
/// spawn points. Created by <see cref="WaveDirector"/> in Start; the director
/// owns the per-wave registry and this spawner keeps the live-enemy registry
/// and death routing (score + drop loot). A plain GameComponent created at
/// runtime (not serialized).
/// </summary>
public class EnemySpawner : GameComponent
{
    public string EnemiesDatabaseName { get; set; } = "Enemies";

    /// <summary>Enemy body spawn offset jitter radius (feel constant).</summary>
    public const float SpawnJitter = 30f;

    public int SpawnedTotal { get; private set; }

    /// <summary>Live enemies for projectile collision; owned by WaveDirector.</summary>
    public List<ArenaEnemyBrain> ActiveEnemies { get; } = new();

    /// <summary>Current player list (wired by the coordinator via WaveDirector).</summary>
    public IReadOnlyList<PlayerController>? Players { get; set; }

    public ScoreController? Score { get; set; }
    public PickupSpawner? Pickups { get; set; }

    private Random _random = new();

    public WaveDirector? Director { get; set; }

    /// <summary>Spawns one enemy from a row at a world position; returns its brain.</summary>
    public ArenaEnemyBrain? SpawnEnemy(string rowName, Vector2 position)
    {
        var scene = gameObject?.ContextScene;
        var row = ArenaRuntimeUtil.FindRow<ArenaEnemyDataComponent>(scene, EnemiesDatabaseName, rowName);
        if(scene == null || row == null || gameObject == null || gameObject._isDestroyed)
        {
            Log.Info($"[Arena] EnemySpawner: unknown enemy row '{rowName}'");
            return null;
        }

        var jitter = new Vector2(
            (float)(_random.NextDouble() * 2.0 - 1.0) * SpawnJitter,
            (float)(_random.NextDouble() * 2.0 - 1.0) * SpawnJitter);
        var spawnPosition = position + jitter;

        var entity = scene.Spawn(
            $"Enemy_{row.DisplayName}_{SpawnedTotal}",
            spawnPosition.X,
            spawnPosition.Y,
            true);
        var transform = entity.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Center;
            transform.Scale = Vector2.One;
            // Size is finalized by ArenaEnemyBrain.Configure from the row Scale.
            transform.Size = new Vector2(
                ProjectileSystem.EnemyBaseRadius * 2f * MathF.Max(0.1f, row.Scale),
                ProjectileSystem.EnemyBaseRadius * 2f * MathF.Max(0.1f, row.Scale));
            transform.WorldPosition = spawnPosition;
        }

        var brain = entity.AddComponent<ArenaEnemyBrain>();
        brain.RowName = row.DisplayName;
        brain.Configure(this);

        BindSprite(entity, row.EnemySprite, scene, DrawLayer.Background, ArenaVisuals.DepthEnemy);

        // Networking: server-spawned enemies replicate their transform, synced
        // SpriteComponent appearance + scale identity; the AI itself never runs
        // on a client (the replica carries no brain — it is not in the synced set).
        ArenaNetIdentity.AttachReplication(
            entity, ArenaNetIdentity.KindEnemy, -1, MathF.Max(0.1f, row.Scale),
            nameof(TransformComponent), nameof(ArenaNetIdentity), nameof(SpriteComponent));

        SpawnedTotal++;
        ActiveEnemies.Add(brain);
        return brain;
    }

    /// <summary>
    /// Binds a row's <c>&lt;sheet&gt;:&lt;slice&gt;</c> sprite ref onto a
    /// SpriteComponent, only when the sheet's texture XNB is built (content is
    /// built by the editor; until then enemies stay invisible and quiet).
    /// </summary>
    public static void BindSprite(GameObject entity, string? spriteRef, GameScene scene)
        => BindSprite(entity, spriteRef, scene, DrawLayer.Default, 0f);

    /// <summary>
    /// Same binding with an explicit draw-order tier: SortingLayer + the role's
    /// LayerDepth band from <see cref="ArenaVisuals"/>. Every runtime role uses
    /// its own band so no two roles share a depth.
    /// </summary>
    public static void BindSprite(GameObject entity, string? spriteRef, GameScene scene, DrawLayer sortingLayer, float layerDepth)
    {
        var parsed = ArenaRuntimeUtil.ParseSpriteRef(spriteRef);
        if(parsed == null)
            return;
        if(!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", parsed.Value.Sheet))
            return;

        var sprite = entity.GetComponent<SpriteComponent>();
        if(sprite == null)
            sprite = entity.AddComponent<SpriteComponent>();
        sprite.SpriteSheetPath = parsed.Value.Sheet;
        sprite.SliceIndex = parsed.Value.Slice;
        sprite.SortingLayer = sortingLayer;
        sprite.LayerDepth = layerDepth;
    }

    /// <summary>Called by a brain when it dies. Routes score + loot drop and
    /// reports to the wave director.</summary>
    public void OnEnemyDied(ArenaEnemyBrain brain, bool scoreAwarded)
    {
        ActiveEnemies.Remove(brain);
        Director?.OnEnemyDied(brain, scoreAwarded);
    }

    public void Tick(float deltaTime)
    {
        // Registry hygiene: drop destroyed brains.
        for(var i = ActiveEnemies.Count - 1; i >= 0; i--)
        {
            var brain = ActiveEnemies[i];
            if(brain == null || brain.gameObject == null || brain.gameObject._isDestroyed)
                ActiveEnemies.RemoveAt(i);
        }
    }
}
