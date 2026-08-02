using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.Creatures;

public class CreatureSystemsManager
{
    public (Vector2, Vector2)? LastLightningBolt { get; private set; }

    /// <summary>
    /// Global system simulation pass operating directly on contiguous SoA buffers.
    /// </summary>
    public void UpdateFrameSystems(CellDataStore cells, SpringDataStore springs, float ambientTemperature, float delta)
    {
        int cellCount = cells.Count;
        int springCount = springs.Count;

        // Step 1: Spring Maturity Ramp-Up & Delta Reset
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

        // Step 2: Spring-Based Transfers (Biomass, Heat, Voltage)
        for (int i = 0; i < springCount; i++)
        {
            int a = springs.CellAIndex[i];
            int b = springs.CellBIndex[i];

            CellTypeProperties propsA = CellProperties.Properties[cells.Type[a]];
            CellTypeProperties propsB = CellProperties.Properties[cells.Type[b]];

            // Biomass Transfer
            float hDiff = cells.Health[a] - cells.Health[b];
            float bResA = 1f / propsA.BiomassConductivity;
            float bResB = 1f / propsB.BiomassConductivity;
            if (bResA + bResB > 0)
            {
                float bCurrent = hDiff / (bResA + bResB);
                cells.HealthDelta[a] -= (bCurrent / propsA.MaxBiomassStorage) * delta;
                cells.HealthDelta[b] += (bCurrent / propsB.MaxBiomassStorage) * delta;
            }

            // Heat Transfer
            float tDiff = cells.Temperature[a] - cells.Temperature[b];
            float hResA = 1f / propsA.HeatConductivity;
            float hResB = 1f / propsB.HeatConductivity;
            if (hResA + hResB > 0)
            {
                float hCurrent = tDiff / (hResA + hResB);
                cells.TemperatureDelta[a] -= (hCurrent / propsA.HeatCapacity) * delta;
                cells.TemperatureDelta[b] += (hCurrent / propsB.HeatCapacity) * delta;
            }

            // Voltage Transfer
            float vDiff = cells.Voltage[a] - cells.Voltage[b];
            float eResA = propsA.InternalResistance;
            float eResB = propsB.InternalResistance;
            if (eResA + eResB > 0)
            {
                float eCurrent = vDiff / (eResA + eResB);
                cells.VoltageDelta[a] -= (eCurrent / propsA.ElectricalCapacitance) * delta;
                cells.VoltageDelta[b] += (eCurrent / propsB.ElectricalCapacitance) * delta;
            }
        }

        // Step 3: Local Ticks, Thermal Overheat & Environmental Cooling
        for (int i = 0; i < cellCount; i++)
        {
            CellTypeProperties props = CellProperties.Properties[cells.Type[i]];

            // Severed cells wither and rapidly lose health
            if (cells.IsSevered[i])
            {
                cells.HealthDelta[i] -= 0.35f * delta; // Withers in ~2.8s
            }
            else
            {
                if (cells.DamageCooldownTimer[i] > 0f)
                {
                    cells.DamageCooldownTimer[i] -= delta;
                }
                else if (cells.Health[i] < 1.0f)
                {
                    cells.HealthDelta[i] += (props.BiomassRegenRate / props.MaxBiomassStorage) * delta;
                }

                // Thermal Overheat & Burn Damage
                float burnThreshold = 100.0f;
                if (cells.Temperature[i] > burnThreshold)
                {
                    float overHeat = cells.Temperature[i] - burnThreshold;
                    float burnDamage = (overHeat * 0.8f) * delta;
                    cells.HealthDelta[i] -= burnDamage / props.MaxBiomassStorage;
                    cells.DamageCooldownTimer[i] = 2.0f;
                }
            }

            // Environmental Heat Exchange
            float tempDifference = ambientTemperature - cells.Temperature[i];
            float heatTransfer = tempDifference * props.EnvironmentalCooling * delta;
            cells.TemperatureDelta[i] += heatTransfer / props.HeatCapacity;

            // Bleeder Resistance
            if (cells.Voltage[i] != 0f && props.BleederResistance > 0f)
            {
                cells.VoltageDelta[i] -= (cells.Voltage[i] / (props.BleederResistance * props.ElectricalCapacitance)) * delta;
            }

            // Commit Final Values
            cells.Health[i] = Mathf.Clamp(cells.Health[i] + cells.HealthDelta[i], 0.0f, 1.0f);
            cells.Temperature[i] += cells.TemperatureDelta[i];
            cells.Voltage[i] += cells.VoltageDelta[i];
        }
    }
}