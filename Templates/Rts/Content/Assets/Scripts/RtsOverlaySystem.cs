#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

/// <summary>
/// Template-local world-space overlay system (registered from the scene's
/// Systems list): draws thin selection outlines + corner brackets (never
/// covering the unit artwork), compact unit health bars, the drag-selection
/// box, and the optional F2 flow-field debug overlay (active field direction
/// arrows + agent separation rings). Debug routes are off by default.
/// </summary>
public class RtsOverlaySystem : GameSystem
{
    public override IComponentQuery RequiredComponents { get; set; } = null!;

    public int ArrowsDrawnLastFrame { get; private set; }
    public int RingsDrawnLastFrame { get; private set; }
    public int SelectionIndicatorsDrawnLastFrame { get; private set; }
    public int HealthBarsDrawnLastFrame { get; private set; }

    private Texture2D? _pixel;
    private Texture2D? _ring;
    private GraphicsDevice? _device;
    private float _time;

    public RtsOverlaySystem()
    {
        RequiredComponents = Query.Has<TransformComponent>();
        UsedInEditor = false;
        UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
    }

    public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
    {
        _time += deltaTime;
    }

    public override void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
    {
        if (spriteBatch == null) return;
        var scene = ContextScene;
        if (scene?.Context?.PlayState != true) return;

        ArrowsDrawnLastFrame = 0;
        RingsDrawnLastFrame = 0;
        SelectionIndicatorsDrawnLastFrame = 0;
        HealthBarsDrawnLastFrame = 0;
        EnsureTextures(spriteBatch.GraphicsDevice);

        // Selection: crisp 1px outline + small corner brackets around the
        // sprite/footprint. No filled ring or bright disc over the unit.
        var selection = RtsRuntimeUtil.FindComponent<SelectionManager>(scene) ?? SelectionManager.Active;
        if (selection != null)
        {
            var pulse = 0.78f + 0.18f * MathF.Sin(_time * 6f);
            var selectionColor = new Color(1f, 0.84f, 0.36f, pulse);
            foreach (var entity in selection.Selected)
            {
                if (entity == null || !entity.isActive) continue;
                var transform = entity.GetComponent<TransformComponent>();
                if (transform == null) continue;
                if (TryGetSelectionBounds(scene, entity, transform, out var bounds))
                {
                    DrawSelectionOutline(spriteBatch, bounds, selectionColor);
                    SelectionIndicatorsDrawnLastFrame++;
                }
            }

            if (selection.IsDragging)
            {
                var rect = selection.SelectionRectWorld;
                var fill = new Color(0.35f, 0.72f, 1f, 0.14f);
                var border = new Color(0.62f, 0.88f, 1f, 0.9f);
                DrawWorldRect(spriteBatch, new RectF(rect.X, rect.Y, rect.Width, rect.Height), fill);
                var t = 1.2f;
                DrawWorldRect(spriteBatch, new RectF(rect.X, rect.Y, rect.Width, t), border);
                DrawWorldRect(spriteBatch, new RectF(rect.X, rect.Bottom - t, rect.Width, t), border);
                DrawWorldRect(spriteBatch, new RectF(rect.X, rect.Y, t, rect.Height), border);
                DrawWorldRect(spriteBatch, new RectF(rect.Right - t, rect.Y, t, rect.Height), border);
            }
        }

        // Compact health bars above every living unit.
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive || entity._isDestroyed) continue;
            var unit = entity.GetComponent<UnitController>();
            if (unit == null || unit.IsDead) continue;
            var unitTransform = entity.GetComponent<TransformComponent>();
            if (unitTransform == null) continue;
            DrawUnitHealthBar(spriteBatch, unitTransform.WorldPosition + new Vector2(0f, -12f), unit.Hp, unit.MaxHp, unit.IsSelected);
            HealthBarsDrawnLastFrame++;
        }

        if (!RtsRuntime.ShowDebugOverlay) return;

        // Debug: separation rings around kinematic avoidance agents.
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive || entity._isDestroyed) continue;
            var avoid = entity.GetComponent<AgentAvoidanceComponent>();
            if (avoid == null) continue;
            var unit = entity.GetComponent<UnitController>();
            if (unit == null || unit.IsDead) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;
            DrawRing(spriteBatch, transform.WorldPosition, MathF.Max(2f, avoid.Radius), new Color(0.95f, 0.85f, 0.3f, 0.42f));
            RingsDrawnLastFrame++;
        }

        // Debug: flow-field direction arrows for every active shared field.
        var flowSystem = scene.Systems.GetSystem<FlowFieldPathfindingSystem>();
        if (flowSystem != null)
        {
            foreach (var pair in flowSystem.ActiveFields)
            {
                var field = pair.Value;
                for (var y = 0; y < field.Height; y += 3)
                {
                    for (var x = 0; x < field.Width; x += 3)
                    {
                        var dir = field.DirectionAt(x, y);
                        if (dir.LengthSquared() < 0.001f) continue;
                        var center = RtsRuntimeUtil.CellCenter(scene.ActiveMap, x, y);
                        DrawLine(spriteBatch, center - dir * 3.5f, center + dir * 3.5f, new Color(0.45f, 0.95f, 0.85f, 0.55f), 1.2f);
                        ArrowsDrawnLastFrame++;
                    }
                }
            }
        }
    }

    private static bool TryGetSelectionBounds(GameScene scene, GameObject entity, TransformComponent transform, out RectF bounds)
    {
        var unit = entity.GetComponent<UnitController>();
        if (unit != null)
        {
            // 16px unit sprite centred on the transform + a small breathing margin.
            var half = 9.5f;
            bounds = new RectF(transform.WorldPosition.X - half, transform.WorldPosition.Y - half, half * 2f, half * 2f);
            return true;
        }

        var producer = entity.GetComponent<Producer>();
        if (producer != null)
        {
            var map = RtsRuntimeUtil.GetActiveMap(scene);
            if (map != null && producer.PlacementCellX >= 0 && producer.PlacementCellY >= 0)
            {
                var left = map.Origin.X + producer.PlacementCellX * map.TileSize - 1f;
                var top = map.Origin.Y + producer.PlacementCellY * map.TileSize - 1f;
                bounds = new RectF(left, top, producer.FootprintW * map.TileSize + 2f, producer.FootprintH * map.TileSize + 2f);
                return true;
            }
            var halfW = producer.FootprintW * 8f + 1f;
            var halfH = producer.FootprintH * 8f + 1f;
            bounds = new RectF(transform.WorldPosition.X - halfW, transform.WorldPosition.Y - halfH, halfW * 2f, halfH * 2f);
            return true;
        }

        bounds = default;
        return false;
    }

    private void DrawSelectionOutline(SpriteBatch spriteBatch, RectF bounds, Color color)
    {
        if (_pixel == null) return;
        const float line = 1f;
        // Full thin outline.
        DrawWorldRect(spriteBatch, new RectF(bounds.X, bounds.Y, bounds.Width, line), color);
        DrawWorldRect(spriteBatch, new RectF(bounds.X, bounds.Bottom - line, bounds.Width, line), color);
        DrawWorldRect(spriteBatch, new RectF(bounds.X, bounds.Y, line, bounds.Height), color);
        DrawWorldRect(spriteBatch, new RectF(bounds.Right - line, bounds.Y, line, bounds.Height), color);

        // Slightly thicker corner brackets for readability at RTS zoom.
        const float corner = 4f;
        const float thick = 1.8f;
        var bright = new Color(color.R, color.G, color.B, MathF.Min(1f, color.A + 0.15f));
        DrawWorldRect(spriteBatch, new RectF(bounds.X - 0.5f, bounds.Y - 0.5f, corner, thick), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.X - 0.5f, bounds.Y - 0.5f, thick, corner), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.Right - corner + 0.5f, bounds.Y - 0.5f, corner, thick), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.Right - thick + 0.5f, bounds.Y - 0.5f, thick, corner), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.X - 0.5f, bounds.Bottom - thick + 0.5f, corner, thick), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.X - 0.5f, bounds.Bottom - corner + 0.5f, thick, corner), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.Right - corner + 0.5f, bounds.Bottom - thick + 0.5f, corner, thick), bright);
        DrawWorldRect(spriteBatch, new RectF(bounds.Right - thick + 0.5f, bounds.Bottom - corner + 0.5f, thick, corner), bright);
    }

    private void DrawUnitHealthBar(SpriteBatch spriteBatch, Vector2 center, int hp, int maxHp, bool selected)
    {
        if (_pixel == null) return;
        var width = selected ? 16f : 14f;
        const float height = 2.2f;
        var ratio = maxHp <= 0 ? 0f : Math.Clamp(hp / (float)maxHp, 0f, 1f);
        var left = center.X - width * 0.5f;
        var top = center.Y;

        // Dark backing with a 1px rim so the bar reads over grass/water.
        DrawWorldRect(spriteBatch, new RectF(left - 0.8f, top - 0.8f, width + 1.6f, height + 1.6f), new Color(0.04f, 0.05f, 0.07f, 0.86f));
        var fillColor = ratio > 0.55f
            ? new Color(0.42f, 0.86f, 0.52f, 1f)
            : ratio > 0.28f
                ? new Color(0.96f, 0.78f, 0.34f, 1f)
                : new Color(0.94f, 0.36f, 0.32f, 1f);
        if (ratio > 0f)
            DrawWorldRect(spriteBatch, new RectF(left, top, Math.Max(0.8f, width * ratio), height), fillColor);
    }

    private void EnsureTextures(GraphicsDevice device)
    {
        if (_device == device && _pixel != null && _ring != null) return;
        _device = device;
        _pixel = new Texture2D(device, 1, 1);
        _pixel.SetData(new[] { Color.White });

        const int size = 32;
        var data = new Color[size * size];
        var half = (size - 1) * 0.5f;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var dx = (x - half) / half;
                var dy = (y - half) / half;
                var d = MathF.Sqrt(dx * dx + dy * dy);
                var inside = d <= 1.0f && d >= 0.86f;
                data[y * size + x] = inside ? Color.White : new Color(255, 255, 255, 0);
            }
        }
        _ring = new Texture2D(device, size, size);
        _ring.SetData(data);
    }

    private void DrawRing(SpriteBatch spriteBatch, Vector2 center, float radius, Color color)
    {
        if (_ring == null) return;
        var size = radius * 2f;
        var dest = new Rectangle((int)MathF.Round(center.X - radius), (int)MathF.Round(center.Y - radius),
            (int)MathF.Round(size), (int)MathF.Round(size));
        spriteBatch.Draw(_ring, dest, color);
    }

    private void DrawWorldRect(SpriteBatch spriteBatch, RectF rect, Color color)
    {
        if (_pixel == null) return;
        var dest = new Rectangle((int)MathF.Round(rect.X), (int)MathF.Round(rect.Y),
            Math.Max(1, (int)MathF.Round(rect.Width)), Math.Max(1, (int)MathF.Round(rect.Height)));
        spriteBatch.Draw(_pixel, dest, color);
    }

    private void DrawLine(SpriteBatch spriteBatch, Vector2 a, Vector2 b, Color color, float thickness)
    {
        if (_pixel == null) return;
        var delta = b - a;
        var length = delta.Length();
        if (length <= 0.001f) return;
        var rotation = MathF.Atan2(delta.Y, delta.X);
        spriteBatch.Draw(_pixel, a, null, color, rotation, new Vector2(0f, 0.5f), new Vector2(length, thickness), SpriteEffects.None, 0f);
    }
}
