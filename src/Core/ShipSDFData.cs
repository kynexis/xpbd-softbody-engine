using System;
using Godot;

namespace SpaceSurvival.Core;

/// <summary>
/// Fast, zero-allocation Signed Distance Field (SDF) with corner smoothing.
/// Stores distance (in tile units) to the nearest solid/hull tile.
/// </summary>
public class ShipSDFData
{
    public int Width { get; }
    public int Height { get; }

    private readonly float[] _distances;

    public ShipSDFData(int width, int height)
    {
        Width = width;
        Height = height;
        _distances = new float[width * height];
    }

    private int GetIndex(int x, int y) => y * Width + x;

    public float GetDistance(int x, int y)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        return _distances[GetIndex(x, y)];
    }

    public Vector2 GetGradient(int x, int y)
    {
        float dRight = GetDistance(x + 1, y);
        float dLeft  = GetDistance(x - 1, y);
        float dDown  = GetDistance(x, y + 1);
        float dUp    = GetDistance(x, y - 1);

        Vector2 grad = new Vector2(dRight - dLeft, dDown - dUp);
        return grad.LengthSquared() > 0.0001f ? grad.Normalized() : Vector2.Zero;
    }

    public void RecalculateFull(ShipGridData grid, int maxRadius = 12)
    {
        RecalculateRegion(grid, Width / 2, Height / 2, Math.Max(Width, Height), maxRadius);
    }

    public void RecalculateRegion(ShipGridData grid, int originX, int originY, int searchRadius, int maxRadius = 12)
    {
        int minX = Math.Max(0, originX - searchRadius);
        int maxX = Math.Min(Width - 1, originX + searchRadius);
        int minY = Math.Max(0, originY - searchRadius);
        int maxY = Math.Min(Height - 1, originY + searchRadius);

        const float cornerRadius = 0.15f; // ~2.4px corner bevel/rounding for smooth corner bouncing

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                int index = GetIndex(x, y);
                var tile = grid.GetTile(x, y);

                if (tile.IsSolid)
                {
                    _distances[index] = 0f;
                    continue;
                }

                float minSqDist = float.MaxValue;
                int sMinX = Math.Max(0, x - maxRadius);
                int sMaxX = Math.Min(Width - 1, x + maxRadius);
                int sMinY = Math.Max(0, y - maxRadius);
                int sMaxY = Math.Min(Height - 1, y + maxRadius);

                for (int sy = sMinY; sy <= sMaxY; sy++)
                {
                    for (int sx = sMinX; sx <= sMaxX; sx++)
                    {
                        if (grid.GetTile(sx, sy).IsSolid)
                        {
                            float dx = x - sx;
                            float dy = y - sy;
                            float sqDist = dx * dx + dy * dy;
                            if (sqDist < minSqDist)
                                minSqDist = sqDist;
                        }
                    }
                }

                float exactDist = minSqDist == float.MaxValue ? maxRadius : MathF.Sqrt(minSqDist);
                
                // Smooth sharp 90° block corners into gentle circular arcs
                _distances[index] = MathF.Max(0f, exactDist - cornerRadius);
            }
        }
    }
}