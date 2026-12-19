#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using System.Collections.Generic;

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

    /// <summary>
    /// Terrain row names (row-major over the footprint) recorded at placement
    /// time so teardown (<see cref="SurvivalRuntimeUtil.DestroyBuilding"/>) can
    /// restore the original cells; empty when a cell had no terrain.
    /// </summary>
    public List<string> OriginalTileRows = new();
}
