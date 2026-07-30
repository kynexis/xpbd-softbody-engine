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

    public float SubDelta { get; private set; }
    public Team Team { get; set; } = Team.Neutral;

    public float CurrentThrustInput { get; private set; }
    public float CurrentTurnInput { get; private set; }

    private float unifiedAngle = 0f;

    private MultiMeshInstance2D multiMeshInstance;
    private static Shader cellCircleShader;

    #endregion

    public float CurrentAngle => unifiedAngle - Mathf.Pi / 2f;
    public Vector2 ForwardDirection => Vector2.FromAngle(unifiedAngle - Mathf.Pi / 2f);

    public override void _Ready()
    {
        SetupMultiMesh();
    }

    private void SetupMultiMesh()
    {
        if (multiMeshInstance != null) return;

        cellCircleShader ??= new Shader
        {
            Code = @"
            shader_type canvas_item;

            void fragment() {
                vec2 center = vec2(0.5, 0.5);
                float dist = distance(UV, center);
                
                float alpha = 1.0 - smoothstep(0.48, 0.50, dist);
                if (alpha <= 0.0) discard;

                vec2 highlightCenter = center + vec2(-0.12, -0.12);
                float highlightDist = distance(UV, highlightCenter);
                float highlightMask = 1.0 - smoothstep(0.12, 0.15, highlightDist);

                vec4 baseCol = COLOR;
                vec3 highlightRGB = vec3(1.0, 1.0, 1.0);
                
                vec3 finalRGB = mix(baseCol.rgb, highlightRGB, highlightMask * 0.4);
                COLOR = vec4(finalRGB, baseCol.a * alpha);
            }
            "
        };

        var shaderMaterial = new ShaderMaterial { Shader = cellCircleShader };

        var multiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
            UseColors = true,
            Mesh = new QuadMesh { Size = new Vector2(1f, 1f) },
            InstanceCount = 0
        };

        multiMeshInstance = new MultiMeshInstance2D
        {
            Name = "CellMultiMesh",
            Multimesh = multiMesh,
            Material = shaderMaterial
        };

        AddChild(multiMeshInstance);
    }

    public void UpdateRenderInstances()
    {
        if (multiMeshInstance == null || multiMeshInstance.Multimesh == null) return;
        var mm = multiMeshInstance.Multimesh;

        if (mm.InstanceCount != cells.Count)
        {
            mm.InstanceCount = cells.Count;
        }

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            Color baseColor = CellProperties.Properties[cell.Type].DrawColor;
            
            // 1. Health Desaturation
            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * cell.Health, baseColor.V * (0.3f + 0.7f * cell.Health), baseColor.A);

            // 2. Heat Glow Overlay (Shifts toward fiery orange/red as Temp rises above 40°C)
            float heatFactor = Mathf.Clamp((cell.Temperature - 40f) / 120f, 0f, 1f);
            Color heatGlowColor = new Color(1.0f, 0.3f, 0.05f); // Fiery orange-red
            
            Color finalColor = healthColor.Lerp(heatGlowColor, heatFactor * 0.85f);

            float diameter = cell.Radius * 2.0f;
            Transform2D xform = new Transform2D(0f, new Vector2(diameter, diameter), 0f, cell.Position);

            mm.SetInstanceTransform2D(i, xform);
            mm.SetInstanceColor(i, finalColor);
        }

        if (DebugDrawCellOrientations || DebugDrawRadialSprings)
        {
            QueueRedraw();
        }
    }

    /// <summary>
    /// Safely destroys a cell, severs all attached springs, and updates GPU instance buffers.
    /// </summary>
    public void RemoveCell(PhysicsCell cell)
    {
        cells.Remove(cell);
        cellSet.Remove(cell);

        // Sever all springs connected to this cell
        for (int i = springs.Count - 1; i >= 0; i--)
        {
            var spring = springs[i];
            if (spring.CellA == cell || spring.CellB == cell)
            {
                var neighbor = (spring.CellA == cell) ? spring.CellB : spring.CellA;
                neighbor.ConnectedSprings.Remove(spring);
                springs.RemoveAt(i);
            }
        }

        if (multiMeshInstance != null && multiMeshInstance.Multimesh != null)
        {
            multiMeshInstance.Multimesh.InstanceCount = cells.Count;
        }
    }

    public void UpdateCellOrientations()
    {
        if (cells.Count == 0) return;

        Vector2 com = GetCenterOfMass();
        float sCross = 0f;
        float sDot = 0f;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            Vector2 p = cell.LocalBlueprintPosition;
            Vector2 r = cell.Position - com;

            sCross += p.X * r.Y - p.Y * r.X;
            sDot += p.X * r.X + p.Y * r.Y;
        }

        if (Mathf.Abs(sCross) > 0.0001f || Mathf.Abs(sDot) > 0.0001f)
        {
            unifiedAngle = Mathf.Atan2(sCross, sDot);
        }

        Vector2 unifiedHeading = ForwardDirection;
        for (int i = 0; i < cells.Count; i++)
        {
            cells[i].Orientation = unifiedHeading;
        }
    }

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
        CurrentThrustInput = (dot > 0.2f) ? Mathf.Clamp(dot, 0.0f, 1.0f) : 0.0f;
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
        float turnForcePerCell = (totalTurnForce / cells.Count) * 15f;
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

    private static long GetPairKey(int idA, int idB)
    {
        int id1 = (idA < idB) ? idA : idB;
        int id2 = (idA < idB) ? idB : idA;
        return (long)id1 << 32 | (long)id2;
    }

    public override void _Draw()
    {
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