using Godot;
using System;
using System.Collections.Generic;

namespace SpaceSurvival.Core;

public class SpatialGrid
{
    private readonly Dictionary<int, List<int>> grid = new();
    private readonly List<List<int>> listPool = new();
    private readonly int cellSize;

    [ThreadStatic]
    private static List<int>? threadLocalQueryCache;

    public SpatialGrid(int size)
    {
        cellSize = size;
    }

    private int GetHash(int x, int y) => x * 92837111 ^ y * 689287499;

    public void RegisterCell(int cellIndex, Vector2 position)
    {
        int gridX = (int)(position.X / cellSize);
        int gridY = (int)(position.Y / cellSize);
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
                cellList = new List<int>(16);
            }
            grid[key] = cellList;
        }
        cellList.Add(cellIndex);
    }

    public List<int> GetNearbyCells(Vector2 position)
    {
        threadLocalQueryCache ??= new List<int>(256);
        threadLocalQueryCache.Clear();

        int gridX = (int)(position.X / cellSize);
        int gridY = (int)(position.Y / cellSize);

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