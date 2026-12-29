#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// World-space aim crosshair rendered at the local player's resolved
/// <see cref="PlayerController.AimPoint"/> — the same point the player's aim
/// direction was derived from this tick (absolute mouse cursor projected
/// through the camera, or stick reticle at a fixed radius for gamepad aim).
/// Hidden while the local player is dead or no aim source is available.
/// </summary>
internal static class ArenaCrosshair
{
    private static GameObject? _crosshair;
    private static GameScene? _scene;

    public static void Update(GameScene? scene, PlayerController? localPlayer)
    {
        if (scene == null || !ArenaRuntimeUtil.IsPlaying(scene))
            return;

        var owner = localPlayer?.gameObject;
        if (localPlayer == null || owner == null || owner._isDestroyed || localPlayer.IsDead)
        {
            if (_crosshair != null && !_crosshair._isDestroyed)
                _crosshair.isActive = false;
            return;
        }

        if (!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", ArenaVisuals.CrosshairSheet))
            return;

        if (_crosshair == null || _crosshair._isDestroyed || !ReferenceEquals(_scene, scene))
        {
            _scene = scene;
            _crosshair = scene.Spawn("Fx_Crosshair", 0f, 0f, true);
            var freshTransform = _crosshair.GetComponent<TransformComponent>();
            if (freshTransform != null)
            {
                freshTransform.Origin = TransformComponent.TransformOrigin.Center;
                freshTransform.Scale = Vector2.One;
                freshTransform.Size = new Vector2(ArenaVisuals.CrosshairSize, ArenaVisuals.CrosshairSize);
            }

            var freshSprite = _crosshair.GetComponent<SpriteComponent>() ?? _crosshair.AddComponent<SpriteComponent>();
            freshSprite.SpriteSheetPath = ArenaVisuals.CrosshairSheet;
            freshSprite.SliceIndex = 0;
            freshSprite.SortingLayer = DrawLayer.Foreground;
            freshSprite.LayerDepth = ArenaVisuals.DepthCrosshair;
        }

        if (!localPlayer.HasAimPoint)
        {
            _crosshair.isActive = false;
            return;
        }

        _crosshair.isActive = true;
        var transform = _crosshair.GetComponent<TransformComponent>();
        if (transform != null)
            transform.WorldPosition = localPlayer.AimPoint;
    }
}
