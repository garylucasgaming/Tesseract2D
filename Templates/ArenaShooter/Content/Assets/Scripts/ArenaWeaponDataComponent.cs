#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a weapon. Rows live in <c>Weapons.database</c>;
/// the ArenaShooter gameplay assembly prefixes the type to avoid colliding
/// with other templates.
/// </summary>
public class ArenaWeaponDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Weapon";

    /// <summary>Damage dealt per projectile hit.</summary>
    public int Damage { get; set; } = 10;

    /// <summary>Seconds between shots when holding the trigger.</summary>
    public float FireInterval { get; set; } = 0.35f;

    /// <summary>Max cone half-angle in degrees applied per shot.</summary>
    public float SpreadDegrees { get; set; } = 1f;

    /// <summary>Projectiles fired per shot (shotgun fires a spread).</summary>
    public int Pellets { get; set; } = 1;

    /// <summary>Projectile travel speed in world units per second.</summary>
    public float ProjectileSpeed { get; set; } = 900f;

    public int MagazineSize { get; set; } = 12;

    /// <summary>Seconds a full reload takes.</summary>
    public float ReloadTime { get; set; } = 1f;

    /// <summary>Ammo pool key consumed by this weapon (e.g. "Pistol").</summary>
    public string AmmoType { get; set; } = "Pistol";

    /// <summary>Projectile sprite asset key; empty means the engine default.</summary>
    public string ProjectileSprite { get; set; } = "";

    /// <summary>Pickup upgrade applied to this weapon: "Pierce", "Explosive",
    /// "Enlarged", or empty for none.</summary>
    public string UpgradeModifier { get; set; } = "";
}
