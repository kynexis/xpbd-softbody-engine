using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Physics;

public class CreatureForceManager
{
    private const float MAX_WALL_REPULSION_FORCE = 2000f;
    private const float MAX_INTERNAL_REPULSION_FORCE = 500f;
    private const float MAX_RADIAL_SPRING_FORCE = 1500f;
    private const float MIN_STIFFNESS_MODIFIER = 0.1f;
    private const float MAX_STIFFNESS_MODIFIER = 20.0f;
    private const float PLAYER_THERMAL_PENALTY_REDUCTION = 0.25f;

    public void ApplyEnvironmentalForces(Creature creature, ShipSDFData sdf, float tileSize)
    {
        foreach (var cell in creature.Cells)
        {
            int gx = Mathf.FloorToInt(cell.Position.X / tileSize);
            int gy = Mathf.FloorToInt(cell.Position.Y / tileSize);

            float distanceInTiles = sdf.GetDistance(gx, gy);
            float distanceInPixels = distanceInTiles * tileSize;

            if (distanceInPixels < cell.Radius)
            {
                Vector2 normal = sdf.GetGradient(gx, gy);

                if (normal.LengthSquared() > 0.001f)
                {
                    Vector2 velocity = cell.Position - cell.OldPosition;
                    float overlap = cell.Radius - distanceInPixels;

                    Vector2 repulsionForce = normal * overlap * creature.WallRepulsionStrength;
                    if (repulsionForce.LengthSquared() > MAX_WALL_REPULSION_FORCE * MAX_WALL_REPULSION_FORCE)
                    {
                        repulsionForce = repulsionForce.Normalized() * MAX_WALL_REPULSION_FORCE;
                    }

                    Vector2 dampingForce = Vector2.Zero;
                    float velocityAlongNormal = velocity.Dot(normal);
                    if (velocityAlongNormal < 0)
                    {
                        dampingForce = -normal * velocityAlongNormal * creature.WallDamping;
                    }

                    Vector2 frictionForce = Vector2.Zero;
                    Vector2 tangentialVelocity = velocity - (normal * velocityAlongNormal);

                    if (tangentialVelocity.LengthSquared() > 0)
                    {
                        float frictionMagnitude = repulsionForce.Length() * cell.Properties.Friction;
                        float maxFrictionForce = tangentialVelocity.Length() * cell.Mass / creature.SubDelta;
                        frictionMagnitude = Mathf.Min(frictionMagnitude, maxFrictionForce);

                        frictionForce = -tangentialVelocity.Normalized() * frictionMagnitude;
                    }

                    cell.ApplyForce(repulsionForce + dampingForce + frictionForce);
                }
            }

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

    public void ApplyGlobalAngularDrag(Creature creature, Vector2 frameCenterOfMass)
    {
        foreach (var cell in creature.Cells)
        {
            Vector2 relativePos = cell.Position - frameCenterOfMass;
            if (relativePos.LengthSquared() < 0.001f) continue;

            Vector2 cellVelocity = cell.Position - cell.OldPosition;
            Vector2 rotationalAxis = new Vector2(-relativePos.Y, relativePos.X).Normalized();

            float tangentialSpeed = cellVelocity.Dot(rotationalAxis);
            Vector2 dragForce = -rotationalAxis * tangentialSpeed * creature.AngularDrag;

            cell.ApplyForce(dragForce);
        }
    }

    public void ApplyRadialSpringForces(Creature creature)
    {
        const float baselineTemperature = 20.0f;
        const float stiffnessTempFactor = 0.2f;
        var springs = creature.Springs;

        // Multithreaded execution across all CPU cores!
        Parallel.For(0, springs.Count, i =>
        {
            var spring = springs[i];
            var cellA = spring.CellA;
            var cellB = spring.CellB;

            float averageTemp = (cellA.Temperature + cellB.Temperature) / 2.0f;
            float tempDiff_phys = averageTemp - baselineTemperature;

            if (tempDiff_phys < 0 && creature.Team == Team.Player)
            {
                tempDiff_phys *= PLAYER_THERMAL_PENALTY_REDUCTION;
            }

            float stiffnessModifier = 1.0f - (tempDiff_phys * stiffnessTempFactor);
            stiffnessModifier = Mathf.Clamp(stiffnessModifier, MIN_STIFFNESS_MODIFIER, MAX_STIFFNESS_MODIFIER);

            float effectiveStiffness = spring.BaseStiffness * stiffnessModifier;
            float effectiveDamping = creature.SpringDamping * stiffnessModifier;

            Vector2 axis = cellA.Position - cellB.Position;
            float currentLength = axis.Length();

            if (currentLength > 0)
            {
                Vector2 direction = axis / currentLength;
                float displacement = currentLength - spring.RestingLength;

                float stiffness = effectiveStiffness;
                if (displacement < 0f)
                {
                    float compressionRatio = currentLength / spring.RestingLength;
                    float nonLinearFactor = 1.0f / Mathf.Max(compressionRatio * compressionRatio, 0.05f);
                    stiffness *= nonLinearFactor;
                }

                Vector2 force = direction * displacement * stiffness;

                Vector2 velocityA = spring.CellA.Position - spring.CellA.OldPosition;
                Vector2 velocityB = spring.CellB.Position - spring.CellB.OldPosition;
                Vector2 relativeVelocity = velocityA - velocityB;
                float speedAlongAxis = relativeVelocity.Dot(direction);
                Vector2 dampingForce = direction * speedAlongAxis * effectiveDamping;

                Vector2 totalForce = force + dampingForce;

                // Note: Use atomic or lock-free force application for thread safety
                cellA.ApplyForce(-totalForce / 2f);
                cellB.ApplyForce(totalForce / 2f);
            }
        });
    }

    public void ApplyCollisionForces(Creature creature)
    {
        for (int i = 0; i < creature.Cells.Count; i++)
        {
            var cellA = creature.Cells[i];

            if (!cellA.IsSurfaceCell) continue;

            var nearbyCells = creature.CollisionGrid.GetNearbyCells(cellA);

            for (int j = 0; j < nearbyCells.Count; j++)
            {
                var cellB = nearbyCells[j];

                // *** NULL CHECK GOES HERE ***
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

                    float effectiveRepulsion = creature.RepulsionStrength * 40.0f;
                    Vector2 force = direction * overlap * effectiveRepulsion;

                    if (force.LengthSquared() > MAX_INTERNAL_REPULSION_FORCE * MAX_INTERNAL_REPULSION_FORCE)
                    {
                        force = force.Normalized() * MAX_INTERNAL_REPULSION_FORCE;
                    }

                    cellA.ApplyForce(force / 2f);
                    cellB.ApplyForce(-force / 2f);

                    // Heat Transfer
                    Creature creatureA = cellA.ParentCreature;
                    Creature creatureB = cellB.ParentCreature;

                    if (creatureA != null && creatureB != null && creatureA != creatureB)
                    {
                        var propsA = cellA.Properties;
                        var propsB = cellB.Properties;

                        float tDiff = cellA.Temperature - cellB.Temperature;
                        float hResA = 1f / propsA.HeatConductivity;
                        float hResB = 1f / propsB.HeatConductivity;

                        if (hResA + hResB > 0)
                        {
                            float baseHeatCurrent = tDiff / (hResA + hResB);
                            float modAonB = EffectResolver.GetTeamInteractionModifier(creatureA, creatureB);
                            float modBonA = EffectResolver.GetTeamInteractionModifier(creatureB, creatureA);
                            float finalMultiplier = (modAonB + modBonA) / 2.0f;

                            float finalHeatCurrent = baseHeatCurrent * finalMultiplier;

                            cellA.Temperature -= (finalHeatCurrent / propsA.HeatCapacity) * creature.SubDelta;
                            cellB.Temperature += (finalHeatCurrent / propsB.HeatCapacity) * creature.SubDelta;
                        }
                    }
                }
            }
        }
    }
}