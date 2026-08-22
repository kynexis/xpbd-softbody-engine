using System;
using Godot;

namespace SpaceSurvival.Core;

public class SpatialGrid
{
    public int[] CellHead;
    public int[] CellNext;

    public float CellSize { get; }
    private readonly float invCellSize;
    private readonly int tableMask;

    public SpatialGrid(float cellSize = 4.0f, int tableSize = 32768, int maxCells = 16384)
    {
        CellSize = cellSize;
        invCellSize = 1.0f / cellSize;

        tableSize = Mathf.NearestPo2(tableSize);
        tableMask = tableSize - 1;

        CellHead = new int[tableSize];
        CellNext = new int[maxCells];
        Array.Fill(CellHead, -1);
    }

    public void EnsureCapacity(int maxCells)
    {
        if (maxCells > CellNext.Length)
        {
            Array.Resize(ref CellNext, Math.Max(CellNext.Length * 2, maxCells));
        }
    }

    /// <summary>
    /// Fast Grid Coordinates using precomputed multiplication
    /// </summary>
    public (int gridX, int gridY) GetGridCoords(Vector2 position)
    {
        return ((int)MathF.Floor(position.X * invCellSize), (int)MathF.Floor(position.Y * invCellSize));
    }

    public int GetHash(int gridX, int gridY)
    {
        return ((gridX * 73856093) ^ (gridY * 19349663)) & tableMask;
    }

    public void RegisterCell(int cellIndex, Vector2 position)
    {
        EnsureCapacity(cellIndex + 1);

        var (gridX, gridY) = GetGridCoords(position);
        int hash = GetHash(gridX, gridY);

        CellNext[cellIndex] = CellHead[hash];
        CellHead[hash] = cellIndex;
    }

    public void Clear()
    {
        Array.Fill(CellHead, -1);
    }
}