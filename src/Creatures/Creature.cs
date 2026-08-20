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

public struct AngularConstraint
{
    public int CellA;
    public int CellB;
    public int CellC;
    public float RestAngle;
    public float Stiffness;

    public AngularConstraint(int cellA, int cellB, int cellC, float restAngle, float stiffness)
    {
        CellA = cellA;
        CellB = cellB;
        CellC = cellC;
        RestAngle = restAngle;
        Stiffness = stiffness;
    }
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
    
    // --- SoA Index Containers ---
    public int CreatureId { get; set; }
    public List<int> CellIndices { get; } = new();
    public List<int> SeveredCellIndices { get; } = new();
    public HashSet<int> CellIndexSet { get; } = new();
    private readonly HashSet<long> connectedCellPairs = new();
    public List<int> SpringIndices { get; } = new();
    public List<AngularConstraint> AngularConstraints { get; } = new();

    private Camera2D _playerCamera;
    private bool _isPlayerControlled = false;
    
    public Dictionary<Vector2I, CellData> OriginalBlueprint { get; set; } = new();
    public SpatialGrid CollisionGrid { get; set; }
    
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
                    PositionSmoothingEnabled = true,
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

    public Vector2 GetCenterOfMass(CellDataStore cells)
    {
        if (CellIndices.Count == 0) return Vector2.Zero;
        Vector2 centerOfMass = Vector2.Zero;
        for (int i = 0; i < CellIndices.Count; i++)
        {
            centerOfMass += cells.Position[CellIndices[i]];
        }
        return centerOfMass / CellIndices.Count;
    }

    public void UpdateCellOrientations(CellDataStore cells)
    {
        if (CellIndices.Count == 0) return;

        Vector2 com = GetCenterOfMass(cells);
        float sCross = 0f;
        float sDot = 0f;

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            Vector2 p = cells.LocalBlueprintPosition[idx];
            Vector2 r = cells.Position[idx] - com;

            sCross += p.X * r.Y - p.Y * r.X;
            sDot += p.X * r.X + p.Y * r.Y;
        }

        if (Mathf.Abs(sCross) > 0.0001f || Mathf.Abs(sDot) > 0.0001f)
        {
            unifiedAngle = Mathf.Atan2(sCross, sDot);
        }

        Vector2 unifiedHeading = ForwardDirection;
        for (int i = 0; i < CellIndices.Count; i++)
        {
            cells.Orientation[CellIndices[i]] = unifiedHeading;
        }
    }

    public void ProcessPlayerWASDInput(CellDataStore cells)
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

    public void ApplySteeringForces(CellDataStore cells)
    {
        if (CellIndices.Count == 0) return;
        if (CurrentThrustInput <= 0f && Mathf.Abs(CurrentTurnInput) <= 0.01f) return;

        Vector2 com = GetCenterOfMass(cells);
        Vector2 creatureForward = ForwardDirection;

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            CellTypeProperties props = CellProperties.Properties[cells.Type[idx]];

            // 1. Forward Thrust
            if (CurrentThrustInput > 0f)
            {
                float swimForce = props.SwimSpeed * GlobalSwimSpeedMultiplier;
                Vector2 force = creatureForward * CurrentThrustInput * swimForce;
                if (cells.Mass[idx] > 0f)
                {
                    cells.Acceleration[idx] += force * cells.InvMass[idx];
                }
            }

            // 2. Turning Torque
            if (Mathf.Abs(CurrentTurnInput) > 0.01f)
            {
                Vector2 relativePos = cells.Position[idx] - com;
                float distFromCom = relativePos.Length();

                if (distFromCom > 0.001f)
                {
                    Vector2 tangentialDir_CW = new Vector2(-relativePos.Y, relativePos.X) / distFromCom;
                    float turnForce = props.TurnSpeed * GlobalTurnSpeedMultiplier * 15.0f;
                    float weightedTurnForce = turnForce * cells.SteeringWeight[idx];

                    Vector2 force = tangentialDir_CW * CurrentTurnInput * weightedTurnForce * TurnSensitivity;
                    if (cells.Mass[idx] > 0f)
                    {
                        cells.Acceleration[idx] += force * cells.InvMass[idx];
                    }
                }
            }
        }
    }

    public void RegrowBlueprintCells(CellDataStore cells, SpringDataStore springs, float delta)
    {
        if (OriginalBlueprint == null || OriginalBlueprint.Count == 0) return;
        if (CellIndices.Count >= OriginalBlueprint.Count) return;

        CombatRegrowthTimer += delta;
        if (CombatRegrowthTimer < BlueprintRegrowthDelay) return;

        int regrownThisFrame = 0;
        int maxRegrowPerFrame = 2;

        Vector2I[] hexDirs = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, -1), new(-1, 1) };

        while (regrownThisFrame < maxRegrowPerFrame && CellIndices.Count < OriginalBlueprint.Count)
        {
            var existingHexes = new HashSet<Vector2I>();
            var existingCellMap = new Dictionary<Vector2I, int>();

            for (int i = 0; i < CellIndices.Count; i++)
            {
                int idx = CellIndices[i];
                existingHexes.Add(cells.HexPosition[idx]);
                existingCellMap[cells.HexPosition[idx]] = idx;
            }

            bool spawnedOne = false;

            for (int i = 0; i < CellIndices.Count; i++)
            {
                int parentIdx = CellIndices[i];
                Vector2I parentHex = cells.HexPosition[parentIdx];

                foreach (var dir in hexDirs)
                {
                    Vector2I neighborHex = parentHex + dir;

                    if (!existingHexes.Contains(neighborHex) && OriginalBlueprint.TryGetValue(neighborHex, out var cellData))
                    {
                        CellTypeProperties props = CellProperties.Properties[cellData.Type];
                        Vector2 blueprintPos = HexGrid.HexToWorld(cellData.HexPosition);
                        Vector2 blueprintOffset = HexGrid.HexToWorld(dir);
                        Vector2 spawnPos = cells.Position[parentIdx] + blueprintOffset.Rotated(CurrentAngle);

                        int newCellIdx = cells.AddCell(spawnPos, blueprintPos, cellData.HexPosition, cellData.Type, props, CreatureId);
                        cells.Mass[newCellIdx] *= GlobalMassMultiplier;
                        cells.InvMass[newCellIdx] = cells.Mass[newCellIdx] > 0f ? 1.0f / cells.Mass[newCellIdx] : 0f;
                        cells.Radius[newCellIdx] *= GlobalRadiusMultiplier;

                        CellIndices.Add(newCellIdx);
                        CellIndexSet.Add(newCellIdx);

                        RebuildSpringsForCell(newCellIdx, cells, springs);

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
            RecalculateSurfaceFlags(cells);
            CreatureBuilder.CalculateCellSteeringWeights(this, cells);
        }
    }

    private void RebuildSpringsForCell(int newCellIdx, CellDataStore cells, SpringDataStore springs)
    {
        Vector2I[] hexNeighborDirections = {
            new(1, 0),  new(-1, 0),
            new(0, 1),  new(0, -1),
            new(1, -1), new(-1, 1)
        };

        var existingCellMap = new Dictionary<Vector2I, int>();
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            existingCellMap[cells.HexPosition[idx]] = idx;
        }

        float regrownMaturity = 0.25f;
        Vector2I newHex = cells.HexPosition[newCellIdx];

        // 1. Primary 1st-Neighbor Springs
        foreach (var dir in hexNeighborDirections)
        {
            Vector2I posB = newHex + dir;
            if (existingCellMap.TryGetValue(posB, out int cellB))
            {
                if (!AreCellsConnected(newCellIdx, cellB))
                {
                    AddSpring(newCellIdx, cellB, cells, springs, regrownMaturity);
                }
            }
        }

        // 2. 2nd-Neighbor Cross-Bracing Springs
        var cellsToCrossBrace = new List<int> { newCellIdx };
        foreach (var dir in hexNeighborDirections)
        {
            if (existingCellMap.TryGetValue(newHex + dir, out int nCell))
            {
                cellsToCrossBrace.Add(nCell);
            }
        }

        foreach (int centerIdx in cellsToCrossBrace)
        {
            List<int> validNeighbors = new List<int>();
            foreach (var dir in hexNeighborDirections)
            {
                if (existingCellMap.TryGetValue(cells.HexPosition[centerIdx] + dir, out int nCell))
                {
                    validNeighbors.Add(nCell);
                }
            }

            for (int i = 0; i < validNeighbors.Count; i++)
            {
                for (int j = i + 1; j < validNeighbors.Count; j++)
                {
                    int cellA = validNeighbors[i];
                    int cellC = validNeighbors[j];

                    if (AreCellsConnected(cellA, cellC)) continue;

                    float unbendA = CellProperties.Properties[cells.Type[cellA]].Unbend;
                    float unbendC = CellProperties.Properties[cells.Type[cellC]].Unbend;
                    float averageUnbend = (unbendA + unbendC) / 2.0f;
                    float effectiveStiffness = averageUnbend * GlobalUnbendMultiplier * 1f;

                    float restingLength = cells.LocalBlueprintPosition[cellA].DistanceTo(cells.LocalBlueprintPosition[cellC]);

                    AddSpring(cellA, cellC, restingLength, effectiveStiffness, springs, regrownMaturity);
                }
            }
        }

        // 3. 3rd-Neighbor Vertebral Spine Springs
        foreach (var dir in hexNeighborDirections)
        {
            Vector2I posD1 = newHex + (dir * 3);
            if (existingCellMap.TryGetValue(posD1, out int cellD1))
            {
                if (!AreCellsConnected(newCellIdx, cellD1))
                {
                    float unbendNew = CellProperties.Properties[cells.Type[newCellIdx]].Unbend;
                    float unbendD = CellProperties.Properties[cells.Type[cellD1]].Unbend;
                    float averageUnbend = (unbendNew + unbendD) / 2.0f;
                    float effectiveStiffness = averageUnbend * GlobalUnbendMultiplier * 0.70f;

                    float restingLength = cells.LocalBlueprintPosition[newCellIdx].DistanceTo(cells.LocalBlueprintPosition[cellD1]);

                    AddSpring(newCellIdx, cellD1, restingLength, effectiveStiffness, springs, regrownMaturity);
                }
            }
        }
    }

    public void RecalculateSurfaceFlags(CellDataStore cells)
    {
        Vector2I[] hexDirs = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, -1), new(-1, 1) };
        var existingHexes = new HashSet<Vector2I>();
        for (int i = 0; i < CellIndices.Count; i++) existingHexes.Add(cells.HexPosition[CellIndices[i]]);

        var ring1Hexes = new HashSet<Vector2I>();

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            int neighborCount = 0;
            foreach (var dir in hexDirs)
            {
                if (existingHexes.Contains(cells.HexPosition[idx] + dir)) neighborCount++;
            }
            if (neighborCount < 6) ring1Hexes.Add(cells.HexPosition[idx]);
        }

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            if (ring1Hexes.Contains(cells.HexPosition[idx]))
            {
                cells.IsSurfaceCell[idx] = true;
                continue;
            }

            bool isRing2 = false;
            foreach (var dir in hexDirs)
            {
                if (ring1Hexes.Contains(cells.HexPosition[idx] + dir))
                {
                    isRing2 = true;
                    break;
                }
            }
            cells.IsSurfaceCell[idx] = isRing2;
        }
    }

    public void CheckAndHandleSegmentation(CellDataStore cells, SpringDataStore springs)
    {
        if (CellIndices.Count == 0) return;

        var visited = new HashSet<int>();
        var islands = new List<List<int>>();

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int startIdx = CellIndices[i];
            if (visited.Contains(startIdx) || cells.IsSevered[startIdx]) continue;

            var island = new List<int>();
            var queue = new Queue<int>();
            queue.Enqueue(startIdx);
            visited.Add(startIdx);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                island.Add(current);

                for (int s = 0; s < springs.Count; s++)
                {
                    if (springs.CellAIndex[s] == current || springs.CellBIndex[s] == current)
                    {
                        int neighbor = (springs.CellAIndex[s] == current) ? springs.CellBIndex[s] : springs.CellAIndex[s];
                        if (!visited.Contains(neighbor) && CellIndexSet.Contains(neighbor) && !cells.IsSevered[neighbor])
                        {
                            visited.Add(neighbor);
                            queue.Enqueue(neighbor);
                        }
                    }
                }
            }

            islands.Add(island);
        }

        if (islands.Count <= 1) return;

        // Find Main Body island
        List<int> mainIsland = null!;
        int maxScore = -1;

        foreach (var island in islands)
        {
            int score = island.Count;
            foreach (int idx in island)
            {
                if (cells.Type[idx] == CellType.Heart) score += 1000;
                if (cells.HexPosition[idx] == Vector2I.Zero) score += 500;
            }

            if (score > maxScore)
            {
                maxScore = score;
                mainIsland = island;
            }
        }

        var mainSet = new HashSet<int>(mainIsland);

        // Move severed islands into SeveredCellIndices list
        foreach (var island in islands)
        {
            if (island == mainIsland) continue;

            foreach (int severedIdx in island)
            {
                cells.IsSevered[severedIdx] = true;
                SeveredCellIndices.Add(severedIdx);
            }
        }

        // Main Body keeps ONLY mainIsland
        CellIndices.Clear();
        CellIndices.AddRange(mainIsland);
        CellIndexSet.Clear();
        foreach (int idx in mainIsland) CellIndexSet.Add(idx);

        // Sever springs connecting main body to severed cells
        for (int i = springs.Count - 1; i >= 0; i--)
        {
            bool aInMain = mainSet.Contains(springs.CellAIndex[i]);
            bool bInMain = mainSet.Contains(springs.CellBIndex[i]);
            if (!aInMain || !bInMain)
            {
                springs.RemoveSpringAtSwapPop(i);
            }
        }

        // Sever angular constraints passing through severed cells
        for (int i = AngularConstraints.Count - 1; i >= 0; i--)
        {
            var constraint = AngularConstraints[i];
            if (!mainSet.Contains(constraint.CellA) || !mainSet.Contains(constraint.CellB) || !mainSet.Contains(constraint.CellC))
            {
                AngularConstraints.RemoveAt(i);
            }
        }

        RecalculateSurfaceFlags(cells);
        CreatureBuilder.CalculateCellSteeringWeights(this, cells);
    }

    public void UpdateRenderInstances(CellDataStore cells)
    {
        if (multiMeshInstance == null || multiMeshInstance.Multimesh == null) return;
        var mm = multiMeshInstance.Multimesh;

        int totalCount = CellIndices.Count + SeveredCellIndices.Count;
        if (mm.InstanceCount != totalCount)
        {
            mm.InstanceCount = totalCount;
        }

        // 1. Render Main Body Cells
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            Color baseColor = CellProperties.Properties[cells.Type[idx]].DrawColor;

            float health = cells.Health[idx];
            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * health, baseColor.V * (0.3f + 0.7f * health), baseColor.A);

            float heatFactor = Mathf.Clamp((cells.Temperature[idx] - 40f) / 120f, 0f, 1f);
            Color heatGlowColor = new Color(1.0f, 0.3f, 0.05f);
            Color finalColor = healthColor.Lerp(heatGlowColor, heatFactor * 0.85f);

            float diameter = cells.Radius[idx] * 2.0f;
            Transform2D xform = new Transform2D(0f, new Vector2(diameter, diameter), 0f, cells.Position[idx]);

            mm.SetInstanceTransform2D(i, xform);
            mm.SetInstanceColor(i, finalColor);
        }

        // 2. Render Severed Decaying Cells
        for (int i = 0; i < SeveredCellIndices.Count; i++)
        {
            int idx = SeveredCellIndices[i];
            Color darkGrey = new Color(0.18f, 0.18f, 0.18f, cells.Health[idx]);

            float diameter = cells.Radius[idx] * 2.0f;
            Transform2D xform = new Transform2D(0f, new Vector2(diameter, diameter), 0f, cells.Position[idx]);

            int instanceIdx = CellIndices.Count + i;
            mm.SetInstanceTransform2D(instanceIdx, xform);
            mm.SetInstanceColor(instanceIdx, darkGrey);
        }

        if (DebugDrawCellOrientations || DebugDrawRadialSprings)
        {
            QueueRedraw();
        }
    }

    public void RemoveCell(int cellIndex, CellDataStore cells, SpringDataStore springs, IReadOnlyList<Creature> allCreatures = null)
    {
        CellIndices.Remove(cellIndex);
        CellIndexSet.Remove(cellIndex);

        // 1. Remove all radial springs attached to this cell
        for (int i = springs.Count - 1; i >= 0; i--)
        {
            if (springs.CellAIndex[i] == cellIndex || springs.CellBIndex[i] == cellIndex)
            {
                springs.RemoveSpringAtSwapPop(i);
            }
        }

        // 2. Remove all angular hinge constraints attached to this cell
        for (int i = AngularConstraints.Count - 1; i >= 0; i--)
        {
            var constraint = AngularConstraints[i];
            if (constraint.CellA == cellIndex || constraint.CellB == cellIndex || constraint.CellC == cellIndex)
            {
                AngularConstraints.RemoveAt(i);
            }
        }

        // 3. Swap-pop the cell in the global CellDataStore
        int lastMovedIndex = cells.RemoveAtSwapPop(cellIndex);

        // 4. Remap indices if a cell was moved from the end of the global store
        if (cellIndex != lastMovedIndex && lastMovedIndex > 0)
        {
            // Remap global spring references
            springs.RemapCellIndex(lastMovedIndex, cellIndex);

            // Find the creature that owns the moved cell via ParentCreatureId
            int movedCellOwnerId = cells.ParentCreatureId[cellIndex]; // The moved cell now lives at cellIndex
            Creature owner = this;

            if (movedCellOwnerId != CreatureId && allCreatures != null)
            {
                for (int c = 0; c < allCreatures.Count; c++)
                {
                    if (allCreatures[c].CreatureId == movedCellOwnerId)
                    {
                        owner = allCreatures[c];
                        break;
                    }
                }
            }

            // Remap cell & angular constraint indices on the owner creature
            owner.RemapCellIndex(lastMovedIndex, cellIndex);
        }

        if (multiMeshInstance != null && multiMeshInstance.Multimesh != null)
        {
            multiMeshInstance.Multimesh.InstanceCount = CellIndices.Count;
        }
    }

    public void RemapCellIndex(int oldIndex, int newIndex)
    {
        int idx = CellIndices.IndexOf(oldIndex);
        if (idx != -1) CellIndices[idx] = newIndex;
        if (CellIndexSet.Contains(oldIndex))
        {
            CellIndexSet.Remove(oldIndex);
            CellIndexSet.Add(newIndex);
        }

        for (int i = 0; i < AngularConstraints.Count; i++)
        {
            var constraint = AngularConstraints[i];
            bool modified = false;

            if (constraint.CellA == oldIndex) { constraint.CellA = newIndex; modified = true; }
            if (constraint.CellB == oldIndex) { constraint.CellB = newIndex; modified = true; }
            if (constraint.CellC == oldIndex) { constraint.CellC = newIndex; modified = true; }

            if (modified)
            {
                AngularConstraints[i] = constraint;
            }
        }
    }

    public void AddSpring(int cellA, int cellB, CellDataStore cells, SpringDataStore springs, float maturity = 1.0f)
    {
        float length = cells.LocalBlueprintPosition[cellA].DistanceTo(cells.LocalBlueprintPosition[cellB]);

        var propsA = CellProperties.Properties[cells.Type[cellA]];
        var propsB = CellProperties.Properties[cells.Type[cellB]];
        float baseStiffness = (propsA.Stiffness + propsB.Stiffness) / 2.0f;
        float effectiveStiffness = baseStiffness * GlobalStiffnessMultiplier;

        int springIdx = springs.AddSpring(cellA, cellB, length, effectiveStiffness, maturity);
        SpringIndices.Add(springIdx);
        connectedCellPairs.Add(GetPairKey(cellA, cellB));
    }

    public void AddSpring(int cellA, int cellB, float restingLength, float baseStiffness, SpringDataStore springs, float maturity = 1.0f)
    {
        int springIdx = springs.AddSpring(cellA, cellB, restingLength, baseStiffness, maturity);
        SpringIndices.Add(springIdx);
        connectedCellPairs.Add(GetPairKey(cellA, cellB));
    }

    public bool AreCellsConnected(int idA, int idB)
    {
        return connectedCellPairs.Contains(GetPairKey(idA, idB));
    }

    private static long GetPairKey(int idA, int idB)
    {
        int id1 = (idA < idB) ? idA : idB;
        int id2 = (idA < idB) ? idB : idA;
        return (long)id1 << 32 | (long)id2;
    }
    
    public override void _Process(double delta)
    {
        if (_isPlayerControlled && _playerCamera != null)
        {
            // Center camera using CreaturePhysicsManager's Cells store if assigned
            var parentManager = GetParent() as CreaturePhysicsManager ?? GetNodeOrNull<CreaturePhysicsManager>("../CreaturePhysicsManager");
            if (parentManager != null)
            {
                _playerCamera.GlobalPosition = GetCenterOfMass(parentManager.Cells);
            }
        }
    }
    
    public override void _UnhandledInput(InputEvent @event)
    {
        if (!_isPlayerControlled || _playerCamera == null) return;

        if (@event is InputEventMouseButton wheelEvent && wheelEvent.Pressed)
        {
            Vector2 currentZoom = _playerCamera.Zoom;

            if (wheelEvent.ButtonIndex == MouseButton.WheelUp)
            {
                currentZoom *= 1.15f;
                GetViewport().SetInputAsHandled();
            }
            else if (wheelEvent.ButtonIndex == MouseButton.WheelDown)
            {
                currentZoom *= 0.85f;
                GetViewport().SetInputAsHandled();
            }

            float clampedX = Mathf.Clamp(currentZoom.X, 0.3f, 2.5f);
            float clampedY = Mathf.Clamp(currentZoom.Y, 0.3f, 2.5f);
            _playerCamera.Zoom = new Vector2(clampedX, clampedY);
        }
    }
}