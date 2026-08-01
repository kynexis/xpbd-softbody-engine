using System;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.World;

namespace SpaceSurvival.Creatures.Physics;

public class CreatureForceManager
{
    /// <summary>
    /// XPBD Radial Spring Solver with Progressive Non-Linear Compression Hardening.
    /// Creates a virtual volume constraint that prevents cells from overlapping during heavy wall impacts.
    /// </summary>
    public void ApplyRadialSpringForces(Creature creature, float subDelta)
    {
        var springs = creature.Springs;
        if (springs.Count == 0) return;

        float dt2 = subDelta * subDelta;
        float globalStiffMult = MathF.Max(creature.GlobalStiffnessMultiplier, 0.0001f);

        for (int i = 0; i < springs.Count; i++)
        {
            var spring = springs[i];
            var cellA = spring.CellA;
            var cellB = spring.CellB;

            Vector2 axis = cellA.Position - cellB.Position;
            float currentLength = axis.Length();

            if (currentLength < 0.0001f) continue;

            float constraintC = currentLength - spring.RestingLength;
            Vector2 n = axis / currentLength;

            float wA = 1f / cellA.Mass;
            float wB = 1f / cellB.Mass;
            float wSum = wA + wB;

            if (wSum <= 0f) continue;

            // Progressive Non-Linear Compression Hardening
            float compressionMult = 1.0f;
            if (constraintC < 0f && spring.RestingLength > 0.0001f)
            {
                float compressionRatio = currentLength / spring.RestingLength; // e.g. 0.8 down to 0.2
                // Ramps up stiffness exponentially as cells try to overlap (1x at 100% -> ~8x at 50% -> 20x cap)
                compressionMult = Mathf.Clamp(Mathf.Pow(1.0f / Mathf.Max(compressionRatio, 0.15f), 2.2f), 1.0f, 20.0f);
            }

            float effectiveStiffness = spring.BaseStiffness * globalStiffMult * compressionMult * spring.Maturity;

            float compliance = 1.0f / MathF.Max(effectiveStiffness, 0.0001f);
            float alphaTilde = compliance / dt2;

            float deltaLambda = (-constraintC) / (wSum + alphaTilde);
            Vector2 impulse = n * deltaLambda;

            cellA.Position += impulse * wA;
            cellB.Position -= impulse * wB;
        }
    }

    /// <summary>
    /// Correct XPBD Inter-Creature Surface Collision Solver.
    /// Modifies Position ONLY so velocity derivation naturally absorbs collision resistance.
    /// </summary>
    public void ApplyCollisionForcesBetween(Creature creatureA, Creature creatureB)
    {
        float collisionStiffness = 0.50f; // Smooth XPBD pushback stiffness

        var cellsA = creatureA.Cells;
        for (int i = 0; i < cellsA.Count; i++)
        {
            var cellA = cellsA[i];
            if (!cellA.IsSurfaceCell) continue;

            var nearbyCells = creatureA.CollisionGrid.GetNearbyCells(cellA);

            for (int j = 0; j < nearbyCells.Count; j++)
            {
                var cellB = nearbyCells[j];

                // Ensure cellB belongs specifically to creatureB and is a surface cell
                if (cellB == null || cellB.ParentCreature != creatureB || !cellB.IsSurfaceCell)
                    continue;

                Vector2 axis = cellA.Position - cellB.Position;
                float distanceSq = axis.LengthSquared();
                if (distanceSq < 0.0001f) continue;

                float minDistance = cellA.Radius + cellB.Radius;
                float minDistanceSq = minDistance * minDistance;

                if (distanceSq < minDistanceSq)
                {
                    float distance = Mathf.Sqrt(distanceSq);
                    Vector2 direction = axis / distance;
                    float overlap = minDistance - distance;

                    float wA = 1f / cellA.Mass;
                    float wB = 1f / cellB.Mass;
                    float wSum = wA + wB;

                    if (wSum > 0f)
                    {
                        // XPBD Rule: Modify Position ONLY! (Do NOT touch PreviousPosition)
                        Vector2 correctionA = direction * (overlap * collisionStiffness) * (wA / wSum);
                        Vector2 correctionB = direction * (overlap * collisionStiffness) * (wB / wSum);

                        cellA.Position += correctionA;
                        cellB.Position -= correctionB;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Force-Based Elastic SDF Wall Solver with Elastic Restitution (Bounce) and Deep Cushioning.
    /// Eliminates jitter and sticking while preserving natural soft-body rebound.
    /// </summary>
    public void ApplyEnvironmentalForces(Creature creature, WorldSDFData sdf, WorldGridData grid, float tileSize)
    {
        var cells = creature.Cells;
        if (cells.Count == 0) return;

        float wallStiffness = 3200.0f;
        float wallQuadratic = 6400.0f;
        float restitution = 0.40f; // Elastic bounce factor (0.0 = dead stop, 1.0 = perfect trampoline)

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            float distanceInPixels = sdf.GetInterpolatedDistance(cell.Position, tileSize);

            // Cushion zone: 2.5x cell radius
            float cushionRadius = cell.Radius * 2.5f;
            float cushionOverlap = cushionRadius - distanceInPixels;

            if (cushionOverlap > 0f)
            {
                Vector2 normal = sdf.GetInterpolatedGradient(cell.Position, tileSize);
                if (normal.LengthSquared() < 0.0001f) normal = Vector2.Up;

                float normalVel = cell.Velocity.Dot(normal);

                // --- 1. PROXIMITY CUSHION: Deep momentum propagation across internal cells ---
                if (normalVel < 0f)
                {
                    float cushionFactor = Mathf.Clamp(cushionOverlap / cushionRadius, 0f, 1f);
                    
                    // Decelerate cell smoothly as it enters the cushion buffer
                    cell.Velocity -= normal * normalVel * cushionFactor * 0.35f;

                    // Propagate cushion 2 hops deep into connected interior springs
                    PropagateNeighborDamping(cell, normal, cushionFactor * 0.30f, depth: 2);
                }

                // --- 2. PHYSICAL CONTACT & ELASTIC BOUNCE ---
                float physicalOverlap = cell.Radius - distanceInPixels;
                if (physicalOverlap > 0f)
                {
                    // Continuous Smooth Repulsion Force
                    float forceMagnitude = (wallStiffness * physicalOverlap) + (wallQuadratic * physicalOverlap * physicalOverlap);
                    cell.ApplyForce(normal * forceMagnitude);

                    // Elastic Velocity Reflection (creates snappy wall bounce)
                    if (normalVel < 0f)
                    {
                        // Reflect normal velocity with restitution coefficient
                        Vector2 velocityReflection = normal * (-(1.0f + restitution) * normalVel);
                        cell.Velocity += velocityReflection;
                    }
                }
            }
        }

        // --- 3. Fluid Surface Drag ---
        Vector2 waterVelocity = Vector2.Zero;
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            if (!cell.IsSurfaceCell) continue;

            Vector2 relVelocity = cell.Velocity - waterVelocity;
            float speed = relVelocity.Length();
            if (speed < 0.0001f) continue;

            Vector2 vDir = relVelocity / speed;
            Vector2 facing = cell.Orientation; 
            float dot = facing.Dot(vDir);

            if (dot > 0f)
            {
                float parallelness = dot;
                float perpendicularness = Mathf.Sqrt(Mathf.Max(0f, 1.0f - dot * dot));

                var props = cell.Properties;
                float totalDragCoeff = (props.DragPerpendicular * perpendicularness) 
                                       + (props.DragParallel * parallelness);

                Vector2 dragForce = -vDir * (totalDragCoeff * speed) * creature.GlobalDragMultiplier;
                cell.ApplyForce(dragForce);
            }
        }
    }

    /// <summary>
    /// Softly cushions interior cells connected via springs to absorb incoming momentum evenly.
    /// </summary>
    private void PropagateNeighborDamping(PhysicsCell cell, Vector2 normal, float dampFraction, int depth)
    {
        if (depth <= 0 || dampFraction <= 0.01f) return;

        for (int j = 0; j < cell.ConnectedSprings.Count; j++)
        {
            var spring = cell.ConnectedSprings[j];
            var neighborCell = (spring.CellA == cell) ? spring.CellB : spring.CellA;

            float neighborNormalVel = neighborCell.Velocity.Dot(normal);
            if (neighborNormalVel < 0f)
            {
                neighborCell.Velocity -= normal * neighborNormalVel * dampFraction;
                
                if (depth > 1)
                {
                    PropagateNeighborDamping(neighborCell, normal, dampFraction * 0.5f, depth - 1);
                }
            }
        }
    }
}