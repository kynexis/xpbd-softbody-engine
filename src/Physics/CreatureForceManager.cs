using System;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Physics;

public class CreatureForceManager
{
    /// <summary>
    /// True XPBD Distance Constraint Solver.
    /// Handles high velocity, momentum preservation, and physical stiffness independent of tick rate.
    /// </summary>
    public void ApplyRadialSpringForces(Creature creature, float subDelta)
    {
        var springs = creature.Springs;
        if (springs.Count == 0) return;

        float dt2 = subDelta * subDelta;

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

            // Convert BaseStiffness into XPBD compliance (alpha)
            float compliance = 1.0f / MathF.Max(spring.BaseStiffness, 0.0001f);
            float alphaTilde = compliance / dt2;

            // Lagrange multiplier step (delta Lambda)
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
    /// Two-Pass Group Wall Solver.
    /// Updates PreviousPosition alongside Position to prevent injecting artificial kinetic energy.
    /// </summary>
    public void ApplyEnvironmentalForces(Creature creature, ShipSDFData sdf, ShipGridData grid, float tileSize)
    {
        var cells = creature.Cells;
        if (cells.Count == 0) return;

        float maxOverlap = 0f;
        Vector2 primaryNormal = Vector2.Zero;
        int collidingCellCount = 0;

        // --- Pass 1: Detect Wall Collisions ---
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            int gx = Mathf.FloorToInt(cell.Position.X / tileSize);
            int gy = Mathf.FloorToInt(cell.Position.Y / tileSize);

            bool isInsideSolidTile = gx >= 0 && gx < sdf.Width && gy >= 0 && gy < sdf.Height && grid.GetTile(gx, gy).IsSolid;
            float distanceInPixels = sdf.GetInterpolatedDistance(cell.Position, tileSize);

            if (isInsideSolidTile || distanceInPixels < cell.Radius)
            {
                Vector2 normal = sdf.GetInterpolatedGradient(cell.Position, tileSize);

                if (normal.LengthSquared() < 0.001f)
                {
                    Vector2 tileCenter = new Vector2((gx + 0.5f) * tileSize, (gy + 0.5f) * tileSize);
                    normal = (cell.Position - tileCenter);
                    normal = normal.LengthSquared() < 0.001f ? Vector2.Up : normal.Normalized();
                }

                float overlap = isInsideSolidTile 
                    ? (cell.Radius + (tileSize * 0.5f)) 
                    : (cell.Radius - distanceInPixels);

                if (overlap > 0f)
                {
                    collidingCellCount++;
                    if (overlap > maxOverlap)
                    {
                        maxOverlap = overlap;
                        primaryNormal = normal;
                    }
                    else
                    {
                        primaryNormal += normal;
                    }
                }
            }
        }

        // --- Pass 2: Apply Unified Group Translation ---
        if (collidingCellCount > 0 && primaryNormal.LengthSquared() > 0.001f)
        {
            primaryNormal = primaryNormal.Normalized();
            Vector2 groupCorrection = primaryNormal * maxOverlap * 0.6f;

            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                cell.Position += groupCorrection;
                cell.PreviousPosition += groupCorrection; // <-- Prevents artificial velocity launch!
            }
        }

        // --- Pass 3: Local Surface Squish & Inelastic Wall Impact ---
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            float distanceInPixels = sdf.GetInterpolatedDistance(cell.Position, tileSize);

            if (distanceInPixels < cell.Radius)
            {
                Vector2 normal = sdf.GetInterpolatedGradient(cell.Position, tileSize);
                float overlap = cell.Radius - distanceInPixels;

                if (overlap > 0f && normal.LengthSquared() > 0.001f)
                {
                    Vector2 localCorrection = normal * overlap * 0.25f;
                    cell.Position += localCorrection;
                    cell.PreviousPosition += localCorrection; // <-- Keeps squish positional
                }
            }

            // Fluid / Surface Drag
            if (cell.Velocity.LengthSquared() > 0f)
            {
                var props = cell.Properties;
                float baseDrag = (props.DragParallel + props.DragPerpendicular) * 0.5f;
                float dragCoefficient = baseDrag * creature.GlobalDragMultiplier;
                cell.ApplyForce(-cell.Velocity * dragCoefficient);
            }
        }
    }
}