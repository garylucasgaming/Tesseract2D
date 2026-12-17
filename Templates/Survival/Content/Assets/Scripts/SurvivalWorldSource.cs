#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;

/// <summary>
/// Procedural world source for the Survival template. WorldGen fills all
/// logical z layers (z0 deepest magma .. z7 surface) from the bound 3D noise
/// graphs once per seed; the scene's five display maps read slices through the
/// engine <see cref="ITileMapSource"/> seam so the tilemap renderer, collider
/// checks and templates all see the same cells without repainting tilemaps.
/// Also owns the cached layered navigation grid used by point-and-click
/// pathfinding (slope cells with <see cref="TileDataComponent.IsSlope"/> link
/// adjacent z layers at the same (x, y)).
/// </summary>
public sealed class SurvivalWorldSource : ITileMapSource
{
    public const int LayerCount = 8;
    public const int SurfaceZ = 7;
    public const int CavernsMinZ = 3;
    public const int MagmaMaxZ = 2;
    public const int DefaultTileSize = 16;
    public const int SlopeVisualSlice = 40; // planks slice stands in for stairs/ramps

    public int Width { get; }
    public int Height { get; }
    public int TileSize { get; }
    public List<Point> SlopeColumns { get; } = new();

    private readonly int[,,] _visual;
    private readonly TileDataComponent?[,,] _tiles;
    private LayeredNavigationGrid? _navigation;

    public SurvivalWorldSource(int width, int height, int tileSize = DefaultTileSize)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        TileSize = Math.Max(1, tileSize);
        _visual = new int[LayerCount, Width, Height];
        _tiles = new TileDataComponent?[LayerCount, Width, Height];
    }

    public bool InBounds(int x, int y, int z)
        => x >= 0 && x < Width && y >= 0 && y < Height && z >= 0 && z < LayerCount;

    public void SetCell(int x, int y, int z, int visualSlice, TileDataComponent? tile)
    {
        if(!InBounds(x, y, z))
            return;
        _visual[z, x, y] = visualSlice;
        _tiles[z, x, y] = tile;
        _navigation = null;
    }

    public int GetGridValue(int x, int y, int slice)
        => InBounds(x, y, slice) ? _visual[slice, x, y] : 0;

    public DataComponent? GetTileData(int x, int y, int slice)
        => InBounds(x, y, slice) ? _tiles[slice, x, y] : null;

    public TileDataComponent? GetTile(int x, int y, int z)
        => InBounds(x, y, z) ? _tiles[z, x, y] : null;

    public bool IsSlope(int x, int y, int z)
        => GetTile(x, y, z)?.IsSlope == true;

    public bool IsWalkable(int x, int y, int z)
    {
        var tile = GetTile(x, y, z);
        if(tile == null || tile.hasCollider)
            return false;
        var tags = tile.Tags;
        if(HasTag(tags, "water") || HasTag(tags, "lava") || HasTag(tags, "wall"))
            return false;
        return true;
    }

    public static bool HasTag(List<string>? tags, string tag)
    {
        if(tags == null || string.IsNullOrEmpty(tag))
            return false;
        for(var i = 0; i < tags.Count; i++)
        {
            if(string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsSurfaceLayer(int z) => z == SurfaceZ;

    public static bool IsMagmaLayer(int z) => z <= MagmaMaxZ;

    public static bool IsCavernLayer(int z) => z >= CavernsMinZ && z < SurfaceZ;

    public static string BandName(int z)
    {
        if(IsSurfaceLayer(z))
            return "Surface";
        if(IsMagmaLayer(z))
            return "Magma Depths";
        return "Caverns";
    }

    public Vector2 CellCenter(int x, int y)
        => new((x + 0.5f) * TileSize, (y + 0.5f) * TileSize);

    public Point? WorldToCell(Vector2 logicalPosition)
    {
        var x = (int)MathF.Floor(logicalPosition.X / TileSize);
        var y = (int)MathF.Floor(logicalPosition.Y / TileSize);
        if(x < 0 || x >= Width || y < 0 || y >= Height)
            return null;
        return new Point(x, y);
    }

    /// <summary>
    /// Builds (once per world-content version) the pure layered A* grid from
    /// the current tile data. SetCell drops the cache so walls/edits rebuild.
    /// </summary>
    public LayeredNavigationGrid GetNavigationGrid()
    {
        if(_navigation != null)
            return _navigation;

        var navigation = new LayeredNavigationGrid(Width, Height, LayerCount);
        for(var z = 0; z < LayerCount; z++)
        {
            for(var y = 0; y < Height; y++)
            {
                for(var x = 0; x < Width; x++)
                {
                    var tile = _tiles[z, x, y];
                    navigation.SetCell(x, y, z, IsWalkable(x, y, z), tile?.IsSlope == true);
                }
            }
        }
        _navigation = navigation;
        return navigation;
    }

    public List<(int X, int Y)> CellsWithTag(int z, string tag)
    {
        var result = new List<(int X, int Y)>();
        if(z < 0 || z >= LayerCount)
            return result;
        for(var y = 0; y < Height; y++)
        {
            for(var x = 0; x < Width; x++)
            {
                var tile = _tiles[z, x, y];
                if(tile != null && HasTag(tile.Tags, tag))
                    result.Add((x, y));
            }
        }
        return result;
    }
}
