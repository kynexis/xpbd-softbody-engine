using Godot;

namespace SpaceSurvival.Physics;

public class CreatureSystemsManager
{
    public (Vector2, Vector2)? LastLightningBolt { get; private set; }

    public void UpdateFrameSystems(Creature creature, float ambientTemperature, bool voltageSupplyIsOn, float delta)
    {
        var cells = creature.Cells;
        var springs = creature.Springs;

        if (cells.Count == 0) return;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            cell.HealthDelta = 0f;
            cell.TemperatureDelta = 0f;
            cell.VoltageDelta = 0f;
        }

        LastLightningBolt = null;

        // Pass 1: Spring-Based Transfers
        for (int i = 0; i < springs.Count; i++)
        {
            var spring = springs[i];
            var cellA = spring.CellA;
            var cellB = spring.CellB;
            var propsA = cellA.Properties;
            var propsB = cellB.Properties;

            // Biomass Transfer
            float hDiff = cellA.Health - cellB.Health;
            float bResA = 1f / propsA.BiomassConductivity; 
            float bResB = 1f / propsB.BiomassConductivity;
            if (bResA + bResB > 0) 
            {
                float bCurrent = hDiff / (bResA + bResB);
                cellA.HealthDelta -= (bCurrent / propsA.MaxBiomassStorage) * delta;
                cellB.HealthDelta += (bCurrent / propsB.MaxBiomassStorage) * delta;
            }

            // Heat Transfer
            float tDiff = cellA.Temperature - cellB.Temperature;
            float hResA = 1f / propsA.HeatConductivity; 
            float hResB = 1f / propsB.HeatConductivity;
            if (hResA + hResB > 0) 
            {
                float hCurrent = tDiff / (hResA + hResB);
                cellA.TemperatureDelta -= (hCurrent / propsA.HeatCapacity) * delta;
                cellB.TemperatureDelta += (hCurrent / propsB.HeatCapacity) * delta;
            }

            // Voltage Transfer
            float vDiff = cellA.Voltage - cellB.Voltage;
            float eResA = propsA.InternalResistance; 
            float eResB = propsB.InternalResistance;
            if (eResA + eResB > 0) 
            {
                float eCurrent = vDiff / (eResA + eResB);
                cellA.VoltageDelta -= (eCurrent / propsA.ElectricalCapacitance) * delta;
                cellB.VoltageDelta += (eCurrent / propsB.ElectricalCapacitance) * delta;
            }
        }

        // Pass 2: Per-Cell Effects & Regrowth Delay
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var props = cell.Properties;

            // Decay damage cooldown timer
            if (cell.DamageCooldownTimer > 0f)
            {
                cell.DamageCooldownTimer -= delta;
            }
            else if (cell.Health < 1.0f) 
            { 
                // Regrow health when not actively taking damage
                cell.HealthDelta += (props.BiomassRegenRate / props.MaxBiomassStorage) * delta; 
            }

            // Environmental Heat Exchange
            float tempDifference = ambientTemperature - cell.Temperature;
            float heatTransfer = tempDifference * props.EnvironmentalCooling * delta;
            cell.TemperatureDelta += heatTransfer / props.HeatCapacity;
            
            // --- Thermal Overheat & Burn Damage ---
            float burnThreshold = 100.0f; // Boiling/Burning temperature
            if (cell.Temperature > burnThreshold)
            {
                // The hotter the cell gets above 100°C, the faster it burns!
                float overHeat = cell.Temperature - burnThreshold;
                float burnDamage = (overHeat * 0.8f) * delta;
                cell.HealthDelta -= burnDamage / props.MaxBiomassStorage;
                
                // Prevent regrowth while burning
                cell.DamageCooldownTimer = 2.0f;
            }

            // Decay damage cooldown timer
            if (cell.DamageCooldownTimer > 0f)
            {
                cell.DamageCooldownTimer -= delta;
            }
            else if (cell.Health < 1.0f) 
            { 
                // Regrow health when cool and not taking damage
                cell.HealthDelta += (props.BiomassRegenRate / props.MaxBiomassStorage) * delta; 
            }

            // Bleeder Resistance
            if (cell.Voltage != 0 && props.BleederResistance > 0) 
            {
                cell.VoltageDelta -= (cell.Voltage / (props.BleederResistance * props.ElectricalCapacitance)) * delta;
            }

            // Pass 3: Commit Final Values
            cell.Health = Mathf.Clamp(cell.Health + cell.HealthDelta, 0.0f, 1.0f);
            cell.Temperature += cell.TemperatureDelta;
            cell.Voltage += cell.VoltageDelta;
        }
    }
}