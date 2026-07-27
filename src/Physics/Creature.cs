using Godot;
using System.Collections.Generic;
using System.Linq;
using SpaceSurvival.Physics;

public enum Team
{
    Player,
    Enemy,
    Neutral,
    Bacteria
}

public partial class Creature : Node2D
{
    #region Physics & Tuning Properties

    [ExportGroup("Physics Properties")]
    [Export] public float Gravity { get; set; }
    [Export] public int PhysicsSubsteps { get; set; } = 4;
    [Export] public int CollisionSolverIterations { get; set; } = 1;
    [Export] public float TurnSensitivity { get; set; } = 1.0f;
    [Export] public float RepulsionStrength { get; set; } = 30.0f;
    [Export] public float WallRepulsionStrength { get; set; } = 2000.0f;
    [Export] public float WallDamping { get; set; } = 1500.0f;
    [Export] public float SpringDamping { get; set; } = 1000.0f;
    [Export] public float AngularSpringDamping { get; set; } = 700.0f;
    [Export] public float AngularDrag { get; set; } = 50f;

    #endregion

    #region Core State & Managers

    [ExportGroup("Global Property Multipliers")]
    [Export] public float GlobalMassMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalRadiusMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalStiffnessMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalUnbendMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalSwimSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalTurnSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalDragMultiplier { get; set; } = 1.0f;

    [ExportGroup("Debug Toggles")]
    [Export] public bool DebugDrawCellOrientations { get; set; }
    [Export] public bool DebugDrawRadialSprings { get; set; }
    [Export] public bool DebugDrawAngularSprings { get; set; }

    private readonly List<PhysicsCell> cells = new();
    private readonly List<PhysicsSpring> springs = new();
    private readonly HashSet<PhysicsCell> cellSet = new();
    public CreatureForceManager forceManager = new();
    public CreatureSystemsManager systemsManager = new();
    public SpatialGrid CollisionGrid { get; set; }
    public List<PhysicsCell> Cells => cells;
    public List<PhysicsSpring> Springs => springs;
    public HashSet<PhysicsCell> CellSet => cellSet;
    private readonly HashSet<long> connectedCellPairs = new();

    private readonly List<PhysicsCell> debrisCells = new();
    public List<PhysicsSpring> RadialSpringsToBreak { get; } = new();
    public List<PhysicsCell> DebrisCells => debrisCells;

    public float SubDelta { get; private set; }
    public float AverageSeekerTurnSpeed { get; set; } = 0.0f;
    public int SeekerCellCount { get; set; } = 0;
    public Team Team { get; set; } = Team.Neutral;

    // Pre-allocated dictionary to prevent GC heap allocations during cell orientation updates
    private readonly Dictionary<int, Vector2> orientationVectorsCache = new();

    #endregion

    public float CurrentAngle
    {
        get
        {
            if (cells.Count == 0) return 0f;

            Vector2 averageOrientation = Vector2.Zero;
            for (int i = 0; i < cells.Count; i++)
            {
                averageOrientation += cells[i].Orientation;
            }

            if (averageOrientation.LengthSquared() == 0) return 0f;
            return averageOrientation.Angle();
        }
    }

    public Vector2 ForwardDirection => Vector2.FromAngle(CurrentAngle);

    public void UpdatePhysics(float delta)
    {
        SubDelta = delta;

        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].Update(delta);
        }

        for (int i = 0; i < debrisCells.Count; i++)
        {
            debrisCells[i].Update(delta);
        }
    }

    public void ApplyPlayerInputForces(float thrustInput, float turnInput, Vector2 frameCenterOfMass)
    {
        if (cells.Count == 0) return;

        float totalSwimForce = 0;
        float totalTurnForce = 0;
        
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            const float baselineTemperature = 20.0f;
            const float movementTempFactor = 0.02f;
            const float playerThermalPenaltyReduction = 0.25f;

            float tempPenalty = 0.0f;
            if (cell.Temperature < baselineTemperature && Team == Team.Player)
            {
                tempPenalty = (baselineTemperature - cell.Temperature) * movementTempFactor * playerThermalPenaltyReduction;
            }

            float movementModifier = Mathf.Max(0.0f, 1.0f - tempPenalty);

            totalSwimForce += cell.Properties.SwimSpeed * GlobalSwimSpeedMultiplier * movementModifier;
            totalTurnForce += cell.Properties.TurnSpeed * GlobalTurnSpeedMultiplier * movementModifier;
        }

        float swimForcePerCell = totalSwimForce / cells.Count;
        float turnForcePerCell = totalTurnForce / cells.Count;
        Vector2 creatureForward = ForwardDirection;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            cell.ApplyForce(creatureForward * thrustInput * swimForcePerCell);

            Vector2 relativePos = cell.Position - frameCenterOfMass;
            Vector2 tangentialDir_CW = new Vector2(relativePos.Y, -relativePos.X);
            cell.ApplyForce(-tangentialDir_CW * turnInput * turnForcePerCell * TurnSensitivity);
        }
    }

    public void AddCell(PhysicsCell cell)
    {
        cell.ParentCreature = this;
        cells.Add(cell);
        cellSet.Add(cell);
    }

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, Creature creature, float restingLength = -1f)
    {
        float length = (restingLength == -1f)
            ? cellA.LocalBlueprintPosition.DistanceTo(cellB.LocalBlueprintPosition)
            : restingLength;

        var propsA = CellProperties.Properties[cellA.Type];
        var propsB = CellProperties.Properties[cellB.Type];
        float baseStiffness = (propsA.Stiffness + propsB.Stiffness) / 2.0f;
        float effectiveStiffness = baseStiffness * creature.GlobalStiffnessMultiplier;

        var spring = new PhysicsSpring(cellA, cellB, length, effectiveStiffness);
        springs.Add(spring);

        long pairKey = GetPairKey(cellA.ID, cellB.ID);
        connectedCellPairs.Add(pairKey);
    }

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, float restingLength, float baseStiffness)
    {
        var spring = new PhysicsSpring(cellA, cellB, restingLength, baseStiffness);
        springs.Add(spring);

        long pairKey = GetPairKey(cellA.ID, cellB.ID);
        connectedCellPairs.Add(pairKey);
    }

    public bool AreCellsConnected(int idA, int idB)
    {
        return connectedCellPairs.Contains(GetPairKey(idA, idB));
    }

    public Vector2 GetCenterOfMass()
    {
        if (cells.Count == 0) return Vector2.Zero;
        Vector2 centerOfMass = Vector2.Zero;
        for (int i = 0; i < cells.Count; i++) centerOfMass += cells[i].Position;
        return centerOfMass / cells.Count;
    }

    public void UpdateCellOrientations()
    {
        orientationVectorsCache.Clear();

        for (int i = 0; i < cells.Count; i++)
        {
            orientationVectorsCache[cells[i].ID] = Vector2.Zero;
        }

        for (int i = 0; i < springs.Count; i++)
        {
            var spring = springs[i];
            var cellA = spring.CellA;
            var cellB = spring.CellB;

            Vector2 blueprintVec = cellB.LocalBlueprintPosition - cellA.LocalBlueprintPosition;
            Vector2 worldVec = cellB.Position - cellA.Position;

            if (blueprintVec.LengthSquared() > 0 && worldVec.LengthSquared() > 0)
            {
                Vector2 rotation = worldVec.Rotated(-blueprintVec.Angle());
                orientationVectorsCache[cellA.ID] += rotation;
                orientationVectorsCache[cellB.ID] += rotation;
            }
        }

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            Vector2 summedVector = orientationVectorsCache[cell.ID];
            if (summedVector.LengthSquared() > 0)
            {
                cell.Orientation = summedVector.Normalized();
            }
            else
            {
                cell.Orientation = ForwardDirection;
            }
        }
    }
    
    public void SetSprings(List<PhysicsSpring> newRadial)
    {
        springs.Clear();
        springs.AddRange(newRadial);
    }

    public void RebuildConnectedCellPairs()
    {
        connectedCellPairs.Clear();

        for (int i = 0; i < springs.Count; i++)
        {
            var spring = springs[i];
            long pairKey = GetPairKey(spring.CellA.ID, spring.CellB.ID);
            connectedCellPairs.Add(pairKey);
        }
    }

    public Dictionary<Vector2I, CellData> GetBlueprint()
    {
        var blueprint = new Dictionary<Vector2I, CellData>();
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var cellData = new CellData(cell.HexPosition, cell.Type);
            blueprint[cell.HexPosition] = cellData;
        }
        return blueprint;
    }

    private static long GetPairKey(int idA, int idB)
    {
        int id1 = (idA < idB) ? idA : idB;
        int id2 = (idA < idB) ? idB : idA;
        return (long)id1 << 32 | (long)id2;
    }

    public override void _Draw()
    {
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            Color baseColor = CellProperties.Properties[cell.Type].DrawColor;
            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * cell.Health, baseColor.V, baseColor.A);
            Color finalColor = healthColor;

            if (cell.Poison > 0.01f)
            {
                float pulse = (Mathf.Sin(Time.GetTicksMsec() * 0.005f) + 1.0f) / 2.0f;
                float poisonBlendFactor = Mathf.Lerp(0.3f, 0.7f, pulse) * Mathf.Clamp(cell.Poison, 0, 1);
                finalColor = healthColor.Lerp(Colors.LawnGreen, poisonBlendFactor);
            }

            DrawCircle(cell.Position, cell.Radius, finalColor);

            Vector2 lightDirection = new Vector2(-0.3f, -0.3f).Normalized();
            Vector2 highlightPos = cell.Position + lightDirection * cell.Radius * 0.4f;
            float highlightRadius = cell.Radius * 0.3f;
            DrawCircle(highlightPos, highlightRadius, new Color(1f, 1f, 1f, 0.4f));
        }

        for (int i = 0; i < debrisCells.Count; i++)
        {
            DrawCircle(debrisCells[i].Position, debrisCells[i].Radius, Colors.DarkGray);
        }

        if (DebugDrawRadialSprings)
        {
            for (int i = 0; i < springs.Count; i++)
            {
                var spring = springs[i];
                Vector2 posA = spring.CellA.Position;
                Vector2 posB = spring.CellB.Position;

                float displacement = posA.DistanceTo(posB) - spring.RestingLength;
                Color debugColor = (displacement < -0.01f) ? Colors.Red : (displacement > 0.01f ? Colors.Blue : Colors.Green);

                DrawLine(posA, posB, debugColor, 0.1f);
            }
        }

        if (DebugDrawCellOrientations)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                Vector2 endPoint = cell.Position + cell.Orientation * (cell.Radius * 1.5f);
                DrawLine(cell.Position, endPoint, Colors.Magenta, 0.15f);
            }
        }

        if (systemsManager.LastLightningBolt.HasValue)
        {
            var (start, end) = systemsManager.LastLightningBolt.Value;
            DrawLine(start, end, Colors.Yellow, 2.0f);
        }

        if (cells.Count > 0)
        {
            Vector2 centerOfMass = GetCenterOfMass();
            DrawLine(centerOfMass, centerOfMass + ForwardDirection * 5.0f, Colors.Red, 0.25f);
        }
    }
}