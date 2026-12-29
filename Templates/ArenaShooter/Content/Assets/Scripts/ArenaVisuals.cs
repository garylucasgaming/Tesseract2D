#nullable enable
using System;
using Engine.Core.ECS.Components;

/// <summary>
/// Single visual scale and draw-order policy for the ArenaShooter template.
/// Every on-screen size (world units == pixels at camera zoom 1) is derived
/// from one place so the player, enemies, pickups, projectiles and the 96px
/// tilemap cells stay in proportion. Gameplay hitboxes stay separate constants
/// (PlayerController.BodyRadius, ProjectileSystem.EnemyBaseRadius / BaseRadius).
/// <para>
/// Draw-order bands: the sprite renderer sorts by <c>SortingLayer</c> then
/// <c>LayerDepth</c>. Scene tilemap layers draw first (ground + wall ring),
/// then world sprites on <c>DrawLayer.Background</c> with distinct LayerDepth
/// bands, then particles on <c>DrawLayer.Default</c>, then the crosshair on
/// <c>DrawLayer.Foreground</c>. Equal-depth sprites are never authored across
/// roles, so unstable re-sorts can no longer flip floor/walls/props against
/// each other.
/// </para>
/// </summary>
public static class ArenaVisuals
{
    // --- Scale policy (source art px -> scale -> on-screen px) ---
    /// <summary>Tilemap cell size: 16px source tiles at x6 = 96px cells.</summary>
    public const float TileCellSize = 96f;
    /// <summary>Player: 24px source at x3 = 72px.</summary>
    public const float PlayerSize = 72f;
    /// <summary>Pickup: 24px source at x1.83 = 44px.</summary>
    public const float PickupSize = 44f;
    /// <summary>Projectile: 24px source at x0.83 = 20px (visual only).</summary>
    public const float ProjectileSize = 20f;
    /// <summary>Held weapon sprite: 24px source at x2.67 = 64px cell.</summary>
    public const float WeaponSize = 64f;
    /// <summary>Crosshair: 64px source drawn at 48px.</summary>
    public const float CrosshairSize = 48f;

    // --- Sprite attachment / aim helpers ---
    /// <summary>Distance from the player center to the muzzle along the aim.</summary>
    public const float MuzzleOffset = 42f;
    /// <summary>Distance from the player center to the held weapon sprite.</summary>
    public const float GunAimDistance = 30f;
    /// <summary>Side offset of the held weapon (right hand) from the aim axis.</summary>
    public const float GunHandOffset = 14f;
    /// <summary>Gamepad reticle radius around the player when stick aim overrides the mouse.</summary>
    public const float CrosshairGamepadDistance = 150f;

    // --- Name tag (world-space UI label above each player) ---
    /// <summary>Label top above the player center: half the 72px body plus a small gap.</summary>
    public const float NameTagOffsetY = PlayerSize * 0.5f + 26f;
    public const float NameTagWidth = 240f;
    public const float NameTagHeight = 32f;
    public const float NameTagTextSize = 22f;
    public const string NameTagFont = "Kenney Future Narrow";

    // --- Draw-order bands ---
    public const float DepthFloor = 0.10f;
    public const float DepthPad = 0.15f;
    public const float DepthPickup = 0.50f;
    public const float DepthEnemy = 0.60f;
    public const float DepthPlayer = 0.65f;
    public const float DepthWeapon = 0.66f;
    public const float DepthProjectile = 0.70f;
    public const float DepthFx = 0.82f;
    public const float DepthCrosshair = 0.95f;

    // --- Asset keys ---
    public const string TileSheet = "arena_tiles";
    public const string WeaponSheet = "weapons";
    public const string CrosshairSheet = "crosshair";

    /// <summary>Enemy visual diameter for a row Scale (24px source x Scale).</summary>
    public static float EnemySize(float scale)
        => ProjectileSystem.EnemyBaseRadius * 2f * MathF.Max(0.1f, scale);

    /// <summary>Held weapon sheet slice for a weapon row name (pistol default).</summary>
    public static int WeaponSliceFor(string? weaponName)
    {
        switch ((weaponName ?? string.Empty).Trim().ToUpperInvariant())
        {
            case "SHOTGUN":
                return 4;
            case "SMG":
                return 2;
            case "PISTOL":
            default:
                return 0;
        }
    }

    /// <summary>Database-style <c>sheet:slice</c> ref for the held weapon sprite.</summary>
    public static string WeaponSpriteRefFor(string? weaponName)
        => WeaponSheet + ":" + WeaponSliceFor(weaponName).ToString();
}
