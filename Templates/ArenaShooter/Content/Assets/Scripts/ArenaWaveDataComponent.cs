#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing one escalation wave. Rows live in
/// <c>Waves.database</c>; the ArenaShooter gameplay assembly prefixes the type
/// to avoid colliding with other templates.
/// </summary>
public class ArenaWaveDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Wave";

    public int CrawlerCount { get; set; }

    public int SkittererCount { get; set; }

    public int BruiserCount { get; set; }

    public int BomberCount { get; set; }

    /// <summary>Seconds between individual enemy spawns within the wave.</summary>
    public float SpawnInterval { get; set; } = 2f;

    /// <summary>Number of arena spawn points the wave distributes across (1..8).</summary>
    public int SpawnerCount { get; set; } = 1;
}
