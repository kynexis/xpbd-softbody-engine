using System;
using System.Runtime.InteropServices;
using Godot;

namespace SpaceSurvival.World;

public class WorldSDFData
{
    public int Width { get; }
    public int Height { get; }

    private readonly float[] _distances;
    private readonly float[] _smoothedDistances; // Dedicated buffer for smoothed physics

    public WorldSDFData(int width, int height)
    {
        Width = width;
        Height = height;
        _distances = new float[width * height];
        _smoothedDistances = new float[width * height];
    }

    private int GetIndex(int x, int y) => y * Width + x;

    public float GetDistance(int x, int y)
    {
        x = Math.Clamp(x, 0, Width - 1);
        y = Math.Clamp(y, 0, Height - 1);
        return _smoothedDistances[GetIndex(x, y)];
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

    /// <summary>
    /// Smooth Hermite/Cubic interpolation prevents physics objects from catching on grid corners.
    /// </summary>
    public float GetInterpolatedDistance(Vector2 pos, float tileSize)
    {
        float tx = (pos.X / tileSize) - 0.5f;
        float ty = (pos.Y / tileSize) - 0.5f;

        int x0 = Mathf.FloorToInt(tx);
        int y0 = Mathf.FloorToInt(ty);
        int x1 = x0 + 1;
        int y1 = y0 + 1;

        // Bilinear interpolation matches GPU filter_linear and avoids zero-gradient ridges at tile boundaries
        float fx = tx - x0;
        float fy = ty - y0;

        float d00 = GetDistance(x0, y0);
        float d10 = GetDistance(x1, y0);
        float d01 = GetDistance(x0, y1);
        float d11 = GetDistance(x1, y1);

        float top = Mathf.Lerp(d00, d10, fx);
        float bottom = Mathf.Lerp(d01, d11, fx);

        return Mathf.Lerp(top, bottom, fy) * tileSize;
    }

    public Vector2 GetInterpolatedGradient(Vector2 pos, float tileSize)
    {
        float eps = 0.5f; // Smaller epsilon yields smoother continuous collision vectors
        float dRight = GetInterpolatedDistance(pos + new Vector2(eps, 0), tileSize);
        float dLeft  = GetInterpolatedDistance(pos - new Vector2(eps, 0), tileSize);
        float dDown  = GetInterpolatedDistance(pos + new Vector2(0, eps), tileSize);
        float dUp    = GetInterpolatedDistance(pos - new Vector2(0, eps), tileSize);

        Vector2 grad = new Vector2(dRight - dLeft, dDown - dUp);
        return grad.LengthSquared() > 0.0001f ? grad.Normalized() : Vector2.Zero;
    }

    public void RecalculateFull(WorldGridData grid, int maxRadius = 12)
    {
        RecalculateRegion(grid, Width / 2, Height / 2, Math.Max(Width, Height), maxRadius);
    }

    public void RecalculateRegion(WorldGridData grid, int originX, int originY, int searchRadius, int maxRadius = 12)
    {
        int minX = Math.Max(0, originX - searchRadius);
        int maxX = Math.Min(Width - 1, originX + searchRadius);
        int minY = Math.Max(0, originY - searchRadius);
        int maxY = Math.Min(Height - 1, originY + searchRadius);

        // 1. Calculate raw distance field
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                int index = GetIndex(x, y);
                bool isSolid = grid.GetTile(x, y).IsSolid;

                float minSqDist = float.MaxValue;
                int sMinX = Math.Max(0, x - maxRadius);
                int sMaxX = Math.Min(Width - 1, x + maxRadius);
                int sMinY = Math.Max(0, y - maxRadius);
                int sMaxY = Math.Min(Height - 1, y + maxRadius);

                for (int sy = sMinY; sy <= sMaxY; sy++)
                {
                    for (int sx = sMinX; sx <= sMaxX; sx++)
                    {
                        bool otherSolid = grid.GetTile(sx, sy).IsSolid;
                        if (isSolid != otherSolid)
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
                _distances[index] = isSolid ? -exactDist : exactDist;
            }
        }

        // 2. Apply a 3x3 Gaussian smoothing pass to eliminate grid staircase artifacts
        ApplySmoothingPass(minX, maxX, minY, maxY);
    }

    private void ApplySmoothingPass(int minX, int maxX, int minY, int maxY)
    {
        minX = Math.Clamp(minX, 0, Width - 1);
        maxX = Math.Clamp(maxX, 0, Width - 1);
        minY = Math.Clamp(minY, 0, Height - 1);
        maxY = Math.Clamp(maxY, 0, Height - 1);

        for (int y = minY; y <= maxY; y++)
        {
            for (int x = minX; x <= maxX; x++)
            {
                float sum = 0f;
                float weightSum = 0f;

                for (int dy = -1; dy <= 1; dy++)
                {
                    int ny = Math.Clamp(y + dy, 0, Height - 1);
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = Math.Clamp(x + dx, 0, Width - 1);

                        // 3x3 Gaussian kernel weights
                        float weight = (dx == 0 && dy == 0) ? 0.36f : ((dx == 0 || dy == 0) ? 0.12f : 0.04f);
                        sum += _distances[GetIndex(nx, ny)] * weight;
                        weightSum += weight;
                    }
                }

                _smoothedDistances[GetIndex(x, y)] = sum / weightSum;
            }
        }
    }

    /// <summary>
    /// Export SDF scalar values as a 32-bit Float Image for GPU texture creation or in-place updates.
    /// </summary>
    public Image CreateSDFImage()
    {
        byte[] bytes = MemoryMarshal.AsBytes(_smoothedDistances.AsSpan()).ToArray();
        return Image.CreateFromData(Width, Height, false, Image.Format.Rf, bytes);
    }

    /// <summary>
    /// Export SDF scalar values as a 32-bit Float ImageTexture for GPU Shader Rendering.
    /// </summary>
    public ImageTexture CreateSDFTexture()
    {
        return ImageTexture.CreateFromImage(CreateSDFImage());
    }
}