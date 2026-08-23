using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.Creatures;

public class CreatureSystemsManager
{
    public (Vector2, Vector2)? LastLightningBolt { get; private set; }

    public void UpdateFrameSystems(CellDataStore cells, SpringDataStore springs, float ambientTemperature, float delta)
    {
        int cellCount = cells.Count;
        int springCount = springs.Count;

        // Step 1: Spring Maturity Ramp-Up
        for (int i = 0; i < springCount; i++)
        {
            if (springs.Maturity[i] < 1.0f)
            {
                springs.Maturity[i] = Mathf.Min(1.0f, springs.Maturity[i] + 3.5f * delta);
            }
        }

        if (cellCount == 0) return;

        for (int i = 0; i < cellCount; i++)
        {
            cells.HealthDelta[i] = 0f;
            cells.TemperatureDelta[i] = 0f;
            cells.VoltageDelta[i] = 0f;
        }

        LastLightningBolt = null;

        // Step 2: Spring-Based Transfers (Biomass, Heat, Voltage) - WITH EARLY OUTS
        for (int i = 0; i < springCount; i++)
        {
            int a = springs.CellAIndex[i];
            int b = springs.CellBIndex[i];

            // Biomass Transfer (Only transfer if BOTH cells are alive!)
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

            // Heat Transfer (Only execute if temperature difference exists!)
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

            // Voltage Transfer (Only execute if voltage difference exists!)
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

        // Step 3: Local Ticks
        for (int i = 0; i < cellCount; i++)
        {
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
                    CellTypeProperties props = CellProperties.Properties[cells.Type[i]];
                    cells.HealthDelta[i] += (props.BiomassRegenRate / cells.MaxBiomassStorage[i]) * delta;
                }

                if (cells.Temperature[i] > 100.0f)
                {
                    float overHeat = cells.Temperature[i] - 100.0f;
                    float burnDamage = (overHeat * 0.8f) * delta;
                    cells.HealthDelta[i] -= burnDamage / cells.MaxBiomassStorage[i];
                    cells.DamageCooldownTimer[i] = 2.0f;
                }
            }

            // Environmental Heat Exchange (Only if cell temp differs from ambient!)
            float tempDifference = ambientTemperature - cells.Temperature[i];
            if (Mathf.Abs(tempDifference) > 0.001f)
            {
                CellTypeProperties props = CellProperties.Properties[cells.Type[i]];
                float heatTransfer = tempDifference * props.EnvironmentalCooling * delta;
                cells.TemperatureDelta[i] += heatTransfer / cells.HeatCapacity[i];
            }

            // Bleeder Resistance
            if (cells.Voltage[i] != 0f)
            {
                CellTypeProperties props = CellProperties.Properties[cells.Type[i]];
                if (props.BleederResistance > 0f)
                {
                    cells.VoltageDelta[i] -= (cells.Voltage[i] / (props.BleederResistance * props.ElectricalCapacitance)) * delta;
                }
            }

            // Commit Final Values
            cells.Health[i] = Mathf.Clamp(cells.Health[i] + cells.HealthDelta[i], 0.0f, 1.0f);
            cells.Temperature[i] += cells.TemperatureDelta[i];
            cells.Voltage[i] += cells.VoltageDelta[i];
        }
    }
}