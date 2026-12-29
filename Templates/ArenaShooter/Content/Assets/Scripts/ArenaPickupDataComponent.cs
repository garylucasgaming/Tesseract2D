#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a floor pickup. Rows live in
/// <c>Pickups.database</c>; the ArenaShooter gameplay assembly prefixes the
/// type to avoid colliding with other templates.
/// </summary>
public class ArenaPickupDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Pickup";

    /// <summary>"Health", "Ammo", "Weapon", or "Upgrade".</summary>
    public string PickupKind { get; set; } = "Health";

    /// <summary>Health points restored or ammo rounds granted (kind-dependent).</summary>
    public int Amount { get; set; }

    /// <summary>For "Ammo" kind: the weapon row name whose pool is refilled.</summary>
    public string TargetWeapon { get; set; } = "";

    /// <summary>For "Weapon" kind: the weapon row name granted on pickup.</summary>
    public string WeaponGrant { get; set; } = "";

    /// <summary>For "Upgrade" kind: "Pierce", "Explosive", or "Enlarged".</summary>
    public string UpgradeModifier { get; set; } = "";

    /// <summary>Pickup sprite asset key; empty until art lands.</summary>
    public string PickupSprite { get; set; } = "";

    /// <summary>Seconds the pickup stays on the floor before despawning.</summary>
    public float Lifetime { get; set; } = 20f;
}
