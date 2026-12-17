#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// One row of <c>Enemies.database</c>: stats, sprite cell and the cyclic
/// intent pattern ("attack,heavy,block,drain") used by the card battle.
/// </summary>
public class EnemyDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "NewEnemy";

    public string Title { get; set; } = "New Enemy";

    public int MaxHp { get; set; } = 20;

    public int AttackDamage { get; set; } = 5;

    public int HeavyDamage { get; set; } = 8;

    public int BlockGain { get; set; }

    /// <summary>Comma-separated encounter move tokens: attack, heavy, block, drain.</summary>
    public string Pattern { get; set; } = "attack,attack,heavy";

    public string SpriteSheet { get; set; } = "actors";

    /// <summary>Cell index of the first idle frame in <see cref="SpriteSheet"/>.</summary>
    public int SpriteSlice { get; set; }

    /// <summary>Rendered world-space size in pixels.</summary>
    public int WorldSize { get; set; } = 72;

    public bool IsBoss { get; set; }

    /// <summary>Boss enrages once HP falls to this fraction of max HP (0.5 for the Lich King).</summary>
    public float EnrageAt { get; set; } = 0.5f;

    public string Description { get; set; } = string.Empty;
}
