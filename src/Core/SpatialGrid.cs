using Godot;
using System;
using System.Collections.Generic;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.Core;

public class SpatialGrid
{
    private readonly Dictionary<int, List<PhysicsCell>> grid = new();
    private readonly List<List<PhysicsCell>> listPool = new();
    private readonly int cellSize;

    // Thread-Local Cache: Every CPU worker thread gets its own private query list!
    // This prevents Parallel.For threads from stepping on each other's cache.
    [ThreadStatic]
    private static List<PhysicsCell>? threadLocalQueryCache;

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
    /// Thread-safe, zero-allocation spatial query.
    /// </summary>
    public List<PhysicsCell> GetNearbyCells(PhysicsCell cell)
    {
        // Lazily initialize a thread-private list for whichever CPU core is running this query
        threadLocalQueryCache ??= new List<PhysicsCell>(256);
        threadLocalQueryCache.Clear();

        int gridX = (int)(cell.Position.X / cellSize);
        int gridY = (int)(cell.Position.Y / cellSize);

        for (int x = gridX - 1; x <= gridX + 1; x++)
        {
            for (int y = gridY - 1; y <= gridY + 1; y++)
            {
                int key = GetHash(x, y);
                if (grid.TryGetValue(key, out var cellList))
                {
                    threadLocalQueryCache.AddRange(cellList);
                }
            }
        }
        return threadLocalQueryCache;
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