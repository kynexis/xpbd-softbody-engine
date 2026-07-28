using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Physics;

public class CreatureForceManager
{
    /// <summary>
    /// Applies SDF wall collisions using Creature.WallCollisionStiffness.
    /// </summary>
    public void ApplyEnvironmentalForces(Creature creature, ShipSDFData sdf, ShipGridData grid, float tileSize)
    {
        float wallStiffness = creature.WallCollisionStiffness;

        foreach (var cell in creature.Cells)
        {
            int gx = Mathf.FloorToInt(cell.Position.X / tileSize);
            int gy = Mathf.FloorToInt(cell.Position.Y / tileSize);

            bool isInsideSolidTile = gx >= 0 && gx < sdf.Width && gy >= 0 && gy < sdf.Height && grid.GetTile(gx, gy).IsSolid;
            float distanceInTiles = sdf.GetDistance(gx, gy);
            float distanceInPixels = distanceInTiles * tileSize;

            if (isInsideSolidTile || distanceInPixels < cell.Radius)
            {
                Vector2 normal = sdf.GetGradient(gx, gy);

                if (normal.LengthSquared() < 0.001f)
                {
                    Vector2 tileCenter = new Vector2((gx + 0.5f) * tileSize, (gy + 0.5f) * tileSize);
                    normal = (cell.Position - tileCenter);
                    if (normal.LengthSquared() < 0.001f) normal = Vector2.Up;
                    else normal = normal.Normalized();
                }

                float overlap = isInsideSolidTile 
                    ? (cell.Radius + (tileSize * 0.5f)) 
                    : (cell.Radius - distanceInPixels);

                if (overlap > 0f)
                {
                    Vector2 correction = normal * overlap * wallStiffness;
                    
                    cell.Position += correction;
                    cell.OldPosition += correction;

                    Vector2 velocity = cell.Position - cell.OldPosition;
                    float normalVel = velocity.Dot(normal);
                    if (normalVel < 0f)
                    {
                        velocity -= normal * normalVel * 0.8f;
                        cell.OldPosition = cell.Position - velocity;
                    }
                }
            }

            // Fluid Drag
            Vector2 dragVelocity = cell.Position - cell.OldPosition;
            if (dragVelocity.LengthSquared() > 0)
            {
                var props = cell.Properties;
                float baseDrag = (props.DragParallel + props.DragPerpendicular) / 2.0f;
                float dragCoefficient = baseDrag * creature.GlobalDragMultiplier;
                Vector2 dragForce = -dragVelocity * dragCoefficient;
                cell.ApplyForce(dragForce);
            }
        }
    }

    /// <summary>
    /// Energy-Conserving PBD Distance + Shape Matching Solver with Kinetic Damping.
    /// </summary>
    public void ApplyRadialSpringForces(Creature creature)
    {
        var cells = creature.Cells;
        var springs = creature.Springs;
        if (cells.Count == 0) return;

        float globalPbdStiffness = creature.PbdSpringStiffness;

        // --- Pass 1: Energy-Conserving PBD Distance Constraints ---
        for (int i = 0; i < springs.Count; i++)
        {
            var spring = springs[i];
            var cellA = spring.CellA;
            var cellB = spring.CellB;

            Vector2 axis = cellA.Position - cellB.Position;
            float currentLength = axis.Length();

            if (currentLength > 0.0001f)
            {
                float displacement = currentLength - spring.RestingLength;
                Vector2 direction = axis / currentLength;

                float wA = 1f / cellA.Mass;
                float wB = 1f / cellB.Mass;
                float wSum = wA + wB;

                if (wSum > 0f)
                {
                    float normStiffness = Mathf.Clamp(spring.BaseStiffness / 600f, 0.5f, 2.0f);
                    float effectivePbdStrength = globalPbdStiffness * normStiffness;

                    Vector2 deltaPos = direction * displacement * effectivePbdStrength;

                    // Exact 1:1 shift on both Position and OldPosition preserves true velocity without injecting energy!
                    cellA.Position -= deltaPos * (wA / wSum);
                    cellB.Position += deltaPos * (wB / wSum);

                    cellA.OldPosition -= deltaPos * (wA / wSum);
                    cellB.OldPosition += deltaPos * (wB / wSum);
                }
            }
        }

        // --- Pass 2: PBD Shape Matching & Kinetic Energy Damping ---
        Vector2 com = creature.GetCenterOfMass();
        float currentAngle = creature.CurrentAngle;
        float shapeStiffness = creature.ShapeMatchingStiffness;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];

            // Shape matching goal position
            Vector2 goalPos = com + cell.LocalBlueprintPosition.Rotated(currentAngle);
            Vector2 shapeCorrection = (goalPos - cell.Position) * shapeStiffness;

            cell.Position += shapeCorrection;
            cell.OldPosition += shapeCorrection;

            // Kinetic energy decay (Dampens collision shockwaves so vibration stops smoothly!)
            Vector2 velocity = cell.Position - cell.OldPosition;
            cell.OldPosition = cell.Position - (velocity * 0.96f);
        }
    }

    /// <summary>
    /// Inter-cell collisions using Creature.CellCollisionStiffness.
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

                if (cellB == null) continue;
                if (cellA.ID >= cellB.ID) continue;
                if (cellA.ParentCreature == cellB.ParentCreature) continue;

                Vector2 axis = cellA.Position - cellB.Position;
                float distanceSq = axis.LengthSquared();
                if (distanceSq == 0) continue;

                float minDistance = cellA.Radius + cellB.Radius;
                float minDistanceSq = minDistance * minDistance;

                if (distanceSq < minDistanceSq)
                {
                    float distance = Mathf.Sqrt(distanceSq);
                    Vector2 direction = axis / distance;
                    float overlap = minDistance - distance;

                    Vector2 correction = direction * overlap * collisionStiffness;
                    cellA.Position += correction;
                    cellB.Position -= correction;

                    cellA.OldPosition += correction * 0.5f;
                    cellB.OldPosition -= correction * 0.5f;
                }
            }
        }
    }
}