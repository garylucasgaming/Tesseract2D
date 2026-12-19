#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Pooled combat feedback presenter: pre-authored <c>CombatFx0..N</c> entities
/// carry a sprite from <c>combat_fx.sprsheet</c>; scripts call this presenter
/// to show a slash (0-3), enemy claw/bite (4-7) or hit spark (8-11) without
/// spawning/destroying entities mid-script-update. Slots animate and hide
/// themselves when their duration expires.
/// </summary>
public class CombatFx : ScriptComponent
{
    public int PoolSize = 8;

    public int ActiveCount
    {
        get
        {
            int count = 0;
            foreach (var entry in _entries)
                if (entry.Active)
                    count++;
            return count;
        }
    }

    public int LastStartSlice { get; private set; } = -1;
    public float LastDuration { get; private set; }
    public Vector2 LastPosition { get; private set; }

    private float FrameDt => DeltaTime;

    private sealed class FxSlot
    {
        public GameObject? Entity;
        public TransformComponent? Transform;
        public SpriteComponent? Sprite;
        public bool Active;
        public float Time;
        public float Duration;
        public int StartSlice;
        public int FrameCount;
        public float StartScale;
        public float EndScale;
    }

    private readonly List<FxSlot> _entries = new();
    private bool _initialized;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        EnsurePool();
        HideAll();
    }

    public bool Spawn(
        string effectName,
        Vector2 position,
        float rotation,
        int startSlice,
        int frameCount,
        float duration,
        float startScale = 1f,
        float endScale = 1.15f,
        Vector3? tint = null)
    {
        EnsurePool();
        if (_entries.Count == 0)
            return false;

        FxSlot? slot = null;
        foreach (var candidate in _entries)
        {
            if (!candidate.Active && candidate.Entity != null)
            {
                slot = candidate;
                break;
            }
        }

        if (slot == null)
        {
            // Reuse the slot closest to expiring so rapid attacks never create entities.
            float oldestProgress = -1f;
            foreach (var candidate in _entries)
            {
                if (candidate.Entity == null)
                    continue;
                float progress = candidate.Duration > 0f ? candidate.Time / candidate.Duration : 1f;
                if (progress > oldestProgress)
                {
                    oldestProgress = progress;
                    slot = candidate;
                }
            }
        }

        if (slot?.Entity == null || slot.Transform == null || slot.Sprite == null)
            return false;

        slot.Active = true;
        slot.Time = 0f;
        slot.Duration = Math.Max(0.02f, duration);
        slot.StartSlice = startSlice;
        slot.FrameCount = Math.Max(1, frameCount);
        slot.StartScale = startScale;
        slot.EndScale = endScale;

        slot.Transform.Origin = TransformComponent.TransformOrigin.Center;
        slot.Transform.Size = new Vector2(32f, 32f);
        slot.Transform.Scale = new Vector2(startScale, startScale);
        slot.Transform.Rotation = rotation;
        slot.Transform.WorldPosition = position;

        slot.Sprite.isUI = false;
        slot.Sprite.SpriteSheetPath = "combat_fx";
        slot.Sprite.SliceIndex = startSlice;
        slot.Sprite.Colour = tint ?? new Vector3(255f, 255f, 255f);
        slot.Sprite.SortingLayer = DrawLayer.Default;
        slot.Sprite.LayerDepth = 0.35f;

        LastStartSlice = startSlice;
        LastDuration = slot.Duration;
        LastPosition = position;
        _ = effectName;
        return true;
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        // Doc 35 §8: frozen while the shell pause menu owns the scene.
        if (RpgRuntimeUtil.IsPaused(scene))
            return;

        EnsurePool();
        foreach (var entry in _entries)
        {
            if (!entry.Active)
                continue;

            entry.Time += FrameDt;
            if (entry.Time >= entry.Duration)
            {
                entry.Active = false;
                if (entry.Transform != null)
                    entry.Transform.Scale = Vector2.Zero;
                continue;
            }

            float progress = Math.Clamp(entry.Time / entry.Duration, 0f, 1f);
            if (entry.Sprite != null)
            {
                int frame = Math.Min(entry.FrameCount - 1, (int)(progress * entry.FrameCount));
                entry.Sprite.SliceIndex = entry.StartSlice + frame;
            }

            if (entry.Transform != null)
            {
                float scale = MathHelper.Lerp(entry.StartScale, entry.EndScale, progress);
                entry.Transform.Scale = new Vector2(scale, scale);
            }
        }
    }

    private void EnsurePool()
    {
        if (_initialized && _entries.Count > 0)
            return;

        _initialized = true;
        if (gameObject == null)
            return;

        _entries.Clear();
        var scene = gameObject.ContextScene;
        if (scene == null)
            return;

        int count = Math.Max(1, PoolSize);
        for (int i = 0; i < count; i++)
        {
            var entity = RpgRuntimeUtil.FindEntity(scene, "CombatFx" + i);
            if (entity == null)
                continue;

            _entries.Add(new FxSlot
            {
                Entity = entity,
                Transform = entity.GetComponent<TransformComponent>(),
                Sprite = entity.GetComponent<SpriteComponent>(),
            });
        }
    }

    private void HideAll()
    {
        foreach (var entry in _entries)
        {
            entry.Active = false;
            if (entry.Transform != null)
                entry.Transform.Scale = Vector2.Zero;
        }
    }
}
