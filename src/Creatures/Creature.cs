using Godot;
using System.Collections.Generic;
using SpaceSurvival.Core;
using SpaceSurvival.Creatures.Physics;

namespace SpaceSurvival.Creatures;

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
    [Export] public float GlobalSwimSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalTurnSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalDragMultiplier { get; set; } = 1.0f;

    [ExportGroup("Global Property Multipliers")]
    [Export] public float GlobalMassMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalRadiusMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalStiffnessMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalUnbendMultiplier { get; set; } = 1.0f;

    [ExportGroup("Regrowth System")]
    [Export] public float BlueprintRegrowthDelay { get; set; } = 10.0f;
    public float CombatRegrowthTimer { get; set; } = 0f;
    
    [ExportGroup("Player")]
    [Export] 
    public bool IsPlayerControlled 
    { 
        get => _isPlayerControlled;
        set => SetPlayerControlled(value);
    }
    [Export] public float TurnSensitivity { get; set; } = 1.0f;
    
    [ExportGroup("Debug Toggles")]
    [Export] public bool DebugDrawCellOrientations { get; set; }
    [Export] public bool DebugDrawRadialSprings { get; set; }
    
    private readonly List<PhysicsCell> cells = new();
    private readonly List<PhysicsSpring> springs = new();
    private readonly HashSet<PhysicsCell> cellSet = new();
    private readonly List<PhysicsCell> severedCells = new();
    
    private Camera2D _playerCamera;
    private bool _isPlayerControlled = false;
    
    public Dictionary<Vector2I, CellData> OriginalBlueprint { get; set; } = new();
    public CreatureForceManager forceManager = new();
    public CreatureSystemsManager systemsManager = new();
    public SpatialGrid CollisionGrid { get; set; }
    public List<PhysicsCell> Cells => cells;
    public List<PhysicsSpring> Springs => springs;
    public List<PhysicsCell> SeveredCells => severedCells;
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
    
    public void SetPlayerControlled(bool enabled)
    {
        _isPlayerControlled = enabled;

        if (enabled)
        {
            if (_playerCamera == null)
            {
                _playerCamera = new Camera2D
                {
                    Name = "CreatureCamera",
                    Zoom = new Vector2(1.0f, 1.0f),
                    PositionSmoothingEnabled = true, // Smooth camera movement
                    PositionSmoothingSpeed = 8.0f
                };
                AddChild(_playerCamera);
            }
            _playerCamera.MakeCurrent();
        }
        else if (_playerCamera != null)
        {
            _playerCamera.QueueFree();
            _playerCamera = null;
        }
    }

    /// <summary>
    /// Rapidly regrows missing blueprint cells once out of combat for BlueprintRegrowthDelay seconds.
    /// Re-attaches 1st, 2nd (cross-bracing), and 3rd (vertebral spine) springs for full stiffness.
    /// </summary>
    public void RegrowBlueprintCells(float delta)
    {
        if (OriginalBlueprint == null || OriginalBlueprint.Count == 0) return;
        if (cells.Count >= OriginalBlueprint.Count) return;

        CombatRegrowthTimer += delta;
        if (CombatRegrowthTimer < BlueprintRegrowthDelay) return;

        int regrownThisFrame = 0;
        int maxRegrowPerFrame = 2;

        Vector2I[] hexDirs = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, -1), new(-1, 1) };

        while (regrownThisFrame < maxRegrowPerFrame && cells.Count < OriginalBlueprint.Count)
        {
            var existingHexes = new HashSet<Vector2I>();
            var existingCellMap = new Dictionary<Vector2I, PhysicsCell>();

            foreach (var cell in cells)
            {
                existingHexes.Add(cell.HexPosition);
                existingCellMap[cell.HexPosition] = cell;
            }

            bool spawnedOne = false;

            for (int i = 0; i < cells.Count; i++)
            {
                var parentCell = cells[i];

                foreach (var dir in hexDirs)
                {
                    Vector2I neighborHex = parentCell.HexPosition + dir;

                    if (!existingHexes.Contains(neighborHex) && OriginalBlueprint.TryGetValue(neighborHex, out var cellData))
                    {
                        CellTypeProperties props = CellProperties.Properties[cellData.Type];
                        Vector2 blueprintPos = HexGrid.HexToWorld(cellData.HexPosition);

                        // Use creature's smooth overall body heading (CurrentAngle) instead of local wobble
                        Vector2 blueprintOffset = HexGrid.HexToWorld(dir);
                        Vector2 spawnPos = parentCell.Position + blueprintOffset.Rotated(CurrentAngle);

                        var newCell = new PhysicsCell(spawnPos, blueprintPos, cellData.HexPosition, cellData.Type, props)
                        {
                            Health = 1.0f,
                            Mass = props.Mass * GlobalMassMultiplier,
                            Radius = props.Radius * GlobalRadiusMultiplier
                        };

                        AddCell(newCell);
                        RebuildSpringsForCell(newCell);

                        spawnedOne = true;
                        regrownThisFrame++;
                        break;
                    }
                }

                if (spawnedOne) break;
            }

            if (!spawnedOne) break;
        }

        if (regrownThisFrame > 0)
        {
            RecalculateSurfaceFlags();
            CreatureBuilder.CalculateCellSteeringWeights(this);
        }
    }

    /// <summary>
    /// Rebuilds 1st, 2nd (cross-bracing X-patterns), and 3rd (vertebral spine) springs for new cells,
    /// matching the exact spring generation logic in CreatureBuilder.
    /// </summary>
    private void RebuildSpringsForCell(PhysicsCell newCell)
    {
        Vector2I[] hexNeighborDirections = {
            new(1, 0),  new(-1, 0),
            new(0, 1),  new(0, -1),
            new(1, -1), new(-1, 1)
        };

        var existingCellMap = new Dictionary<Vector2I, PhysicsCell>();
        foreach (var c in cells) existingCellMap[c.HexPosition] = c;

        // Initialize newly regrown springs at 0.15f maturity (15% stiffness warm-up)
        float regrownMaturity = 0.25f;

        // 1. Primary 1st-Neighbor Springs
        foreach (var dir in hexNeighborDirections)
        {
            Vector2I posB = newCell.HexPosition + dir;
            if (existingCellMap.TryGetValue(posB, out var cellB))
            {
                if (!AreCellsConnected(newCell.ID, cellB.ID))
                {
                    AddSpring(newCell, cellB, this, maturity: regrownMaturity);
                }
            }
        }

        // 2. 2nd-Neighbor Cross-Bracing Springs
        var cellsToCrossBrace = new List<PhysicsCell> { newCell };
        foreach (var dir in hexNeighborDirections)
        {
            if (existingCellMap.TryGetValue(newCell.HexPosition + dir, out var nCell))
            {
                cellsToCrossBrace.Add(nCell);
            }
        }

        foreach (var centerCell in cellsToCrossBrace)
        {
            List<PhysicsCell> validNeighbors = new List<PhysicsCell>();
            foreach (var dir in hexNeighborDirections)
            {
                if (existingCellMap.TryGetValue(centerCell.HexPosition + dir, out var nCell))
                {
                    validNeighbors.Add(nCell);
                }
            }

            for (int i = 0; i < validNeighbors.Count; i++)
            {
                for (int j = i + 1; j < validNeighbors.Count; j++)
                {
                    PhysicsCell cellA = validNeighbors[i];
                    PhysicsCell cellC = validNeighbors[j];

                    if (AreCellsConnected(cellA.ID, cellC.ID)) continue;

                    float unbendA = cellA.Properties.Unbend;
                    float unbendC = cellC.Properties.Unbend;
                    float averageUnbend = (unbendA + unbendC) / 2.0f;
                    float effectiveStiffness = averageUnbend * GlobalUnbendMultiplier * 1f;

                    float restingLength = cellA.LocalBlueprintPosition.DistanceTo(cellC.LocalBlueprintPosition);

                    AddSpring(cellA, cellC, restingLength, effectiveStiffness, maturity: regrownMaturity);
                }
            }
        }

        // 3. 3rd-Neighbor Vertebral Spine Springs
        foreach (var dir in hexNeighborDirections)
        {
            Vector2I posD1 = newCell.HexPosition + (dir * 3);
            if (existingCellMap.TryGetValue(posD1, out var cellD1))
            {
                if (!AreCellsConnected(newCell.ID, cellD1.ID))
                {
                    float unbendNew = newCell.Properties.Unbend;
                    float unbendD = cellD1.Properties.Unbend;
                    float averageUnbend = (unbendNew + unbendD) / 2.0f;
                    float effectiveStiffness = averageUnbend * GlobalUnbendMultiplier * 0.70f;

                    float restingLength = newCell.LocalBlueprintPosition.DistanceTo(cellD1.LocalBlueprintPosition);

                    AddSpring(newCell, cellD1, restingLength, effectiveStiffness, maturity: regrownMaturity);
                }
            }

            Vector2I posD2 = newCell.HexPosition - (dir * 3);
            if (existingCellMap.TryGetValue(posD2, out var cellD2))
            {
                if (!AreCellsConnected(newCell.ID, cellD2.ID))
                {
                    float unbendNew = newCell.Properties.Unbend;
                    float unbendD = cellD2.Properties.Unbend;
                    float averageUnbend = (unbendNew + unbendD) / 2.0f;
                    float effectiveStiffness = averageUnbend * GlobalUnbendMultiplier * 1.5f;

                    float restingLength = newCell.LocalBlueprintPosition.DistanceTo(cellD2.LocalBlueprintPosition);

                    AddSpring(newCell, cellD2, restingLength, effectiveStiffness, maturity: regrownMaturity);
                }
            }
        }
    }

    public void RecalculateSurfaceFlags()
    {
        Vector2I[] hexDirs = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, -1), new(-1, 1) };
        var existingHexes = new HashSet<Vector2I>();
        foreach (var cell in cells) existingHexes.Add(cell.HexPosition);

        var ring1Hexes = new HashSet<Vector2I>();

        foreach (var cell in cells)
        {
            int neighborCount = 0;
            foreach (var dir in hexDirs)
            {
                if (existingHexes.Contains(cell.HexPosition + dir)) neighborCount++;
            }
            if (neighborCount < 6) ring1Hexes.Add(cell.HexPosition);
        }

        foreach (var cell in cells)
        {
            if (ring1Hexes.Contains(cell.HexPosition))
            {
                cell.IsSurfaceCell = true;
                continue;
            }

            bool isRing2 = false;
            foreach (var dir in hexDirs)
            {
                if (ring1Hexes.Contains(cell.HexPosition + dir))
                {
                    isRing2 = true;
                    break;
                }
            }
            cell.IsSurfaceCell = isRing2;
        }
    }

    public void CheckAndHandleSegmentation()
    {
        if (cells.Count == 0) return;

        var visited = new HashSet<PhysicsCell>();
        var islands = new List<List<PhysicsCell>>();

        for (int i = 0; i < cells.Count; i++)
        {
            var startCell = cells[i];
            if (visited.Contains(startCell) || startCell.IsSevered) continue;

            var island = new List<PhysicsCell>();
            var queue = new Queue<PhysicsCell>();
            queue.Enqueue(startCell);
            visited.Add(startCell);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                island.Add(current);

                for (int s = 0; s < current.ConnectedSprings.Count; s++)
                {
                    var spring = current.ConnectedSprings[s];
                    var neighbor = (spring.CellA == current) ? spring.CellB : spring.CellA;

                    if (!visited.Contains(neighbor) && cellSet.Contains(neighbor) && !neighbor.IsSevered)
                    {
                        visited.Add(neighbor);
                        queue.Enqueue(neighbor);
                    }
                }
            }

            islands.Add(island);
        }

        if (islands.Count <= 1) return;

        // Find Main Body island (Heart/Core priority)
        List<PhysicsCell> mainIsland = null!;
        int maxScore = -1;

        foreach (var island in islands)
        {
            int score = island.Count;
            foreach (var c in island)
            {
                if (c.Type == CellType.Heart) score += 1000;
                if (c.HexPosition == Vector2I.Zero) score += 500;
            }

            if (score > maxScore)
            {
                maxScore = score;
                mainIsland = island;
            }
        }

        var mainSet = new HashSet<PhysicsCell>(mainIsland);

        // Move severed islands into severedCells list (no COM impact on Main Body)
        foreach (var island in islands)
        {
            if (island == mainIsland) continue;

            foreach (var severedCell in island)
            {
                severedCell.IsSevered = true;
                severedCells.Add(severedCell);
            }
        }

        // Main Body keeps ONLY mainIsland
        cells.Clear();
        cells.AddRange(mainIsland);
        cellSet.Clear();
        foreach (var c in mainIsland) cellSet.Add(c);

        // Sever springs connecting main body to severed cells
        for (int i = springs.Count - 1; i >= 0; i--)
        {
            var sp = springs[i];
            if (!mainSet.Contains(sp.CellA) || !mainSet.Contains(sp.CellB))
            {
                sp.CellA.ConnectedSprings.Remove(sp);
                sp.CellB.ConnectedSprings.Remove(sp);
                springs.RemoveAt(i);
            }
        }

        RecalculateSurfaceFlags();
        CreatureBuilder.CalculateCellSteeringWeights(this);
    }

    public void UpdateRenderInstances()
    {
        if (multiMeshInstance == null || multiMeshInstance.Multimesh == null) return;
        var mm = multiMeshInstance.Multimesh;

        int totalCount = cells.Count + severedCells.Count;
        if (mm.InstanceCount != totalCount)
        {
            mm.InstanceCount = totalCount;
        }

        // 1. Render Main Body Cells
        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            Color baseColor = CellProperties.Properties[cell.Type].DrawColor;

            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * cell.Health, baseColor.V * (0.3f + 0.7f * cell.Health), baseColor.A);

            float heatFactor = Mathf.Clamp((cell.Temperature - 40f) / 120f, 0f, 1f);
            Color heatGlowColor = new Color(1.0f, 0.3f, 0.05f);
            Color finalColor = healthColor.Lerp(heatGlowColor, heatFactor * 0.85f);

            float diameter = cell.Radius * 2.0f;
            Transform2D xform = new Transform2D(0f, new Vector2(diameter, diameter), 0f, cell.Position);

            mm.SetInstanceTransform2D(i, xform);
            mm.SetInstanceColor(i, finalColor);
        }

        // 2. Render Severed Decaying Cells (Grey & Fading out)
        for (int i = 0; i < severedCells.Count; i++)
        {
            var cell = severedCells[i];
            Color darkGrey = new Color(0.18f, 0.18f, 0.18f, cell.Health);

            float diameter = cell.Radius * 2.0f;
            Transform2D xform = new Transform2D(0f, new Vector2(diameter, diameter), 0f, cell.Position);

            int instanceIdx = cells.Count + i;
            mm.SetInstanceTransform2D(instanceIdx, xform);
            mm.SetInstanceColor(instanceIdx, darkGrey);
        }

        if (DebugDrawCellOrientations || DebugDrawRadialSprings)
        {
            QueueRedraw();
        }
    }

    public void RemoveCell(PhysicsCell cell)
    {
        cells.Remove(cell);
        cellSet.Remove(cell);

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
    
    public void ProcessPlayerWASDInput()
    {
        if (!IsPlayerControlled) return;

        float thrust = 0f;
        if (Input.IsKeyPressed(Key.W)) thrust += 1.0f;
        if (Input.IsKeyPressed(Key.S)) thrust -= 0.5f;

        float turn = 0f;
        if (Input.IsKeyPressed(Key.A)) turn -= 1.0f;
        if (Input.IsKeyPressed(Key.D)) turn += 1.0f;

        CurrentThrustInput = Mathf.Clamp(thrust, 0f, 1f);
        CurrentTurnInput = Mathf.Clamp(turn, -1f, 1f);
    }

    public void ApplySteeringForces()
    {
        if (cells.Count == 0) return;
        if (CurrentThrustInput <= 0f && Mathf.Abs(CurrentTurnInput) <= 0.01f) return;

        Vector2 com = GetCenterOfMass();
        Vector2 creatureForward = ForwardDirection;

        for (int i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var props = cell.Properties;

            // 1. Forward Thrust: Applied along creature heading
            if (CurrentThrustInput > 0f)
            {
                float swimForce = props.SwimSpeed * GlobalSwimSpeedMultiplier;
                cell.ApplyForce(creatureForward * CurrentThrustInput * swimForce);
            }

            // 2. Turning Torque: Tangential force weighted by head-to-tail gradient
            if (Mathf.Abs(CurrentTurnInput) > 0.01f)
            {
                Vector2 relativePos = cell.Position - com;
                float distFromCom = relativePos.Length();

                if (distFromCom > 0.001f)
                {
                    // Clockwise tangential vector relative to COM
                    Vector2 tangentialDir_CW = new Vector2(-relativePos.Y, relativePos.X) / distFromCom;

                    float turnForce = props.TurnSpeed * GlobalTurnSpeedMultiplier * 15.0f;
                
                    // MULTIPLY BY CELL STEERING WEIGHT (100% head -> 15% tail)
                    float weightedTurnForce = turnForce * cell.SteeringWeight;

                    cell.ApplyForce(tangentialDir_CW * CurrentTurnInput * weightedTurnForce * TurnSensitivity);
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

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, Creature creature, float restingLength = -1f, float maturity = 1.0f)
    {
        float length = (restingLength == -1f)
            ? cellA.LocalBlueprintPosition.DistanceTo(cellB.LocalBlueprintPosition)
            : restingLength;

        var propsA = CellProperties.Properties[cellA.Type];
        var propsB = CellProperties.Properties[cellB.Type];
        float baseStiffness = (propsA.Stiffness + propsB.Stiffness) / 2.0f;
        float effectiveStiffness = baseStiffness * creature.GlobalStiffnessMultiplier;

        var spring = new PhysicsSpring(cellA, cellB, length, effectiveStiffness, maturity);
        springs.Add(spring);

        cellA.ConnectedSprings.Add(spring);
        cellB.ConnectedSprings.Add(spring);

        long pairKey = GetPairKey(cellA.ID, cellB.ID);
        connectedCellPairs.Add(pairKey);
    }

    public void AddSpring(PhysicsCell cellA, PhysicsCell cellB, float restingLength, float baseStiffness, float maturity = 1.0f)
    {
        var spring = new PhysicsSpring(cellA, cellB, restingLength, baseStiffness, maturity);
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
    
    public override void _Process(double delta)
    {
        // Keep camera smoothly centered on the soft-body Center of Mass
        if (_isPlayerControlled && _playerCamera != null)
        {
            _playerCamera.GlobalPosition = GetCenterOfMass();
        }
    }
    
    public override void _UnhandledInput(InputEvent @event)
    {
        if (!_isPlayerControlled || _playerCamera == null) return;

        // --- Camera Zoom In / Zoom Out Controls ---
        if (@event is InputEventMouseButton wheelEvent && wheelEvent.Pressed)
        {
            Vector2 currentZoom = _playerCamera.Zoom;

            if (wheelEvent.ButtonIndex == MouseButton.WheelUp)
            {
                currentZoom *= 1.15f; // Zoom in
                GetViewport().SetInputAsHandled();
            }
            else if (wheelEvent.ButtonIndex == MouseButton.WheelDown)
            {
                currentZoom *= 0.85f; // Zoom out
                GetViewport().SetInputAsHandled();
            }

            // Clamp zoom between 0.3x (wide world view) and 2.5x (close up)
            float clampedX = Mathf.Clamp(currentZoom.X, 0.3f, 2.5f);
            float clampedY = Mathf.Clamp(currentZoom.Y, 0.3f, 2.5f);
            _playerCamera.Zoom = new Vector2(clampedX, clampedY);
        }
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