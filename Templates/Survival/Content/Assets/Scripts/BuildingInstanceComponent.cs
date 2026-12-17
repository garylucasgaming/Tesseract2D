#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Runtime state for a placed building entity (spawned by
/// <see cref="BuildPlacer"/>): row name, footprint cell origin and z level.
/// </summary>
public class BuildingInstanceComponent : GameComponent
{
    public string RowName = string.Empty;

    public int Z;

    public int CellX;

    public int CellY;

    public int FootprintW = 1;

    public int FootprintH = 1;

    public float CurrentHp;

    public float MaxHp = 1f;

    public string Station = string.Empty;
}
