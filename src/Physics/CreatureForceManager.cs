using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Physics;

public class CreatureForceManager
{
    // --- CONSOLIDATED CONSTANTS ---
    private const float UNBEND_STIFFNESS_SCALE_FACTOR = 20.0f;
    private const float MAX_WALL_REPULSION_FORCE = 2000f;
    private const float MAX_INTERNAL_REPULSION_FORCE = 500f;
    private const float MAX_RADIAL_SPRING_FORCE = 1000f;
    private const float MAX_ANGULAR_SPRING_ARM_FORCE = 500f; 
    private const float MIN_STIFFNESS_MODIFIER = 0.1f;
    private const float MAX_STIFFNESS_MODIFIER = 20.0f;
    private const float PLAYER_THERMAL_PENALTY_REDUCTION = 0.25f;

    /// <summary>
    /// Applies SDF wall collisions and hydrodynamic drag to all cells in the creature.
    /// Operates in Ship Local Space coordinates.
    /// </summary>
    public void ApplyEnvironmentalForces(Creature creature, ShipSDFData sdf, float tileSize)
    {
        foreach (var cell in creature.Cells)
        {
            // Convert cell local position (pixels) to grid coordinate (tiles)
            int gx = Mathf.FloorToInt(cell.Position.X / tileSize);
            int gy = Mathf.FloorToInt(cell.Position.Y / tileSize);

            float distanceInTiles = sdf.GetDistance(gx, gy);
            float distanceInPixels = distanceInTiles * tileSize;

            // --- 1. SDF-BASED WALL COLLISION ---
            if (distanceInPixels < cell.Radius)
            {
                Vector2 normal = sdf.GetGradient(gx, gy);

                if (normal.LengthSquared() > 0.001f)
                {
                    Vector2 velocity = cell.Position - cell.OldPosition;
                    float overlap = cell.Radius - distanceInPixels;

                    // A. Spring Repulsion Force
                    Vector2 repulsionForce = normal * overlap * creature.WallRepulsionStrength;
                    if (repulsionForce.LengthSquared() > MAX_WALL_REPULSION_FORCE * MAX_WALL_REPULSION_FORCE)
                    {
                        repulsionForce = repulsionForce.Normalized() * MAX_WALL_REPULSION_FORCE;
                    }

                    // B. Damping Force (Shock Absorber)
                    Vector2 dampingForce = Vector2.Zero;
                    float velocityAlongNormal = velocity.Dot(normal);
                    if (velocityAlongNormal < 0)
                    {
                        dampingForce = -normal * velocityAlongNormal * creature.WallDamping;
                    }

                    // C. Friction Force (Surface Sliding Resistance)
                    Vector2 frictionForce = Vector2.Zero;
                    Vector2 tangentialVelocity = velocity - (normal * velocityAlongNormal);

                    if (tangentialVelocity.LengthSquared() > 0)
                    {
                        float frictionMagnitude = repulsionForce.Length() * cell.Properties.Friction;
                        
                        // Prevent friction from pulling cell backwards
                        float maxFrictionForce = tangentialVelocity.Length() * cell.Mass / creature.SubDelta;
                        frictionMagnitude = Mathf.Min(frictionMagnitude, maxFrictionForce);

                        frictionForce = -tangentialVelocity.Normalized() * frictionMagnitude;
                    }

                    // D. Apply Combined Force
                    cell.ApplyForce(repulsionForce + dampingForce + frictionForce);
                }
            }

            // --- 2. DRAG ---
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

        foreach (var spring in creature.Springs)
        {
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
                Vector2 force = direction * displacement * effectiveStiffness;

                Vector2 velocityA = spring.CellA.Position - spring.CellA.OldPosition;
                Vector2 velocityB = spring.CellB.Position - spring.CellB.OldPosition;
                Vector2 relativeVelocity = velocityA - velocityB;
                float speedAlongAxis = relativeVelocity.Dot(direction);
                Vector2 dampingForce = direction * speedAlongAxis * effectiveDamping;

                Vector2 totalForce = force + dampingForce;

                // Circuit breaker
                if (totalForce.LengthSquared() > MAX_RADIAL_SPRING_FORCE * MAX_RADIAL_SPRING_FORCE)
                {
                    totalForce = totalForce.Normalized() * MAX_RADIAL_SPRING_FORCE;
                    creature.RadialSpringsToBreak.Add(spring);
                }

                spring.CellA.ApplyForce(-totalForce / 2f);
                spring.CellB.ApplyForce(totalForce / 2f);
            }
        }
    }

    public void ApplyAngularSpringForces(Creature creature)
    {
        const float ANGLE_TOLERANCE = 0.0001f;
        const float baselineTemperature = 20.0f;
        const float stiffnessTempFactor = 0.2f;

        foreach (var spring in creature.AngularSprings)
        {
            Vector2 vBA_world = spring.CellA.Position - spring.CellB.Position;
            Vector2 vBC_world = spring.CellC.Position - spring.CellB.Position;

            float currentAngle = Mathf.Atan2(vBA_world.Cross(vBC_world), vBA_world.Dot(vBC_world));
            float angularDisplacement = currentAngle - spring.RestingAngle;

            if (angularDisplacement > Mathf.Pi) angularDisplacement -= Mathf.Pi * 2;
            if (angularDisplacement < -Mathf.Pi) angularDisplacement += Mathf.Pi * 2;

            if (Mathf.Abs(angularDisplacement) < ANGLE_TOLERANCE)
            {
                continue;
            }

            float avgTemp = (spring.CellA.Temperature + spring.CellB.Temperature + spring.CellC.Temperature) / 3.0f;
            float tempDiff = avgTemp - baselineTemperature;

            if (tempDiff < 0 && creature.Team == Team.Player)
            {
                tempDiff *= PLAYER_THERMAL_PENALTY_REDUCTION;
            }

            float stiffnessModifier = 1.0f - (tempDiff * stiffnessTempFactor);
            stiffnessModifier = Mathf.Clamp(stiffnessModifier, MIN_STIFFNESS_MODIFIER, MAX_STIFFNESS_MODIFIER);

            float scaledStiffness = spring.BaseStiffness * UNBEND_STIFFNESS_SCALE_FACTOR * stiffnessModifier;
            float effectiveAngularDamping = creature.AngularSpringDamping * stiffnessModifier;

            Vector2 ideal_vBA = vBA_world.Rotated(-angularDisplacement);
            Vector2 ideal_vBC = vBC_world.Rotated(angularDisplacement);

            Vector2 displacementVectorA = ideal_vBA - vBA_world;
            Vector2 displacementVectorC = ideal_vBC - vBC_world;

            Vector2 correctiveForceA = -scaledStiffness * displacementVectorA / 2.0f;
            Vector2 correctiveForceC = -scaledStiffness * displacementVectorC / 2.0f;

            Vector2 velA = spring.CellA.Position - spring.CellA.OldPosition;
            Vector2 velB = spring.CellB.Position - spring.CellB.OldPosition;
            Vector2 velC = spring.CellC.Position - spring.CellC.OldPosition;
            Vector2 relVelA = velA - velB;
            Vector2 relVelC = velC - velB;

            Vector2 forceDirA = correctiveForceA.Normalized();
            Vector2 forceDirC = correctiveForceC.Normalized();

            float speedAlongAxisA = relVelA.Dot(forceDirA);
            float speedAlongAxisC = relVelC.Dot(forceDirC);

            Vector2 dampingForceA = -forceDirA * speedAlongAxisA * effectiveAngularDamping;
            Vector2 dampingForceC = -forceDirC * speedAlongAxisC * effectiveAngularDamping;

            Vector2 totalForceA = correctiveForceA + dampingForceA;
            Vector2 totalForceC = correctiveForceC + dampingForceC;

            bool shouldBreak = false;
            if (totalForceA.LengthSquared() > MAX_ANGULAR_SPRING_ARM_FORCE * MAX_ANGULAR_SPRING_ARM_FORCE)
            {
                totalForceA = totalForceA.Normalized() * MAX_ANGULAR_SPRING_ARM_FORCE;
                shouldBreak = true;
            }
            if (totalForceC.LengthSquared() > MAX_ANGULAR_SPRING_ARM_FORCE * MAX_ANGULAR_SPRING_ARM_FORCE)
            {
                totalForceC = totalForceC.Normalized() * MAX_ANGULAR_SPRING_ARM_FORCE;
                shouldBreak = true;
            }

            if (shouldBreak && !creature.AngularSpringsToBreak.Contains(spring))
            {
                creature.AngularSpringsToBreak.Add(spring);
            }

            spring.CellA.ApplyForce(totalForceA);
            spring.CellC.ApplyForce(totalForceC);
            spring.CellB.ApplyForce(-(totalForceA + totalForceC));
        }
    }

    public void ApplyCollisionForces(Creature creature)
    {
        foreach (var cellA in creature.Cells)
        {
            var nearbyCells = creature.CollisionGrid.GetNearbyCellsEnumerable(cellA);
            foreach (var cellB in nearbyCells)
            {
                if (cellA.ID >= cellB.ID) continue;
                if (creature.AreCellsConnected(cellA.ID, cellB.ID)) continue;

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
                    Vector2 force = direction * overlap * creature.RepulsionStrength;

                    if (force.LengthSquared() > MAX_INTERNAL_REPULSION_FORCE * MAX_INTERNAL_REPULSION_FORCE)
                    {
                        force = force.Normalized() * MAX_INTERNAL_REPULSION_FORCE;
                    }

                    cellA.ApplyForce(force / 2);
                    cellB.ApplyForce(-force / 2);

                    // Team-Based Heat Transfer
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

                            float deltaTempA = -(finalHeatCurrent / propsA.HeatCapacity) * creature.SubDelta;
                            float deltaTempB = (finalHeatCurrent / propsB.HeatCapacity) * creature.SubDelta;

                            cellA.Temperature += deltaTempA;
                            cellB.Temperature += deltaTempB;
                        }
                    }
                }
            }
        }
    }
}