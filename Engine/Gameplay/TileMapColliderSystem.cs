using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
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

            // Doc 36 R4: scenes with any IsRaycastGeometry map use role-based
            // solidity (Wall/None fallback) for fixtures, matching the ray
            // caster's solid cells. Z-gated blocking is evaluated per mover in
            // TryQueryRaycastCell/TryMoveRaycastCircle (Aether is 2D).
            public bool IsRaycast;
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
            bool raycastScene = IsRaycastScene(scene);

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
                    entry = Attach(map, world, ppm, raycastScene);
                }
                else if(!ReferenceEquals(entry.AttachedWorld, world) || entry.IsRaycast != raycastScene)
                {
                    // The scene recreated its PhysicsManager (project reload):
                    // the old body died with the old world — full rebuild.
                    // A scene flipping into/out of the raycast path also
                    // rebuilds so the solid mask matches the active rule set.
                    Detach(map);
                    entry = Attach(map, world, ppm, raycastScene);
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
        private MapColliderEntry Attach(Map map, World world, float ppm, bool raycastScene)
        {
            var entry = new MapColliderEntry
            {
                AttachedWorld = world,
                Body = world.CreateBody(new Vector2(map.Origin.X / ppm, map.Origin.Y / ppm)),
                IsRaycast = raycastScene,
            };
            entry.Body.BodyType = BodyType.Static;
            entry.IsIso = map.GridType == MapGridType.Isometric;
            bool useRoleSolidity = raycastScene && map.IsRaycastGeometry;
            Func<int, int, bool> solid = (x, y) => IsColliderCellSolid(map, useRoleSolidity, x, y);

            if(entry.IsIso)
            {
                for(var y = 0; y < map.Height; y++)
                {
                    for(var x = 0; x < map.Width; x++)
                    {
                        if(solid(x, y))
                            entry.IsoFixtures[new MapCell(x, y)] = CreateIsoFixture(entry.Body, map, x, y, ppm);
                    }
                }
            }
            else
            {
                entry.Rects.AddRange(TileColliderMesh.BuildRects(
                    map.Width, map.Height, solid));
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
            bool useRoleSolidity = entry.IsRaycast && map.IsRaycastGeometry;
            Func<int, int, bool> solid = (x, y) => IsColliderCellSolid(map, useRoleSolidity, x, y);

            if(allDirty)
            {
                if(entry.IsIso)
                {
                    RebuildIso(map, entry, ppm, useRoleSolidity);
                    return;
                }

                foreach(var fixture in entry.Fixtures.Values)
                    entry.Body.Remove(fixture);
                entry.Fixtures.Clear();
                entry.Rects.Clear();

                entry.Rects.AddRange(TileColliderMesh.BuildRects(
                    map.Width, map.Height, solid));
                foreach(var rect in entry.Rects)
                    entry.Fixtures[rect] = CreateFixture(entry.Body, map, rect, ppm);

                return;
            }

            if(entry.IsIso)
            {
                foreach(var dirty in _dirtyBuffer)
                    PatchIso(map, entry, ppm, dirty, useRoleSolidity);

                return;
            }

            foreach(var dirty in _dirtyBuffer)
            {
                var (removed, added) = TileColliderMesh.PatchRects(
                    entry.Rects, dirty, map.Width, map.Height, solid);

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
        private void RebuildIso(Map map, MapColliderEntry entry, float ppm, bool useRoleSolidity)
        {
            foreach(var fixture in entry.IsoFixtures.Values)
                entry.Body.Remove(fixture);
            entry.IsoFixtures.Clear();

            for(var y = 0; y < map.Height; y++)
            {
                for(var x = 0; x < map.Width; x++)
                {
                    if(IsColliderCellSolid(map, useRoleSolidity, x, y))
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
        private void PatchIso(Map map, MapColliderEntry entry, float ppm, MapCellRect dirty, bool useRoleSolidity)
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
                    if(IsColliderCellSolid(map, useRoleSolidity, x, y))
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

        // ------------------------------------------------------------------
        // Doc 36 R4 — raycast-scene z-gated collision + step-up movement
        // ------------------------------------------------------------------

        /// <summary>Default mover body height in world px (one standard 32 px tile).</summary>
        public const float DefaultBodyHeight = TransformComponent.DefaultBodyHeight;

        /// <summary>True when the scene contains an enabled square map flagged <see cref="Map.IsRaycastGeometry"/>.</summary>
        public static bool IsRaycastScene(GameScene? scene)
        {
            var maps = scene?.SceneMaps;
            if(maps == null)
                return false;

            for(var i = 0; i < maps.Count; i++)
            {
                var map = maps[i];
                if(map != null && map.IsEnabled && map.GridType == MapGridType.Square && map.IsRaycastGeometry)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Half-open span intersection: [minA, maxA) and [minB, maxB). Touching
        /// endpoints (head exactly on a ceiling plane) do not intersect.
        /// </summary>
        public static bool SpansIntersect(float minA, float maxA, float minB, float maxB)
            => minA < maxB && minB < maxA;

        /// <summary>
        /// R4 solidity rule: a raycast wall cell blocks a mover iff the mover
        /// span [feetZ, headZ] intersects the map sector span [FloorHeight,
        /// CeilingHeight]. Non-wall cells (Floor/Ceiling/None-without-collider)
        /// never block.
        /// </summary>
        public static bool IsWallCellBlockingSpan(Map map, int x, int y, float feetZ, float headZ)
        {
            if(!RaycastRenderSystem.IsRaycastCellSolid(map, x, y))
                return false;
            return SpansIntersect(feetZ, headZ, map.FloorHeight, map.CeilingHeight);
        }

        /// <summary>
        /// Z-gated point query over the scene's raycast sectors: returns false
        /// when a wall span blocks [feetZ, feetZ + bodyHeight], when a sector
        /// floor is a step taller than <paramref name="maxStepUp"/> and
        /// intersects the mover body, or when no sector floor/headroom fits.
        /// On success <paramref name="supportFloor"/> is the highest reachable
        /// sector floor (≤ feetZ + maxStepUp) at the point.
        /// </summary>
        public static bool TryQueryRaycastCell(
            GameScene? scene,
            Vector2 world,
            float feetZ,
            float bodyHeight,
            float maxStepUp,
            out float supportFloor)
        {
            supportFloor = feetZ;
            var maps = scene?.SceneMaps;
            if(maps == null)
                return false;

            const float epsilon = 0.001f;
            float body = MathF.Max(0f, bodyHeight);
            float headZ = feetZ + body;
            float stepLimit = feetZ + MathF.Max(0f, maxStepUp) + epsilon;

            Span<(float Floor, float Ceil)> volumes = stackalloc (float, float)[32];
            int volumeCount = 0;
            bool insideAny = false;

            for(var i = 0; i < maps.Count; i++)
            {
                var map = maps[i];
                if(map == null || !map.IsEnabled || map.GridType != MapGridType.Square || !map.IsRaycastGeometry)
                    continue;

                float tile = map.TileSize > 0 ? map.TileSize : 32f;
                float lx = (world.X - map.Origin.X) / tile;
                float ly = (world.Y - map.Origin.Y) / tile;
                if(lx < 0f || ly < 0f || lx >= map.Width || ly >= map.Height)
                    continue;

                insideAny = true;
                int cx = (int)MathF.Floor(lx);
                int cy = (int)MathF.Floor(ly);

                if(RaycastRenderSystem.IsRaycastCellSolid(map, cx, cy))
                {
                    // R4 span rule: wall blocks only when mover and sector spans intersect.
                    if(SpansIntersect(feetZ, headZ, map.FloorHeight, map.CeilingHeight))
                        return false;
                    continue;
                }

                // Grid value 0 with no tile data is absent (sparse sector maps).
                if(!RaycastRenderSystem.IsRaycastCellPresent(map, cx, cy))
                    continue;

                if(volumeCount < volumes.Length)
                {
                    float ceiling = map.HasCeiling ? map.CeilingHeight : float.PositiveInfinity;
                    volumes[volumeCount++] = (map.FloorHeight, ceiling);
                }
            }

            if(!insideAny || volumeCount == 0)
                return false;

            float bestFloor = float.NegativeInfinity;
            bool found = false;
            for(var i = 0; i < volumeCount; i++)
            {
                var (floor, ceiling) = volumes[i];
                // A step above MaxStepUp whose riser intersects the mover body blocks.
                if(floor > stepLimit && floor < headZ - epsilon)
                    return false;
                if(floor <= stepLimit && floor > bestFloor)
                {
                    bestFloor = floor;
                    found = true;
                }
            }

            if(!found)
                return false;

            // Headroom: every sector sharing the support floor must clear head.
            float minCeiling = float.PositiveInfinity;
            for(var i = 0; i < volumeCount; i++)
            {
                if(MathF.Abs(volumes[i].Floor - bestFloor) <= 0.01f)
                    minCeiling = MathF.Min(minCeiling, volumes[i].Ceil);
            }

            if(bestFloor + body > minCeiling + epsilon)
                return false;

            supportFloor = bestFloor;
            return true;
        }

        private static bool CanOccupyRaycastCircle(
            GameScene? scene,
            Vector2 center,
            float feetZ,
            float bodyHeight,
            float radius,
            float maxStepUp)
        {
            if(!TryQueryRaycastCell(scene, center, feetZ, bodyHeight, maxStepUp, out _))
                return false;

            float r = MathF.Max(0f, radius);
            for(var i = 0; i < 8; i++)
            {
                float angle = i * MathF.PI * 0.25f;
                var sample = new Vector2(
                    center.X + MathF.Cos(angle) * r,
                    center.Y + MathF.Sin(angle) * r);
                if(!TryQueryRaycastCell(scene, sample, feetZ, bodyHeight, maxStepUp, out _))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// R4 engine-side mover path: slides a circle one axis at a time using
        /// the span-gated raycast rule, allows steps up to
        /// <paramref name="maxStepUp"/> above <see cref="TransformComponent.Z"/>,
        /// starts/retargets the mover's Z tween to the support floor, and ticks
        /// the tween by <paramref name="deltaSeconds"/>. Returns true when XY
        /// moved. No-op movement in flat (non-raycast) scenes.
        /// </summary>
        public static bool TryMoveRaycastCircle(
            GameScene? scene,
            TransformComponent? mover,
            Vector2 delta,
            float radius,
            float maxStepUp,
            float deltaSeconds)
        {
            if(mover == null)
                return false;

            if(!IsRaycastScene(scene))
            {
                mover.TickZTween(deltaSeconds);
                return false;
            }

            float feet = mover.Z;
            float body = mover.BodyHeight;
            Vector2 pos = mover.WorldPosition;
            bool moved = false;

            if(MathF.Abs(delta.X) > 0f)
            {
                var candidate = new Vector2(pos.X + delta.X, pos.Y);
                if(CanOccupyRaycastCircle(scene, candidate, feet, body, radius, maxStepUp))
                {
                    pos.X = candidate.X;
                    moved = true;
                }
            }

            if(MathF.Abs(delta.Y) > 0f)
            {
                var candidate = new Vector2(pos.X, pos.Y + delta.Y);
                if(CanOccupyRaycastCircle(scene, candidate, feet, body, radius, maxStepUp))
                {
                    pos.Y = candidate.Y;
                    moved = true;
                }
            }

            if(moved)
                mover.WorldPosition = pos;

            if(TryQueryRaycastCell(scene, pos, feet, body, maxStepUp, out float supportFloor))
                mover.SetZTweenTarget(supportFloor);

            mover.TickZTween(deltaSeconds);
            return moved;
        }

        private static bool IsColliderCellSolid(Map map, bool useRoleSolidity, int x, int y)
        {
            if(!useRoleSolidity)
                return map.IsCellColliderSolid(x, y);
            return RaycastRenderSystem.IsRaycastCellSolid(map, x, y);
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
