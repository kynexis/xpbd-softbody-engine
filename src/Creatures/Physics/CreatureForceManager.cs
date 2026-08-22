using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.World;

namespace SpaceSurvival.Creatures.Physics;

public class CreatureForceManager
{
    /// <summary>
    /// Solves all angular hinge constraints for a specific creature.
    /// Multi-thread safe when run per-creature.
    /// </summary>
    public void SolveAngularConstraints(List<AngularConstraint> constraints, CellDataStore cells, float globalUnbendMult, float subDelta)
    {
        int count = constraints.Count;
        if (count == 0) return;

        float globalUnbend = MathF.Max(globalUnbendMult, 0.0001f);

        for (int i = 0; i < count; i++)
        {
            var c = constraints[i];
            SolveAngularConstraint(c.CellA, c.CellB, c.CellC, c.RestAngle, c.Stiffness * globalUnbend, cells, subDelta);
        }
    }

    /// <summary>
    /// XPBD Positional Angular Hinge Constraint for 3 consecutive cells (A - B - C).
    /// Prevents plastic folding on thin cell chains while maintaining XPBD performance.
    /// </summary>
    public void SolveAngularConstraint(
        int a, int b, int c, 
        float restAngle, 
        float stiffness, 
        CellDataStore cells, 
        float subDelta)
    {
        Vector2 posA = cells.Position[a];
        Vector2 posB = cells.Position[b];
        Vector2 posC = cells.Position[c];

        Vector2 u = posA - posB;
        Vector2 v = posC - posB;

        float lenU = u.Length();
        float lenV = v.Length();

        if (lenU < 0.0001f || lenV < 0.0001f) return;

        // Current angle between segments
        float currentAngle = u.AngleTo(v);
        
        // Angle error relative to rest blueprint angle
        float angleError = WrapAngle(currentAngle - restAngle);

        if (Mathf.Abs(angleError) < 0.001f) return;

        // Corrected Perpendicular Gradients (True Angle Derivatives)
        Vector2 gradA = new Vector2(u.Y, -u.X) / (lenU * lenU);
        Vector2 gradC = new Vector2(-v.Y, v.X) / (lenV * lenV);
        Vector2 gradB = -gradA - gradC;

        float wA = cells.InvMass[a];
        float wB = cells.InvMass[b];
        float wC = cells.InvMass[c];

        float sumGradients = wA * gradA.LengthSquared() + 
                             wB * gradB.LengthSquared() + 
                             wC * gradC.LengthSquared();

        if (sumGradients <= 0f) return;

        float dt2 = subDelta * subDelta;
        float compliance = 1.0f / MathF.Max(stiffness, 0.0001f);
        float alphaTilde = compliance / dt2;

        float deltaLambda = -angleError / (sumGradients + alphaTilde);

        // Apply direct positional corrections
        cells.Position[a] += gradA * (wA * deltaLambda);
        cells.Position[b] += gradB * (wB * deltaLambda);
        cells.Position[c] += gradC * (wC * deltaLambda);
    }
    
    /// /// <summary>
    /// Closed-Form 2D PBD Shape Matching Solver.
    /// Computes the exact optimal rigid transformation (rotation + translation) of the blueprint shape
    /// and pulls cells toward their goal positions with zero linear momentum drift.
    /// </summary>
    public void ApplyShapeMatching(
        List<int> cellIndices, 
        CellDataStore cells, 
        float shapeWeight, 
        float subDelta)
    {
        int count = cellIndices.Count;
        if (count <= 2 || shapeWeight <= 0.0001f) return;

        // 1. Calculate Current and Rest Centers of Mass
        Vector2 comCurrent = Vector2.Zero;
        Vector2 comRest = Vector2.Zero;
        float totalMass = 0f;

        for (int i = 0; i < count; i++)
        {
            int idx = cellIndices[i];
            float m = cells.Mass[idx];
            comCurrent += cells.Position[idx] * m;
            comRest += cells.LocalBlueprintPosition[idx] * m;
            totalMass += m;
        }

        if (totalMass <= 0.0001f) return;
        comCurrent /= totalMass;
        comRest /= totalMass;

        // 2. Compute 2D Covariance Matrix A
        float a00 = 0f, a01 = 0f, a10 = 0f, a11 = 0f;

        for (int i = 0; i < count; i++)
        {
            int idx = cellIndices[i];
            float m = cells.Mass[idx];

            Vector2 r = cells.Position[idx] - comCurrent;
            Vector2 p = cells.LocalBlueprintPosition[idx] - comRest;

            a00 += m * r.X * p.X;
            a01 += m * r.X * p.Y;
            a10 += m * r.Y * p.X;
            a11 += m * r.Y * p.Y;
        }

        // 3. Extract Exact 2D Optimal Rotation Angle
        float optimalAngle = Mathf.Atan2(a10 - a01, a00 + a11);

        // 4. Smooth Substep-Independent Correction Pull
        float effectiveAlpha = Mathf.Clamp(shapeWeight * subDelta * 60.0f, 0f, 1f);

        for (int i = 0; i < count; i++)
        {
            int idx = cellIndices[i];
            if (cells.InvMass[idx] <= 0f) continue;

            Vector2 p = cells.LocalBlueprintPosition[idx] - comRest;
            Vector2 goalPos = comCurrent + p.Rotated(optimalAngle);
            Vector2 correction = (goalPos - cells.Position[idx]) * effectiveAlpha;

            cells.Position[idx] += correction;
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
    /// Force-Based Elastic SDF Wall Solver with Elastic Restitution (Bounce) and Deep Cushioning (SoA).
    /// </summary>
    public void ApplyEnvironmentalForces(CellDataStore cells, int cellCount, WorldSDFData sdf, WorldGridData grid,
        float tileSize, float globalDragMultiplier)
    {
        if (cellCount == 0) return;

        float wallStiffness = 800.0f;
        float wallQuadratic = 1600.0f;
        float restitution = 0.25f;

        // Parallelize across ALL CPU cores!
        Parallel.For(0, cellCount, i =>
        {
            Vector2 pos = cells.Position[i];
            float radius = cells.Radius[i];
            float distanceInPixels = sdf.GetInterpolatedDistance(pos, tileSize);

            // Cushion zone: 2.5x cell radius
            float cushionRadius = radius * 2.5f;
            float cushionOverlap = cushionRadius - distanceInPixels;

            if (cushionOverlap > 0f)
            {
                Vector2 normal = sdf.GetInterpolatedGradient(pos, tileSize);
                if (normal.LengthSquared() < 0.0001f) normal = Vector2.Up;

                float normalVel = cells.Velocity[i].Dot(normal);

                // 1. Proximity Cushion
                if (normalVel < 0f)
                {
                    float cushionFactor = Mathf.Clamp(cushionOverlap / cushionRadius, 0f, 1f);
                    cells.Velocity[i] -= normal * normalVel * cushionFactor * 0.35f;
                }

                // 2. Physical Contact & Elastic Bounce
                float physicalOverlap = radius - distanceInPixels;
                if (physicalOverlap > 0f)
                {
                    float forceMagnitude = (wallStiffness * physicalOverlap) +
                                           (wallQuadratic * physicalOverlap * physicalOverlap);
                    Vector2 force = normal * forceMagnitude;

                    if (cells.Mass[i] > 0f)
                    {
                        cells.Acceleration[i] += force * cells.InvMass[i];
                    }

                    if (normalVel < 0f)
                    {
                        Vector2 velocityReflection = normal * (-(1.0f + restitution) * normalVel);
                        cells.Velocity[i] += velocityReflection;
                    }
                }
            }

            // 3. Fluid Surface Drag
            if (cells.IsSurfaceCell[i])
            {
                Vector2 vel = cells.Velocity[i];
                float speed = vel.Length();
                if (speed > 0.0001f)
                {
                    Vector2 vDir = vel / speed;
                    Vector2 facing = cells.Orientation[i];

                    // Measure dot product (-1.0 to 1.0)
                    float dot = facing.Dot(vDir);

                    // Absolute parallel component (0.0 = pure sideways, 1.0 = pure forward/backward)
                    float parallelness = Mathf.Abs(dot);
                    float perpendicularness = Mathf.Sqrt(Mathf.Max(0f, 1.0f - dot * dot));

                    CellTypeProperties props = CellProperties.Properties[cells.Type[i]];

                    // Ensure DragPerpendicular is much higher than DragParallel in CellProperties (e.g. 8.0 vs 0.5)
                    float totalDragCoeff = (props.DragPerpendicular * perpendicularness)
                                           + (props.DragParallel * parallelness);

                    Vector2 dragForce = -vDir * (totalDragCoeff * speed) * globalDragMultiplier;
                    if (cells.Mass[i] > 0f)
                    {
                        cells.Acceleration[i] += dragForce * cells.InvMass[i];
                    }
                }
            }
        });
    }
}