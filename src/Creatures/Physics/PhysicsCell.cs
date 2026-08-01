using System.Collections.Generic;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Creatures.Physics;

public class PhysicsCell
{
    private static int nextId = 0;

    // --- Mechanical Properties ---
    public int ID { get; private set; }
    public Vector2I HexPosition { get; private set; }
    public CellType Type { get; private set; }
    public CellTypeProperties Properties { get; private set; }
    
    public Vector2 Position;
    public Vector2 PreviousPosition;
    public Vector2 Velocity;
    public Vector2 Acceleration;
    
    public float Mass { get; set; }
    public float Radius { get; set; }
    public Vector2 LocalBlueprintPosition { get; private set; }
    public Creature ParentCreature { get; set; }
    public Vector2 Orientation { get; set; } = Vector2.Right;
    public bool IsSurfaceCell { get; set; } = false;
    public bool IsSevered { get; set; } = false;
    public float SteeringWeight { get; set; } = 1.0f;

    // Direct access to connected springs
    public List<PhysicsSpring> ConnectedSprings { get; } = new();

    // --- Internal System Variables ---
    public float Health { get; set; } = 1.0f;
    public float Temperature { get; set; } = 20.0f;
    public float Voltage { get; set; } = 0.0f;
    public float Shock { get; set; } = 0.0f;
    public float Poison { get; set; } = 0.0f;
    public float Maturity { get; set; } = 0.0f;

    // Damage & Regrowth Timers
    public float DamageCooldownTimer { get; set; } = 0f;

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

    public void TakeLaserDamage(float rawDamage)
    {
        // Reduce health proportional to MaxBiomassStorage
        float healthRatioReduction = rawDamage / Properties.MaxBiomassStorage;
        Health = Mathf.Clamp(Health - healthRatioReduction, 0f, 1f);
        
        // Reset 2.5-second damage delay before regrowth kicks in
        DamageCooldownTimer = 2.5f;
    }

    public void ApplyForce(Vector2 force)
    {
        if (Mass <= 0f) return;
        Acceleration += force / Mass;
    }

    public void IntegrateVelocity(float dt)
    {
        Velocity += Acceleration * dt;
        Acceleration = Vector2.Zero;
        Velocity *= 0.999f;

        PreviousPosition = Position;
        Position += Velocity * dt;
    }

    public void UpdateVelocityFromPosition(float dt)
    {
        if (dt > 0.00001f)
        {
            Velocity = (Position - PreviousPosition) / dt;
        }
    }
}