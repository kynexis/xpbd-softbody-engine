using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.World;

/// <summary>
/// High-performance 2D world map grid backed by a flat 1D struct array.
/// </summary>
public class WorldGridData
{
    public int Width { get; }
    public int Height { get; }
    public int CellCount => Width * Height;

    private readonly GridTile[] _tiles;
    private readonly HashSet<Vector2I> _dirtyCells = new();

    public WorldGridData(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Grid dimensions must be positive.");

        Width = width;
        Height = height;
        _tiles = new GridTile[width * height];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetIndex(int x, int y) => y * Width + x;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref GridTile GetTileRef(int x, int y)
        => ref _tiles[GetIndex(x, y)];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GridTile GetTile(int x, int y)
        => _tiles[GetIndex(x, y)];

    public void SetTile(int x, int y, GridTile tile)
    {
        _tiles[GetIndex(x, y)] = tile;
        _dirtyCells.Add(new Vector2I(x, y));
    }

    public bool IsInBounds(int x, int y)
        => x >= 0 && x < Width && y >= 0 && y < Height;

    public Vector2I[] FlushDirtyCells()
    {
        var count = _dirtyCells.Count;
        if (count == 0) return Array.Empty<Vector2I>();

        var result = new Vector2I[count];
        int i = 0;
        foreach (var cell in _dirtyCells)
            result[i++] = cell;

        _dirtyCells.Clear();
        return result;
    }

    public void MarkDirty(int x, int y) => _dirtyCells.Add(new Vector2I(x, y));

    public void ClearAll()
    {
        Array.Clear(_tiles);
        _dirtyCells.Clear();
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                _dirtyCells.Add(new Vector2I(x, y));
    }
}