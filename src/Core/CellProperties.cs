using Godot;
using System.Collections.Generic;

namespace SpaceSurvival.Core;

public class CellTypeProperties
{
    // Mechanical Properties
    public float Mass { get; set; }
    public float Radius { get; set; }
    public float Stiffness { get; set; }
    public float Unbend { get; set; }
    public Color DrawColor { get; set; }
    public float Friction { get; set; }
    public int Max_connections { get; set; }
    public int Range { get; set; }
    public float SwimSpeed { get; set; }
    public float TurnSpeed { get; set; }
    public float DragParallel { get; set; }
    public float DragPerpendicular { get; set; }
    
    // Internal Characteristics
    public float BiomassCost { get; set; } = 10f;
    public float MaxBiomassStorage { get; set; } = 100f;
    public float BiomassRegenRate { get; set; } = 0.1f;
    public float BiomassConductivity { get; set; } = 1.0f;

    // Heat System
    public float HeatConductivity { get; set; } = 1.0f;
    public float HeatCapacity { get; set; } = 1.0f;
    public float HeatGeneration { get; set; } = 0.0f;
    public float EnvironmentalCooling { get; set; } = 0.1f;

    // Electrical System
    public float InternalResistance { get; set; } = 0.1f;    // Low resistance = fast conduction
    public float ElectricalCapacitance { get; set; } = 1.0f;   // Standardized near 1.0
    public float BleederResistance { get; set; } = 0.8f;      // Bleed time constant ~0.8s
    public float VoltageGenerationRate { get; set; } = 0.0f; // Active generation per second
    public float MaxVoltage { get; set; } = 100.0f;           // Max storage cap

    public float Stickiness { get; set; } = 0.0f;
    public float LightRadius { get; set; } = 0.0f;
    
    public ShaderMaterial VoltageGlowMaterial { get; set; }
}

public static class CellProperties
{
    public static Texture2D WhitePixelTexture { get; private set; }
    
    static CellProperties()
    {
        var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
        image.SetPixel(0, 0, Colors.White);
        WhitePixelTexture = ImageTexture.CreateFromImage(image);

        var voltageShader = GD.Load<Shader>("res://assets/shaders/voltage_glow.gdshader");
        
        foreach (var props in Properties.Values)
        {
            var material = new ShaderMaterial();
            material.Shader = voltageShader;
            props.VoltageGlowMaterial = material;
        }
    }

    public static readonly Dictionary<CellType, CellTypeProperties> Properties = new Dictionary<CellType, CellTypeProperties>
    {
        {
            CellType.Basic, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(0.68f, 0.72f, 0.78f),
                SwimSpeed = 2000.0f, TurnSpeed = 50.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 7500f, Max_connections = 6, Range = 1,
                BiomassCost = 10f, MaxBiomassStorage = 100f, BiomassRegenRate = 10.0f,
                BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 100f, EnvironmentalCooling = 10.0f,
                InternalResistance = 0.1f, ElectricalCapacitance = 1.0f, BleederResistance = 0.8f, // Rapid transfer, fast bleed
            }
        },
        {
            CellType.Heart, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(1.0f, 0.4f, 0.4f),
                SwimSpeed = 1500.0f, TurnSpeed = 25.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 7500f, Max_connections = 6, Range = 1,
                BiomassCost = 25f, MaxBiomassStorage = 200f, BiomassRegenRate = 20.0f,
                BiomassConductivity = 1.0f, HeatConductivity = 0.8f, HeatCapacity = 200f, EnvironmentalCooling = 10.0f,
                InternalResistance = 0.12f, ElectricalCapacitance = 1.5f, BleederResistance = 1.0f,
            }
        },
        {
            CellType.AbilityTrigger, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(0.65f, 0.35f, 0.95f),
                SwimSpeed = 1500.0f, TurnSpeed = 2.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 7500f, Max_connections = 6, Range = 1,
                BiomassCost = 20f, MaxBiomassStorage = 100f, BiomassRegenRate = 10.0f,
                BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 150f, EnvironmentalCooling = 10.0f,
                InternalResistance = 0.02f, ElectricalCapacitance = 2.0f, BleederResistance = 0.5f, // Superconductor source
                VoltageGenerationRate = 100.0f, MaxVoltage = 100.0f
            }
        },
        {
            CellType.Seeker, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(0.2f, 0.9f, 0.6f),
                SwimSpeed = 0f, TurnSpeed = 100.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 7500f, Max_connections = 6, Range = 1,
                BiomassCost = 30f, MaxBiomassStorage = 100f, BiomassRegenRate = 10.0f,
                BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 100f,
                InternalResistance = 0.15f, ElectricalCapacitance = 1.0f, BleederResistance = 1.0f,
            }
        },
        {
            CellType.HeatPump, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(0.95f, 0.55f, 0.15f),
                SwimSpeed = 1500.0f, TurnSpeed = 2.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 7500f, Max_connections = 6, Range = 1,
                BiomassCost = 40f, MaxBiomassStorage = 100f, BiomassRegenRate = 10.0f,
                HeatCapacity = 200f, HeatConductivity = 1.0f, HeatGeneration = 50f, EnvironmentalCooling = 100.0f,
                InternalResistance = 0.06f, ElectricalCapacitance = 1.0f, BleederResistance = 0.6f,
            }
        },
        {
            CellType.Lightning, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(0.8f, 0.8f, 0.1f),
                SwimSpeed = 1500f, TurnSpeed = 0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Unbend = 7500f, Max_connections = 6, Range = 1,
                BiomassCost = 50f, MaxBiomassStorage = 100f, BiomassRegenRate = 10.0f,
                HeatCapacity = 100f, HeatConductivity = 1.0f,
                InternalResistance = 0.01f, ElectricalCapacitance = 5.0f, BleederResistance = 3.0f, // Capacitor cell
            }
        },
        {
            CellType.Jet, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 10000f,
                DrawColor = new Color(1.0f, 0.8f, 0.3f), 
                SwimSpeed = 3000.0f, TurnSpeed = 3.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 7500.0f, Max_connections = 6, Range = 1,
                BiomassCost = 20f, MaxBiomassStorage = 150f, BiomassRegenRate = 10.0f,
                BiomassConductivity = 1.0f, HeatConductivity = 5.0f, HeatCapacity = 120f,
                InternalResistance = 0.08f, ElectricalCapacitance = 1.0f, BleederResistance = 0.8f,
            }
        },
        {
            CellType.Spike, new CellTypeProperties {
                Mass = 1.0f, Radius = 2.0f, Stiffness = 15000.0f,
                DrawColor = new Color(0.95f, 0.95f, 0.95f), 
                SwimSpeed = 1500.0f, TurnSpeed = 50.0f, DragParallel = 1.0f, DragPerpendicular = 15f,
                Friction = 0.5f, Unbend = 10000.0f, Max_connections = 6, Range = 1,
                BiomassCost = 15f, MaxBiomassStorage = 100f, BiomassRegenRate = 10.0f,
                BiomassConductivity = 0.5f, HeatConductivity = 2.0f, HeatCapacity = 80f,
                InternalResistance = 0.30f, ElectricalCapacitance = 0.5f, BleederResistance = 0.5f, // Poor conductor
            }
        }
    };
}