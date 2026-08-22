using System;
using System.Runtime.InteropServices;
using Godot;

namespace SpaceSurvival.Core;

public static class MemoryMarshalExtensions
{
    /// <summary>
    /// Reinterprets a Vector2 array slice directly as a contiguous Span of floats
    /// with zero memory allocations or copies.
    /// </summary>
    public static Span<float> AsFloatSpan(this Vector2[] array, int count)
    {
        return MemoryMarshal.Cast<Vector2, float>(array.AsSpan(0, count));
    }
}