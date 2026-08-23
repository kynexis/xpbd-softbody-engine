using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.Creatures;

public class CreatureSystemsManager
{
    public (Vector2, Vector2)? LastLightningBolt { get; private set; }

    public void UpdateFrameSystems(
        CellDataStore cells, 
        SpringDataStore springs, 
        SpatialGrid spatialGrid,
        float ambientTemperature, 
        float delta,
        IReadOnlyDictionary<int, Creature> creatureMap = null)
    {
        int cellCount = cells.Count;
        int springCount = springs.Count;

        // Step 1: Spring Maturity
        for (int i = 0; i < springCount; i++)
        {
            if (springs.Maturity[i] < 1.0f)
            {
                springs.Maturity[i] = Mathf.Min(1.0f, springs.Maturity[i] + 3.5f * delta);
            }
        }

        if (cellCount == 0) return;

        // Step 2: Reset Deltas for this frame
        for (int i = 0; i < cellCount; i++)
        {
            cells.HealthDelta[i] = 0f;
            cells.TemperatureDelta[i] = 0f;
            cells.VoltageDelta[i] = 0f;
        }

        LastLightningBolt = null;

        // Step 3: Conductive Network Transfers (Internal Conduction)
        for (int i = 0; i < springCount; i++)
        {
            int a = springs.CellAIndex[i];
            int b = springs.CellBIndex[i];

            // Internal Biomass
            if (cells.Health[a] > 0.001f && cells.Health[b] > 0.001f)
            {
                float hDiff = cells.Health[a] - cells.Health[b];
                if (Mathf.Abs(hDiff) > 0.001f)
                {
                    float bResA = 1f / cells.BiomassConductivity[a];
                    float bResB = 1f / cells.BiomassConductivity[b];
                    if (bResA + bResB > 0)
                    {
                        float bCurrent = hDiff / (bResA + bResB);
                        cells.HealthDelta[a] -= (bCurrent / cells.MaxBiomassStorage[a]) * delta;
                        cells.HealthDelta[b] += (bCurrent / cells.MaxBiomassStorage[b]) * delta;
                    }
                }
            }

            // Internal Heat Conduction
            float tDiff = cells.Temperature[a] - cells.Temperature[b];
            if (Mathf.Abs(tDiff) > 0.001f)
            {
                float hResA = 1f / cells.HeatConductivity[a];
                float hResB = 1f / cells.HeatConductivity[b];
                if (hResA + hResB > 0)
                {
                    float hCurrent = tDiff / (hResA + hResB);
                    cells.TemperatureDelta[a] -= (hCurrent / cells.HeatCapacity[a]) * delta;
                    cells.TemperatureDelta[b] += (hCurrent / cells.HeatCapacity[b]) * delta;
                }
            }

            // Internal Voltage Conduction
            float vDiff = cells.Voltage[a] - cells.Voltage[b];
            if (Mathf.Abs(vDiff) > 0.001f)
            {
                CellTypeProperties propsA = CellProperties.Properties[cells.Type[a]];
                CellTypeProperties propsB = CellProperties.Properties[cells.Type[b]];
                float eResA = propsA.InternalResistance;
                float eResB = propsB.InternalResistance;
                if (eResA + eResB > 0)
                {
                    float eCurrent = vDiff / (eResA + eResB);
                    cells.VoltageDelta[a] -= (eCurrent / propsA.ElectricalCapacitance) * delta;
                    cells.VoltageDelta[b] += (eCurrent / propsB.ElectricalCapacitance) * delta;
                }
            }
        }

        // Step 4: Radiated Thermal Field AoE
        // (Must run BEFORE committing deltas so target cells actually receive temperature!)
        ProcessRadiatedHeatAoE(cells, ambientTemperature, delta, creatureMap);

        // Step 5: Local Cell Ticks, Active Heat Generation & Overheating Damage
        for (int i = 0; i < cellCount; i++)
        {
            CellTypeProperties props = CellProperties.Properties[cells.Type[i]];

            // --- HeatPump Active Voltage Conversion ---
            if (cells.Type[i] == CellType.HeatPump && cells.Voltage[i] > 0.1f)
            {
                float maxDrainRate = 120.0f; 
                float voltageConsumed = Mathf.Min(cells.Voltage[i], maxDrainRate * delta);

                cells.VoltageDelta[i] -= voltageConsumed / props.ElectricalCapacitance;

                float generatedHeat = voltageConsumed * (props.HeatGeneration * 2.5f);
                cells.TemperatureDelta[i] += generatedHeat / props.HeatCapacity;
            }

            if (cells.IsSevered[i])
            {
                cells.HealthDelta[i] -= 0.35f * delta;
            }
            else
            {
                if (cells.DamageCooldownTimer[i] > 0f)
                {
                    cells.DamageCooldownTimer[i] -= delta;
                }
                else if (cells.Health[i] < 1.0f)
                {
                    cells.HealthDelta[i] += (props.BiomassRegenRate / cells.MaxBiomassStorage[i]) * delta;
                }
            }

            // Environmental Cooling
            float predictedTemp = cells.Temperature[i] + cells.TemperatureDelta[i];
            float tempDifference = ambientTemperature - predictedTemp;
            if (Mathf.Abs(tempDifference) > 0.001f)
            {
                float heatTransfer = tempDifference * props.EnvironmentalCooling * delta;
                cells.TemperatureDelta[i] += heatTransfer / cells.HeatCapacity[i];
            }

            // Overheating Damage (>55°C for normal cells, >250°C for HeatPumps)
            float finalNextTemp = cells.Temperature[i] + cells.TemperatureDelta[i];
            float maxSafeTemp = (cells.Type[i] == CellType.HeatPump) ? 250.0f : 55.0f;
            if (finalNextTemp > maxSafeTemp)
            {
                float overHeat = finalNextTemp - maxSafeTemp;
                float burnDamage = (overHeat * 1.5f) * delta;
                cells.HealthDelta[i] -= burnDamage / cells.MaxBiomassStorage[i];
                cells.DamageCooldownTimer[i] = 2.0f;
            }

            // Bleeder Discharge
            if (cells.Voltage[i] > 0f && props.BleederResistance > 0f)
            {
                cells.VoltageDelta[i] -= (cells.Voltage[i] / (props.BleederResistance * props.ElectricalCapacitance)) * delta;
            }

            // --- Step 6: COMMIT ALL DELTAS TO CELL STATE ---
            cells.Health[i] = Mathf.Clamp(cells.Health[i] + cells.HealthDelta[i], 0.0f, 1.0f);
            cells.Temperature[i] += cells.TemperatureDelta[i];
            cells.Voltage[i] = Mathf.Max(0f, cells.Voltage[i] + cells.VoltageDelta[i]);
        }
    }

    private void ProcessRadiatedHeatAoE(
        CellDataStore cells, 
        float ambientTemp, 
        float delta, 
        IReadOnlyDictionary<int, Creature> creatureMap)
    {
        int cellCount = cells.Count;

        for (int sourceIdx = 0; sourceIdx < cellCount; sourceIdx++)
        {
            if (cells.Type[sourceIdx] != CellType.HeatPump) continue;

            float excessTemp = cells.Temperature[sourceIdx] - ambientTemp;
            if (excessTemp < 5.0f) continue;

            Vector2 sourcePos = cells.Position[sourceIdx];
            int sourceParentId = cells.ParentCreatureId[sourceIdx];

            // Re-scaled radius range (20 to 80 world units)
            float heatRadius = Mathf.Clamp(20.0f + (excessTemp * 0.5f), 20.0f, 80.0f);
            float radiusSq = heatRadius * heatRadius;

            Creature sourceCreature = (creatureMap != null && creatureMap.TryGetValue(sourceParentId, out var sc)) ? sc : null;

            for (int targetIdx = 0; targetIdx < cellCount; targetIdx++)
            {
                int targetParentId = cells.ParentCreatureId[targetIdx];
                bool isSameCreature = (sourceParentId == targetParentId);

                Creature targetCreature = (creatureMap != null && creatureMap.TryGetValue(targetParentId, out var tc)) ? tc : null;

                float teamMod = (sourceCreature != null && targetCreature != null)
                    ? EffectResolver.GetTeamInteractionModifier(sourceCreature, targetCreature)
                    : EffectResolver.GetTeamInteractionModifier(Team.Player, Team.Enemy, isSameCreature);

                if (teamMod <= 0.001f) continue;

                Vector2 diff = cells.Position[targetIdx] - sourcePos;
                float distSq = diff.LengthSquared();

                if (distSq < radiusSq && distSq > 0.0001f)
                {
                    float dist = Mathf.Sqrt(distSq);
                    float falloff = 1.0f - (dist / heatRadius); // Linear falloff

                    float radiatedHeat = excessTemp * falloff * 50.0f * teamMod * delta;
                    cells.TemperatureDelta[targetIdx] += radiatedHeat / cells.HeatCapacity[targetIdx];
                }
            }
        }
    }
}