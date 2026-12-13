using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Creatures.Physics;

public static class PhysicsSIMDKernels
{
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
        float[] invMass = cells.InvMass;

        float dragFactor = MathF.Exp(-0.96f * subDelta);
        Vector256<float> vSubDelta = Vector256.Create(subDelta);
        Vector256<float> vDamp = Vector256.Create(dragFactor);
        Vector256<float> vZero = Vector256<float>.Zero;

        for (int i = 0; i < simdEnd; i += vectorSize)
        {
            int idx = startFloat + i;
            int cellIdx = startCell + (i >> 1);

            Vector256<float> vInvMass = Vector256.Create(
                invMass[cellIdx], invMass[cellIdx],
                invMass[cellIdx + 1], invMass[cellIdx + 1],
                invMass[cellIdx + 2], invMass[cellIdx + 2],
                invMass[cellIdx + 3], invMass[cellIdx + 3]);
            Vector256<float> vMobileMask = Vector256.GreaterThan(vInvMass, vZero);

            Vector256<float> vVel = Vector256.LoadUnsafe(ref vel[idx]);
            Vector256<float> vAccel = Vector256.LoadUnsafe(ref accel[idx]);
            Vector256<float> vPos = Vector256.LoadUnsafe(ref pos[idx]);

            // Velocity = (Velocity + Acceleration * subDelta) * dragFactor (for mobile cells)
            Vector256<float> vVelNew = Vector256.Multiply(
                Vector256.Add(vVel, Vector256.Multiply(vAccel, vSubDelta)),
                vDamp);
            vVel = Vector256.ConditionalSelect(vMobileMask, vVelNew, vVel);

            // Acceleration = 0
            vZero.StoreUnsafe(ref accel[idx]);
            vVel.StoreUnsafe(ref vel[idx]);

            // PreviousPosition = Position
            vPos.StoreUnsafe(ref prevPos[idx]);

            // Position += Velocity * subDelta (for mobile cells)
            Vector256<float> vPosNew = Vector256.Add(vPos, Vector256.Multiply(vVel, vSubDelta));
            vPos = Vector256.ConditionalSelect(vMobileMask, vPosNew, vPos);
            vPos.StoreUnsafe(ref pos[idx]);
        }

        // Scalar tail loop for remainder
        for (int i = startCell + (simdEnd / 2); i < startCell + count; i++)
        {
            if (cells.InvMass[i] <= 0f)
            {
                cells.Acceleration[i] = Godot.Vector2.Zero;
                cells.PreviousPosition[i] = cells.Position[i];
                continue;
            }

            cells.Velocity[i] += cells.Acceleration[i] * subDelta;
            cells.Acceleration[i] = Godot.Vector2.Zero;
            cells.Velocity[i] *= dragFactor;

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

    /// <summary>
    /// Per-Creature Gauss-Seidel XPBD Spring Solver:
    /// Updates positions immediately per spring so adjacent constraints see fresh positions.
    /// Safe to run in parallel across creatures!
    /// </summary>
    public static void ApplyRadialSpringForcesSIMD(
        List<int> springIndices,
        SpringDataStore springs,
        CellDataStore cells,
        float globalStiffnessMult,
        float subDelta)
    {
        int count = springIndices.Count;
        if (count == 0) return;

        float dt2 = subDelta * subDelta;
        float globalStiffMult = MathF.Max(globalStiffnessMult, 0.0001f);

        // --- ASYMMETRIC IMPULSE CLAMPING ---
        // Compression (+500): Prevents explosions when crushed
        // Tension (-3000): Allows high forces so long tails pull smoothly
        const float maxCrushImpulse = 500.0f;
        const float maxStretchImpulse = -3000.0f;

        for (int i = 0; i < count; i++)
        {
            int springIdx = springIndices[i];
            int a = springs.CellAIndex[springIdx];
            int b = springs.CellBIndex[springIdx];

            Vector2 axis = cells.Position[a] - cells.Position[b];
            float currentLength = axis.Length();
            if (currentLength < 0.0001f) continue;

            float restingLength = springs.RestingLength[springIdx];
            float constraintC = currentLength - restingLength;
            Vector2 n = axis / currentLength;

            float wA = cells.InvMass[a];
            float wB = cells.InvMass[b];
            float wSum = wA + wB;
            if (wSum <= 0f) continue;

            float effectiveStiffness =
                MathF.Max(springs.BaseStiffness[springIdx] * globalStiffMult * springs.Maturity[springIdx], 0.0001f);
            float compliance = 1.0f / effectiveStiffness;
            float alphaTilde = compliance / dt2;

            float deltaLambda = (-constraintC) / (wSum + alphaTilde);
            deltaLambda = Math.Clamp(deltaLambda, maxStretchImpulse, maxCrushImpulse);

            Vector2 impulse = n * deltaLambda;

            cells.Position[a] += impulse * wA;
            cells.Position[b] -= impulse * wB;
        }
    }

    /// <summary>
    /// Per-Creature Gauss-Seidel Spring Relative Velocity Damping:
    /// Damps relative velocity strictly along spring axes in a subDelta-independent manner
    /// to absorb internal whip/recoil oscillations without affecting global movement velocity.
    /// </summary>
    public static void ApplySpringDampingSIMD(
        List<int> springIndices,
        SpringDataStore springs,
        CellDataStore cells,
        float subDelta,
        float dampingRate = 75.0f)
    {
        int count = springIndices.Count;
        if (count == 0 || dampingRate <= 0.0001f || subDelta <= 0.00001f) return;

        float effectiveDamp = 1.0f - MathF.Exp(-dampingRate * subDelta);

        for (int i = 0; i < count; i++)
        {
            int springIdx = springIndices[i];
            int a = springs.CellAIndex[springIdx];
            int b = springs.CellBIndex[springIdx];

            Vector2 axis = cells.Position[a] - cells.Position[b];
            float dist = axis.Length();
            if (dist < 0.0001f) continue;

            Vector2 n = axis / dist;
            Vector2 relVel = cells.Velocity[a] - cells.Velocity[b];
            float vNorm = relVel.Dot(n);

            float wA = cells.InvMass[a];
            float wB = cells.InvMass[b];
            float wSum = wA + wB;
            if (wSum <= 0f) continue;

            Vector2 impulse = n * ((vNorm * effectiveDamp) / wSum);

            cells.Velocity[a] -= impulse * wA;
            cells.Velocity[b] += impulse * wB;
        }
    }

    /// <summary>
    /// Per-Creature Gauss-Seidel XPBD Angular Hinge Solver
    /// </summary>
    public static void SolveAngularConstraintsSIMD(
        List<int> constraintIndices,
        ConstraintDataStore constraints,
        CellDataStore cells,
        float globalUnbendMult,
        float subDelta)
    {
        int count = constraintIndices.Count;
        if (count == 0) return;

        float globalUnbend = MathF.Max(globalUnbendMult, 0.0001f);
        float dt2 = subDelta * subDelta;

        for (int i = 0; i < count; i++)
        {
            int g = constraintIndices[i];
            int a = constraints.CellAIndex[g];
            int b = constraints.CellBIndex[g];
            int c = constraints.CellCIndex[g];

            Vector2 posA = cells.Position[a];
            Vector2 posB = cells.Position[b];
            Vector2 posC = cells.Position[c];

            Vector2 u = posA - posB;
            Vector2 v = posC - posB;

            float lenUSq = u.LengthSquared();
            float lenVSq = v.LengthSquared();

            if (lenUSq < 0.00000001f || lenVSq < 0.00000001f) continue;

            float currentAngle = u.AngleTo(v);
            float angleError = WrapAngle(currentAngle - constraints.RestAngle[g]);

            if (Mathf.Abs(angleError) < 0.001f) continue;

            Vector2 gradA = new Vector2(u.Y, -u.X) / lenUSq;
            Vector2 gradC = new Vector2(-v.Y, v.X) / lenVSq;
            Vector2 gradB = -gradA - gradC;

            float wA = cells.InvMass[a];
            float wB = cells.InvMass[b];
            float wC = cells.InvMass[c];

            float sumGradients = wA * gradA.LengthSquared() +
                                 wB * gradB.LengthSquared() +
                                 wC * gradC.LengthSquared();

            if (sumGradients <= 0f) continue;

            float compliance = 1.0f / MathF.Max(constraints.BaseStiffness[g] * globalUnbend, 0.0001f);
            float alphaTilde = compliance / dt2;

            float deltaLambda = -angleError / (sumGradients + alphaTilde);

            cells.Position[a] += gradA * (wA * deltaLambda);
            cells.Position[b] += gradB * (wB * deltaLambda);
            cells.Position[c] += gradC * (wC * deltaLambda);
        }
    }

    private static float WrapAngle(float angle)
    {
        float tau = Mathf.Pi * 2.0f;
        angle = (angle + Mathf.Pi) % tau;
        if (angle < 0f) angle += tau;
        return angle - Mathf.Pi;
    }

    /// <summary>
    /// Precision-Safe Ultra-Fast SoA 2D Shape Matching Kernel
    /// </summary>
    public static void ApplyShapeMatchingSoA(
        ClusterDataStore clusters,
        CellDataStore cells,
        float shapeWeight,
        float subDelta)
    {
        int numClusters = clusters.Count;
        if (numClusters == 0 || shapeWeight <= 0.0001f) return;

        float effectiveAlpha = MathF.Min(shapeWeight * subDelta * 60.0f, 1.0f);

        for (int c = 0; c < numClusters; c++)
        {
            int offset = clusters.ClusterOffset[c];
            int size = clusters.ClusterSize[c];
            int end = offset + size;

            Vector2 comCurrent = Vector2.Zero;
            float totalMass = 0f;

            for (int i = offset; i < end; i++)
            {
                int cellIdx = clusters.CellIndices[i];
                float m = cells.Mass[cellIdx];
                comCurrent += cells.Position[cellIdx] * m;
                totalMass += m;
            }

            if (totalMass <= 0.0001f) continue;
            comCurrent /= totalMass;

            float a00 = 0f, a01 = 0f, a10 = 0f, a11 = 0f;

            for (int i = offset; i < end; i++)
            {
                int cellIdx = clusters.CellIndices[i];
                float m = cells.Mass[cellIdx];

                Vector2 r = cells.Position[cellIdx] - comCurrent;
                Vector2 q = clusters.LocalRestOffset[i];

                a00 += m * r.X * q.X;
                a01 += m * r.X * q.Y;
                a10 += m * r.Y * q.X;
                a11 += m * r.Y * q.Y;
            }

            float optimalAngle = MathF.Atan2(a10 - a01, a00 + a11);

            float cos = MathF.Cos(optimalAngle);
            float sin = MathF.Sin(optimalAngle);

            for (int i = offset; i < end; i++)
            {
                int cellIdx = clusters.CellIndices[i];
                if (cells.InvMass[cellIdx] <= 0f) continue;

                Vector2 q = clusters.LocalRestOffset[i];

                float rotX = q.X * cos - q.Y * sin;
                float rotY = q.X * sin + q.Y * cos;

                Vector2 goalPos = comCurrent + new Vector2(rotX, rotY);
                Vector2 diff = goalPos - cells.Position[cellIdx];
                float distSq = diff.LengthSquared();

                if (distSq > 0.000001f)
                {
                    float dist = MathF.Sqrt(distSq);
                    float cellRadius = cells.Radius[cellIdx];

                    float stretchRatio = dist / MathF.Max(cellRadius, 0.001f);
                    float progressiveMultiplier = 1.0f + (stretchRatio * stretchRatio * 3.0f);

                    float alpha = MathF.Min(effectiveAlpha * progressiveMultiplier, 1.0f);

                    cells.Position[cellIdx] += diff * alpha;
                }
            }
        }
    }
}