using Godot;

namespace SpaceSurvival.Creatures;

public class CreatureSystemsManager
{
    public (Vector2, Vector2)? LastLightningBolt { get; private set; }

    public void UpdateFrameSystems(Creature creature, float ambientTemperature, bool voltageSupplyIsOn, float delta)
    {
        // Decay and despawn passive severed cells (~3 seconds to fade out)
        var severedList = creature.SeveredCells;
        for (int i = severedList.Count - 1; i >= 0; i--)
        {
            var severedCell = severedList[i];
            severedCell.Health = Mathf.Max(0f, severedCell.Health - 0.35f * delta);

            if (severedCell.Health <= 0f)
            {
                severedList.RemoveAt(i);
            }
        }
        
        var cells = creature.Cells;
        var springs = creature.Springs;
        
        // Ramp up newly regrown spring maturity over ~0.3 seconds
        for (int i = 0; i < springs.Count; i++)
        {
            var sp = springs[i];
            if (sp.Maturity < 1.0f)
            {
                sp.Maturity = Mathf.Min(1.0f, sp.Maturity + 3.5f * delta);
            }
        }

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
            
            // Severed cells wither and rapidly lose health
            if (cell.IsSevered)
            {
                cell.HealthDelta -= 0.35f * delta; // Withers and dies in ~2.8 seconds
            }
            // Thermal Overheat & Burn Damage
            else
            {
                float burnThreshold = 100.0f;
                if (cell.Temperature > burnThreshold)
                {
                    float overHeat = cell.Temperature - burnThreshold;
                    float burnDamage = (overHeat * 0.8f) * delta;
                    cell.HealthDelta -= burnDamage / props.MaxBiomassStorage;
                    
                    cell.DamageCooldownTimer = 2.0f;
                    creature.CombatRegrowthTimer = 0f; // Reset 25s blueprint regrowth timer on damage
                }

                if (cell.DamageCooldownTimer > 0f)
                {
                    cell.DamageCooldownTimer -= delta;
                }
                else if (cell.Health < 1.0f) 
                { 
                    cell.HealthDelta += (props.BiomassRegenRate / props.MaxBiomassStorage) * delta; 
                }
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