using Godot;

public class PhysicsCell
{
    private static int nextId = 0;

    // --- Mechanical Properties ---
    public int ID { get; private set; }
    public Vector2I HexPosition { get; private set; }
    public CellType Type { get; private set; }
    public CellTypeProperties Properties { get; private set; }
    
    public Vector2 Position;
    public Vector2 PreviousPosition; // Temporary position storage for velocity derivation
    public Vector2 Velocity;
    public Vector2 Acceleration;
    
    public float Mass { get; set; }
    public float Radius { get; set; }
    public Vector2 LocalBlueprintPosition { get; private set; }
    public Creature ParentCreature { get; set; }
    public Vector2 Orientation { get; set; } = Vector2.Right;
    public Vector2 CurlVector { get; set; } = Vector2.Zero;

    public bool IsSurfaceCell { get; set; } = false;

    // --- Internal System Variables ---
    public float Health { get; set; } = 1.0f;
    public float Temperature { get; set; } = 20.0f;
    public float Voltage { get; set; } = 0.0f;
    public float Shock { get; set; } = 0.0f;
    public float Poison { get; set; } = 0.0f;
    public float Maturity { get; set; } = 0.0f;

    // Accumulators
    public float HealthDelta { get; set; } = 0f;
    public float TemperatureDelta { get; set; } = 0f;
    public float VoltageDelta { get; set; } = 0f;

    public PhysicsCell(Vector2 startPosition, Vector2 localBlueprintPosition, Vector2I hexPosition, CellType type, CellTypeProperties properties)
    {
        ID = nextId++;
        HexPosition = hexPosition;
        Type = type;
        Properties = properties;
        Position = startPosition;
        PreviousPosition = startPosition;
        Velocity = Vector2.Zero;
        Acceleration = Vector2.Zero;
        Mass = properties.Mass;
        Radius = properties.Radius;
        LocalBlueprintPosition = localBlueprintPosition;
    }

    public void ApplyForce(Vector2 force)
    {
        if (Mass <= 0f) return;
        Acceleration += force / Mass;
    }

    /// <summary>
    /// Step A: Symplectic Euler Prediction Step.
    /// Integrates acceleration into velocity, applies velocity drag, and predicts position.
    /// </summary>
    public void IntegrateVelocity(float dt)
    {
        Velocity += Acceleration * dt;
        Acceleration = Vector2.Zero;

        // Subtle ambient velocity damping
        Velocity *= 0.999f;

        PreviousPosition = Position;
        Position += Velocity * dt;
    }

    /// <summary>
    /// Step C: Derives exact post-XPBD velocity after positional constraint projections.
    /// </summary>
    public void UpdateVelocityFromPosition(float dt)
    {
        if (dt > 0.00001f)
        {
            Velocity = (Position - PreviousPosition) / dt;
        }
    }

    public void ApplyHealthReduction(float reduction)
    {
        Health = Mathf.Clamp(Health - reduction, 0f, 1f);
    }
}