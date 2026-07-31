using Godot;
using System.Collections.Generic;

namespace SpaceSurvival.Core;

// A simple class to hold the physical properties of a cell.
public class CellTypeProperties
{
	// --- Mechanical Properties ---
	public float Mass { get; set; }
	public float Radius { get; set; }
	public float Stiffness { get; set; } // The stiffness of springs connected to this cell.
	public Color DrawColor { get; set; }
	public float Friction { get; set; }
	public float Unbend { get; set; }
	public int Max_connections { get; set; }
	public int Range { get; set; }
	public float SwimSpeed { get; set; }
	public float TurnSpeed { get; set; }
	public float DragParallel { get; set; } // Drag along the cell's forward direction
	public float DragPerpendicular { get; set; } // Drag against the cell's sideways direction
	
	// --- Internal Characteristics (Constants) ---

	// Biomass System
	public float BiomassCost { get; set; } = 10f;
	public float MaxBiomassStorage { get; set; } = 100f;
	public float BiomassRegenRate { get; set; } = 0.1f;
	public float BiomassConductivity { get; set; } = 1.0f;

	// Heat System
	public float HeatConductivity { get; set; } = 1.0f;
	public float HeatCapacity { get; set; } = 1.0f;
	public float HeatGeneration { get; set; } = 0.0f; // Rate of heat creation when powered
	public float EnvironmentalCooling { get; set; } = 0.1f; // Rate of cooling to ambient temp

	// Electrical System
	public float InternalResistance { get; set; } = 1.0f;
	public float ElectricalCapacitance { get; set; } = 1.0f;
	public float BleederResistance { get; set; } = 1000f;

	// Others
	public float Stickiness { get; set; } = 0.0f;
	public float LightRadius { get; set; } = 0.0f;
	
	public ShaderMaterial VoltageGlowMaterial { get; set; }
}

// A static class to act as a central database for our cell types.
public static class CellProperties
{
	public static Texture2D WhitePixelTexture { get; private set; }
	
	static CellProperties()
	{
		// --- NEW: Create the white pixel texture ---
		var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
		image.SetPixel(0, 0, Colors.White);
		WhitePixelTexture = ImageTexture.CreateFromImage(image);

		// Load the shader resource from the file system.
		var voltageShader = GD.Load<Shader>("res://assets/shaders/voltage_glow.gdshader");
		
		// Iterate through all our defined cell types to create their materials.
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
			// Starting Cells
			CellType.Basic, new CellTypeProperties {
				// The most basic structural cell. All Cells should be designed around this as a base. 
				// Think of it as a control and every other cell as modifiers that balance around it.
				// Mechanical
				Mass = 10f, Radius = 2.0f, Stiffness = 5000.0f,
				DrawColor = new Color(0.5f, 0.7f, 1.0f),
				SwimSpeed = 500.0f, TurnSpeed = 25.0f, DragParallel = 0.5f, DragPerpendicular = 4f,
				Friction = 0.2f, Unbend = 5000f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 10f, MaxBiomassStorage = 100f, BiomassRegenRate = 0.1f,
				BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 100f,
				InternalResistance = 5.0f, ElectricalCapacitance = 10f, BleederResistance = 1000f,
				Stickiness = 0f, LightRadius = 0f
			}
		},
		{
			CellType.Heart, new CellTypeProperties {
				// Mechanical
				Mass = 7.5f, Radius = 2.0f, Stiffness = 4000f,
				DrawColor = new Color(1.0f, 0.4f, 0.4f),
				SwimSpeed = 400.0f, TurnSpeed = 20.0f, DragParallel = 0.5f, DragPerpendicular = 2.5f,
				Friction = 0.2f, Unbend = 4000f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 25f, MaxBiomassStorage = 200f, BiomassRegenRate = 10.0f, // Higher regen
				BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 100f,
				InternalResistance = 5.0f, ElectricalCapacitance = 10f, BleederResistance = 1000f,
				Stickiness = 0f, LightRadius = 15f // Heart cells might glow
			}
		},
		{
			CellType.AbilityTrigger, new CellTypeProperties {
				// Mechanical
				Mass = 1.0f, Radius = 8.0f, Stiffness = 800.0f,
				DrawColor = new Color(0.6f, 0.4f, 1.0f), // A distinct purple
				SwimSpeed = 3000.0f, TurnSpeed = 2.0f, DragParallel = 0.01f, DragPerpendicular = 0.1f,
				Friction = 0.2f, Unbend = 500.0f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 20f, MaxBiomassStorage = 100f, BiomassRegenRate = 0.1f,
				BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 100f,
				// Key Property: Very low resistance to conduct its signal
				InternalResistance = 0.1f, ElectricalCapacitance = 100f, BleederResistance = 200f,
				Stickiness = 0f, LightRadius = 5f
			}
		},
		{
			CellType.Seeker, new CellTypeProperties {
				// Mechanical
				Mass = 1.0f, Radius = 8.0f, Stiffness = 500.0f,
				DrawColor = new Color(0.2f, 0.9f, 0.6f), // A teal/cyan color
				// This cell's purpose is turning, so it provides a high TurnSpeed value
				SwimSpeed = 0f, TurnSpeed = 5.0f, DragParallel = 0.003f, DragPerpendicular = 0.03f,
				Friction = 0.2f, Unbend = 200.0f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 30f, MaxBiomassStorage = 100f, BiomassRegenRate = 0.1f,
				BiomassConductivity = 1.0f, HeatConductivity = 1.0f, HeatCapacity = 100f,
				InternalResistance = 5.0f, ElectricalCapacitance = 10f, BleederResistance = 1000f,
				Stickiness = 0f, LightRadius = 0f
			}
		},
		// Effector Cells
		{
			CellType.HeatPump, new CellTypeProperties {
				// Mechanical
				Mass = 1.3f, Radius = 8.0f, Stiffness = 800.0f,
				DrawColor = new Color(0.9f, 0.5f, 0.2f), // A fiery orange
				SwimSpeed = 3000.0f, TurnSpeed = 2.0f, DragParallel = 0.01f, DragPerpendicular = 0.1f,
				Friction = 0.2f, Unbend = 500.0f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 40f, MaxBiomassStorage = 150f, BiomassRegenRate = 0.1f,
				// Key Properties: Heat Generation, High heat capacity, Decent conductivity
				HeatCapacity = 300f, HeatConductivity = 2.0f, HeatGeneration = 200f, EnvironmentalCooling = 0.5f,
				InternalResistance = 10f, ElectricalCapacitance = 50f, BleederResistance = 1000f,
			}
		},
		{
			CellType.Lightning, new CellTypeProperties {
				// Mechanical
				Mass = 1.3f, Radius = 8.0f, Stiffness = 800.0f,
				DrawColor = new Color(0.8f, 0.8f, 0.1f), // A sharp yellow
				SwimSpeed = 3000f, TurnSpeed = 0f, DragParallel = 0.01f, DragPerpendicular = 0.1f,
				Unbend = 500.0f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 50f, MaxBiomassStorage = 100f, BiomassRegenRate = 0.1f,
				HeatCapacity = 100f, HeatConductivity = 1.0f,
				// Key Properties: Designed to build up and discharge charge
				InternalResistance = 10f, ElectricalCapacitance = 500f, BleederResistance = 5000f,
			}
		},
		{
			CellType.Jet, new CellTypeProperties {
				// Mechanical
				Mass = 1.0f, Radius = 8.0f, Stiffness = 800.0f,
				DrawColor = new Color(1.0f, 0.8f, 0.3f), 
				SwimSpeed = 3000.0f, TurnSpeed = 3.0f, DragParallel = 0.01f, DragPerpendicular = 0.1f,
				Friction = 0.2f, Unbend = 500.0f, Max_connections = 6, Range = 1,
				// Internal
				BiomassCost = 20f, MaxBiomassStorage = 150f, BiomassRegenRate = 0.1f,
				BiomassConductivity = 1.0f, HeatConductivity = 5.0f, HeatCapacity = 120f, // Jets might get hot
				InternalResistance = 2.0f, ElectricalCapacitance = 20f, BleederResistance = 500f, // Jets might use electricity
				Stickiness = 0f, LightRadius = 0f
				// Key Properities: We will add thrust/propulsion here later.
			}
		},
		// Structural Cells 
		// Replace line to add cells (Placeholder) 
		
		// Contact Cells
		{
			CellType.Spike, new CellTypeProperties {
				// Mechanical
				Mass = 2.5f, Radius = 8.0f, Stiffness = 1400.0f,
				DrawColor = new Color(0.9f, 0.9f, 0.9f), 
				SwimSpeed = 1500.0f, TurnSpeed = 50.0f, DragParallel = 0.1f, DragPerpendicular = 0.2f,
				Friction = 0.5f, Unbend = 1000.0f, Max_connections = 6, Range = 1,
				//Internal
				BiomassCost = 15f, MaxBiomassStorage = 100f, BiomassRegenRate = 0.1f,
				BiomassConductivity = 0.5f, HeatConductivity = 2.0f, HeatCapacity = 80f, // More conductive, less capacity
				InternalResistance = 5.0f, ElectricalCapacitance = 10f, BleederResistance = 1000f,
				Stickiness = 0f, LightRadius = 0f
			}
		}
	};
}
