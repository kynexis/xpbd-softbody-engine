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

    [ExportGroup("Shape Matching Tuning")]
    [Export] public bool EnableShapeMatching { get; set; } = true;
    [Export] public float ShapeMatchingWeight { get; set; } = 0.4f;

    [ExportGroup("Regrowth System")]
    [Export] public float BlueprintRegrowthDelay { get; set; } = 3.0f;
    public float CombatRegrowthTimer { get; set; } = 0f;

    [ExportGroup("Debris & Rot System")]
    [Export] public bool IsDebris { get; set; } = false;
    [Export] public float DebrisDecayRate { get; set; } = 0.06f;
    [Export] public float DebrisLifetimeTimer { get; set; } = 0f;

    [ExportGroup("Player Controls")]
    [Export]
    public bool IsPlayerControlled
    {
        get => _isPlayerControlled;
        set => SetPlayerControlled(value);
    }
    [Export] public float TurnSensitivity { get; set; } = 1.0f;

    [ExportGroup("Debug Visualizers")]
    [Export] public bool DrawThermalAoE { get; set; } = true;
    [Export] public bool DebugDrawCellOrientations { get; set; }
    [Export] public bool DebugDrawRadialSprings { get; set; }

    public ClusterDataStore Clusters { get; } = new ClusterDataStore();

    public int CreatureId { get; set; }
    public List<int> CellIndices { get; } = new();
    public HashSet<int> CellIndexSet { get; } = new();
    public List<int> SpringIndices { get; } = new();
    public List<int> ConstraintIndices { get; } = new();
    private readonly HashSet<long> connectedCellPairs = new();

    private Camera2D _playerCamera;
    private bool _isPlayerControlled = false;

    public Vector2 BlueprintCenter { get; set; } = Vector2.Zero;
    public Dictionary<Vector2I, CellData> OriginalBlueprint { get; set; } = new();
    public SpatialGrid CollisionGrid { get; set; }

    // Every creature starts as Neutral by default
    public Team Team { get; set; } = Team.Neutral;

    private float CurrentThrustInput { get; set; }
    private float CurrentTurnInput { get; set; }

    private MultiMeshInstance2D multiMeshInstance;
    private float[] _multimeshBuffer = Array.Empty<float>();
    private static Shader cellCircleShader;

    private bool _prevDebugSprings = false;
    private bool _prevDebugOrientations = false;

    private float unifiedAngle = 0f;

    #endregion

    public override void _Ready()
    {
        SetupMultiMesh();
    }

    public void SetPlayerControlled(bool enabled)
    {
        _isPlayerControlled = enabled;
        
        // Dynamic team assignment
        Team = enabled ? Team.Player : Team.Neutral;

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

    public void SetupMultiMesh()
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

    public void ProcessPlayerWASDInput(CellDataStore cells)
    {
        if (!IsPlayerControlled || IsDebris) return;

        float thrust = 0f;
        if (Input.IsKeyPressed(Key.W)) thrust += 1.0f;
        if (Input.IsKeyPressed(Key.S)) thrust -= 0.5f;

        float turn = 0f;
        if (Input.IsKeyPressed(Key.A)) turn -= 1.0f;
        if (Input.IsKeyPressed(Key.D)) turn += 1.0f;

        CurrentThrustInput = Mathf.Clamp(thrust, 0f, 1f);
        CurrentTurnInput = Mathf.Clamp(turn, -1f, 1f);

        // Continuous Hold-Type Ability Activation via Spacebar
        if (Input.IsKeyPressed(Key.Space))
        {
            float delta = (float)GetPhysicsProcessDeltaTime();
            for (int i = 0; i < CellIndices.Count; i++)
            {
                int idx = CellIndices[i];
                CellTypeProperties props = CellProperties.Properties[cells.Type[idx]];

                if (props.VoltageGenerationRate > 0f)
                {
                    cells.Voltage[idx] = Mathf.Min(cells.Voltage[idx] + props.VoltageGenerationRate * delta, props.MaxVoltage);
                }
            }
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
        if (CellIndices.Count == 0 || IsDebris) return;

        float turnInput = CurrentTurnInput;
        float thrustInput = CurrentThrustInput;

        float lengthFactor = Mathf.Clamp(CellIndices.Count / 25.0f, 0.2f, 1.2f);
        float turnDrivenThrust = Mathf.Abs(turnInput) * 0.40f * lengthFactor;

        float effectiveThrust = Mathf.Max(thrustInput, turnDrivenThrust);

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            if (cells.Mass[idx] <= 0f) continue;

            CellTypeProperties props = CellProperties.Properties[cells.Type[idx]];

            if (effectiveThrust > 0f)
            {
                float swimForce = props.SwimSpeed * GlobalSwimSpeedMultiplier * effectiveThrust;
                Vector2 thrustForce = cells.Orientation[idx] * swimForce;
                cells.Acceleration[idx] += thrustForce * cells.InvMass[idx];
            }

            if (Mathf.Abs(turnInput) > 0.01f)
            {
                Vector2 localCurl = cells.LocalCurl[idx];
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

    public void UpdateRenderInstances(CellDataStore cells)
    {
        if (multiMeshInstance == null || multiMeshInstance.Multimesh == null) return;
        var mm = multiMeshInstance.Multimesh;

        int totalCount = CellIndices.Count;
        if (totalCount == 0)
        {
            mm.InstanceCount = 0;
            return;
        }

        if (mm.InstanceCount != totalCount)
        {
            mm.InstanceCount = totalCount;
        }

        int floatsPerInstance = 12;
        int requiredBufferSize = totalCount * floatsPerInstance;

        if (_multimeshBuffer.Length != requiredBufferSize)
        {
            _multimeshBuffer = new float[requiredBufferSize];
        }

        Color rotColor = new Color(0.22f, 0.20f, 0.18f, 0.85f);

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int idx = CellIndices[i];
            int offset = i * floatsPerInstance;

            Vector2 worldPos = cells.Position[idx];
            float diameter = cells.Radius[idx] * 2.0f;

            Color baseColor = CellProperties.Properties[cells.Type[idx]].DrawColor;
            float health = cells.Health[idx];

            if (IsDebris)
            {
                baseColor = baseColor.Lerp(rotColor, 1.0f - health);
            }

            Color healthColor = Color.FromHsv(baseColor.H, baseColor.S * health, baseColor.V * (0.3f + 0.7f * health), baseColor.A);

            // Fiery Heat Glow
            float heatFactor = Mathf.Clamp((cells.Temperature[idx] - 30f) / 140f, 0f, 1f);
            Color heatGlowColor = new Color(1.0f, 0.35f, 0.05f);

            // Electric Cyan Voltage Glow
            float voltFactor = Mathf.Clamp(cells.Voltage[idx] / 20.0f, 0f, 1f);
            Color voltGlowColor = new Color(0.20f, 0.90f, 1.0f);

            Color finalColor = healthColor
                .Lerp(heatGlowColor, heatFactor * 0.85f)
                .Lerp(voltGlowColor, voltFactor * 0.75f);

            _multimeshBuffer[offset + 0] = diameter;
            _multimeshBuffer[offset + 1] = 0f;
            _multimeshBuffer[offset + 2] = 0f;
            _multimeshBuffer[offset + 3] = worldPos.X;

            _multimeshBuffer[offset + 4] = 0f;
            _multimeshBuffer[offset + 5] = diameter;
            _multimeshBuffer[offset + 6] = 0f;
            _multimeshBuffer[offset + 7] = worldPos.Y;

            _multimeshBuffer[offset + 8] = finalColor.R;
            _multimeshBuffer[offset + 9] = finalColor.G;
            _multimeshBuffer[offset + 10] = finalColor.B;
            _multimeshBuffer[offset + 11] = finalColor.A;
        }

        RenderingServer.MultimeshSetBuffer(mm.GetRid(), _multimeshBuffer);
    }

    public override void _Process(double delta)
    {
        var parentManager = GetParent() as CreaturePhysicsManager ??
                            GetNodeOrNull<CreaturePhysicsManager>("../CreaturePhysicsManager");
        if (parentManager != null && CellIndices.Count > 0)
        {
            Vector2 com = GetCenterOfMass(parentManager.Cells);
            GlobalPosition = com;

            if (_isPlayerControlled && _playerCamera != null)
            {
                _playerCamera.GlobalPosition = com;
            }
        }

        if (DrawThermalAoE || DebugDrawRadialSprings || DebugDrawCellOrientations || _prevDebugSprings || _prevDebugOrientations)
        {
            QueueRedraw();
            _prevDebugSprings = DebugDrawRadialSprings;
            _prevDebugOrientations = DebugDrawCellOrientations;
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
        Font defaultFont = ThemeDB.FallbackFont;

        // --- Thermal AoE Overlay (ONLY HeatPump cells emit/draw thermal fields!) ---
        if (DrawThermalAoE)
        {
            for (int i = 0; i < CellIndices.Count; i++)
            {
                int idx = CellIndices[i];

                if (cells.Type[idx] != CellType.HeatPump) continue;

                float volt = cells.Voltage[idx];
                if (volt > 0.1f)
                {
                    Vector2 localPos = ToLocal(cells.Position[idx]);
                    CellTypeProperties props = CellProperties.Properties[cells.Type[idx]];

                    // Visual radius driven smoothly by Voltage ratio (0.0 to 1.0)
                    float voltRatio = Mathf.Clamp(volt / props.MaxVoltage, 0.0f, 1.0f);
                    float heatRadius = Mathf.Lerp(20.0f, 120.0f, voltRatio);

                    float intensity = Mathf.Clamp(voltRatio, 0.20f, 0.80f);
                    Color auraColor = new Color(1.0f, 0.35f, 0.05f, intensity * 0.25f);
                    Color ringColor = new Color(1.0f, 0.50f, 0.10f, intensity * 0.75f);

                    DrawCircle(localPos, heatRadius, auraColor);
                    DrawArc(localPos, heatRadius, 0, Mathf.Tau, 32, ringColor, 2.0f);
                }
            }
        }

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

                Color springColor = (Mathf.Abs(strain) < 0.03f)
                    ? new Color(0f, 1f, 0f, 0.6f)
                    : (strain > 0f)
                        ? new Color(0f, 1f, 0f, 0.6f).Lerp(new Color(0f, 0.4f, 1f, 0.9f), Mathf.Clamp(strain / 0.20f, 0f, 1f))
                        : new Color(0f, 1f, 0f, 0.6f).Lerp(new Color(1f, 0.1f, 0.1f, 0.9f), Mathf.Clamp(-strain / 0.20f, 0f, 1f));

                DrawLine(posA, posB, springColor, 1.5f);
            }
        }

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

            float clampedX = Mathf.Clamp(currentZoom.X, 0.5f, 6.0f);
            float clampedY = Mathf.Clamp(currentZoom.Y, 0.5f, 6.0f);
            _playerCamera.Zoom = new Vector2(clampedX, clampedY);
        }
    }

    #region Helper Methods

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

        Vector2[] rawCurls = ArrayPool<Vector2>.Shared.Rent(count);
        Vector2[] smoothedCurls = ArrayPool<Vector2>.Shared.Rent(count);

        try
        {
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
        if (IsDebris || OriginalBlueprint == null || OriginalBlueprint.Count == 0) return;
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

    public void CheckAndHandleSegmentation(
        CellDataStore cells, 
        SpringDataStore springs, 
        ConstraintDataStore constraints,
        CreaturePhysicsManager physicsManager)
    {
        if (CellIndices.Count == 0) return;

        var visited = new HashSet<int>();
        var islands = new List<List<int>>();

        for (int i = 0; i < CellIndices.Count; i++)
        {
            int startIdx = CellIndices[i];
            if (visited.Contains(startIdx)) continue;

            var island = new List<int>();
            var queue = new Queue<int>();
            queue.Enqueue(startIdx);
            visited.Add(startIdx);

            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                island.Add(current);

                int neighborBase = current * 6;
                int neighborCount = cells.NeighborCount[current];

                for (int n = 0; n < neighborCount; n++)
                {
                    int neighbor = cells.Neighbors[neighborBase + n];

                    if (!visited.Contains(neighbor) && 
                        CellIndexSet.Contains(neighbor) && 
                        AreCellsConnected(current, neighbor))
                    {
                        visited.Add(neighbor);
                        queue.Enqueue(neighbor);
                    }
                }
            }
            islands.Add(island);
        }

        if (islands.Count <= 1) return;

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

        Node parentNode = GetParent();

        foreach (var island in islands)
        {
            if (island == mainIsland) continue;

            var islandCellSet = new HashSet<int>(island);

            var debris = new Creature
            {
                CreatureId = physicsManager.GetNextCreatureId(),
                Name = $"DebrisChunk_{physicsManager.Creatures.Count}",
                CollisionGrid = CollisionGrid,
                Team = Team.Neutral,
                IsDebris = true,
                GlobalMassMultiplier = GlobalMassMultiplier,
                GlobalRadiusMultiplier = GlobalRadiusMultiplier,
                GlobalStiffnessMultiplier = GlobalStiffnessMultiplier,
                GlobalUnbendMultiplier = GlobalUnbendMultiplier,
                ShapeMatchingWeight = ShapeMatchingWeight * 0.5f
            };

            if (parentNode != null)
            {
                parentNode.AddChild(debris);
            }
            physicsManager.RegisterCreature(debris);

            for (int i = 0; i < island.Count; i++)
            {
                int cellIdx = island[i];

                CellIndices.Remove(cellIdx);
                CellIndexSet.Remove(cellIdx);

                debris.CellIndices.Add(cellIdx);
                debris.CellIndexSet.Add(cellIdx);

                cells.ParentCreatureId[cellIdx] = debris.CreatureId;
                cells.IsSevered[cellIdx] = false;
            }

            for (int s = SpringIndices.Count - 1; s >= 0; s--)
            {
                int springIdx = SpringIndices[s];
                int cellA = springs.CellAIndex[springIdx];
                int cellB = springs.CellBIndex[springIdx];

                bool aInIsland = islandCellSet.Contains(cellA);
                bool bInIsland = islandCellSet.Contains(cellB);

                if (aInIsland && bInIsland)
                {
                    debris.SpringIndices.Add(springIdx);
                    SpringIndices.RemoveAt(s);
                }
                else if (aInIsland || bInIsland)
                {
                    int lastSpringGlobalIdx = springs.Count - 1;
                    springs.RemoveSpringAtSwapPop(springIdx);

                    if (springIdx != lastSpringGlobalIdx)
                    {
                        physicsManager.RemapGlobalSpringIndex(lastSpringGlobalIdx, springIdx);
                    }

                    SpringIndices.RemoveAt(s);
                }
            }

            for (int c = ConstraintIndices.Count - 1; c >= 0; c--)
            {
                int constraintIdx = ConstraintIndices[c];
                int cellA = constraints.CellAIndex[constraintIdx];
                int cellB = constraints.CellBIndex[constraintIdx];
                int cellC = constraints.CellCIndex[constraintIdx];

                bool aIn = islandCellSet.Contains(cellA);
                bool bIn = islandCellSet.Contains(cellB);
                bool cIn = islandCellSet.Contains(cellC);

                if (aIn && bIn && cIn)
                {
                    debris.ConstraintIndices.Add(constraintIdx);
                    ConstraintIndices.RemoveAt(c);
                }
                else if (aIn || bIn || cIn)
                {
                    int lastConstraintGlobalIdx = constraints.Count - 1;
                    constraints.RemoveConstraintAtSwapPop(constraintIdx);

                    if (constraintIdx != lastConstraintGlobalIdx)
                    {
                        physicsManager.RemapGlobalConstraintIndex(lastConstraintGlobalIdx, constraintIdx);
                    }

                    ConstraintIndices.RemoveAt(c);
                }
            }

            debris.RefreshConnectedCellPairs(springs);
            debris.RecalculateSurfaceFlags(cells);
            debris.RecalculateLocalCurls(cells);
            debris.RebuildClusters(cells);
            debris.SetupMultiMesh();
            debris.UpdateRenderInstances(cells);
        }

        RebuildClusters(cells);
        RecalculateSurfaceFlags(cells);
        RefreshConnectedCellPairs(springs);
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

            if (owner != this)
            {
                owner.RefreshConnectedCellPairs(springs);
            }
        }

        RefreshConnectedCellPairs(springs);
    }

    public void RemapGlobalConstraintIndex(int oldGlobalIdx, int newGlobalIdx, IReadOnlyList<Creature> allCreatures)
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

    public void RemapGlobalSpringIndex(int oldGlobalIdx, int newGlobalIdx, IReadOnlyList<Creature> allCreatures)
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

    #endregion
}