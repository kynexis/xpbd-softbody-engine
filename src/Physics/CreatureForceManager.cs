using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Physics;

public class CreatureForceManager
{
    private const float MAX_INTERNAL_REPULSION_FORCE = 500f;

    /// <summary>
    /// Applies SDF wall collisions using position correction while preserving true cell velocity.
    /// </summary>
    public void ApplyEnvironmentalForces(Creature creature, ShipSDFData sdf, ShipGridData grid, float tileSize)
    {
        foreach (var cell in creature.Cells)
        {
            int gx = Mathf.FloorToInt(cell.Position.X / tileSize);
            int gy = Mathf.FloorToInt(cell.Position.Y / tileSize);

            bool isInsideSolidTile =
                gx >= 0 && gx < sdf.Width && gy >= 0 && gy < sdf.Height && grid.GetTile(gx, gy).IsSolid;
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
                    Vector2 correction = normal * overlap * 0.4f;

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

            // Drag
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
    /// Pure PBD Distance + Shape Matching Solver with Anti-Compression Floor.
    /// </summary>
    public void ApplyRadialSpringForces(Creature creature)
    {
        var cells = creature.Cells;
        var springs = creature.Springs;
        if (cells.Count == 0) return;

        // --- Pass 1: PBD Distance Constraints with Compression Floor ---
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

                // Anti-compression floor: Squeezing below 80% rest length applies 3x stiffer push
                if (displacement < -spring.RestingLength * 0.2f)
                {
                    displacement *= 2.5f;
                }

                float wA = 1f / cellA.Mass;
                float wB = 1f / cellB.Mass;
                float wSum = wA + wB;

                if (wSum > 0f)
                {
                    Vector2 deltaPos = direction * displacement * 0.35f;

                    cellA.Position -= deltaPos * (wA / wSum);
                    cellB.Position += deltaPos * (wB / wSum);

                    cellA.OldPosition -= deltaPos * (wA / wSum) * 0.5f;
                    cellB.OldPosition += deltaPos * (wB / wSum) * 0.5f;
                }
            }
        }

        // --- Pass 2: Stronger Shape Matching Memory (0.18f stiffness) ---
        Vector2 com = creature.GetCenterOfMass();
        float currentAngle = creature.CurrentAngle;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];

            // Ideal blueprint goal position
            Vector2 goalPos = com + cell.LocalBlueprintPosition.Rotated(currentAngle);

            // Pull cell toward goal position
            Vector2 shapeCorrection = (goalPos - cell.Position) * 0.18f;
            cell.Position += shapeCorrection;
            cell.OldPosition += shapeCorrection;
        }
    }

    /// <summary>
    /// Fast inter-cell collisions running across the 2-ring surface shell.
    /// </summary>
    public void ApplyCollisionForces(Creature creature)
    {
        for (int i = 0; i < creature.Cells.Count; i++)
        {
            var cellA = creature.Cells[i];

            // Fast filter: Only run for 2-ring surface shell cells!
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

                    Vector2 correction = direction * overlap * 0.5f;
                    cellA.Position += correction;
                    cellB.Position -= correction;

                    cellA.OldPosition += correction * 0.5f;
                    cellB.OldPosition -= correction * 0.5f;
                }
            }
        }
    }
}