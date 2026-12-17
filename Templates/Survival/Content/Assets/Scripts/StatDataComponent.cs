#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing one allocatable character stat. Rows live in
/// <c>Stats.database</c>; <see cref="StatsController"/> computes the current
/// value from <c>StartingValue + allocatedPoints * PerPointGain</c>.
/// </summary>
public class StatDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Stat";

    public float StartingValue { get; set; }

    public float PerPointGain { get; set; } = 1f;

    /// <summary>Maximum number of points that may be allocated to this stat.</summary>
    public int Cap { get; set; } = 20;
}
