#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Typed engine row bindings for the player's three parallel equipment links
/// (doc 35 §4.1 / §6.1). A GameObject's component table holds one component
/// per runtime type, so binding Swords, Armor and Spells rows side by side on
/// the same entity requires three distinct subclasses of
/// <see cref="DataLinkComponent"/>; every row capability (resolve, typed
/// <c>GetRow&lt;T&gt;</c>, runtime switching, change notification) comes from
/// the engine component. Scene YAML keys keep these historical names, and the
/// single-binding consumers (NPCs, pickups, enemies) use
/// <see cref="DataLinkComponent"/> directly.
/// </summary>
public class SwordSlotComponent : DataLinkComponent
{
}

/// <summary>Typed engine row binding for the player's armor row.</summary>
public class ArmorSlotComponent : DataLinkComponent
{
}

/// <summary>Typed engine row binding for the player's spell row.</summary>
public class SpellSlotComponent : DataLinkComponent
{
}
