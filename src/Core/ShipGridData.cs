using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Godot;

namespace SpaceSurvival.Core;

/// <summary>
/// High-performance 2D grid backed by a flat 1D struct array.
/// All game logic reads/writes go through this class.
/// TileMapLayer is purely a visual consumer of the dirty cell set.
/// </summary>
public class ShipGridData
{
    public int Width { get; }
    public int Height { get; }
    public int CellCount => Width * Height;

    private readonly GridTile[] _tiles;

    /// <summary>Accumulates changed cell coordinates during a frame. Deduplicates automatically.</summary>
    private readonly HashSet<Vector2I> _dirtyCells = new();

    public ShipGridData(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentException("Grid dimensions must be positive.");

        Width = width;
        Height = height;
        _tiles = new GridTile[width * height];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetIndex(int x, int y) => y * Width + x;

    /// <summary>
    /// Returns a reference to the tile at (x, y) for in-place mutation.
    /// Caller is responsible for bounds-checking via IsInBounds.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref GridTile GetTileRef(int x, int y)
        => ref _tiles[GetIndex(x, y)];

    /// <summary>
    /// Returns a copy of the tile at (x, y). Use GetTileRef for mutation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public GridTile GetTile(int x, int y)
        => _tiles[GetIndex(x, y)];

    /// <summary>
    /// Sets a tile and marks the cell as dirty for visual sync.
    /// </summary>
    public void SetTile(int x, int y, GridTile tile)
    {
        _tiles[GetIndex(x, y)] = tile;
        _dirtyCells.Add(new Vector2I(x, y));
    }

    public bool IsInBounds(int x, int y)
        => x >= 0 && x < Width && y >= 0 && y < Height;

    /// <summary>
    /// Enumerates the 4 cardinal neighbors of (x, y). Skips out-of-bounds.
    /// </summary>
    public Span<(int nx, int ny)> GetNeighbors(int x, int y, Span<(int nx, int ny)> buffer)
    {
        int count = 0;
        if (x > 0) buffer[count++] = (x - 1, y);
        if (x < Width - 1) buffer[count++] = (x + 1, y);
        if (y > 0) buffer[count++] = (x, y - 1);
        if (y < Height - 1) buffer[count++] = (x, y + 1);
        return buffer[..count];
    }

    /// <summary>
    /// Returns an array of dirty cells and clears the set for the next frame.
    /// Call this once per frame before SyncVisuals.
    /// </summary>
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

    /// <summary>
    /// Marks a single cell as dirty without modifying the tile.
    /// Useful when a visual-only change is needed (e.g., power state toggle).
    /// </summary>
    public void MarkDirty(int x, int y) => _dirtyCells.Add(new Vector2I(x, y));

    /// <summary>
    /// Clears the entire grid to empty tiles. Marks all cells dirty.
    /// </summary>
    public void ClearAll()
    {
        Array.Clear(_tiles);
        _dirtyCells.Clear();
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
                _dirtyCells.Add(new Vector2I(x, y));
    }

    /// <summary>
    /// Returns the total power supply available from all non-empty tiles.
    /// </summary>
    public int GetTotalPower()
    {
        int total = 0;
        for (int i = 0; i < _tiles.Length; i++)
            total += _tiles[i].PowerSupply;
        return total;
    }
    
    public struct ThrustCapabilities
    {
        public float ForwardPower;
        public float ReversePower;
        public float StrafeLeftPower;
        public float StrafeRightPower;
        public float TurnPower;
    }

    /// <summary>
    /// Scans the 1D grid array and calculates total available thrust power per direction.
    /// </summary>
    /// <summary>
    /// Scans the 1D grid array and calculates total thrust power based on tile rotation.
    /// </summary>
    public ThrustCapabilities GetThrustCapabilities(float powerPerThruster = 1500f, float torquePerRCS = 500f)
    {
        ThrustCapabilities capabilities = default;

        for (int i = 0; i < _tiles.Length; i++)
        {
            var tile = _tiles[i];
            if (tile.IsEmpty || tile.Health <= 0f) continue;

            if (tile.TileTypeId == 5) // Unified Thruster Tile
            {
                switch (tile.Rotation)
                {
                    case 0: capabilities.ForwardPower += powerPerThruster; break;    // Facing Down/South -> Pushes Forward
                    case 2: capabilities.ReversePower += powerPerThruster; break;    // Facing Up/North -> Pushes Reverse
                    case 1: capabilities.StrafeLeftPower += powerPerThruster; break; // Facing Right/East -> Pushes Left
                    case 3: capabilities.StrafeRightPower += powerPerThruster; break;// Facing Left/West -> Pushes Right
                }
                capabilities.TurnPower += torquePerRCS; // Adds turning agility
            }
        }

        // Default base maneuvering if ship has no thrusters built yet
        if (capabilities.ForwardPower == 0f) capabilities.ForwardPower = 400f;
        if (capabilities.ReversePower == 0f) capabilities.ReversePower = 300f;
        if (capabilities.StrafeLeftPower == 0f) capabilities.StrafeLeftPower = 200f;
        if (capabilities.StrafeRightPower == 0f) capabilities.StrafeRightPower = 200f;
        if (capabilities.TurnPower == 0f) capabilities.TurnPower = 200f;

        return capabilities;
    }
}
