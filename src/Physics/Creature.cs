using Godot;
using System.Collections.Generic;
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

    [ExportGroup("PBD Soft-Body Tuning")]
    [Export] public float CellCollisionStiffness { get; set; } = 0.40f;
    [Export] public float WallCollisionStiffness { get; set; } = 0.35f;

    [ExportGroup("Locomotion & Drag")]
    [Export] public float TurnSensitivity { get; set; } = 1.0f;
    [Export] public float GlobalSwimSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalTurnSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalDragMultiplier { get; set; } = 1.0f;

    [ExportGroup("Global Property Multipliers")]
    [Export] public float GlobalMassMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalRadiusMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalStiffnessMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalUnbendMultiplier { get; set; } = 1.0f;

    [ExportGroup("Debug Toggles")]
    [Export] public bool DebugDrawCellOrientations { get; set; }
    [Export] public bool DebugDrawRadialSprings { get; set; }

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
    public float BoundingRadius { get; private set; }

    public float SubDelta { get; private set; }
    public Team Team { get; set; } = Team.Neutral;

    public float CurrentThrustInput { get; private set; }
    public float CurrentTurnInput { get; private set; }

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

    public void UpdateAISteering(Vector2 targetLocalPos)
    {
        if (cells.Count == 0) return;

        Vector2 com = GetCenterOfMass();
        Vector2 toTarget = (targetLocalPos - com);
        float distSq = toTarget.LengthSquared();

        if (distSq < 400f)
        {
            CurrentThrustInput = 0f;
            CurrentTurnInput = 0f;
            return;
        }

        Vector2 desiredDir = toTarget.Normalized();
        Vector2 currentForward = ForwardDirection;

        float dot = currentForward.Dot(desiredDir);
        float cross = currentForward.Cross(desiredDir);

        CurrentTurnInput = Mathf.Clamp(cross * 2.5f, -1.0f, 1.0f);
        CurrentThrustInput = (dot > 0.5f) ? Mathf.Clamp(dot, 0.0f, 1.0f) : 0.0f;
    }

    public void ApplySteeringForces()
    {
        if (cells.Count == 0) return;
        if (CurrentThrustInput <= 0f && Mathf.Abs(CurrentTurnInput) <= 0.01f) return;

        Vector2 com = GetCenterOfMass();
        float totalSwimForce = 0;
        float totalTurnForce = 0;
        
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            totalSwimForce += cell.Properties.SwimSpeed * GlobalSwimSpeedMultiplier;
            totalTurnForce += cell.Properties.TurnSpeed * GlobalTurnSpeedMultiplier;
        }

        float swimForcePerCell = totalSwimForce / cells.Count;
        float turnForcePerCell = (totalTurnForce / cells.Count) * 15f; // Scaled turn force for soft-body torque
        Vector2 creatureForward = ForwardDirection;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];

            if (CurrentThrustInput > 0f)
            {
                cell.ApplyForce(creatureForward * CurrentThrustInput * swimForcePerCell);
            }

            if (Mathf.Abs(CurrentTurnInput) > 0.01f)
            {
                Vector2 relativePos = cell.Position - com;
                if (relativePos.LengthSquared() > 0.001f)
                {
                    Vector2 tangentialDir_CW = new Vector2(-relativePos.Y, relativePos.X).Normalized();
                    cell.ApplyForce(tangentialDir_CW * CurrentTurnInput * turnForcePerCell * TurnSensitivity);
                }
            }
        }
    }
    
    public void RecalculateBoundingRadius()
    {
        Vector2 com = GetCenterOfMass();
        float maxDistSq = 0f;
        for (int i = 0; i < cells.Count; i++)
        {
            float distSq = cells[i].Position.DistanceSquaredTo(com);
            if (distSq > maxDistSq) maxDistSq = distSq;
        }
        BoundingRadius = Mathf.Sqrt(maxDistSq) + 4.0f; // Add cell radius buffer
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
        
        cellA.ConnectedSprings.Add(spring);
        cellB.ConnectedSprings.Add(spring);

        long pairKey = GetPairKey(cellA.ID, cellB.ID);
        connectedCellPairs.Add(pairKey);
    }

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, float restingLength, float baseStiffness)
    {
        var spring = new PhysicsSpring(cellA, cellB, restingLength, baseStiffness);
        springs.Add(spring);
        
        cellA.ConnectedSprings.Add(spring);
        cellB.ConnectedSprings.Add(spring);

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

            Vector2 worldVec = cellB.Position - cellA.Position;

            if (worldVec.LengthSquared() > 0)
            {
                Vector2 rotation = worldVec.Rotated(-spring.BlueprintAngle);
                orientationVectorsCache[cellA.ID] += rotation;
                orientationVectorsCache[cellB.ID] += rotation;
            }
        }

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            Vector2 summedVector = orientationVectorsCache[cell.ID];
            cell.Orientation = summedVector.LengthSquared() > 0 ? summedVector.Normalized() : ForwardDirection;
        }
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

            DrawCircle(cell.Position, cell.Radius, healthColor);

            Vector2 lightDirection = new Vector2(-0.3f, -0.3f).Normalized();
            Vector2 highlightPos = cell.Position + lightDirection * cell.Radius * 0.4f;
            DrawCircle(highlightPos, cell.Radius * 0.3f, new Color(1f, 1f, 1f, 0.4f));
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
    }
}