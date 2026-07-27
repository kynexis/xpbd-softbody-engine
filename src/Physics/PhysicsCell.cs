using Godot;


public class PhysicsCell
{
	// static ID counter
	private static int nextId = 0;
	
	// --- Mechanical Properties ---
	public int ID { get; private set; }
	public Vector2I HexPosition { get; private set; } // The cell's original hex coordinate.
	public CellType Type { get; private set; }
	public CellTypeProperties Properties { get; private set; }
	public Vector2 Position;
	public Vector2 OldPosition; // For Verlet integration
	public Vector2 Acceleration;
	public float Mass { get; set; }
	public float Radius { get; set; }
	public Vector2 LocalBlueprintPosition { get; private set; }
	public Creature ParentCreature { get; set; }
	public Vector2 Orientation { get; set; } = Vector2.Right; // Default to (1, 0)
	public Vector2 CurlVector { get; set; } = Vector2.Zero;
	
	public bool IsSurfaceCell { get; set; } = false; // Flag for surface boundary cells
	
	// --- Internal Characteristics (Variables) ---
	// Biomass System
	public float Health { get; set; } = 1.0f; // Potential (0.0 to 1.0)
	// Heat System
	public float Temperature { get; set; } = 20.0f; // Potential (e.g., in Celsius)
	// Electrical System
	public float Voltage { get; set; } = 0.0f; // Potential
	public float Shock { get; set; } = 0.0f;   // Potential
	// Others
	public float Poison { get; set; } = 0.0f;
	public float Maturity { get; set; } = 0.0f; // Could be used for growth animations/logic
	
	// Accumulator fields for zero-allocation system updates
	public float HealthDelta { get; set; } = 0f;
	public float TemperatureDelta { get; set; } = 0f;
	public float VoltageDelta { get; set; } = 0f;

	public PhysicsCell(Vector2 startPosition, Vector2 localBlueprintPosition, Vector2I hexPosition, CellType type, CellTypeProperties properties)
	{
		ID = nextId++;
		HexPosition = hexPosition;
		Type = type;
		Properties = properties; // Cache the properties.
		Position = startPosition;
		OldPosition = startPosition;
		Acceleration = Vector2.Zero;
		Mass = properties.Mass; // Mass and Radius can now be set from the cached properties.
		Radius = properties.Radius;
		LocalBlueprintPosition = localBlueprintPosition;
	}

	public void Update(float delta)
	{
		// 1. Linear Integration (Verlet)
		Vector2 velocity = Position - OldPosition;
		OldPosition = Position;
		Position = Position + velocity + Acceleration * delta * delta;
		Acceleration = Vector2.Zero; // Reset acceleration after it's applied.
	}

	public void ApplyForce(Vector2 force)
	{
		if (Mass == 0) return;
		Acceleration += force / Mass;
	}
	// Directly reduces the cell's health potential.
	// The caller is responsible for calculating the appropriate reduction amount.
	public void ApplyHealthReduction(float reduction)
	{
		Health -= reduction;
		Health = Mathf.Clamp(Health, 0f, 1f);
	}
}
