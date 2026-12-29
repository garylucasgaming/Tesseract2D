#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

/// <summary>
/// World-space weapon sprite attached to a player entity (local player, host
/// ghost, or network replica). Mirrors the <c>Fx_PlayerDust</c> follower
/// pattern: a persistent runtime entity re-positioned every tick from its
/// owner's transform + aim direction.
/// <para>
/// The slice follows the player's current weapon through
/// <see cref="ArenaNetIdentity.WeaponRef"/> (synced for replicas) or the local
/// <see cref="WeaponSystem.CurrentWeaponName"/>; without either it falls back
/// to the starting pistol. Rotation is the aim angle (radians); aiming left
/// flips the sprite vertically so the gun does not render upside down.
/// </para>
/// </summary>
internal static class ArenaGunVisual
{
    private static readonly Dictionary<PlayerController, GameObject> Guns = new();

    /// <summary>Positions/rotates (and lazily creates) the gun for one player.</summary>
    public static void UpdateFor(PlayerController? player)
    {
        if (player == null)
            return;

        var owner = player.gameObject;
        var scene = owner?.ContextScene;
        if (scene == null)
            return;

        if (owner == null || owner._isDestroyed)
        {
            Remove(player);
            return;
        }

        var spriteRef = ResolveWeaponSpriteRef(player);
        var parsed = ArenaRuntimeUtil.ParseSpriteRef(spriteRef) ?? (ArenaVisuals.WeaponSheet, 0);
        if (!ArenaRuntimeUtil.BuiltAssetExists(scene, "Textures", parsed.Sheet))
            return;

        if (!Guns.TryGetValue(player, out var gun)
            || gun == null
            || gun._isDestroyed
            || !ReferenceEquals(gun.ContextScene, scene))
        {
            gun = scene.Spawn($"Gun_{owner.Name}_{player.PlayerId}", owner.GetComponent<TransformComponent>()?.WorldPosition.X ?? 0f, owner.GetComponent<TransformComponent>()?.WorldPosition.Y ?? 0f, true);
            var freshTransform = gun.GetComponent<TransformComponent>();
            if (freshTransform != null)
            {
                freshTransform.Origin = TransformComponent.TransformOrigin.Center;
                freshTransform.Scale = Vector2.One;
                freshTransform.Size = new Vector2(ArenaVisuals.WeaponSize, ArenaVisuals.WeaponSize);
            }

            var freshSprite = gun.GetComponent<SpriteComponent>() ?? gun.AddComponent<SpriteComponent>();
            freshSprite.SortingLayer = DrawLayer.Background;
            freshSprite.LayerDepth = ArenaVisuals.DepthWeapon;
            Guns[player] = gun;
        }

        var sprite = gun.GetComponent<SpriteComponent>() ?? gun.AddComponent<SpriteComponent>();
        sprite.SpriteSheetPath = parsed.Sheet;
        sprite.SliceIndex = parsed.Slice;
        sprite.SortingLayer = DrawLayer.Background;
        sprite.LayerDepth = ArenaVisuals.DepthWeapon;

        var aim = player.AimDirection;
        sprite.Effects = aim.X < 0f ? SpriteEffects.FlipVertically : SpriteEffects.None;

        var transform = gun.GetComponent<TransformComponent>();
        if (transform != null)
        {
            var perpendicular = new Vector2(-aim.Y, aim.X);
            transform.WorldPosition = player.Position
                + aim * ArenaVisuals.GunAimDistance
                + perpendicular * ArenaVisuals.GunHandOffset;
            transform.Rotation = MathF.Atan2(aim.Y, aim.X);
        }

        gun.isActive = !player.IsDead;
    }

    /// <summary>Destroys the gun visual for a player (owner destroyed / scene teardown).</summary>
    public static void Remove(PlayerController? player)
    {
        if (player == null || !Guns.Remove(player, out var gun))
            return;
        if (gun != null && !gun._isDestroyed)
            gun.Destroy();
    }

    private static string ResolveWeaponSpriteRef(PlayerController player)
    {
        var identity = player.gameObject?.GetComponent<ArenaNetIdentity>();
        if (identity != null && !string.IsNullOrWhiteSpace(identity.WeaponRef))
            return identity.WeaponRef;

        var weapon = player.Weapon;
        if (weapon != null && !string.IsNullOrWhiteSpace(weapon.CurrentWeaponName))
            return ArenaVisuals.WeaponSpriteRefFor(weapon.CurrentWeaponName);

        return ArenaVisuals.WeaponSpriteRefFor("Pistol");
    }
}
