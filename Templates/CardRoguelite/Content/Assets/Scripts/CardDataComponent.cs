#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// One row of <c>Cards.database</c>: a fully data-driven card definition.
/// Adding a card to the game is one database row - no scene or code edits.
/// <see cref="CardEffectSystem"/> interprets the effect parameters.
/// </summary>
public class CardDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "NewCard";

    public string Title { get; set; } = "New Card";

    public string CardType { get; set; } = "Attack";

    public string Rarity { get; set; } = "Common";

    public int Cost { get; set; } = 1;

    public string Description { get; set; } = string.Empty;

    /// <summary>Cell index in the <c>cards_art</c> spritesheet (legacy fallback).</summary>
    public int ArtSlice { get; set; }

    /// <summary>
    /// Legacy icon key (the HEAD-era art set has no <c>Textures/Icons/</c>
    /// textures); unused for rendering - card art always renders from the
    /// <c>cards_art</c> spritesheet <see cref="ArtSlice"/>.
    /// </summary>
    public string Icon { get; set; } = string.Empty;

    public int Damage { get; set; }

    /// <summary>Number of damage instances (multi-hit cards set this above 1).</summary>
    public int Hits { get; set; } = 1;

    public int Block { get; set; }

    public int Draw { get; set; }

    public int EnergyGain { get; set; }

    public int Heal { get; set; }

    public int Poison { get; set; }

    /// <summary>Permanent attack bonus gained for the rest of the combat.</summary>
    public int Strength { get; set; }

    /// <summary>Block gained at the end of every player turn for the rest of the combat.</summary>
    public int Metallicize { get; set; }
}
