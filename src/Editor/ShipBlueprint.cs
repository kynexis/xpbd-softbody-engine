using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Editor;

/// <summary>
/// Data structure for editing and serializing ship layouts.
/// </summary>
public class ShipBlueprint
{
    public int Width { get; }
    public int Height { get; }
    private readonly Dictionary<Vector2I, ShipTile> _tiles = new();

    public ShipBlueprint(int width, int height)
    {
        Width = width;
        Height = height;
    }

    public void SetTile(int x, int y, ShipTile tile)
    {
        Vector2I pos = new Vector2I(x, y);
        if (tile.IsEmpty)
            _tiles.Remove(pos);
        else
            _tiles[pos] = tile;
    }

    public ShipTile GetTile(int x, int y)
    {
        Vector2I pos = new Vector2I(x, y);
        return _tiles.TryGetValue(pos, out var tile) ? tile : ShipTile.Empty;
    }

    public Dictionary<Vector2I, ShipTile> GetAllTiles() => _tiles;

    public void Clear() => _tiles.Clear();
}