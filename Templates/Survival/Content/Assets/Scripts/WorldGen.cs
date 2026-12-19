#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Procedural multi-z world generator and centerpiece of the Survival
/// template. Samples the bound 3D <c>.noise</c> fields (terrain3d, ores,
/// shafts) once per layer for all 8 logical z levels (z0 deepest Magma
/// Depths .. z7 Surface) and fills a <see cref="SurvivalWorldSource"/> that
/// the scene's five stacked display maps render through the engine tile-source
/// seam. Slope columns picked from the shaft noise are forced walkable on
/// every layer and flagged with <see cref="TileDataComponent.IsSlope"/> so
/// point-and-click layered pathfinding can cross z levels there.
/// Resource nodes, natural fauna and the player spawn deterministically from
/// the seed.
/// </summary>
public class WorldGen : ScriptComponent
{
    public int Seed { get; set; } = 1337;

    public bool AutoGenerate { get; set; } = true;

    public int SlopeCount { get; set; } = 4;

    public string TerrainNoiseEntity { get; set; } = "NoiseTerrain";
    public string OreNoiseEntity { get; set; } = "NoiseOres";
    public string ShaftNoiseEntity { get; set; } = "NoiseShafts";

    public bool Generated { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public Point SpawnCell { get; private set; }
    public List<Point> SlopeColumns { get; } = new();
    public SurvivalWorldSource? Source { get; private set; }
    public string LastMessage { get; private set; } = string.Empty;

    private float FrameDt => DeltaTime;
    private const float SeedOffsetX = 13.37f;
    private const float SeedOffsetY = 7.91f;

    // Visual tile keys into terrain_tiles.sprsheet (matches painted tiles).
    private static readonly Dictionary<string, int> TerrainVisualSlices = new(StringComparer.OrdinalIgnoreCase)
    {
        // Grid value 0 is the renderer's empty-cell sentinel (TileDisplayResolver
        // skips gridVal <= 0), so grass maps to slice 2 (grass_flowers) instead of
        // atlas slice 0; all painted cells use a nonzero visual index.
        ["Grass"] = 2,        // grass_flowers
        ["Dirt"] = 4,         // dirt
        ["Water"] = 16,       // water
        ["Stone"] = 12,       // stone
        ["CaveFloor"] = 28,   // cave_floor
        ["CaveRock"] = 30,    // cave_wall
        ["MagmaFloor"] = 29,  // cave_floor_alt
        ["Lava"] = 32,        // lava
        ["CopperOre"] = 36,   // ore_copper
        ["IronOre"] = 37,     // ore_iron
        ["Wall"] = 21,        // wall_stone
    };

    /// <summary>
    /// Visual slice index for a terrain row name, shared with building
    /// teardown (<see cref="SurvivalRuntimeUtil.DestroyBuilding"/>) so restored
    /// cells render like worldgen-painted cells. Grid value 0 is the
    /// renderer's empty-cell sentinel, so grass (and any unmapped row) uses a
    /// nonzero fallback.
    /// </summary>
    public static int VisualSliceFor(string tileName)
    {
        var slice = TerrainVisualSlices.TryGetValue(tileName, out var index) ? index : 1;
        return slice <= 0 ? 1 : slice;
    }

    public override void Start()
    {
        if(!IsActive)
            IsActive = true;
        if(AutoGenerate)
            Generate(Seed);
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if(scene?.Context?.PlayState != true)
            return;

        // Professional shell (plan doc 35 §8): worldgen/respawn ticks and the
        // enemy-brain sweep freeze while the pause overlay owns gameplay.
        if(SurvivalRuntimeUtil.IsPaused(scene))
            return;

        // EnemyBrain is a plain GameComponent ticked here instead of living
        // inside ScriptComponentSystem's query set: runtime enemy spawns during
        // play would otherwise invalidate the script system's iteration set.
        var entities = scene.Entities.GetSerializableEntities();
        foreach(var entity in entities)
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var brain = entity.GetComponent<EnemyBrain>();
            if(brain != null && brain.isEnabled)
                brain.Tick(FrameDt);
        }
    }

    public bool Generate(int seed)
    {
        var scene = gameObject?.ContextScene;
        if(scene?.SceneMaps == null || scene.SceneMaps.Count < ZLevelController.DefaultDisplaySlotCount)
        {
            LastMessage = "WorldGen requires five display maps";
            return false;
        }

        Width = scene.SceneMaps[0]?.Width ?? 0;
        Height = scene.SceneMaps[0]?.Height ?? 0;
        if(Width <= 0 || Height <= 0)
        {
            LastMessage = "WorldGen maps have no dimensions";
            return false;
        }

        if(!TryResolveSampler(scene, TerrainNoiseEntity, "worldgen/terrain3d", out var terrainSampler) ||
           !TryResolveSampler(scene, OreNoiseEntity, "worldgen/ores", out var oreSampler) ||
           !TryResolveSampler(scene, ShaftNoiseEntity, "worldgen/shafts", out var shaftSampler))
        {
            LastMessage = "WorldGen noise graph resolution failed";
            return false;
        }

        Seed = seed;
        var terrainRows = ResolveTerrainRows(scene);
        var resourcesRows = ResolveResourceRows(scene);
        if(terrainRows.Count == 0)
        {
            LastMessage = "TerrainTiles database unavailable";
            return false;
        }

        // Remove runtime-generated entities from any previous seed before clearing.
        SurvivalRuntimeUtil.DestroyEntitiesWithPrefix(scene, "Resource_");
        SurvivalRuntimeUtil.DestroyEntitiesWithPrefix(scene, "Enemy_");
        SurvivalRuntimeUtil.DestroyEntitiesWithPrefix(scene, "Building_");

        var source = new SurvivalWorldSource(Width, Height, Math.Max(1, scene.SceneMaps[0]?.TileSize ?? 16));
        Source = source;

        var shaderSeedX = seed * SeedOffsetX;
        var shaderSeedY = seed * SeedOffsetY;

        // 1. Slope columns: one Worley sample grid evaluated at a fixed z, so
        // the same (x, y) ramp/stair cells align on every layer (decomposable
        // cross-z travel via TileDataComponent.IsSlope).
        var slopeCandidates = new List<(Point Cell, float Value)>(Width * Height);
        for(var y = 0; y < Height; y++)
        {
            for(var x = 0; x < Width; x++)
            {
                var value = shaftSampler!.Sample01(x + shaderSeedX, y + shaderSeedY, 0.37f);
                slopeCandidates.Add((new Point(x, y), value));
            }
        }
        slopeCandidates.Sort((a, b) => b.Value.CompareTo(a.Value));

        SlopeColumns.Clear();
        var minSpacing = Math.Max(6, Math.Min(Width, Height) / 5);
        foreach(var candidate in slopeCandidates)
        {
            if(SlopeColumns.Count >= Math.Max(1, SlopeCount))
                break;
            if(SlopeColumns.Any(existing => Math.Abs(existing.X - candidate.Cell.X) + Math.Abs(existing.Y - candidate.Cell.Y) < minSpacing))
                continue;
            SlopeColumns.Add(candidate.Cell);
        }
        if(SlopeColumns.Count == 0)
            SlopeColumns.Add(new Point(Width / 2, Height / 2));

        // Main slope column = nearest map centre; player spawns two cells west
        // of it inside the carved walkable landing.
        var centre = new Vector2(Width * 0.5f, Height * 0.5f);
        var orderedColumns = SlopeColumns
            .OrderBy(cell => Vector2.DistanceSquared(new Vector2(cell.X, cell.Y), centre))
            .ToList();
        SlopeColumns.Clear();
        SlopeColumns.AddRange(orderedColumns);
        source.SlopeColumns.Clear();
        source.SlopeColumns.AddRange(orderedColumns);
        var mainSlope = SlopeColumns[0];
        SpawnCell = new Point(
            Math.Clamp(mainSlope.X - 2, 1, Width - 2),
            Math.Clamp(mainSlope.Y, 1, Height - 2));
        var slopeSet = new HashSet<Point>(SlopeColumns);

        // 2. Per-z 3D noise sampling, slice filling and resource/fauna spawning.
        for(var z = 0; z < SurvivalWorldSource.LayerCount; z++)
        {
            var density = new float[Width, Height];
            var ore = new float[Width, Height];
            var allDensity = new List<float>(Width * Height);
            var allOre = new List<float>(Width * Height);

            for(var y = 0; y < Height; y++)
            {
                for(var x = 0; x < Width; x++)
                {
                    var ax = x + shaderSeedX;
                    var ay = y + shaderSeedY;
                    var d = terrainSampler!.Sample01(ax, ay, z * 1.7f + 0.25f);
                    var o = oreSampler!.Sample01(ax, ay, z * 2.3f + 0.6f);
                    density[x, y] = d;
                    ore[x, y] = o;
                    allDensity.Add(d);
                    allOre.Add(o);
                }
            }

            var pDensity = BuildQuantiles(allDensity);
            var pOre = BuildQuantiles(allOre);
            var floorCells = new List<(int X, int Y, string Tile)>();
            var oreNodes = new List<(int X, int Y, string Row)>();

            for(var y = 0; y < Height; y++)
            {
                for(var x = 0; x < Width; x++)
                {
                    var cell = new Point(x, y);
                    var isSlope = slopeSet.Contains(cell);
                    var nearSlope = SlopeColumns.Any(s => Math.Abs(s.X - x) <= 2 && Math.Abs(s.Y - y) <= 2);
                    var tile = ChooseTerrainTile(z, x, y, density[x, y], ore[x, y], pDensity, pOre, nearSlope, isSlope, out var oreNode);

                    if(isSlope)
                    {
                        PaintSlopeTile(source, z, terrainRows, x, y);
                        oreNode = null;
                    }
                    else
                    {
                        PaintTile(source, terrainRows, z, x, y, tile);
                        if(oreNode != null)
                            oreNodes.Add((x, y, oreNode));
                        else if(!nearSlope && IsWalkableTile(tile))
                            floorCells.Add((x, y, tile));
                    }
                }
            }

            if(z == SurvivalWorldSource.SurfaceZ)
                SpawnSurfaceResources(scene, source, z, floorCells, resourcesRows);
            else if(SurvivalWorldSource.IsCavernLayer(z))
                SpawnCavernResources(scene, source, z, floorCells, oreNodes, resourcesRows);
            else
                SpawnMagmaResources(scene, source, z, floorCells, oreNodes, resourcesRows);
        }

        // 3. Natural fauna on underground layers.
        SpawnFauna(scene, source, "CaveCrawler", 5, 4, "floor", "cave");
        SpawnFauna(scene, source, "CaveCrawler", 4, 3, "floor", "cave");
        SpawnFauna(scene, source, "DeepStalker", 1, 2, "floor", "magma");

        // 4. Place the player at the Surface spawn cell.
        var player = SurvivalRuntimeUtil.GetPlayer(scene);
        if(player != null)
        {
            var spawnLogical = source.CellCenter(SpawnCell.X, SpawnCell.Y);
            var playerZ = player.GetComponent<ZLevelComponent>() ?? player.AddComponent<ZLevelComponent>();
            playerZ.Z = SurvivalWorldSource.SurfaceZ;
            playerZ.LogicalPosition = spawnLogical;
            SurvivalRuntimeUtil.ApplyDisplay(scene, player, SurvivalWorldSource.SurfaceZ, spawnLogical);
            SurvivalRuntimeUtil.FindEntity(scene, "MoveController")?.GetComponent<ClickMoveController>()?.ResyncFromComponent();
        }

        // Re-point the display stack at the fresh source and refresh entities.
        SurvivalRuntimeUtil.FindComponent<ZLevelController>(scene)?.RefreshView();

        Generated = true;
        LastMessage = $"Generated world seed {seed} ({SurvivalWorldSource.LayerCount} z layers, {SlopeColumns.Count} slopes)";
        return true;
    }

    // ------------------------------------------------------------------
    // Noise sampler resolution
    // ------------------------------------------------------------------

    private static bool TryResolveSampler(GameScene scene, string entityName, string fallbackKey, out NoiseGraphSampler? sampler)
    {
        sampler = null;
        var entity = SurvivalRuntimeUtil.FindEntity(scene, entityName);
        var noiseComponent = entity?.GetComponent<NoiseComponent>();
        if(noiseComponent != null && noiseComponent.TryGetSampler(out sampler, scene.Context) && sampler != null)
            return true;

        var graph = NoiseGraph.TryLoad(fallbackKey, scene.Context);
        if(graph == null)
            return false;

        try
        {
            sampler = new NoiseGraphSampler(graph, scene.Context);
            return true;
        }
        catch
        {
            sampler = null;
            return false;
        }
    }

    private static Dictionary<string, TileDataComponent> ResolveTerrainRows(GameScene scene)
    {
        var rows = new Dictionary<string, TileDataComponent>(StringComparer.OrdinalIgnoreCase);
        var database = SurvivalRuntimeUtil.FindDatabase(scene, "TerrainTiles");
        if(database == null)
            return rows;
        foreach(var row in database.ComponentDatabase.Values)
        {
            if(row is TileDataComponent tile && !string.IsNullOrWhiteSpace(tile.DisplayName))
                rows[tile.DisplayName] = tile;
        }
        return rows;
    }

    private static Dictionary<string, ResourceNodeDataComponent> ResolveResourceRows(GameScene scene)
    {
        var rows = new Dictionary<string, ResourceNodeDataComponent>(StringComparer.OrdinalIgnoreCase);
        var database = SurvivalRuntimeUtil.FindDatabase(scene, "Resources");
        if(database == null)
            return rows;
        foreach(var row in database.ComponentDatabase.Values.OfType<ResourceNodeDataComponent>())
        {
            if(!string.IsNullOrWhiteSpace(row.DisplayName))
                rows[row.DisplayName] = row;
        }
        return rows;
    }

    // ------------------------------------------------------------------
    // Terrain rule selection (template rules, not engine code)
    // ------------------------------------------------------------------

    private static string BandFloor(int z)
    {
        if(SurvivalWorldSource.IsSurfaceLayer(z))
            return "Grass";
        if(SurvivalWorldSource.IsCavernLayer(z))
            return "CaveFloor";
        return "MagmaFloor";
    }

    private static string ChooseTerrainTile(
        int z,
        int x,
        int y,
        float density,
        float ore,
        float[] pDensity,
        float[] pOre,
        bool nearSlope,
        bool isSlope,
        out string? oreNode)
    {
        oreNode = null;
        if(isSlope || nearSlope)
            return BandFloor(z);

        if(SurvivalWorldSource.IsSurfaceLayer(z))
        {
            if(density < pDensity[10])
                return "Water";
            if(density < pDensity[68])
                return "Grass";
            if(density < pDensity[82])
                return "Dirt";
            return "Stone";
        }

        if(SurvivalWorldSource.IsCavernLayer(z))
        {
            var rock = density > pDensity[35] || MathF.Abs(density - 0.5f) < 0.03f;
            if(ore >= pOre[99] && rock)
            {
                oreNode = "IronVein";
                return "IronOre";
            }
            if(ore >= pOre[98])
            {
                oreNode = "CopperVein";
                return "CopperOre";
            }
            return rock ? "CaveRock" : "CaveFloor";
        }

        // Magma Depths: denser rock, lava pools in the low band, richest ore.
        if(density < pDensity[15])
            return "Lava";
        var magmaRock = density > pDensity[32];
        if(ore >= pOre[98])
        {
            oreNode = "RichIronVein";
            return "IronOre";
        }
        return magmaRock ? "CaveRock" : "MagmaFloor";
    }

    private static bool IsWalkableTile(string tile)
        => tile is "Grass" or "Dirt" or "CaveFloor" or "MagmaFloor";

    private static void PaintTile(
        SurvivalWorldSource source,
        Dictionary<string, TileDataComponent> rows,
        int z,
        int x,
        int y,
        string tileName)
    {
        if(!rows.TryGetValue(tileName, out var row) || row == null)
            return;
        var slice = VisualSliceFor(tileName);
        source.SetCell(x, y, z, slice, row);
    }

    private static void PaintSlopeTile(
        SurvivalWorldSource source,
        int z,
        Dictionary<string, TileDataComponent> rows,
        int x,
        int y)
    {
        if(!rows.TryGetValue(BandFloor(z), out var baseRow) || baseRow == null)
            return;

        // Clone the floor row so the worldgen flag never mutates the shared
        // database row, then mark this cell as a slope for layered nav.
        var slope = (TileDataComponent)baseRow.Clone();
        slope.IsSlope = true;
        slope.Tags ??= new List<string>();
        if(!SurvivalRuntimeUtil.ContainsIgnoreCase(slope.Tags, "slope"))
            slope.Tags.Add("slope");
        source.SetCell(x, y, z, SurvivalWorldSource.SlopeVisualSlice, slope);
    }

    private static float[] BuildQuantiles(List<float> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        var quantiles = new float[101];
        for(var i = 0; i <= 100; i++)
        {
            var index = Math.Clamp((int)MathF.Round(sorted.Length * (i / 100f)) - 1, 0, Math.Max(0, sorted.Length - 1));
            if(i == 0)
                index = 0;
            quantiles[i] = sorted.Length > 0 ? sorted[index] : 0f;
        }
        return quantiles;
    }

    // ------------------------------------------------------------------
    // Resource node / fauna spawners
    // ------------------------------------------------------------------

    private void SpawnSurfaceResources(
        GameScene scene,
        SurvivalWorldSource source,
        int z,
        List<(int X, int Y, string Tile)> floorCells,
        Dictionary<string, ResourceNodeDataComponent> rows)
    {
        var grass = floorCells.Where(c => c.Tile == "Grass" || c.Tile == "Dirt").ToList();
        if(grass.Count == 0)
            return;

        SpawnTopNodes(scene, source, grass, rows, "Tree", 24, 11, z);
        SpawnTopNodes(scene, source, grass, rows, "StoneOutcrop", 10, 23, z);
        SpawnTopNodes(scene, source, grass, rows, "FiberBush", 14, 37, z);
        SpawnTopNodes(scene, source, grass, rows, "BerryBush", 10, 41, z);
    }

    private void SpawnCavernResources(
        GameScene scene,
        SurvivalWorldSource source,
        int z,
        List<(int X, int Y, string Tile)> floorCells,
        List<(int X, int Y, string Row)> oreNodes,
        Dictionary<string, ResourceNodeDataComponent> rows)
    {
        SpawnTopNodes(scene, source, floorCells, rows, "Mushroom", 4, (uint)(53 + z * 17), z);
        foreach(var (x, y, rowName) in oreNodes)
            SpawnNode(scene, source, rowName, x, y, z, rows);
    }

    private void SpawnMagmaResources(
        GameScene scene,
        SurvivalWorldSource source,
        int z,
        List<(int X, int Y, string Tile)> floorCells,
        List<(int X, int Y, string Row)> oreNodes,
        Dictionary<string, ResourceNodeDataComponent> rows)
    {
        foreach(var (x, y, rowName) in oreNodes)
            SpawnNode(scene, source, rowName, x, y, z, rows);
        SpawnTopNodes(scene, source, floorCells, rows, "Mushroom", 2, (uint)(61 + z * 19), z);
    }

    private void SpawnTopNodes(
        GameScene scene,
        SurvivalWorldSource source,
        List<(int X, int Y, string Tile)> candidates,
        Dictionary<string, ResourceNodeDataComponent> rows,
        string rowName,
        int count,
        uint salt,
        int z)
    {
        if(candidates.Count == 0)
            return;
        var ordered = candidates
            .OrderBy(c => CellHash(Seed, c.X, c.Y, salt))
            .Take(Math.Min(count, candidates.Count));
        foreach(var cell in ordered)
            SpawnNode(scene, source, rowName, cell.X, cell.Y, z, rows);
    }

    private void SpawnNode(
        GameScene scene,
        SurvivalWorldSource source,
        string rowName,
        int x,
        int y,
        int z,
        Dictionary<string, ResourceNodeDataComponent> rows)
    {
        if(!rows.TryGetValue(rowName, out var row) || row == null)
            return;

        var logicalPosition = source.CellCenter(x, y);
        var entity = SurvivalRuntimeUtil.SpawnSpriteEntity(
            scene,
            $"Resource_{row.DisplayName}_{z}_{x}_{y}",
            logicalPosition,
            z,
            string.IsNullOrWhiteSpace(row.IconSheet) ? "nodes" : row.IconSheet,
            row.IconSlice,
            row.TintR,
            row.TintG,
            row.TintB);
        var node = entity.AddComponent<ResourceNodeComponent>();
        node.RowName = row.DisplayName;
        node.Z = z;
        node.MaxHp = Math.Max(1, row.MaxHp);
        node.CurrentHp = node.MaxHp;
    }

    private void SpawnFauna(
        GameScene scene,
        SurvivalWorldSource source,
        string rowName,
        int z,
        int count,
        string floorTag,
        string layerTag)
    {
        var candidates = new List<(int X, int Y)>();
        for(var y = 2; y < source.Height - 2; y++)
        {
            for(var x = 2; x < source.Width - 2; x++)
            {
                var tile = source.GetTile(x, y, z);
                if(tile == null || tile.hasCollider || tile.IsSlope)
                    continue;
                if(!SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, floorTag) ||
                   !SurvivalRuntimeUtil.ContainsIgnoreCase(tile.Tags, layerTag))
                    continue;
                candidates.Add((x, y));
            }
        }

        var ordered = candidates
            .OrderBy(c => CellHash(Seed, c.X, c.Y, (uint)(z + 71)))
            .Take(Math.Min(count, candidates.Count));
        foreach(var cell in ordered)
        {
            var pos = source.CellCenter(cell.X, cell.Y);
            SurvivalRuntimeUtil.SpawnEnemy(scene, rowName, pos, z, false);
        }
    }

    // Deterministic cell hash for node/fauna placement.
    private static float CellHash(int seed, int x, int y, uint salt)
    {
        unchecked
        {
            uint h = (uint)seed * 0x9E3779B1u ^ salt * 0x85EBCA6Bu;
            h ^= (uint)x * 0xC2B2AE35u;
            h = (h << 13) | (h >> 19);
            h ^= (uint)y * 0x27D4EB2Fu;
            h *= 0x165667B1u;
            h ^= h >> 15;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            return (h & 0x00FFFFFFu) / 16777216f;
        }
    }
}
