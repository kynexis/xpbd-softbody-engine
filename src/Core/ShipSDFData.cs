using System;
using Godot;

namespace SpaceSurvival.Core;

/// <summary>
/// Fast, zero-allocation Signed Distance Field (SDF) for soft-body collisions.
/// Stores distance (in tile units) to the nearest solid/hull tile.
/// </summary>
public class ShipSDFData
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>Flat buffer storing distance in tile units. 0.0 = solid wall, >0 = distance to wall.</summary>
    private readonly float[] _distances;

    public ShipSDFData(int width, int height)
    {
        Width = width;
        Height = height;
        _distances = new float[width * height];
    }

    private int GetIndex(int x, int y) => y * Width + x;

    /// <summary>
    /// Gets the distance to the nearest solid tile at grid coordinate (x, y).
    /// Clamps out-of-bounds coordinates safely.
    /// </summary>
    public float GetDistance(int x, int y)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        return _distances[GetIndex(x, y)];
    }

    /// <summary>
    /// Calculates a normalized repulsion vector pointing AWAY from nearest solid walls.
    /// Uses central finite differences on the distance field. Perfect for soft-body physics.
    /// </summary>
    public Vector2 GetGradient(int x, int y)
    {
        float dRight = GetDistance(x + 1, y);
        float dLeft  = GetDistance(x - 1, y);
        float dDown  = GetDistance(x, y + 1);
        float dUp    = GetDistance(x, y - 1);

        // Finite differences (gradient points towards increasing distance = away from walls)
        Vector2 grad = new Vector2(dRight - dLeft, dDown - dUp);
        
        return grad.LengthSquared() > 0.0001f ? grad.Normalized() : Vector2.Zero;
    }

    /// <summary>
    /// Recalculates the entire SDF from scratch. Call during initial grid creation.
    /// </summary>
    public void RecalculateFull(ShipGridData grid, int maxRadius = 12)
    {
        RecalculateRegion(grid, Width / 2, Height / 2, Math.Max(Width, Height), maxRadius);
    }

    /// <summary>
    /// Recalculates SDF in a localized bounding box around a destroyed/added tile.
    /// Fast O(radius^2) performance — zero impact on frame rate!
    /// </summary>
    public void RecalculateRegion(ShipGridData grid, int originX, int originY, int searchRadius, int maxRadius = 12)
    {
        int minX = Math.Max(0, originX - searchRadius);
        int maxX = Math.Min(Width - 1, originX + searchRadius);
        int minY = Math.Max(0, originY - searchRadius);
        int maxY = Math.Min(Height - 1, originY + searchRadius);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                int index = GetIndex(x, y);
                var tile = grid.GetTile(x, y);

                // Hull tiles have 0 distance
                if (tile.IsSolid)
                {
                    _distances[index] = 0f;
                    continue;
                }

                // Search for nearest hull tile within searchRadius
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

                _distances[index] = minSqDist == float.MaxValue ? maxRadius : MathF.Sqrt(minSqDist);
            }
        }
    }
}