#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Runtime state for one spawned resource node entity: which Resources row it
/// represents, its current hit points, depletion flag and respawn countdown.
/// Ticked by <see cref="Harvester"/> (respawn is independent of active z).
/// </summary>
public class ResourceNodeComponent : GameComponent
{
    public string RowName = string.Empty;

    public float CurrentHp;

    public bool IsDepleted;

    public float RespawnRemaining;

    public int Z;

    public float MaxHp = 1f;
}
