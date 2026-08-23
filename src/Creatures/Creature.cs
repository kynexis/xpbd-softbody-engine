using System;
using System.Buffers;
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
    [Export]
    public float CellCollisionStiffness { get; set; } = 0.40f;

    [Export] public float WallCollisionStiffness { get; set; } = 0.35f;

    [ExportGroup("Locomotion & Drag")]
    [Export]
    public float GlobalSwimSpeedMultiplier { get; set; } = 1.0f;

    [Export] public float GlobalTurnSpeedMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalDragMultiplier { get; set; } = 1.0f;

    [ExportGroup("Global Property Multipliers")]
    [Export]
    public float GlobalMassMultiplier { get; set; } = 1.0f;

    [Export] public float GlobalRadiusMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalStiffnessMultiplier { get; set; } = 1.0f;
    [Export] public float GlobalUnbendMultiplier { get; set; } = 1.0f;

    [ExportGroup("Shape Matching Tuning")]
    [Export]
    public bool EnableShapeMatching { get; set; } = true;

    /// <summary>
    /// Shape matching compliance weight. 
    /// 0.05 = Soft & fluid | 0.15 = Firm & responsive | 0.40+ = Highly rigid
    /// </summary>
    [Export]
    public float ShapeMatchingWeight { get; set; } = 0.4f;

    [ExportGroup("Regrowth System")]
    [Export]
    public float BlueprintRegrowthDelay { get; set; } = 10.0f;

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
    [Export]
    public bool DebugDrawCellOrientations { get; set; }

    [Export] public bool DebugDrawRadialSprings { get; set; }

    public ClusterDataStore Clusters { get; } = new ClusterDataStore();

    // --- SoA Index Containers ---
    public int CreatureId { get; set; }
    public List<int> CellIndices { get; } = new();
    public List<int> SeveredCellIndices { get; } = new();

    public HashSet<int> CellIndexSet { get; } = new();
    public List<int> SpringIndices { get; } = new();
    public List<int> ConstraintIndices { get; } = new();
    private readonly HashSet<long> connectedCellPairs = new();

    private Camera2D _playerCamera;
    private bool _isPlayerControlled = false;

    public Vector2 BlueprintCenter { get; set; } = Vector2.Zero;
    public Dictionary<Vector2I, CellData> OriginalBlueprint { get; set; } = new();
    public SpatialGrid CollisionGrid { get; set; }

    public Team Team { get; set; } = Team.Neutral;

    private float CurrentThrustInput { get; set; }
    private float CurrentTurnInput { get; set; }

    private MultiMeshInstance2D multiMeshInstance;
    private float[] _multimeshBuffer = Array.Empty<float>();
    private static Shader cellCircleShader;

    private bool _prevDebugSprings = false;
    private bool _prevDebugOrientations = false;

    private float unifiedAngle = 0f;
    private float CurrentAngle => unifiedAngle - Mathf.Pi / 2f;
    private Vector2 ForwardDirection => Vector2.FromAngle(unifiedAngle - Mathf.Pi / 2f);

    #endregion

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

            // DISABLES INCORRECT FRUSTUM CULLING!
            // Tells Godot this MultiMesh covers a large world region so it never vanishes off-screen.
            CustomAabb = new Aabb(new Vector3(-100000f, -100000f, -100000f), new Vector3(200000f, 200000f, 200000f)),

            InstanceCount = 0
        };

        multiMeshInstance = new MultiMeshInstance2D
        {
            Name = "CellMultiMesh",
            Multimesh = multiMesh,
            Material = shaderMaterial,
            ShowBehindParent = true,
            ZIndex = -1,
            TopLevel = true
        };

        AddChild(multiMeshInstance);
    }

    public void RecalculateLocalCurls(CellDataStore cells)
    {
        int count = CellIndices.Count;
        if (count == 0) return;

        var existingHexes = new HashSet<Vector2I>();
        var cellIndexToLocalMap = new Dictionary<int, int>();

        for (int i = 0; i < count; i++)
        {
            int idx = CellIndices[i];
            existingHexes.Add(cells.HexPosition[idx]);
            cellIndexToLocalMap[idx] = i;
        }

        Vector2I[] hexNeighborDirections =
        {
            new(1, 0), new(-1, 0),
            new(0, 1), new(0, -1),
            new(1, -1), new(-1, 1)
        };

        // Rent zero-allocation temporary buffers from .NET ArrayPool
        Vector2[] rawCurls = ArrayPool<Vector2>.Shared.Rent(count);
        Vector2[] smoothedCurls = ArrayPool<Vector2>.Shared.Rent(count);

        try
        {
            // 1. Calculate open-sides curl vectors based on CURRENT surviving hex positions
            for (int i = 0; i < count; i++)
            {
                int cellIdx = CellIndices[i];
                Vector2I hexPos = cells.HexPosition[cellIdx];
                Vector2 openSum = Vector2.Zero;

                foreach (var dir in hexNeighborDirections)
                {
                    Vector2I neighborHex = hexPos + dir;
                    if (!existingHexes.Contains(neighborHex))
                    {
                        openSum += HexGrid.HexToWorld(dir);
                    }
                }

                if (openSum.LengthSquared() > 0.0001f)
                {
                    Vector2 outwardNormal = openSum.Normalized();
                    rawCurls[i] = new Vector2(-outwardNormal.Y, outwardNormal.X);
                }
                else
                {
                    rawCurls[i] = Vector2.Zero;
                }
            }

            // 2. Smooth / propagate to interior cells
            int passes = 2;
            for (int pass = 0; pass < passes; pass++)
            {
                for (int i = 0; i < count; i++)
                {
                    Vector2 sum = rawCurls[i];
                    float weight = 1.0f;

                    int cellIdx = CellIndices[i];
                    int neighborBase = cellIdx * 6;
                    int neighborCount = cells.NeighborCount[cellIdx];
                    for (int n = 0; n < neighborCount; n++)
                    {
                        int neighborCellIdx = cells.Neighbors[neighborBase + n];
                        if (cellIndexToLocalMap.TryGetValue(neighborCellIdx, out int neighborLocalIdx))
                        {
                            sum += rawCurls[neighborLocalIdx];
                            weight += 1.0f;
                        }
                    }

                    smoothedCurls[i] = sum / weight;
                }

                Array.Copy(smoothedCurls, rawCurls, count);
            }

            // 3. Store directly into CellDataStore!
            for (int i = 0; i < count; i++)
            {
                int cellIdx = CellIndices[i];
                cells.LocalCurl[cellIdx] = rawCurls[i].LengthSquared() > 0.0001f
                    ? rawCurls[i].Normalized()
                    : Vector2.Zero;
            }
        }
        finally
        {
            ArrayPool<Vector2>.Shared.Return(rawCurls);
            ArrayPool<Vector2>.Shared.Return(smoothedCurls);
        }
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
        int count = CellIndices.Count;
        if (count == 0) return Vector2.Zero;

        Vector2 totalPos = Vector2.Zero;
        float totalMass = 0f;

        for (int i = 0; i < count; i++)
        {
            int idx = CellIndices[i];
            float m = cells.Mass[idx];
            totalPos += cells.Position[idx] * m;
            totalMass += m;
        }

        return totalMass > 0.0001f ? totalPos / totalMass : Vector2.Zero;
    }

    public void UpdateCellOrientations(CellDataStore cells)
    {
        if (CellIndices.Count == 0) return;

        // Derive orientation purely from physical neighbor layout (no kinematic angle overrides)
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            Vector2 posA = cells.Position[idx];
            Vector2 bpA = cells.LocalBlueprintPosition[idx];

            int neighborBase = idx * 6;
            int neighborCount = cells.NeighborCount[idx];

            float sCross = 0f;
            float sDot = 0f;

            for (int n = 0; n < neighborCount; n++)
            {
                int nIdx = cells.Neighbors[neighborBase + n];
                Vector2 p = cells.LocalBlueprintPosition[nIdx] - bpA;
                Vector2 r = cells.Position[nIdx] - posA;

                sCross += p.X * r.Y - p.Y * r.X;
                sDot += p.X * r.X + p.Y * r.Y;
            }

            if (neighborCount > 0 && (Mathf.Abs(sCross) > 0.0001f || Mathf.Abs(sDot) > 0.0001f))
            {
                float localAngle = Mathf.Atan2(sCross, sDot);
                cells.Orientation[idx] = Vector2.FromAngle(localAngle - Mathf.Pi / 2f);
            }
            else if (cells.Velocity[idx].LengthSquared() > 0.01f)
            {
                cells.Orientation[idx] = cells.Velocity[idx].Normalized();
            }
        }

        // Update global unified angle for camera tracking based on average forward vector
        Vector2 avgFacing = Vector2.Zero;
        for (int i = 0; i < CellIndices.Count; i++)
        {
            avgFacing += cells.Orientation[CellIndices[i]];
        }

        if (avgFacing.LengthSquared() > 0.001f)
        {
            unifiedAngle = avgFacing.Angle() + Mathf.Pi / 2f;
        }
    }

    public void ApplySteeringForces(CellDataStore cells)
    {
        if (CellIndices.Count == 0) return;

        float turnInput = CurrentTurnInput; // -1.0 to +1.0
        float thrustInput = CurrentThrustInput; // 0.0 to 1.0

        // Length factor: longer creatures generate baseline forward propulsion while flexing/turning
        float lengthFactor = Mathf.Clamp(CellIndices.Count / 25.0f, 0.2f, 1.2f);
        float turnDrivenThrust = Mathf.Abs(turnInput) * 0.40f * lengthFactor;

        // Use whichever thrust is higher (player pressing W OR turning forward momentum)
        float effectiveThrust = Mathf.Max(thrustInput, turnDrivenThrust);

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            if (cells.Mass[idx] <= 0f) continue;

            CellTypeProperties props = CellProperties.Properties[cells.Type[idx]];

            // 1. Forward Thrust (Coupled to turning + length)
            if (effectiveThrust > 0f)
            {
                float swimForce = props.SwimSpeed * GlobalSwimSpeedMultiplier * effectiveThrust;
                Vector2 thrustForce = cells.Orientation[idx] * swimForce;
                cells.Acceleration[idx] += thrustForce * cells.InvMass[idx];
            }

            // 2. Local Curl Turning Force directly from CellDataStore
            if (Mathf.Abs(turnInput) > 0.01f)
            {
                Vector2 localCurl = cells.LocalCurl[idx]; // Direct SoA array access!
                if (localCurl.LengthSquared() > 0.0001f)
                {
                    float rotAngle = cells.Orientation[idx].Angle() + Mathf.Pi / 2f;
                    Vector2 worldCurl = localCurl.Rotated(rotAngle);

                    float headBonus = cells.SteeringWeight[idx] > 0.7f ? 1.8f : 1.0f;
                    float turnForceMag = props.SwimSpeed * GlobalTurnSpeedMultiplier * turnInput * headBonus;

                    Vector2 turnForce = worldCurl * turnForceMag;
                    cells.Acceleration[idx] += turnForce * cells.InvMass[idx];
                }
            }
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
    
    public void UpdateNeighborCache(CellDataStore cells)
    {
        Vector2I[] hexNeighborDirections =
        {
            new(1, 0), new(-1, 0),
            new(0, 1), new(0, -1),
            new(1, -1), new(-1, 1)
        };

        var existingCellMap = new Dictionary<Vector2I, int>();
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            existingCellMap[cells.HexPosition[idx]] = idx;
        }

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int cellA = CellIndices[i];
            Vector2I posA = cells.HexPosition[cellA];
            int neighborBase = cellA * 6;
            int neighborCount = 0;

            foreach (Vector2I dir in hexNeighborDirections)
            {
                Vector2I posB = posA + dir;
                if (existingCellMap.TryGetValue(posB, out int cellB))
                {
                    cells.Neighbors[neighborBase + neighborCount++] = cellB;
                }
            }

            cells.NeighborCount[cellA] = (byte)neighborCount;
        }
    }

    public void RegrowBlueprintCells(CellDataStore cells, SpringDataStore springs, float delta)
    {
        if (OriginalBlueprint == null || OriginalBlueprint.Count == 0) return;
        if (CellIndices.Count >= OriginalBlueprint.Count) return;

        CombatRegrowthTimer += delta;
        if (CombatRegrowthTimer < BlueprintRegrowthDelay) return;

        int regrownThisFrame = 0;
        int maxRegrowPerFrame = 1;

        Vector2I[] hexDirs = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, -1), new(-1, 1) };

        while (regrownThisFrame < maxRegrowPerFrame && CellIndices.Count < OriginalBlueprint.Count)
        {
            var existingCellMap = new Dictionary<Vector2I, int>();

            for (int i = 0; i < CellIndices.Count; i++)
            {
                int idx = CellIndices[i];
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

                    if (!existingCellMap.ContainsKey(neighborHex) &&
                        OriginalBlueprint.TryGetValue(neighborHex, out var cellData))
                    {
                        CellTypeProperties props = CellProperties.Properties[cellData.Type];

                        Vector2 blueprintPos = HexGrid.HexToWorld(cellData.HexPosition) - BlueprintCenter;

                        // NOTCH CENTERING: Average predicted spawn positions across ALL existing adjacent neighbors
                        Vector2 spawnPosSum = Vector2.Zero;
                        int validNeighborCount = 0;

                        foreach (var nDir in hexDirs)
                        {
                            Vector2I existingNeighborHex = neighborHex + nDir;
                            if (existingCellMap.TryGetValue(existingNeighborHex, out int nIdx))
                            {
                                Vector2 nBpOffset = blueprintPos - cells.LocalBlueprintPosition[nIdx];
                                float nAngle = cells.Orientation[nIdx].Angle() + Mathf.Pi / 2f;

                                spawnPosSum += cells.Position[nIdx] + nBpOffset.Rotated(nAngle);
                                validNeighborCount++;
                            }
                        }

                        Vector2 bpOffset = blueprintPos - cells.LocalBlueprintPosition[parentIdx];
                        float parentAngle = cells.Orientation[parentIdx].Angle() + Mathf.Pi / 2f;
                        Vector2 fallbackSpawnPos = cells.Position[parentIdx] + bpOffset.Rotated(parentAngle);

                        Vector2 spawnPos = (validNeighborCount > 0)
                            ? (spawnPosSum / validNeighborCount)
                            : fallbackSpawnPos;

                        int newCellIdx = cells.AddCell(spawnPos, blueprintPos, cellData.HexPosition, cellData.Type, props, CreatureId);

                        Vector2 parentVel = cells.Velocity[parentIdx];
                        cells.Velocity[newCellIdx] = parentVel;
                        cells.PreviousPosition[newCellIdx] = spawnPos - (parentVel * delta);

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
            UpdateNeighborCache(cells);
            RecalculateSurfaceFlags(cells);
            RecalculateLocalCurls(cells);
            RebuildClusters(cells);
        }
    }

    private void RebuildSpringsForCell(int newCellIdx, CellDataStore cells, SpringDataStore springs)
    {
        Vector2I[] hexNeighborDirections =
        {
            new(1, 0), new(-1, 0),
            new(0, 1), new(0, -1),
            new(1, -1), new(-1, 1)
        };

        var existingCellMap = new Dictionary<Vector2I, int>();
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            existingCellMap[cells.HexPosition[idx]] = idx;
        }

        // 2. FULL MATURITY (1.0) for tight, instant spring binding
        float regrownMaturity = 1.0f; 
        Vector2I newHex = cells.HexPosition[newCellIdx];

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
    
    public void RebuildClusters(CellDataStore cells)
    {
        Clusters.Clear();
        if (CellIndices.Count == 0) return;

        var existingCellMap = new Dictionary<Vector2I, int>();
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            existingCellMap[cells.HexPosition[idx]] = idx;
        }

        Vector2I[] hexNeighborDirections =
        {
            new(1, 0), new(-1, 0),
            new(0, 1), new(0, -1),
            new(1, -1), new(-1, 1)
        };

        var clusteredCells = new HashSet<int>();

        // 1. Generate staggered hex clusters
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            Vector2I hex = cells.HexPosition[idx];

            if (Math.Abs(hex.X + 2 * hex.Y) % 3 != 0) continue;

            var cluster = new List<int> { idx };
            foreach (Vector2I dir in hexNeighborDirections)
            {
                if (existingCellMap.TryGetValue(hex + dir, out int nIdx))
                {
                    cluster.Add(nIdx);
                }
            }

            if (cluster.Count >= 3)
            {
                Clusters.AddCluster(cluster, cells);
                for (int c = 0; c < cluster.Count; c++) clusteredCells.Add(cluster[c]);
            }
        }

        // 2. Orphan sweep so all regrown cells are covered
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            if (!clusteredCells.Contains(idx))
            {
                Vector2I hex = cells.HexPosition[idx];
                var orphanCluster = new List<int> { idx };

                foreach (Vector2I dir in hexNeighborDirections)
                {
                    if (existingCellMap.TryGetValue(hex + dir, out int nIdx))
                    {
                        orphanCluster.Add(nIdx);
                    }
                }

                if (orphanCluster.Count >= 2)
                {
                    Clusters.AddCluster(orphanCluster, cells);
                }
            }
        }
    }

    public void CheckAndHandleSegmentation(CellDataStore cells, SpringDataStore springs, IReadOnlyList<Creature> allCreatures = null)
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

                // Fast O(1) Neighbor Traversal using 1st-ring neighbor cache + pair lookup
                int neighborBase = current * 6;
                int neighborCount = cells.NeighborCount[current];

                for (int n = 0; n < neighborCount; n++)
                {
                    int neighbor = cells.Neighbors[neighborBase + n];

                    if (!visited.Contains(neighbor) && 
                        CellIndexSet.Contains(neighbor) && 
                        !cells.IsSevered[neighbor] && 
                        AreCellsConnected(current, neighbor)) // O(1) HashSet lookup!
                    {
                        visited.Add(neighbor);
                        queue.Enqueue(neighbor);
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

        var severedCells = new List<int>();
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            if (!mainSet.Contains(idx))
            {
                severedCells.Add(idx);
            }
        }

        foreach (int severedIdx in severedCells)
        {
            CellIndices.Remove(severedIdx);
            CellIndexSet.Remove(severedIdx);

            cells.IsSevered[severedIdx] = true;
            SeveredCellIndices.Add(severedIdx);

            for (int s = SpringIndices.Count - 1; s >= 0; s--)
            {
                int springIdx = SpringIndices[s];
                if (springs.CellAIndex[springIdx] == severedIdx || springs.CellBIndex[springIdx] == severedIdx)
                {
                    int lastSpringGlobalIdx = springs.Count - 1;
                    springs.RemoveSpringAtSwapPop(springIdx);

                    if (springIdx != lastSpringGlobalIdx)
                    {
                        RemapGlobalSpringIndex(lastSpringGlobalIdx, springIdx, allCreatures);
                    }

                    SpringIndices.RemoveAt(s);
                }
            }
        }

        RebuildClusters(cells);
        RecalculateSurfaceFlags(cells);
        RefreshConnectedCellPairs(springs);
    }

    public void UpdateRenderInstances(CellDataStore cells)
    {
        if (multiMeshInstance == null || multiMeshInstance.Multimesh == null) return;
        var mm = multiMeshInstance.Multimesh;

        int totalCount = CellIndices.Count + SeveredCellIndices.Count;
        if (totalCount == 0)
        {
            mm.InstanceCount = 0;
            return;
        }

        if (mm.InstanceCount != totalCount)
        {
            mm.InstanceCount = totalCount;
        }

        // 12 floats per instance (Transform2D + Color)
        int floatsPerInstance = 12;
        int requiredBufferSize = totalCount * floatsPerInstance;

        // Must be EXACT length for Godot's MultimeshSetBuffer check
        if (_multimeshBuffer.Length != requiredBufferSize)
        {
            _multimeshBuffer = new float[requiredBufferSize];
        }

        // 1. Main Body Cells (Direct World Positions!)
        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            int offset = i * floatsPerInstance;

            Vector2 worldPos = cells.Position[idx]; // Direct world position!
            float diameter = cells.Radius[idx] * 2.0f;

            Color baseColor = CellProperties.Properties[cells.Type[idx]].DrawColor;
            float health = cells.Health[idx];
            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * health, baseColor.V * (0.3f + 0.7f * health),
                baseColor.A);

            float heatFactor = Mathf.Clamp((cells.Temperature[idx] - 40f) / 120f, 0f, 1f);
            Color heatGlowColor = new Color(1.0f, 0.3f, 0.05f);
            Color finalColor = healthColor.Lerp(heatGlowColor, heatFactor * 0.85f);

            // Transform2D row-major float layout: (x.x, y.x, pad, origin.x, x.y, y.y, pad, origin.y)
            _multimeshBuffer[offset + 0] = diameter; // x.x
            _multimeshBuffer[offset + 1] = 0f; // y.x
            _multimeshBuffer[offset + 2] = 0f; // pad
            _multimeshBuffer[offset + 3] = worldPos.X; // origin.x

            _multimeshBuffer[offset + 4] = 0f; // x.y
            _multimeshBuffer[offset + 5] = diameter; // y.y
            _multimeshBuffer[offset + 6] = 0f; // pad
            _multimeshBuffer[offset + 7] = worldPos.Y; // origin.y

            // Color (R, G, B, A)
            _multimeshBuffer[offset + 8] = finalColor.R;
            _multimeshBuffer[offset + 9] = finalColor.G;
            _multimeshBuffer[offset + 10] = finalColor.B;
            _multimeshBuffer[offset + 11] = finalColor.A;
        }

        // 2. Severed Decaying Cells (Direct World Positions!)
        int mainCellCount = CellIndices.Count;
        for (int i = 0; i < SeveredCellIndices.Count; i++)
        {
            int idx = SeveredCellIndices[i];
            int offset = (mainCellCount + i) * floatsPerInstance;

            Vector2 worldPos = cells.Position[idx];
            float diameter = cells.Radius[idx] * 2.0f;
            Color darkGrey = new Color(0.18f, 0.18f, 0.18f, cells.Health[idx]);

            _multimeshBuffer[offset + 0] = diameter;
            _multimeshBuffer[offset + 1] = 0f;
            _multimeshBuffer[offset + 2] = 0f;
            _multimeshBuffer[offset + 3] = worldPos.X;

            _multimeshBuffer[offset + 4] = 0f;
            _multimeshBuffer[offset + 5] = diameter;
            _multimeshBuffer[offset + 6] = 0f;
            _multimeshBuffer[offset + 7] = worldPos.Y;

            _multimeshBuffer[offset + 8] = darkGrey.R;
            _multimeshBuffer[offset + 9] = darkGrey.G;
            _multimeshBuffer[offset + 10] = darkGrey.B;
            _multimeshBuffer[offset + 11] = darkGrey.A;
        }

        // 3. Send exact packed float buffer to GPU in 1 C++ interop call
        RenderingServer.MultimeshSetBuffer(mm.GetRid(), _multimeshBuffer);

        if (DebugDrawCellOrientations || DebugDrawRadialSprings)
        {
            QueueRedraw();
        }
    }

    public void RemoveCell(int cellIndex, CellDataStore cells, SpringDataStore springs,
    ConstraintDataStore constraints, IReadOnlyList<Creature> allCreatures = null)
    {
        CellIndices.Remove(cellIndex);
        CellIndexSet.Remove(cellIndex);

        Clusters.RemoveInvalidClusters(CellIndexSet);

        for (int i = SpringIndices.Count - 1; i >= 0; i--)
        {
            int g = SpringIndices[i];
            if (springs.CellAIndex[g] == cellIndex || springs.CellBIndex[g] == cellIndex)
            {
                int lastSpringGlobalIdx = springs.Count - 1;
                springs.RemoveSpringAtSwapPop(g);

                if (g != lastSpringGlobalIdx)
                {
                    RemapGlobalSpringIndex(lastSpringGlobalIdx, g, allCreatures);
                }

                SpringIndices.RemoveAt(i);
            }
        }

        for (int i = ConstraintIndices.Count - 1; i >= 0; i--)
        {
            int g = ConstraintIndices[i];
            if (constraints.CellAIndex[g] == cellIndex || constraints.CellBIndex[g] == cellIndex ||
                constraints.CellCIndex[g] == cellIndex)
            {
                int lastConstraintGlobalIdx = constraints.Count - 1;
                constraints.RemoveConstraintAtSwapPop(g);

                if (g != lastConstraintGlobalIdx)
                {
                    ConstraintIndices.RemoveAt(i);
                }
                else
                {
                    ConstraintIndices.RemoveAt(i);
                }
            }
        }

        int lastMovedIndex = cells.RemoveAtSwapPop(cellIndex);

        if (cellIndex != lastMovedIndex && lastMovedIndex > 0)
        {
            cells.RemapCellIndex(lastMovedIndex, cellIndex);
            springs.RemapCellIndex(lastMovedIndex, cellIndex);

            int movedCellOwnerId = cells.ParentCreatureId[cellIndex];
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

            owner.RemapCellIndex(lastMovedIndex, cellIndex, constraints);

            // If the moved cell belonged to another creature, refresh that creature too
            if (owner != this)
            {
                owner.RefreshConnectedCellPairs(springs);
            }
        }

        // ALWAYS refresh THIS creature's connected cell pairs after cell/spring removal!
        RefreshConnectedCellPairs(springs);
    }
    
    public void RemoveSeveredCell(int cellIndex, CellDataStore cells, SpringDataStore springs,
    ConstraintDataStore constraints, IReadOnlyList<Creature> allCreatures = null, bool skipPairRefresh = false)
    {
        SeveredCellIndices.Remove(cellIndex);

        for (int i = SpringIndices.Count - 1; i >= 0; i--)
        {
            int g = SpringIndices[i];
            if (springs.CellAIndex[g] == cellIndex || springs.CellBIndex[g] == cellIndex)
            {
                int lastSpringGlobalIdx = springs.Count - 1;
                springs.RemoveSpringAtSwapPop(g);

                if (g != lastSpringGlobalIdx)
                {
                    RemapGlobalSpringIndex(lastSpringGlobalIdx, g, allCreatures);
                }

                SpringIndices.RemoveAt(i);
            }
        }

        for (int i = ConstraintIndices.Count - 1; i >= 0; i--)
        {
            int g = ConstraintIndices[i];
            if (constraints.CellAIndex[g] == cellIndex || constraints.CellBIndex[g] == cellIndex ||
                constraints.CellCIndex[g] == cellIndex)
            {
                int lastConstraintGlobalIdx = constraints.Count - 1;
                constraints.RemoveConstraintAtSwapPop(g);

                if (g != lastConstraintGlobalIdx)
                {
                    RemapGlobalConstraintIndex(lastConstraintGlobalIdx, g, allCreatures);
                }

                ConstraintIndices.RemoveAt(i);
            }
        }

        int lastMovedIndex = cells.RemoveAtSwapPop(cellIndex);

        if (cellIndex != lastMovedIndex && lastMovedIndex > 0)
        {
            cells.RemapCellIndex(lastMovedIndex, cellIndex);
            springs.RemapCellIndex(lastMovedIndex, cellIndex);

            int movedCellOwnerId = cells.ParentCreatureId[cellIndex];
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

            owner.RemapCellIndex(lastMovedIndex, cellIndex, constraints);

            if (owner != this && !skipPairRefresh)
            {
                owner.RefreshConnectedCellPairs(springs);
            }
        }

        if (!skipPairRefresh)
        {
            RefreshConnectedCellPairs(springs);
        }
    }
    
    private void RemapGlobalConstraintIndex(int oldGlobalIdx, int newGlobalIdx, IReadOnlyList<Creature> allCreatures)
    {
        int idx = ConstraintIndices.IndexOf(oldGlobalIdx);
        if (idx != -1)
        {
            ConstraintIndices[idx] = newGlobalIdx;
            return;
        }

        if (allCreatures != null)
        {
            for (int c = 0; c < allCreatures.Count; c++)
            {
                var other = allCreatures[c];
                if (other != this)
                {
                    int otherIdx = other.ConstraintIndices.IndexOf(oldGlobalIdx);
                    if (otherIdx != -1)
                    {
                        other.ConstraintIndices[otherIdx] = newGlobalIdx;
                        break;
                    }
                }
            }
        }
    }
    
    private void RemapGlobalSpringIndex(int oldGlobalIdx, int newGlobalIdx, IReadOnlyList<Creature> allCreatures)
    {
        int idx = SpringIndices.IndexOf(oldGlobalIdx);
        if (idx != -1)
        {
            SpringIndices[idx] = newGlobalIdx;
            return;
        }

        if (allCreatures != null)
        {
            for (int c = 0; c < allCreatures.Count; c++)
            {
                var other = allCreatures[c];
                if (other != this)
                {
                    int otherIdx = other.SpringIndices.IndexOf(oldGlobalIdx);
                    if (otherIdx != -1)
                    {
                        other.SpringIndices[otherIdx] = newGlobalIdx;
                        break;
                    }
                }
            }
        }
    }

    public void RemapCellIndex(int oldIndex, int newIndex, ConstraintDataStore constraints)
    {
        int idx = CellIndices.IndexOf(oldIndex);
        if (idx != -1) CellIndices[idx] = newIndex;

        int sIdx = SeveredCellIndices.IndexOf(oldIndex);
        if (sIdx != -1) SeveredCellIndices[sIdx] = newIndex;

        if (CellIndexSet.Contains(oldIndex))
        {
            CellIndexSet.Remove(oldIndex);
            CellIndexSet.Add(newIndex);
        }

        Clusters.RemapCellIndex(oldIndex, newIndex);
        constraints.RemapCellIndex(oldIndex, newIndex);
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

    public void AddSpring(int cellA, int cellB, float restingLength, float baseStiffness, SpringDataStore springs,
        float maturity = 1.0f)
    {
        int springIdx = springs.AddSpring(cellA, cellB, restingLength, baseStiffness, maturity);
        SpringIndices.Add(springIdx);
        connectedCellPairs.Add(GetPairKey(cellA, cellB));
    }

    public bool AreCellsConnected(int idA, int idB)
    {
        return connectedCellPairs.Contains(GetPairKey(idA, idB));
    }
    
    public void RefreshConnectedCellPairs(SpringDataStore springs)
    {
        connectedCellPairs.Clear();
        for (int i = 0; i < SpringIndices.Count; i++)
        {
            int s = SpringIndices[i];
            connectedCellPairs.Add(GetPairKey(springs.CellAIndex[s], springs.CellBIndex[s]));
        }
    }

    private static long GetPairKey(int idA, int idB)
    {
        int id1 = (idA < idB) ? idA : idB;
        int id2 = (idA < idB) ? idB : idA;
        return (long)id1 << 32 | (long)id2;
    }

    public override void _Process(double delta)
    {
        var parentManager = GetParent() as CreaturePhysicsManager ??
                            GetNodeOrNull<CreaturePhysicsManager>("../CreaturePhysicsManager");
        if (parentManager != null && CellIndices.Count > 0)
        {
            Vector2 com = GetCenterOfMass(parentManager.Cells);
            GlobalPosition = com; // Keep Creature Node2D centered on its physical Center of Mass

            if (_isPlayerControlled && _playerCamera != null)
            {
                _playerCamera.GlobalPosition = com;
            }
        }

        // Trigger redraw when debug toggles are active OR on the exact frame they turn OFF (to clear canvas)
        if (DebugDrawRadialSprings || DebugDrawCellOrientations || _prevDebugSprings || _prevDebugOrientations)
        {
            QueueRedraw();
            _prevDebugSprings = DebugDrawRadialSprings;
            _prevDebugOrientations = DebugDrawCellOrientations;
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

    public override void _Draw()
    {
        base._Draw();

        var parentManager = GetParent() as CreaturePhysicsManager ??
                            GetNodeOrNull<CreaturePhysicsManager>("../CreaturePhysicsManager");
        if (parentManager == null) return;

        var cells = parentManager.Cells;
        var springs = parentManager.Springs;

        // 1. Debug Draw Radial Springs
        if (DebugDrawRadialSprings)
        {
            for (int i = 0; i < SpringIndices.Count; i++)
            {
                int s = SpringIndices[i];
                int a = springs.CellAIndex[s];
                int b = springs.CellBIndex[s];

                if (a >= cells.Count || b >= cells.Count) continue;

                Vector2 posA = ToLocal(cells.Position[a]);
                Vector2 posB = ToLocal(cells.Position[b]);

                float restLen = springs.RestingLength[s];
                float currLen = cells.Position[a].DistanceTo(cells.Position[b]);
                float strain = (currLen - restLen) / Mathf.Max(restLen, 0.001f);

                Color springColor;
                if (Mathf.Abs(strain) < 0.03f)
                {
                    springColor = new Color(0f, 1f, 0f, 0.6f); // Green = Resting
                }
                else if (strain > 0f)
                {
                    float t = Mathf.Clamp(strain / 0.20f, 0f, 1f);
                    springColor = new Color(0f, 1f, 0f, 0.6f).Lerp(new Color(0f, 0.4f, 1f, 0.9f), t); // Blue = Tension
                }
                else
                {
                    float t = Mathf.Clamp(-strain / 0.20f, 0f, 1f);
                    springColor =
                        new Color(0f, 1f, 0f, 0.6f).Lerp(new Color(1f, 0.1f, 0.1f, 0.9f), t); // Red = Compression
                }

                DrawLine(posA, posB, springColor, 1.5f);
            }
        }

        // 2. Debug Draw Cell Orientations
        if (DebugDrawCellOrientations)
        {
            for (int i = 0; i < CellIndices.Count; i++)
            {
                int idx = CellIndices[i];
                Vector2 localPos = ToLocal(cells.Position[idx]);
                Vector2 orientation = cells.Orientation[idx];
                DrawLine(localPos, localPos + orientation * 12.0f, new Color(1f, 1f, 0f, 0.8f), 2.0f);
            }
        }
    }
}