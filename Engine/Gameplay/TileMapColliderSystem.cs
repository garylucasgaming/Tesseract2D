using Engine.Core.ECS;
using Engine.Core.GamePlay;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework;
using nkast.Aether.Physics2D.Collision.Shapes;
using nkast.Aether.Physics2D.Common;
using nkast.Aether.Physics2D.Dynamics;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.Gameplay
{
    /// <summary>
    /// Phase 6b: play-mode-only system that turns each collision-enabled map's
    /// solid cells (<see cref="Map.IsCellColliderSolid"/>, i.e. per-cell tile
    /// data with <c>hasCollider</c>) into static fixtures on ONE static Aether
    /// body per map — the tilemap collider entity.
    ///
    /// Design notes:
    /// - One body per map (not per scene): maps can have different
    ///   <see cref="Map.Origin"/>s, so each body sits at its map's origin in
    ///   meters and the merged cell rects become body-local fixtures.
    /// - Rect set comes from <see cref="TileColliderMesh"/> (greedy maximal
    ///   rectangles); a typical level collapses from thousands of cell boxes to
    ///   dozens of rects, one fixture per rect.
    /// - Incremental: the system drains <see cref="Map.DrainCellDataDirty"/>
    ///   (the data-dirty queue written by Map's data-write seams and the editor
    ///   journal) and patches only rects overlapping each dirty region;
    ///   a full-map flag or a first attach does a full rebuild.
    /// - Eligibility is re-checked every tick (map enabled + map collision
    ///   enabled + Square/Isometric projection), so toggles take effect without
    ///   extra plumbing; DualGrid is still skipped (its display lattice is
    ///   offset from the logical cells — the same reason NavigationGrid forces
    ///   it to Square).
    /// - The bodies are raw Aether bodies, deliberately NOT GameObjects: they
    ///   are static, never rendered, and keeping them out of the entity list
    ///   avoids PhysicsSystem's per-entity init/sync machinery and runtime-
    ///   entity cleanup semantics. The world itself is owned by
    ///   <see cref="ECS.Managers.PhysicsManager"/>; this system only attaches/
    ///   detaches bodies in it, with the same pixels-per-meter conversion
    ///   conventions as <see cref="ECS.Systems.PhysicsSystem"/> (divide pixel
    ///   coordinates by PixelsPerMeter, epsilon-guarded against ≤ 0).
    /// </summary>
    public class TileMapColliderSystem : GameSystem, IDisposable
    {
        private sealed class MapColliderEntry
        {
            public World AttachedWorld = null!;
            public Body Body = null!;
            // The live rect set (greedy partition, disjoint rects — unique
            // dictionary keys) and the fixture built from each rect.
            public readonly List<MapCellRect> Rects = new();
            public readonly Dictionary<MapCellRect, Fixture> Fixtures = new();

            // Isometric maps skip the greedy-rect merge (diamond footprints do
            // not partition into disjoint axis-aligned rects): one diamond
            // fixture per solid cell, keyed by cell for incremental patching.
            public bool IsIso;
            public readonly Dictionary<MapCell, Fixture> IsoFixtures = new();
        }

        private readonly Dictionary<Map, MapColliderEntry> _entries = new();
        private readonly List<MapCellRect> _dirtyBuffer = new();
        private bool _disposed;

        public override IComponentQuery RequiredComponents { get; set; } = null!;

        // Global infrastructure system: iterates scene maps, not entities
        // (same shape as TileMapRenderSystem). A null query is the supported
        // "no entities" state in SystemsManager (empty warm cache).
        public override bool RequiresComponentQuery => false;

        public TileMapColliderSystem()
        {
            // Global infrastructure system: it iterates scene maps, not entities
            // (same shape as TileMapRenderSystem). A null query is the supported
            // "no entities" state in SystemsManager (empty warm cache).
            UpdatePolicy = SystemUpdatePolicy.TickUpdate;
            // Physics runs in play mode only; fixtures sync in the TickUpdate
            // bucket BEFORE PhysicsSystem steps the world (registration order).
            UsedInEditor = false;
        }

        private float PixelsPerMeter =>
            ContextScene?.Physics != null && ContextScene.Physics.PixelsPerMeter > 0f
                ? ContextScene.Physics.PixelsPerMeter
                : 64f;

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            var scene = ContextScene;
            if(scene?.Physics?.PhysicsSpace == null || _disposed)
                return;

            var world = scene.Physics.PhysicsSpace;
            float ppm = PixelsPerMeter;

            // Reconcile every map: attach/rebuild eligible maps, detach
            // ineligible ones (switch turned off, map hidden, non-Square),
            // rebuild on world replacement, prune removed maps, and drain the
            // incremental data-dirty queue.
            for(var i = scene.SceneMaps.Count - 1; i >= 0; i--)
            {
                var map = scene.SceneMaps[i];
                var eligible = map.IsEnabled
                               && map.CollisionEnabled
                               && map.GridType is MapGridType.Square or MapGridType.Isometric;

                if(!eligible)
                {
                    Detach(map);
                    continue;
                }

                if(!_entries.TryGetValue(map, out var entry))
                {
                    entry = Attach(map, world, ppm);
                }
                else if(!ReferenceEquals(entry.AttachedWorld, world))
                {
                    // The scene recreated its PhysicsManager (project reload):
                    // the old body died with the old world — full rebuild.
                    Detach(map);
                    entry = Attach(map, world, ppm);
                }

                if(map.DrainCellDataDirty(_dirtyBuffer, out var allDirty))
                {
                    SyncDirty(map, entry, ppm, allDirty);
                }
            }
            // Maps removed from the scene must not keep bodies in the world.
            if(_entries.Count > 0)
            {
                List<Map>? doomed = null;
                foreach(var map in _entries.Keys)
                {
                    if(!scene.SceneMaps.Contains(map))
                    {
                        doomed ??= new List<Map>();
                        doomed.Add(map);
                    }
                }

                if(doomed != null)
                {
                    foreach(var map in doomed)
                        Detach(map);
                }
            }
        }

        /// <summary>
        /// Creates the map's static body at its origin (pixels→meters) and
        /// builds the full rect set once. The very first attach happens
        /// lazily on the first play-mode tick, not at scene load.
        /// </summary>
        private MapColliderEntry Attach(Map map, World world, float ppm)
        {
            var entry = new MapColliderEntry
            {
                AttachedWorld = world,
                Body = world.CreateBody(new Vector2(map.Origin.X / ppm, map.Origin.Y / ppm)),
            };
            entry.Body.BodyType = BodyType.Static;
            entry.IsIso = map.GridType == MapGridType.Isometric;

            if(entry.IsIso)
            {
                for(var y = 0; y < map.Height; y++)
                {
                    for(var x = 0; x < map.Width; x++)
                    {
                        if(map.IsCellColliderSolid(x, y))
                            entry.IsoFixtures[new MapCell(x, y)] = CreateIsoFixture(entry.Body, map, x, y, ppm);
                    }
                }
            }
            else
            {
                entry.Rects.AddRange(TileColliderMesh.BuildRects(
                    map.Width, map.Height, map.IsCellColliderSolid));
                foreach(var rect in entry.Rects)
                    entry.Fixtures[rect] = CreateFixture(entry.Body, map, rect, ppm);
            }

            // One-shot attach diagnostics: a zero fixture count means the
            // map's tile data grid was empty at play start (collision gate
            // passed but no cell carried hasCollider data) — the usual silent
            // "no collisions" cause.
            Log.Info(
                $"[TileMapColliderSystem] Attached '{map.MapName}': {map.Width}x{map.Height} @ {(map.TileSize > 0 ? map.TileSize : 32)}px " +
                $"{(entry.IsIso ? "iso-diamond" : "square-rects")}, ppm {ppm}, rects {entry.Rects.Count}, fixtures {entry.Fixtures.Count + entry.IsoFixtures.Count}");

            _entries[map] = entry;
            return entry;
        }

        /// <summary>
        /// Applies the drained dirty state: a full-map flag (or a first sync
        /// after attach) rebuilds the whole rect set; otherwise each queued
        /// rect region is patched independently —
        /// <see cref="TileColliderMesh.PatchRects"/> reports exactly which rects
        /// died and which were born, and only those fixtures are removed/created.
        /// </summary>
        private void SyncDirty(Map map, MapColliderEntry entry, float ppm, bool allDirty)
        {
            if(allDirty)
            {
                if(entry.IsIso)
                {
                    RebuildIso(map, entry, ppm);
                    return;
                }

                foreach(var fixture in entry.Fixtures.Values)
                    entry.Body.Remove(fixture);
                entry.Fixtures.Clear();
                entry.Rects.Clear();

                entry.Rects.AddRange(TileColliderMesh.BuildRects(
                    map.Width, map.Height, map.IsCellColliderSolid));
                foreach(var rect in entry.Rects)
                    entry.Fixtures[rect] = CreateFixture(entry.Body, map, rect, ppm);

                return;
            }

            if(entry.IsIso)
            {
                foreach(var dirty in _dirtyBuffer)
                    PatchIso(map, entry, ppm, dirty);

                return;
            }

            foreach(var dirty in _dirtyBuffer)
            {
                var (removed, added) = TileColliderMesh.PatchRects(
                    entry.Rects, dirty, map.Width, map.Height, map.IsCellColliderSolid);

                foreach(var rect in removed)
                {
                    if(entry.Fixtures.Remove(rect, out var fixture))
                        entry.Body.Remove(fixture);
                }

                foreach(var rect in added)
                    entry.Fixtures[rect] = CreateFixture(entry.Body, map, rect, ppm);
            }
        }

        /// <summary>Removes the map's body from its world and forgets the entry.</summary>
        private void Detach(Map map)
        {
            if(!_entries.TryGetValue(map, out var entry))
                return;

            entry.AttachedWorld.Remove(entry.Body);
            _entries.Remove(map);
        }

        /// <summary>
        /// Full iso rebuild: drop every cell fixture and rebuild from the live
        /// solid mask (GridType can flip between Square/Isometric at runtime —
        /// the entry's mode tracks the map at attach time, and a grid-type
        /// flip re-attaches from scratch anyway because eligibility drives
        /// Detach; this path covers allDirty data edits on an iso map).
        /// </summary>
        private void RebuildIso(Map map, MapColliderEntry entry, float ppm)
        {
            foreach(var fixture in entry.IsoFixtures.Values)
                entry.Body.Remove(fixture);
            entry.IsoFixtures.Clear();

            for(var y = 0; y < map.Height; y++)
            {
                for(var x = 0; x < map.Width; x++)
                {
                    if(map.IsCellColliderSolid(x, y))
                        entry.IsoFixtures[new MapCell(x, y)] = CreateIsoFixture(entry.Body, map, x, y, ppm);
                }
            }
        }

        /// <summary>
        /// Incremental iso patch over one dirty cell region: cells that left
        /// the solid mask lose their fixture, cells that joined gain one.
        /// Untouched cells keep their fixture objects (same stability
        /// contract as the Square rect path).
        /// </summary>
        private void PatchIso(Map map, MapColliderEntry entry, float ppm, MapCellRect dirty)
        {
            int minX = Math.Max(0, dirty.X);
            int minY = Math.Max(0, dirty.Y);
            int maxX = Math.Min(map.Width - 1, dirty.X + dirty.Width - 1);
            int maxY = Math.Min(map.Height - 1, dirty.Y + dirty.Height - 1);

            for(var y = minY; y <= maxY; y++)
            {
                for(var x = minX; x <= maxX; x++)
                {
                    var cell = new MapCell(x, y);
                    if(map.IsCellColliderSolid(x, y))
                    {
                        if(!entry.IsoFixtures.ContainsKey(cell))
                            entry.IsoFixtures[cell] = CreateIsoFixture(entry.Body, map, x, y, ppm);
                    }
                    else if(entry.IsoFixtures.Remove(cell, out var fixture))
                    {
                        entry.Body.Remove(fixture);
                    }
                }
            }
        }

        /// <summary>
        /// One diamond footprint fixture for an isometric cell: the 2:1
        /// diamond inscribed in the cell's render bounding box
        /// (<see cref="MapGridMath.CellToWorld"/> top-left, <see cref="Map.TileSize"/>
        /// wide/tall), in map-relative pixels divided by the scene's
        /// pixels-per-meter (same conversion and ≤ 0 epsilon guard as
        /// PhysicsSystem). Vertices are ordered so the shoelace sum is
        /// positive (CCW in Aether's coordinate frame — custom polygons
        /// supplied clockwise would invert the collision normals).
        /// </summary>
        private static Fixture CreateIsoFixture(Body body, Map map, int cellX, int cellY, float ppm)
        {
            float safePpm = ppm <= 0f ? 64f : ppm;
            float tileSize = map.TileSize > 0 ? map.TileSize : 32;

            var topLeft = MapGridMath.CellToWorld(MapGridType.Isometric, cellX, cellY, tileSize, tileSize);
            float halfW = tileSize / 2f;
            float halfH = tileSize / 2f;

            // Diamond corners relative to the bounding-box top-left: top,
            // right, bottom, left.
            var vertices = new Vertices(4)
            {
                new Vector2(topLeft.X + halfW, topLeft.Y) / safePpm,
                new Vector2(topLeft.X + halfW * 2f, topLeft.Y + halfH) / safePpm,
                new Vector2(topLeft.X + halfW, topLeft.Y + halfH * 2f) / safePpm,
                new Vector2(topLeft.X, topLeft.Y + halfH) / safePpm,
            };

            var fixture = body.CreateFixture(new PolygonShape(vertices, 1f));
            // Match the default editor collider feel (ColliderComponent defaults).
            fixture.CollisionCategories = Category.All;
            fixture.CollidesWith = Category.All;
            fixture.Friction = 0.2f;
            return fixture;
        }

        /// <summary>
        /// One box fixture for a merged cell rect: local coordinates relative
        /// to the map origin, divided by the scene's pixels-per-meter (same
        /// conversion and ≤ 0 epsilon guard as PhysicsSystem).
        /// </summary>
        private static Fixture CreateFixture(Body body, Map map, MapCellRect rect, float ppm)
        {
            float safePpm = ppm <= 0f ? 64f : ppm;
            float tileSize = map.TileSize > 0 ? map.TileSize : 32;

            float hx = rect.Width * tileSize / safePpm / 2f;
            float hy = rect.Height * tileSize / safePpm / 2f;
            var center = new Vector2(
                (rect.X + rect.Width / 2f) * tileSize / safePpm,
                (rect.Y + rect.Height / 2f) * tileSize / safePpm);

            var vertices = PolygonTools.CreateRectangle(hx, hy);
            for(var i = 0; i < vertices.Count; i++)
                vertices[i] += center;

            var fixture = body.CreateFixture(new PolygonShape(vertices, 1f));
            // Match the default editor collider feel (ColliderComponent defaults).
            fixture.CollisionCategories = Category.All;
            fixture.CollidesWith = Category.All;
            fixture.Friction = 0.2f;
            return fixture;
        }

        /// <summary>
        /// Detaches every body (scene shutdown / simulation stop). Play-mode
        /// teardown also flows through
        /// <see cref="ECS.Managers.SystemsManager.ResetSimulationStates"/>.
        /// </summary>
        public void Dispose()
        {
            if(_disposed)
                return;
            _disposed = true;
            ResetColliders();
        }

        /// <summary>Detaches every map's body from the physics world (idempotent).</summary>
        public void ResetColliders()
        {
            foreach(var map in _entries.Keys.ToList())
                Detach(map);
        }
    }
}
