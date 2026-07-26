using Godot;
using System.Collections.Generic;

namespace SpaceSurvival.Physics;

public class CreatureSystemsManager
{
    public (Vector2, Vector2)? LastLightningBolt { get; private set; }

    /// <summary>
    /// Runs ONCE per frame for slow-moving logic (Health regen, Heat exchange, Environmental cooling).
    /// </summary>
    public void UpdateFrameSystems(Creature creature, float ambientTemperature, bool voltageSupplyIsOn, float delta)
    {
        var potentialDeltas = new Dictionary<PhysicsCell, (float health, float temp)>();
        foreach (var cell in creature.Cells) { potentialDeltas[cell] = (0, 0); }

        // --- Pass 1: Calculate SLOW transfers (Health, Temp) ---
        foreach (var spring in creature.Springs)
        {
            var cellA = spring.CellA;
            var cellB = spring.CellB;
            var propsA = cellA.Properties;
            var propsB = cellB.Properties;

            // Health / Biomass Transfer (Slow)
            float hDiff = cellA.Health - cellB.Health;
            float bResA = 1f / propsA.BiomassConductivity; 
            float bResB = 1f / propsB.BiomassConductivity;
            if (bResA + bResB > 0) 
            {
                float bCurrent = hDiff / (bResA + bResB);
                potentialDeltas[cellA] = (potentialDeltas[cellA].health - (bCurrent / propsA.MaxBiomassStorage) * delta, potentialDeltas[cellA].temp);
                potentialDeltas[cellB] = (potentialDeltas[cellB].health + (bCurrent / propsB.MaxBiomassStorage) * delta, potentialDeltas[cellB].temp);
            }

            // Temperature / Heat Transfer (Slow)
            float tDiff = cellA.Temperature - cellB.Temperature;
            float hResA = 1f / propsA.HeatConductivity; 
            float hResB = 1f / propsB.HeatConductivity;
            if (hResA + hResB > 0) 
            {
                float hCurrent = tDiff / (hResA + hResB);
                potentialDeltas[cellA] = (potentialDeltas[cellA].health, potentialDeltas[cellA].temp - (hCurrent / propsA.HeatCapacity) * delta);
                potentialDeltas[cellB] = (potentialDeltas[cellB].health, potentialDeltas[cellB].temp + (hCurrent / propsB.HeatCapacity) * delta);
            }
        }

        // --- Pass 2: Apply SLOW per-cell effects (Regen & Ambient Cooling) ---
        foreach (var cell in creature.Cells)
        {
            var props = cell.Properties;
            var (h, t) = potentialDeltas[cell];

            if (cell.Health < 1.0f) 
            { 
                h += (props.BiomassRegenRate / props.MaxBiomassStorage) * delta; 
            }

            // Environmental Heat Exchange against local ambient temperature
            float tempDifference = ambientTemperature - cell.Temperature;
            float heatTransfer = tempDifference * props.EnvironmentalCooling * delta;
            t += heatTransfer / props.HeatCapacity;

            potentialDeltas[cell] = (h, t);
        }

        // --- Pass 3: Apply the final SLOW deltas ---
        foreach (var cell in creature.Cells)
        {
            var (h, t) = potentialDeltas[cell];
            cell.Health = Mathf.Clamp(cell.Health + h, 0.0f, 1.0f);
            cell.Temperature += t;
        }
    }

    /// <summary>
    /// Runs on EVERY SUBSTEP for fast, physics-dependent logic (Voltage, Bleeder Resistance).
    /// </summary>
    public void UpdateSubstepSystems(Creature creature, bool voltageSupplyIsOn, float subDelta)
    {
        var voltageDeltas = new Dictionary<PhysicsCell, float>();
        foreach (var cell in creature.Cells) { voltageDeltas[cell] = 0; }

        LastLightningBolt = null;

        // --- Pass 1: Calculate FAST transfers (Voltage) ---
        foreach (var spring in creature.Springs)
        {
            var cellA = spring.CellA;
            var cellB = spring.CellB;
            var propsA = cellA.Properties;
            var propsB = cellB.Properties;

            float vDiff = cellA.Voltage - cellB.Voltage;
            float eResA = propsA.InternalResistance; 
            float eResB = propsB.InternalResistance;
            if (eResA + eResB > 0) 
            {
                float eCurrent = vDiff / (eResA + eResB);
                voltageDeltas[cellA] -= (eCurrent / propsA.ElectricalCapacitance) * subDelta;
                voltageDeltas[cellB] += (eCurrent / propsB.ElectricalCapacitance) * subDelta;
            }
        }

        // --- Pass 2: Apply FAST per-cell effects (Bleed) ---
        foreach (var cell in creature.Cells)
        {
            var props = cell.Properties;
            if (cell.Voltage != 0 && props.BleederResistance > 0) 
            {
                voltageDeltas[cell] -= (cell.Voltage / (props.BleederResistance * props.ElectricalCapacitance)) * subDelta;
            }
        }

        // --- Pass 3: Apply the final FAST deltas ---
        foreach (var cell in creature.Cells)
        {
            cell.Voltage += voltageDeltas[cell];
        }
    }
}