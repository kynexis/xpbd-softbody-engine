using System;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.World;

namespace SpaceSurvival.Creatures.Physics;

public class CreatureForceManager
{
    /// <summary>
    /// True XPBD Distance Constraint Solver with Compression Hardening.
    /// Handles high velocity, momentum preservation, and physical stiffness independent of tick rate.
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

            float compressionMult = (constraintC < 0f) ? 2.5f : 1.0f;
            
            // --- Multiply stiffness by spring.Maturity (15% -> 100% warm-up) ---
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
    /// Soft Inter-Cell Collision Solver.
    /// </summary>
    public void ApplyCollisionForces(Creature creature)
    {
        float collisionStiffness = creature.CellCollisionStiffness;

        for (int i = 0; i < creature.Cells.Count; i++)
        {
            var cellA = creature.Cells[i];
            if (!cellA.IsSurfaceCell) continue;

            var nearbyCells = creature.CollisionGrid.GetNearbyCells(cellA);

            for (int j = 0; j < nearbyCells.Count; j++)
            {
                var cellB = nearbyCells[j];

                if (cellB == null || cellA.ID >= cellB.ID || cellA.ParentCreature == cellB.ParentCreature)
                    continue;

                Vector2 axis = cellA.Position - cellB.Position;
                float distanceSq = axis.LengthSquared();
                if (distanceSq == 0f) continue;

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
                        Vector2 correction = direction * overlap * collisionStiffness;
                        cellA.Position += correction * (wA / wSum);
                        cellB.Position -= correction * (wB / wSum);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Smooth Quadratic SDF Wall Solver with Neighbor Shock Absorption.
    /// Distributes normal velocity dampening to connected inner nodes to prevent crushing surface cells.
    /// </summary>
    public void ApplyEnvironmentalForces(Creature creature, WorldSDFData sdf, WorldGridData grid, float tileSize)
    {
        var cells = creature.Cells;
        if (cells.Count == 0) return;

        float wallStiffness = 8000.0f;
        float wallQuadratic = 16000.0f;
        float neighborDampeningFraction = 0.4f; // Absorbs 40% of connected inward neighbor momentum

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            float distanceInPixels = sdf.GetInterpolatedDistance(cell.Position, tileSize);

            float overlap = cell.Radius - distanceInPixels;

            if (overlap > 0f)
            {
                Vector2 normal = sdf.GetInterpolatedGradient(cell.Position, tileSize);
                if (normal.LengthSquared() < 0.0001f) normal = Vector2.Up;

                // 1. Smooth Quadratic Penalty Force
                float forceMagnitude = (wallStiffness * overlap) + (wallQuadratic * overlap * overlap);
                Vector2 ejectionForce = normal * forceMagnitude;
                cell.ApplyForce(ejectionForce);

                // 2. Inward Velocity Cancellation & Neighbor Shock Absorption
                float normalVel = cell.Velocity.Dot(normal);
                if (normalVel < 0f)
                {
                    // Cancel colliding cell's inward velocity vector
                    Vector2 velocityKill = normal * normalVel;
                    cell.Velocity -= velocityKill;

                    // Distribute velocity dampening to connected 1st-neighbor cells
                    for (int j = 0; j < cell.ConnectedSprings.Count; j++)
                    {
                        var spring = cell.ConnectedSprings[j];
                        var neighborCell = (spring.CellA == cell) ? spring.CellB : spring.CellA;

                        float neighborNormalVel = neighborCell.Velocity.Dot(normal);
                        if (neighborNormalVel < 0f)
                        {
                            // Softly cushion incoming interior mass
                            neighborCell.Velocity -= normal * neighborNormalVel * neighborDampeningFraction;
                        }
                    }
                }

                // 3. Hard Safety Cap for High-Speed Tunneling
                if (overlap > cell.Radius * 0.4f)
                {
                    Vector2 hardCorrection = normal * (overlap - cell.Radius * 0.4f);
                    cell.Position += hardCorrection;
                    cell.PreviousPosition += hardCorrection;
                }
            }
        }
        // 4. Per-Cell Surface Fluid Drag
        Vector2 waterVelocity = Vector2.Zero; // Can be updated later for water currents!

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];

            // Design Doc: "Cells with faces exposed to the environment are subject to drag."
            if (!cell.IsSurfaceCell) continue;

            Vector2 relVelocity = cell.Velocity - waterVelocity;
            float speed = relVelocity.Length();

            if (speed < 0.0001f) continue;

            // Normalized direction of movement through the water
            Vector2 vDir = relVelocity / speed;

            // The absolute facing direction of the cell
            Vector2 facing = cell.Orientation; 

            // Design Doc: "Sides facing away from the water velocity don't experience drag"
            // Dot product > 0 means the cell's face is moving forward into the fluid
            float dot = facing.Dot(vDir);

            if (dot > 0f)
            {
                // Trigonometric breakdown of velocity relative to cell face
                float parallelness = dot; // Cosine of angle
                float perpendicularness = Mathf.Sqrt(Mathf.Max(0f, 1.0f - dot * dot)); // Sine of angle

                var props = cell.Properties;

                // Design Doc: Total Drag Coeff = PerpendicularCoeff * Perpendicularness + ParallelCoeff * Parallelness
                float totalDragCoeff = (props.DragPerpendicular * perpendicularness) 
                                       + (props.DragParallel * parallelness);

                // Design Doc: Drag Force = - Total Drag Coefficient * Relative Velocity
                Vector2 dragForce = -vDir * (totalDragCoeff * speed) * creature.GlobalDragMultiplier;

                cell.ApplyForce(dragForce);
            }
        }
    }
}