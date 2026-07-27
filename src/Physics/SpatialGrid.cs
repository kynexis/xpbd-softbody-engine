using Godot;
using System.Collections.Generic;

public class SpatialGrid
{
    private readonly Dictionary<int, List<PhysicsCell>> grid = new();
    private readonly List<List<PhysicsCell>> listPool = new();
    private readonly List<PhysicsCell> queryResultCache = new(256);
    private readonly int cellSize;

    public SpatialGrid(int size)
    {
        cellSize = size;
    }

    private int GetHash(int x, int y)
    {
        return x * 92837111 ^ y * 689287499;
    }

    public void RegisterCell(PhysicsCell cell)
    {
        int gridX = (int)(cell.Position.X / cellSize);
        int gridY = (int)(cell.Position.Y / cellSize);
        int key = GetHash(gridX, gridY);

        if (!grid.TryGetValue(key, out var cellList))
        {
            // Reuse a list from the pool to avoid heap allocations
            if (listPool.Count > 0)
            {
                int lastIdx = listPool.Count - 1;
                cellList = listPool[lastIdx];
                listPool.RemoveAt(lastIdx);
                cellList.Clear();
            }
            else
            {
                cellList = new List<PhysicsCell>(16);
            }
            grid[key] = cellList;
        }
        cellList.Add(cell);
    }

    /// <summary>
    /// Zero-allocation query method. Returns a pooled reference list.
    /// </summary>
    public List<PhysicsCell> GetNearbyCells(PhysicsCell cell)
    {
        queryResultCache.Clear();
        int gridX = (int)(cell.Position.X / cellSize);
        int gridY = (int)(cell.Position.Y / cellSize);

        for (int x = gridX - 1; x <= gridX + 1; x++)
        {
            for (int y = gridY - 1; y <= gridY + 1; y++)
            {
                int key = GetHash(x, y);
                if (grid.TryGetValue(key, out var cellList))
                {
                    queryResultCache.AddRange(cellList);
                }
            }
        }
        return queryResultCache;
    }

    public void Clear()
    {
        foreach (var pair in grid)
        {
            pair.Value.Clear();
            listPool.Add(pair.Value);
        }
        grid.Clear();
    }
}