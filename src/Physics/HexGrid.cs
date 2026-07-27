using System;
using Godot;

namespace SpaceSurvival.Physics;

/// <summary>
/// Handles axial-to-world and world-to-axial hex grid coordinate transforms.
/// </summary>
public static class HexGrid
{
    // Scaled for cell radius 2.0f (Neighbor distance = 4.0f -> 4.0 / sqrt(3) ≈ 2.3094f)
    public static readonly float HexSize = 2.309401f;

    private static readonly double SQRT3 = Math.Sqrt(3.0);

    public static Vector2I WorldToHex(Vector2 point)
    {
        float q = (float)((SQRT3 / 3.0 * point.X - 1.0 / 3.0 * point.Y) / HexSize);
        float r = (float)((2.0 / 3.0 * point.Y) / HexSize);
        return HexRound(q, r);
    }

    public static Vector2 HexToWorld(Vector2I hex)
    {
        float x = (float)(HexSize * (SQRT3 * hex.X + SQRT3 / 2.0 * hex.Y));
        float y = (float)(HexSize * (3.0 / 2.0 * hex.Y));
        return new Vector2(x, y);
    }

    private static Vector2I HexRound(float q, float r)
    {
        float s = -q - r;
        int rq = Mathf.RoundToInt(q);
        int rr = Mathf.RoundToInt(r);
        int rs = Mathf.RoundToInt(s);

        float qDiff = Mathf.Abs(rq - q);
        float rDiff = Mathf.Abs(rr - r);
        float sDiff = Mathf.Abs(rs - s);

        if (qDiff > rDiff && qDiff > sDiff)
            rq = -rr - rs;
        else if (rDiff > sDiff)
            rr = -rq - rs;

        return new Vector2I(rq, rr);
    }
}