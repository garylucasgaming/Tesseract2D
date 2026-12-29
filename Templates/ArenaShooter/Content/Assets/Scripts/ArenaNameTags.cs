#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;

/// <summary>
/// World-space name tag follower above each player's head. Mirrors the
/// <see cref="ArenaGunVisual"/> follower pattern: one scene-shared world-space
/// UI canvas holds one label child per player, re-positioned every tick from the
/// player's transform. The name text comes from
/// <see cref="ArenaNetIdentity.DisplayName"/> (synced for networked players)
/// or the lobby's <see cref="ArenaNetRuntime.LocalPlayerName"/> offline; it is
/// re-read each tick only as a string reference compare, so the label updates
/// when the synced name arrives without allocating per frame.
/// </summary>
internal static class ArenaNameTags
{
    private const string CanvasName = "NameTagCanvas";

    private sealed class TagEntry
    {
        public GameObject? LabelObject;
        public TransformComponent? Transform;
        public LabelComponent? Label;
        public UICanvasComponent? Canvas;
        public string Name = string.Empty;
    }

    private static readonly Dictionary<PlayerController, TagEntry> Tags = new();

    /// <summary>Positions (and lazily creates) the name tag for one player.</summary>
    public static void UpdateFor(PlayerController? player)
    {
        if(player == null)
            return;

        var owner = player.gameObject;
        var scene = owner?.ContextScene;
        if(scene == null)
            return;

        if(owner == null || owner._isDestroyed)
        {
            Remove(player);
            return;
        }

        var position = player.Position;
        var tagPosition = new Vector2(position.X, position.Y - ArenaVisuals.NameTagOffsetY);

        if(Tags.TryGetValue(player, out var existing)
           && existing.LabelObject != null
           && !existing.LabelObject._isDestroyed
           && ReferenceEquals(existing.LabelObject.ContextScene, scene))
        {
            var syncedName = owner.GetComponent<ArenaNetIdentity>()?.DisplayName;
            if(!string.IsNullOrEmpty(syncedName) && !string.Equals(syncedName, existing.Name, StringComparison.Ordinal))
            {
                existing.Name = syncedName;
                if(existing.Label != null)
                    existing.Label.Text = syncedName;
            }
            if(existing.Transform != null)
                existing.Transform.WorldPosition = tagPosition;
            return;
        }

        var name = ResolveInitialName(owner, player);
        var canvasGo = EnsureCanvas(scene);
        var canvas = canvasGo.GetComponent<UICanvasComponent>();

        var labelGo = scene.Spawn($"NameTag_{owner.Name}_{player.PlayerId}", canvasGo, true);
        var transform = labelGo.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.Top;
            transform.SizeX = ArenaVisuals.NameTagWidth;
            transform.SizeY = ArenaVisuals.NameTagHeight;
            transform.ScaleX = 1f;
            transform.ScaleY = 1f;
            transform.WorldPosition = tagPosition;
        }

        var label = labelGo.AddComponent<LabelComponent>();
        label.Text = name;
        label.TextSize = ArenaVisuals.NameTagTextSize;
        label.TextColor = new Vector3(0.95f, 0.96f, 1f);
        label.FontAssetPath = ArenaVisuals.NameTagFont;
        label.HorizontalAlignment = UITextHorizontalAlignment.Center;
        label.VerticalAlignment = UITextVerticalAlignment.Top;
        label.RaycastTarget = false;
        label.IsActive = true;

        canvas?.ReloadChildren();
        Tags[player] = new TagEntry
        {
            LabelObject = labelGo,
            Transform = transform,
            Label = label,
            Canvas = canvas,
            Name = name,
        };
    }

    /// <summary>Destroys the name tag for a player (owner destroyed / scene teardown).</summary>
    public static void Remove(PlayerController? player)
    {
        if(player == null || !Tags.Remove(player, out var tag))
            return;

        if(tag.LabelObject != null && !tag.LabelObject._isDestroyed)
            tag.LabelObject.Destroy();
        if(tag.Canvas != null && tag.Canvas.gameObject != null && !tag.Canvas.gameObject._isDestroyed)
            tag.Canvas.ReloadChildren();
    }

    private static string ResolveInitialName(GameObject owner, PlayerController player)
    {
        var scene = owner.ContextScene;
        var syncedName = owner.GetComponent<ArenaNetIdentity>()?.DisplayName;
        if(!string.IsNullOrEmpty(syncedName))
            return syncedName;

        var session = ArenaNetRuntime.SessionOf(scene);
        if(session == null)
            return ArenaNetIdentity.SanitizeDisplayName(ArenaNetRuntime.LocalPlayerName, player.PlayerId);
        return ArenaNetIdentity.SanitizeDisplayName(null, player.PlayerId);
    }

    private static GameObject EnsureCanvas(GameScene scene)
    {
        var existing = ArenaRuntimeUtil.FindEntity(scene, CanvasName);
        if(existing != null)
        {
            var existingCanvas = existing.GetComponent<UICanvasComponent>() ?? existing.AddComponent<UICanvasComponent>();
            existingCanvas.Space = UISpace.World;
            existingCanvas.CanvasDrawLayer = DrawLayer.UI;
            return existing;
        }

        var canvasGo = scene.Spawn(CanvasName, 0f, 0f, true);
        var transform = canvasGo.GetComponent<TransformComponent>();
        if(transform != null)
        {
            transform.Origin = TransformComponent.TransformOrigin.TopLeft;
            transform.ScaleX = 1f;
            transform.ScaleY = 1f;
        }

        var canvas = canvasGo.AddComponent<UICanvasComponent>();
        canvas.Space = UISpace.World;
        canvas.CanvasDrawLayer = DrawLayer.UI;
        canvas.SortOrder = 100;
        return canvasGo;
    }
}
