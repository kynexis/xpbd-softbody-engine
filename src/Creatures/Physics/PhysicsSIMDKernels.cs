using System;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;
using SpaceSurvival.Core;

namespace SpaceSurvival.Creatures.Physics;

public static class PhysicsSIMDKernels
{
    /// <summary>
    /// Vectorized .NET 8 SIMD Integration:
    /// Updates Velocity, Acceleration, PreviousPosition, and Position
    /// 4 cells (8 floats) at a time using Vector256.
    /// </summary>
    public static void IntegrateAndPredictSIMD(CellDataStore cells, int count, float subDelta)
    {
        if (count == 0) return;

        int totalFloats = count * 2;
        int vectorSize = Vector256<float>.Count; // 8 floats (4 Vector2 cells)
        int simdEnd = totalFloats - (totalFloats % vectorSize);

        Span<float> pos = cells.Position.AsFloatSpan(count);
        Span<float> prevPos = cells.PreviousPosition.AsFloatSpan(count);
        Span<float> vel = cells.Velocity.AsFloatSpan(count);
        Span<float> accel = cells.Acceleration.AsFloatSpan(count);

        Vector256<float> vSubDelta = Vector256.Create(subDelta);
        Vector256<float> vDamp = Vector256.Create(0.999f);
        Vector256<float> vZero = Vector256<float>.Zero;

        // --- SIMD HOT LOOP (Processes 8 floats / 4 cells per step) ---
        for (int i = 0; i < simdEnd; i += vectorSize)
        {
            Vector256<float> vVel = Vector256.LoadUnsafe(ref vel[i]);
            Vector256<float> vAccel = Vector256.LoadUnsafe(ref accel[i]);
            Vector256<float> vPos = Vector256.LoadUnsafe(ref pos[i]);

            // 1. Velocity += Acceleration * subDelta
            vVel = Vector256.Add(vVel, Vector256.Multiply(vAccel, vSubDelta));

            // 2. Acceleration = 0
            vZero.StoreUnsafe(ref accel[i]);

            // 3. Velocity *= 0.999f
            vVel = Vector256.Multiply(vVel, vDamp);
            vVel.StoreUnsafe(ref vel[i]);

            // 4. PreviousPosition = Position
            vPos.StoreUnsafe(ref prevPos[i]);

            // 5. Position += Velocity * subDelta
            vPos = Vector256.Add(vPos, Vector256.Multiply(vVel, vSubDelta));
            vPos.StoreUnsafe(ref pos[i]);
        }

        // --- SCALAR TAIL LOOP (For remaining < 4 cells) ---
        for (int i = simdEnd / 2; i < count; i++)
        {
            if (cells.Mass[i] <= 0f) continue;

            cells.Velocity[i] += cells.Acceleration[i] * subDelta;
            cells.Acceleration[i] = Godot.Vector2.Zero;
            cells.Velocity[i] *= 0.999f;

            cells.PreviousPosition[i] = cells.Position[i];
            cells.Position[i] += cells.Velocity[i] * subDelta;
        }
    }

    /// <summary>
    /// Multi-Threaded SIMD Integration:
    /// Splits cells across CPU cores in parallel chunks, processing 8 floats (4 cells) per instruction.
    /// </summary>
    public static void IntegrateAndPredictParallelSIMD(CellDataStore cells, int count, float subDelta)
    {
        if (count == 0) return;

        int chunkSize = 256; // Process in chunks of 256 cells per thread
        int numChunks = (count + chunkSize - 1) / chunkSize;

        Parallel.For(0, numChunks, chunkIdx =>
        {
            int startCell = chunkIdx * chunkSize;
            int localCount = Math.Min(chunkSize, count - startCell);

            IntegrateSliceSIMD(cells, startCell, localCount, subDelta);
        });
    }

    private static void IntegrateSliceSIMD(CellDataStore cells, int startCell, int count, float subDelta)
    {
        int startFloat = startCell * 2;
        int totalFloats = count * 2;
        int vectorSize = Vector256<float>.Count; // 8 floats
        int simdEnd = totalFloats - (totalFloats % vectorSize);

        Span<float> pos = cells.Position.AsFloatSpan(cells.Count);
        Span<float> prevPos = cells.PreviousPosition.AsFloatSpan(cells.Count);
        Span<float> vel = cells.Velocity.AsFloatSpan(cells.Count);
        Span<float> accel = cells.Acceleration.AsFloatSpan(cells.Count);

        Vector256<float> vSubDelta = Vector256.Create(subDelta);
        Vector256<float> vDamp = Vector256.Create(0.999f);
        Vector256<float> vZero = Vector256<float>.Zero;

        for (int i = 0; i < simdEnd; i += vectorSize)
        {
            int idx = startFloat + i;

            Vector256<float> vVel = Vector256.LoadUnsafe(ref vel[idx]);
            Vector256<float> vAccel = Vector256.LoadUnsafe(ref accel[idx]);
            Vector256<float> vPos = Vector256.LoadUnsafe(ref pos[idx]);

            // Velocity += Acceleration * subDelta
            vVel = Vector256.Add(vVel, Vector256.Multiply(vAccel, vSubDelta));

            // Acceleration = 0
            vZero.StoreUnsafe(ref accel[idx]);

            // Velocity *= 0.999f
            vVel = Vector256.Multiply(vVel, vDamp);
            vVel.StoreUnsafe(ref vel[idx]);

            // PreviousPosition = Position
            vPos.StoreUnsafe(ref prevPos[idx]);

            // Position += Velocity * subDelta
            vPos = Vector256.Add(vPos, Vector256.Multiply(vVel, vSubDelta));
            vPos.StoreUnsafe(ref pos[idx]);
        }

        // Scalar tail loop for remainder
        for (int i = startCell + (simdEnd / 2); i < startCell + count; i++)
        {
            if (cells.Mass[i] <= 0f) continue;

            cells.Velocity[i] += cells.Acceleration[i] * subDelta;
            cells.Acceleration[i] = Godot.Vector2.Zero;
            cells.Velocity[i] *= 0.999f;

            cells.PreviousPosition[i] = cells.Position[i];
            cells.Position[i] += cells.Velocity[i] * subDelta;
        }
    }

    /// <summary>
    /// Vectorized .NET 8 SIMD Velocity Derivation
    /// Derive Velocity = (Position - PreviousPosition) / subDelta
    /// </summary>
    public static void DeriveVelocitySIMD(CellDataStore cells, int count, float subDelta)
    {
        if (count == 0 || subDelta <= 0.00001f) return;

        int totalFloats = count * 2;
        int vectorSize = Vector256<float>.Count;
        int simdEnd = totalFloats - (totalFloats % vectorSize);

        Span<float> pos = cells.Position.AsFloatSpan(count);
        Span<float> prevPos = cells.PreviousPosition.AsFloatSpan(count);
        Span<float> vel = cells.Velocity.AsFloatSpan(count);

        Vector256<float> vInvSubDelta = Vector256.Create(1.0f / subDelta);

        for (int i = 0; i < simdEnd; i += vectorSize)
        {
            Vector256<float> vPos = Vector256.LoadUnsafe(ref pos[i]);
            Vector256<float> vPrev = Vector256.LoadUnsafe(ref prevPos[i]);

            // Velocity = (Position - PreviousPosition) / subDelta
            Vector256<float> vVel = Vector256.Multiply(Vector256.Subtract(vPos, vPrev), vInvSubDelta);
            vVel.StoreUnsafe(ref vel[i]);
        }

        for (int i = simdEnd / 2; i < count; i++)
        {
            cells.Velocity[i] = (cells.Position[i] - cells.PreviousPosition[i]) / subDelta;
        }
    }
}