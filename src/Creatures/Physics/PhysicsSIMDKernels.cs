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

        Vector256<float> vSubDelta = Vector256.Create(subDelta);
        Vector256<float> vDamp = Vector256.Create(0.998f); // Fluid atmospheric drag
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

            // Velocity *= 0.998f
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
            cells.Velocity[i] *= 0.998f;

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
    /// Per-Creature 4-Lane SIMD XPBD Spring Solver:
    /// Solves a creature's radial springs 4 at a time using Vector128 SIMD instructions.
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
        Vector128<float> vDt2 = Vector128.Create(dt2);

        // --- ASYMMETRIC IMPULSE CLAMPING ---
        // Compression (+500): Prevents explosions when crushed
        // Tension (-3000): Allows high forces so long tails pull smoothly
        float maxCrushImpulse = 500.0f;
        float maxStretchImpulse = -3000.0f;
        Vector128<float> vMaxImpulse = Vector128.Create(maxCrushImpulse);
        Vector128<float> vMinImpulse = Vector128.Create(maxStretchImpulse);

        int simdEnd = count - (count % 4);

        for (int i = 0; i < simdEnd; i += 4)
        {
            int s0 = springIndices[i];
            int s1 = springIndices[i + 1];
            int s2 = springIndices[i + 2];
            int s3 = springIndices[i + 3];

            int a0 = springs.CellAIndex[s0], b0 = springs.CellBIndex[s0];
            int a1 = springs.CellAIndex[s1], b1 = springs.CellBIndex[s1];
            int a2 = springs.CellAIndex[s2], b2 = springs.CellBIndex[s2];
            int a3 = springs.CellAIndex[s3], b3 = springs.CellBIndex[s3];

            Vector128<float> vA_x = Vector128.Create(cells.Position[a0].X, cells.Position[a1].X, cells.Position[a2].X,
                cells.Position[a3].X);
            Vector128<float> vA_y = Vector128.Create(cells.Position[a0].Y, cells.Position[a1].Y, cells.Position[a2].Y,
                cells.Position[a3].Y);
            Vector128<float> vB_x = Vector128.Create(cells.Position[b0].X, cells.Position[b1].X, cells.Position[b2].X,
                cells.Position[b3].X);
            Vector128<float> vB_y = Vector128.Create(cells.Position[b0].Y, cells.Position[b1].Y, cells.Position[b2].Y,
                cells.Position[b3].Y);

            Vector128<float> vAxisX = Vector128.Subtract(vA_x, vB_x);
            Vector128<float> vAxisY = Vector128.Subtract(vA_y, vB_y);

            Vector128<float> vLengthSq =
                Vector128.Add(Vector128.Multiply(vAxisX, vAxisX), Vector128.Multiply(vAxisY, vAxisY));
            Vector128<float> vLength = Vector128.Sqrt(vLengthSq);
            Vector128<float> vSafeLength = Vector128.Max(vLength, Vector128.Create(0.0001f));

            Vector128<float> vRestLen = Vector128.Create(springs.RestingLength[s0], springs.RestingLength[s1],
                springs.RestingLength[s2], springs.RestingLength[s3]);
            Vector128<float> vBaseStiff = Vector128.Create(springs.BaseStiffness[s0], springs.BaseStiffness[s1],
                springs.BaseStiffness[s2], springs.BaseStiffness[s3]);
            Vector128<float> vMaturity = Vector128.Create(springs.Maturity[s0], springs.Maturity[s1],
                springs.Maturity[s2], springs.Maturity[s3]);

            Vector128<float> vWA = Vector128.Create(cells.InvMass[a0], cells.InvMass[a1], cells.InvMass[a2],
                cells.InvMass[a3]);
            Vector128<float> vWB = Vector128.Create(cells.InvMass[b0], cells.InvMass[b1], cells.InvMass[b2],
                cells.InvMass[b3]);
            Vector128<float> vWSum = Vector128.Add(vWA, vWB);

            Vector128<float> vConstraintC = Vector128.Subtract(vLength, vRestLen);

            Vector128<float> vEffStiff =
                Vector128.Max(
                    Vector128.Multiply(Vector128.Multiply(vBaseStiff, vMaturity), Vector128.Create(globalStiffMult)),
                    Vector128.Create(0.0001f));
            Vector128<float> vCompliance = Vector128.Divide(Vector128.Create(1.0f), vEffStiff);
            Vector128<float> vAlphaTilde = Vector128.Divide(vCompliance, vDt2);

            // Compute XPBD Delta Lambda
            Vector128<float> vDeltaLambda =
                Vector128.Divide(Vector128.Negate(vConstraintC), Vector128.Add(vWSum, vAlphaTilde));

            // --- ASYMMETRIC IMPULSE CLAMP ---
            vDeltaLambda = Vector128.Min(Vector128.Max(vDeltaLambda, vMinImpulse), vMaxImpulse);

            Vector128<float> vImpulseX = Vector128.Multiply(Vector128.Divide(vAxisX, vSafeLength), vDeltaLambda);
            Vector128<float> vImpulseY = Vector128.Multiply(Vector128.Divide(vAxisY, vSafeLength), vDeltaLambda);

            cells.Position[a0] += new Godot.Vector2(vImpulseX.GetElement(0) * vWA.GetElement(0),
                vImpulseY.GetElement(0) * vWA.GetElement(0));
            cells.Position[b0] -= new Godot.Vector2(vImpulseX.GetElement(0) * vWB.GetElement(0),
                vImpulseY.GetElement(0) * vWB.GetElement(0));

            cells.Position[a1] += new Godot.Vector2(vImpulseX.GetElement(1) * vWA.GetElement(1),
                vImpulseY.GetElement(1) * vWA.GetElement(1));
            cells.Position[b1] -= new Godot.Vector2(vImpulseX.GetElement(1) * vWB.GetElement(1),
                vImpulseY.GetElement(1) * vWB.GetElement(1));

            cells.Position[a2] += new Godot.Vector2(vImpulseX.GetElement(2) * vWA.GetElement(2),
                vImpulseY.GetElement(2) * vWA.GetElement(2));
            cells.Position[b2] -= new Godot.Vector2(vImpulseX.GetElement(2) * vWB.GetElement(2),
                vImpulseY.GetElement(2) * vWB.GetElement(2));

            cells.Position[a3] += new Godot.Vector2(vImpulseX.GetElement(3) * vWA.GetElement(3),
                vImpulseY.GetElement(3) * vWA.GetElement(3));
            cells.Position[b3] -= new Godot.Vector2(vImpulseX.GetElement(3) * vWB.GetElement(3),
                vImpulseY.GetElement(3) * vWB.GetElement(3));
        }

        // Scalar Tail Loop
        for (int i = simdEnd; i < count; i++)
        {
            int springIdx = springIndices[i];
            int a = springs.CellAIndex[springIdx];
            int b = springs.CellBIndex[springIdx];

            Godot.Vector2 axis = cells.Position[a] - cells.Position[b];
            float currentLength = axis.Length();
            if (currentLength < 0.0001f) continue;

            float restingLength = springs.RestingLength[springIdx];
            float constraintC = currentLength - restingLength;
            Godot.Vector2 n = axis / currentLength;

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

            Godot.Vector2 impulse = n * deltaLambda;

            cells.Position[a] += impulse * wA;
            cells.Position[b] -= impulse * wB;
        }
    }

    /// <summary>
    /// Per-Creature SIMD Spring Relative Velocity Damping:
    /// Damps relative velocity strictly along spring axes to absorb internal whip/recoil oscillations
    /// without affecting global world-space movement velocity.
    /// </summary>
    public static void ApplySpringDampingSIMD(
        List<int> springIndices,
        SpringDataStore springs,
        CellDataStore cells,
        float dampingCoeff = 0.15f)
    {
        int count = springIndices.Count;
        if (count == 0 || dampingCoeff <= 0.0001f) return;

        Vector128<float> vDamp = Vector128.Create(dampingCoeff);
        int simdEnd = count - (count % 4);

        for (int i = 0; i < simdEnd; i += 4)
        {
            int s0 = springIndices[i], s1 = springIndices[i + 1], s2 = springIndices[i + 2], s3 = springIndices[i + 3];

            int a0 = springs.CellAIndex[s0], b0 = springs.CellBIndex[s0];
            int a1 = springs.CellAIndex[s1], b1 = springs.CellBIndex[s1];
            int a2 = springs.CellAIndex[s2], b2 = springs.CellBIndex[s2];
            int a3 = springs.CellAIndex[s3], b3 = springs.CellBIndex[s3];

            Vector128<float> vAx = Vector128.Create(cells.Position[a0].X, cells.Position[a1].X, cells.Position[a2].X, cells.Position[a3].X);
            Vector128<float> vAy = Vector128.Create(cells.Position[a0].Y, cells.Position[a1].Y, cells.Position[a2].Y, cells.Position[a3].Y);
            Vector128<float> vBx = Vector128.Create(cells.Position[b0].X, cells.Position[b1].X, cells.Position[b2].X, cells.Position[b3].X);
            Vector128<float> vBy = Vector128.Create(cells.Position[b0].Y, cells.Position[b1].Y, cells.Position[b2].Y, cells.Position[b3].Y);

            Vector128<float> vAxisX = Vector128.Subtract(vAx, vBx);
            Vector128<float> vAxisY = Vector128.Subtract(vAy, vBy);

            Vector128<float> vLenSq = Vector128.Add(Vector128.Multiply(vAxisX, vAxisX), Vector128.Multiply(vAxisY, vAxisY));
            Vector128<float> vLen = Vector128.Sqrt(vLenSq);
            Vector128<float> vSafeLen = Vector128.Max(vLen, Vector128.Create(0.0001f));

            Vector128<float> vNx = Vector128.Divide(vAxisX, vSafeLen);
            Vector128<float> vNy = Vector128.Divide(vAxisY, vSafeLen);

            Vector128<float> vVAx = Vector128.Create(cells.Velocity[a0].X, cells.Velocity[a1].X, cells.Velocity[a2].X, cells.Velocity[a3].X);
            Vector128<float> vVAy = Vector128.Create(cells.Velocity[a0].Y, cells.Velocity[a1].Y, cells.Velocity[a2].Y, cells.Velocity[a3].Y);
            Vector128<float> vVBx = Vector128.Create(cells.Velocity[b0].X, cells.Velocity[b1].X, cells.Velocity[b2].X, cells.Velocity[b3].X);
            Vector128<float> vVBy = Vector128.Create(cells.Velocity[b0].Y, cells.Velocity[b1].Y, cells.Velocity[b2].Y, cells.Velocity[b3].Y);

            Vector128<float> vRelVx = Vector128.Subtract(vVAx, vVBx);
            Vector128<float> vRelVy = Vector128.Subtract(vVAy, vVBy);

            // Dot(relVel, n)
            Vector128<float> vVNorm = Vector128.Add(Vector128.Multiply(vRelVx, vNx), Vector128.Multiply(vRelVy, vNy));

            Vector128<float> vWA = Vector128.Create(cells.InvMass[a0], cells.InvMass[a1], cells.InvMass[a2], cells.InvMass[a3]);
            Vector128<float> vWB = Vector128.Create(cells.InvMass[b0], cells.InvMass[b1], cells.InvMass[b2], cells.InvMass[b3]);
            Vector128<float> vWSum = Vector128.Max(Vector128.Add(vWA, vWB), Vector128.Create(0.0001f));

            // Damping Impulse = (vNorm * dampingCoeff) / wSum
            Vector128<float> vImpulseScalar = Vector128.Divide(Vector128.Multiply(vVNorm, vDamp), vWSum);

            Vector128<float> vImpX = Vector128.Multiply(vNx, vImpulseScalar);
            Vector128<float> vImpY = Vector128.Multiply(vNy, vImpulseScalar);

            cells.Velocity[a0] -= new Vector2(vImpX.GetElement(0) * vWA.GetElement(0), vImpY.GetElement(0) * vWA.GetElement(0));
            cells.Velocity[b0] += new Vector2(vImpX.GetElement(0) * vWB.GetElement(0), vImpY.GetElement(0) * vWB.GetElement(0));

            cells.Velocity[a1] -= new Vector2(vImpX.GetElement(1) * vWA.GetElement(1), vImpY.GetElement(1) * vWA.GetElement(1));
            cells.Velocity[b1] += new Vector2(vImpX.GetElement(1) * vWB.GetElement(1), vImpY.GetElement(1) * vWB.GetElement(1));

            cells.Velocity[a2] -= new Vector2(vImpX.GetElement(2) * vWA.GetElement(2), vImpY.GetElement(2) * vWA.GetElement(2));
            cells.Velocity[b2] += new Vector2(vImpX.GetElement(2) * vWB.GetElement(2), vImpY.GetElement(2) * vWB.GetElement(2));

            cells.Velocity[a3] -= new Vector2(vImpX.GetElement(3) * vWA.GetElement(3), vImpY.GetElement(3) * vWA.GetElement(3));
            cells.Velocity[b3] += new Vector2(vImpX.GetElement(3) * vWB.GetElement(3), vImpY.GetElement(3) * vWB.GetElement(3));
        }

        // Scalar Tail Loop
        for (int i = simdEnd; i < count; i++)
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

            Vector2 impulse = n * ((vNorm * dampingCoeff) / wSum);

            cells.Velocity[a] -= impulse * wA;
            cells.Velocity[b] += impulse * wB;
        }
    }

    /// <summary>
    /// Per-Creature 4-Lane SIMD XPBD Angular Hinge Solver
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

        Vector128<float> vDt2 = Vector128.Create(dt2);
        Vector128<float> vGlobalUnbend = Vector128.Create(globalUnbend);
        Vector128<float> vEps = Vector128.Create(0.0001f);
        Vector128<float> vLenSqEps = Vector128.Create(0.00000001f);
        Vector128<float> vErrorThreshold = Vector128.Create(0.001f);
        Vector128<float> vZero = Vector128<float>.Zero;
        Vector128<float> vOne = Vector128.Create(1.0f);

        int simdEnd = count - (count % 4);

        for (int i = 0; i < simdEnd; i += 4)
        {
            int g0 = constraintIndices[i];
            int g1 = constraintIndices[i + 1];
            int g2 = constraintIndices[i + 2];
            int g3 = constraintIndices[i + 3];

            int a0 = constraints.CellAIndex[g0], b0 = constraints.CellBIndex[g0], c0 = constraints.CellCIndex[g0];
            int a1 = constraints.CellAIndex[g1], b1 = constraints.CellBIndex[g1], c1 = constraints.CellCIndex[g1];
            int a2 = constraints.CellAIndex[g2], b2 = constraints.CellBIndex[g2], c2 = constraints.CellCIndex[g2];
            int a3 = constraints.CellAIndex[g3], b3 = constraints.CellBIndex[g3], c3 = constraints.CellCIndex[g3];

            Vector128<float> vAx = Vector128.Create(cells.Position[a0].X, cells.Position[a1].X, cells.Position[a2].X,
                cells.Position[a3].X);
            Vector128<float> vAy = Vector128.Create(cells.Position[a0].Y, cells.Position[a1].Y, cells.Position[a2].Y,
                cells.Position[a3].Y);
            Vector128<float> vBx = Vector128.Create(cells.Position[b0].X, cells.Position[b1].X, cells.Position[b2].X,
                cells.Position[b3].X);
            Vector128<float> vBy = Vector128.Create(cells.Position[b0].Y, cells.Position[b1].Y, cells.Position[b2].Y,
                cells.Position[b3].Y);
            Vector128<float> vCx = Vector128.Create(cells.Position[c0].X, cells.Position[c1].X, cells.Position[c2].X,
                cells.Position[c3].X);
            Vector128<float> vCy = Vector128.Create(cells.Position[c0].Y, cells.Position[c1].Y, cells.Position[c2].Y,
                cells.Position[c3].Y);

            Vector128<float> vUx = Vector128.Subtract(vAx, vBx);
            Vector128<float> vUy = Vector128.Subtract(vAy, vBy);
            Vector128<float> vVx = Vector128.Subtract(vCx, vBx);
            Vector128<float> vVy = Vector128.Subtract(vCy, vBy);

            Vector128<float> vLenUSq =
                Vector128.Add(Vector128.Multiply(vUx, vUx), Vector128.Multiply(vUy, vUy));
            Vector128<float> vLenVSq =
                Vector128.Add(Vector128.Multiply(vVx, vVx), Vector128.Multiply(vVy, vVy));

            Vector128<float> vSafeLenUSq = Vector128.Max(vLenUSq, vLenSqEps);
            Vector128<float> vSafeLenVSq = Vector128.Max(vLenVSq, vLenSqEps);

            Vector128<float> vCross =
                Vector128.Subtract(Vector128.Multiply(vUx, vVy), Vector128.Multiply(vUy, vVx));
            Vector128<float> vDot =
                Vector128.Add(Vector128.Multiply(vUx, vVx), Vector128.Multiply(vUy, vVy));

            float e0 = WrapAngle(MathF.Atan2(vCross.GetElement(0), vDot.GetElement(0)) - constraints.RestAngle[g0]);
            float e1 = WrapAngle(MathF.Atan2(vCross.GetElement(1), vDot.GetElement(1)) - constraints.RestAngle[g1]);
            float e2 = WrapAngle(MathF.Atan2(vCross.GetElement(2), vDot.GetElement(2)) - constraints.RestAngle[g2]);
            float e3 = WrapAngle(MathF.Atan2(vCross.GetElement(3), vDot.GetElement(3)) - constraints.RestAngle[g3]);
            Vector128<float> vAngleError = Vector128.Create(e0, e1, e2, e3);

            Vector128<float> skipMask = Vector128.LessThan(Vector128.Abs(vAngleError), vErrorThreshold);
            vAngleError = Vector128.ConditionalSelect<float>(skipMask, vZero, vAngleError);

            Vector128<float> vGradAx = Vector128.Divide(vUy, vSafeLenUSq);
            Vector128<float> vGradAy = Vector128.Divide(Vector128.Negate(vUx), vSafeLenUSq);
            Vector128<float> vGradCx = Vector128.Divide(Vector128.Negate(vVy), vSafeLenVSq);
            Vector128<float> vGradCy = Vector128.Divide(vVx, vSafeLenVSq);
            Vector128<float> vGradBx = Vector128.Negate(Vector128.Add(vGradAx, vGradCx));
            Vector128<float> vGradBy = Vector128.Negate(Vector128.Add(vGradAy, vGradCy));

            Vector128<float> vWA = Vector128.Create(cells.InvMass[a0], cells.InvMass[a1], cells.InvMass[a2],
                cells.InvMass[a3]);
            Vector128<float> vWB = Vector128.Create(cells.InvMass[b0], cells.InvMass[b1], cells.InvMass[b2],
                cells.InvMass[b3]);
            Vector128<float> vWC = Vector128.Create(cells.InvMass[c0], cells.InvMass[c1], cells.InvMass[c2],
                cells.InvMass[c3]);

            Vector128<float> vSumGradients = Vector128.Add(
                Vector128.Add(
                    Vector128.Multiply(vWA,
                        Vector128.Add(Vector128.Multiply(vGradAx, vGradAx),
                            Vector128.Multiply(vGradAy, vGradAy))),
                    Vector128.Multiply(vWB,
                        Vector128.Add(Vector128.Multiply(vGradBx, vGradBx),
                            Vector128.Multiply(vGradBy, vGradBy)))),
                Vector128.Multiply(vWC,
                    Vector128.Add(Vector128.Multiply(vGradCx, vGradCx),
                        Vector128.Multiply(vGradCy, vGradCy))));

            Vector128<float> vStiffness = Vector128.Create(constraints.BaseStiffness[g0], constraints.BaseStiffness[g1],
                constraints.BaseStiffness[g2], constraints.BaseStiffness[g3]);
            Vector128<float> vEffStiff =
                Vector128.Max(Vector128.Multiply(vStiffness, vGlobalUnbend), vEps);
            Vector128<float> vAlphaTilde = Vector128.Divide(Vector128.Divide(vOne, vEffStiff), vDt2);

            Vector128<float> vDeltaLambda =
                Vector128.Divide(Vector128.Negate(vAngleError), Vector128.Add(vSumGradients, vAlphaTilde));

            cells.Position[a0] += new Godot.Vector2(
                vGradAx.GetElement(0) * vWA.GetElement(0) * vDeltaLambda.GetElement(0),
                vGradAy.GetElement(0) * vWA.GetElement(0) * vDeltaLambda.GetElement(0));
            cells.Position[b0] += new Godot.Vector2(
                vGradBx.GetElement(0) * vWB.GetElement(0) * vDeltaLambda.GetElement(0),
                vGradBy.GetElement(0) * vWB.GetElement(0) * vDeltaLambda.GetElement(0));
            cells.Position[c0] += new Godot.Vector2(
                vGradCx.GetElement(0) * vWC.GetElement(0) * vDeltaLambda.GetElement(0),
                vGradCy.GetElement(0) * vWC.GetElement(0) * vDeltaLambda.GetElement(0));

            cells.Position[a1] += new Godot.Vector2(
                vGradAx.GetElement(1) * vWA.GetElement(1) * vDeltaLambda.GetElement(1),
                vGradAy.GetElement(1) * vWA.GetElement(1) * vDeltaLambda.GetElement(1));
            cells.Position[b1] += new Godot.Vector2(
                vGradBx.GetElement(1) * vWB.GetElement(1) * vDeltaLambda.GetElement(1),
                vGradBy.GetElement(1) * vWB.GetElement(1) * vDeltaLambda.GetElement(1));
            cells.Position[c1] += new Godot.Vector2(
                vGradCx.GetElement(1) * vWC.GetElement(1) * vDeltaLambda.GetElement(1),
                vGradCy.GetElement(1) * vWC.GetElement(1) * vDeltaLambda.GetElement(1));

            cells.Position[a2] += new Godot.Vector2(
                vGradAx.GetElement(2) * vWA.GetElement(2) * vDeltaLambda.GetElement(2),
                vGradAy.GetElement(2) * vWA.GetElement(2) * vDeltaLambda.GetElement(2));
            cells.Position[b2] += new Godot.Vector2(
                vGradBx.GetElement(2) * vWB.GetElement(2) * vDeltaLambda.GetElement(2),
                vGradBy.GetElement(2) * vWB.GetElement(2) * vDeltaLambda.GetElement(2));
            cells.Position[c2] += new Godot.Vector2(
                vGradCx.GetElement(2) * vWC.GetElement(2) * vDeltaLambda.GetElement(2),
                vGradCy.GetElement(2) * vWC.GetElement(2) * vDeltaLambda.GetElement(2));

            cells.Position[a3] += new Godot.Vector2(
                vGradAx.GetElement(3) * vWA.GetElement(3) * vDeltaLambda.GetElement(3),
                vGradAy.GetElement(3) * vWA.GetElement(3) * vDeltaLambda.GetElement(3));
            cells.Position[b3] += new Godot.Vector2(
                vGradBx.GetElement(3) * vWB.GetElement(3) * vDeltaLambda.GetElement(3),
                vGradBy.GetElement(3) * vWB.GetElement(3) * vDeltaLambda.GetElement(3));
            cells.Position[c3] += new Godot.Vector2(
                vGradCx.GetElement(3) * vWC.GetElement(3) * vDeltaLambda.GetElement(3),
                vGradCy.GetElement(3) * vWC.GetElement(3) * vDeltaLambda.GetElement(3));
        }

        for (int i = simdEnd; i < count; i++)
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

            float lenU = u.Length();
            float lenV = v.Length();

            if (lenU < 0.0001f || lenV < 0.0001f) continue;

            float currentAngle = u.AngleTo(v);
            float angleError = WrapAngle(currentAngle - constraints.RestAngle[g]);

            if (Mathf.Abs(angleError) < 0.001f) continue;

            Vector2 gradA = new Vector2(u.Y, -u.X) / (lenU * lenU);
            Vector2 gradC = new Vector2(-v.Y, v.X) / (lenV * lenV);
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