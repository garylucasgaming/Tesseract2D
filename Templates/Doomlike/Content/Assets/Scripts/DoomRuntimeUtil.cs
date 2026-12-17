#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.GamePlay;
using Microsoft.Xna.Framework;

/// <summary>
/// Shared null-safe helpers for the Doomlike template: entity/LabelComponent
/// lookup (including HUD canvas descendants), map collision sampling, wall
/// raycasts, line-of-sight checks, BFS next-step pathing and enemy counting.
/// </summary>
internal static class DoomRuntimeUtil
{
    private const float WallSampleStep = 8f;
    private const float LineOfSightEndTolerance = 4f;
    private const float CircleSampleAngleStep = MathF.PI / 4f;

    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if (scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;

        var direct = scene.Entities.FindByName(name);
        if (direct != null)
            return direct;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;

            if (entity.Name == name)
                return entity;

            foreach (var descendant in entity.GetAllChildren())
            {
                if (descendant != null && descendant.Name == name)
                    return descendant;
            }
        }

        return null;
    }

    public static T? FindComponent<T>(GameScene? scene) where T : Engine.Core.ECS.GameComponent
    {
        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;

            var candidate = entity.GetComponent<T>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static DoomPlayer? FindPlayer(GameScene? scene)
    {
        var player = FindEntity(scene, "Player")?.GetComponent<DoomPlayer>();
        if (player != null)
            return player;

        return FindComponent<DoomPlayer>(scene);
    }

    public static void PlayNamedSfx(GameScene? scene, string fallbackName)
    {
        if (scene == null || string.IsNullOrEmpty(fallbackName))
            return;

        var audio = FindEntity(scene, fallbackName)?.GetComponent<AudioComponent>();
        audio?.Play();
    }

    public static void TuneReadableFont(LabelComponent? label, float spacing = 2f)
    {
        var font = label?.Font;
        if (font == null)
            return;

        if (Math.Abs(font.Spacing - spacing) > 0.0001f)
            font.Spacing = spacing;
    }

    public static Map? ResolveMap(GameScene? scene)
    {
        if (scene == null)
            return null;

        var maps = scene.SceneMaps;
        if (maps != null && maps.Count > 0)
        {
            var active = scene.ActiveMap;
            if (active != null)
                return active;

            for (int i = 0; i < maps.Count; i++)
            {
                var candidate = maps[i];
                if (candidate != null && candidate.IsEnabled)
                    return candidate;
            }
        }

        return scene.ActiveMap;
    }

    public static bool IsSolidCell(Map? map, int x, int y)
    {
        if (map == null)
            return true;

        if (x < 0 || y < 0 || x >= map.Width || y >= map.Height)
            return true;

        return map.IsCellColliderSolid(x, y);
    }

    private static float TileSizeOf(Map map)
    {
        return map.TileSize > 0 ? map.TileSize : 32f;
    }

    public static void WorldToCell(Map map, Vector2 world, out int x, out int y)
    {
        float tile = TileSizeOf(map);
        var origin = map.Origin;
        x = (int)MathF.Floor((world.X - origin.X) / tile);
        y = (int)MathF.Floor((world.Y - origin.Y) / tile);
    }

    public static Vector2 CellCenterToWorld(Map map, int x, int y)
    {
        float tile = TileSizeOf(map);
        var origin = map.Origin;
        return new Vector2(origin.X + (x + 0.5f) * tile, origin.Y + (y + 0.5f) * tile);
    }

    private static bool IsSolidPoint(Map map, Vector2 world)
    {
        WorldToCell(map, world, out int x, out int y);
        return IsSolidCell(map, x, y);
    }

    public static bool IsSolidAt(GameScene? scene, Vector2 world)
    {
        var map = ResolveMap(scene);
        if (map == null)
            return false;
        return IsSolidPoint(map, world);
    }

    private static bool CircleHitsSolid(Map map, Vector2 center, float radius)
    {
        for (int i = 0; i < 8; i++)
        {
            float angle = i * CircleSampleAngleStep;
            var sample = new Vector2(
                center.X + MathF.Cos(angle) * radius,
                center.Y + MathF.Sin(angle) * radius);
            if (IsSolidPoint(map, sample))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Moves a circle by <paramref name="delta"/> one axis at a time so it
    /// slides along walls. Mutates <paramref name="pos"/> only along free axes.
    /// </summary>
    public static void TryMoveCircle(GameScene? scene, ref Vector2 pos, Vector2 delta, float radius)
    {
        var map = ResolveMap(scene);
        if (map == null)
        {
            pos += delta;
            return;
        }

        float r = Math.Max(0f, radius);
        Vector2 candidate = pos;
        candidate.X += delta.X;
        if (!CircleHitsSolid(map, candidate, r))
            pos.X = candidate.X;

        candidate = pos;
        candidate.Y += delta.Y;
        if (!CircleHitsSolid(map, candidate, r))
            pos.Y = candidate.Y;
    }

    /// <summary>
    /// Marches the ray in 8px samples and returns the distance to the first
    /// solid cell, or <paramref name="maxDist"/> when nothing blocks it.
    /// </summary>
    public static float RayWallDistance(GameScene? scene, Vector2 from, Vector2 dir, float maxDist)
    {
        float limit = Math.Max(0f, maxDist);
        var map = ResolveMap(scene);
        if (map == null || limit <= 0f)
            return limit;

        float dirLenSq = dir.LengthSquared();
        if (dirLenSq <= 0.000001f)
            return limit;

        Vector2 unit = dir / MathF.Sqrt(dirLenSq);
        for (float t = 0f; t <= limit; t += WallSampleStep)
        {
            if (IsSolidPoint(map, from + unit * t))
                return Math.Min(t, limit);
        }

        return limit;
    }

    /// <summary>
    /// True when no solid cell lies along the segment between from and to,
    /// sampled every 8px with a small tolerance at both endpoints.
    /// </summary>
    public static bool HasLineOfSight(GameScene? scene, Vector2 from, Vector2 to)
    {
        var map = ResolveMap(scene);
        if (map == null)
            return true;

        Vector2 delta = to - from;
        float length = delta.Length();
        if (length <= 0.0001f)
            return true;

        Vector2 unit = delta / length;
        for (float t = 0f; t <= length; t += WallSampleStep)
        {
            if (t < LineOfSightEndTolerance || t > length - LineOfSightEndTolerance)
                continue;

            if (IsSolidPoint(map, from + unit * t))
                return false;
        }

        return true;
    }

    /// <summary>
    /// BFS over 4-neighbor walkable cells from (fromX,fromY) toward
    /// (toX,toY). On success returns the world-space center of the first step
    /// cell; otherwise false with nextCenter = Zero.
    /// </summary>
    public static bool TryNextStep(
        GameScene? scene,
        int fromX,
        int fromY,
        int toX,
        int toY,
        out Vector2 nextCenter)
    {
        nextCenter = Vector2.Zero;
        var map = ResolveMap(scene);
        if (map == null)
            return false;

        int width = map.Width;
        int height = map.Height;
        if (width <= 0 || height <= 0)
            return false;

        if (fromX == toX && fromY == toY)
            return false;

        if (IsSolidCell(map, fromX, fromY) || IsSolidCell(map, toX, toY))
            return false;

        int total = width * height;
        bool[] visited = new bool[total];
        int[] firstStepX = new int[total];
        int[] firstStepY = new int[total];
        int[] queue = new int[total];

        int head = 0;
        int tail = 0;
        int startIndex = fromY * width + fromX;
        visited[startIndex] = true;
        queue[tail++] = startIndex;

        while (head < tail)
        {
            int current = queue[head++];
            int cx = current % width;
            int cy = current / width;

            for (int dirIndex = 0; dirIndex < 4; dirIndex++)
            {
                int nx = cx;
                int ny = cy;
                switch (dirIndex)
                {
                    case 0: nx = cx + 1; break;
                    case 1: nx = cx - 1; break;
                    case 2: ny = cy + 1; break;
                    default: ny = cy - 1; break;
                }

                if (IsSolidCell(map, nx, ny))
                    continue;

                int nextIndex = ny * width + nx;
                if (visited[nextIndex])
                    continue;

                visited[nextIndex] = true;

                int stepX;
                int stepY;
                if (current == startIndex)
                {
                    stepX = nx;
                    stepY = ny;
                }
                else
                {
                    stepX = firstStepX[current];
                    stepY = firstStepY[current];
                }

                firstStepX[nextIndex] = stepX;
                firstStepY[nextIndex] = stepY;

                if (nx == toX && ny == toY)
                {
                    nextCenter = CellCenterToWorld(map, stepX, stepY);
                    return true;
                }

                queue[tail++] = nextIndex;
            }
        }

        return false;
    }

    public static int CountRemainingEnemies(GameScene? scene)
    {
        if (scene?.Entities == null)
            return 0;

        int count = 0;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive)
                continue;

            var enemy = entity.GetComponent<DoomEnemy>();
            if (enemy != null && !enemy.IsDead)
                count++;
        }

        return count;
    }
}
