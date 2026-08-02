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
    /// XPBD Radial Spring Solver operating on a specific creature's spring index list.
    /// Multi-thread safe when run per-creature.
    /// </summary>
    public void ApplyRadialSpringForces(List<int> springIndices, SpringDataStore springs, CellDataStore cells,
        float globalStiffnessMult, float subDelta)
    {
        int count = springIndices.Count;
        if (count == 0) return;

        float dt2 = subDelta * subDelta;
        float globalStiffMult = MathF.Max(globalStiffnessMult, 0.0001f);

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

            // Progressive Non-Linear Compression Hardening
            float compressionMult = 1.0f;
            if (constraintC < 0f && restingLength > 0.0001f)
            {
                float compressionRatio = currentLength / restingLength;
                float invRatio = 1.0f / Mathf.Max(compressionRatio, 0.15f);
                float invRatioSq = invRatio * invRatio; // x^2
                compressionMult =
                    Mathf.Clamp(invRatioSq * (0.8f + 0.2f * invRatio), 1.0f, 20.0f); // ~x^2.2 approximation
            }

            float effectiveStiffness = springs.BaseStiffness[springIdx] * globalStiffMult * compressionMult *
                                       springs.Maturity[springIdx];

            float compliance = 1.0f / MathF.Max(effectiveStiffness, 0.0001f);
            float alphaTilde = compliance / dt2;

            float deltaLambda = (-constraintC) / (wSum + alphaTilde);
            Vector2 impulse = n * deltaLambda;

            cells.Position[a] += impulse * wA;
            cells.Position[b] -= impulse * wB;
        }
    }

    /// <summary>
    /// Force-Based Elastic SDF Wall Solver with Elastic Restitution (Bounce) and Deep Cushioning (SoA).
    /// </summary>
    public void ApplyEnvironmentalForces(CellDataStore cells, int cellCount, WorldSDFData sdf, WorldGridData grid,
        float tileSize, float globalDragMultiplier)
    {
        if (cellCount == 0) return;

        float wallStiffness = 3200.0f;
        float wallQuadratic = 6400.0f;
        float restitution = 0.40f;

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
                    float dot = facing.Dot(vDir);

                    if (dot > 0f)
                    {
                        float parallelness = dot;
                        float perpendicularness = Mathf.Sqrt(Mathf.Max(0f, 1.0f - dot * dot));

                        CellTypeProperties props = CellProperties.Properties[cells.Type[i]];
                        float totalDragCoeff = (props.DragPerpendicular * perpendicularness)
                                               + (props.DragParallel * parallelness);

                        Vector2 dragForce = -vDir * (totalDragCoeff * speed) * globalDragMultiplier;
                        if (cells.Mass[i] > 0f)
                        {
                            cells.Acceleration[i] += dragForce * cells.InvMass[i];
                        }
                    }
                }
            }
        });
    }
}