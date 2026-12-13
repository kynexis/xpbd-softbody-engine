using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.World;

namespace SpaceSurvival.Creatures.Physics;

public partial class CreaturePhysicsManager : Node
{
    private readonly List<Creature> _creatures = new();
    private readonly SpatialGrid _spatialGrid = new SpatialGrid(4.0f, 32768, 16384);
    private readonly List<int> _allSurfaceCellIndices = new();

    // Central Data Stores (Structure of Arrays)
    public CellDataStore Cells { get; } = new CellDataStore(16384);
    public SpringDataStore Springs { get; } = new SpringDataStore(65536);
    public ConstraintDataStore Constraints { get; } = new ConstraintDataStore(65536);

    public WorldGridData Grid { get; private set; } = null!;
    public WorldSDFData SDF { get; private set; } = null!;
    public float TileSize { get; set; } = 16f;

    public IReadOnlyList<Creature> Creatures => _creatures;
    private readonly Dictionary<int, Creature> _creatureByIdMap = new();

    private int _nextCreatureId = 1;

    // Profiling Metrics
    private readonly Stopwatch _profStopwatch = new Stopwatch();
    private float _profTimer = 0f;
    private double _timeGridClear = 0;
    private double _timeSprings = 0;
    private double _timeCollisions = 0;
    private double _timeSDF = 0;
    private double _timePhysicsIntegration = 0;
    private double _timeSystems = 0;
    private double _timeRenderDraw = 0;

    private readonly CreatureForceManager _forceManager = new CreatureForceManager();
    private readonly CreatureSystemsManager _systemsManager = new CreatureSystemsManager();

    // Race-free collision accumulation buffers
    private Vector2[] _collisionCorrections = Array.Empty<Vector2>();
    private float[] _collisionDamage = Array.Empty<float>();

    // Global MultiMesh renderer for all cells across all creatures/debris
    private MultiMeshInstance2D _globalMultiMeshInstance = null!;
    private float[] _multimeshBuffer = Array.Empty<float>();
    private static Shader _cellCircleShader;
    private readonly Stopwatch _renderStopwatch = new Stopwatch();

    public override void _Ready()
    {
        SetupGlobalMultiMesh();
    }

    private void SetupGlobalMultiMesh()
    {
        if (_globalMultiMeshInstance != null) return;

        _cellCircleShader ??= new Shader
        {
            Code = @"
shader_type canvas_item;

void fragment() {
    vec2 center = vec2(0.5, 0.5);
    float dist = distance(UV, center);

    float aa = max(fwidth(dist) * 0.75, 0.005);
    float alpha = 1.0 - smoothstep(0.50 - aa, 0.50, dist);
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

        const int initialInstances = 256;
        var multiMesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform2D,
            UseColors = true,
            Mesh = new QuadMesh { Size = new Vector2(1f, 1f) },
            InstanceCount = initialInstances,
            VisibleInstanceCount = 0
        };

        _multimeshBuffer = new float[initialInstances * 12];

        _globalMultiMeshInstance = new MultiMeshInstance2D
        {
            Name = "GlobalCellMultiMesh",
            Multimesh = multiMesh,
            Material = new ShaderMaterial { Shader = _cellCircleShader },
            ShowBehindParent = true,
            ZIndex = -1,
            TopLevel = true
        };

        AddChild(_globalMultiMeshInstance);
    }

    public void Initialize(WorldGridData grid, WorldSDFData sdf, float tileSize)
    {
        Grid = grid;
        SDF = sdf;
        TileSize = tileSize;
    }

    public int GetNextCreatureId() => _nextCreatureId++;

    public void RegisterCreature(Creature creature)
    {
        if (!_creatures.Contains(creature))
        {
            _creatures.Add(creature);
            _creatureByIdMap[creature.CreatureId] = creature;
            creature.PhysicsManager = this;
        }
    }

    public void RemapGlobalSpringIndex(int oldGlobalIdx, int newGlobalIdx)
    {
        for (int c = 0; c < _creatures.Count; c++)
        {
            int idx = _creatures[c].SpringIndices.IndexOf(oldGlobalIdx);
            if (idx != -1)
            {
                _creatures[c].SpringIndices[idx] = newGlobalIdx;
                return;
            }
        }
    }

    public void RemapGlobalConstraintIndex(int oldGlobalIdx, int newGlobalIdx)
    {
        for (int c = 0; c < _creatures.Count; c++)
        {
            int idx = _creatures[c].ConstraintIndices.IndexOf(oldGlobalIdx);
            if (idx != -1)
            {
                _creatures[c].ConstraintIndices[idx] = newGlobalIdx;
                return;
            }
        }
    }

    public void SpawnCreature(Node2D parentNode, Vector2 localPosition)
    {
        var creature = new Creature
        {
            CreatureId = GetNextCreatureId(),
            Name = $"Creature_{_creatures.Count}",
            CollisionGrid = _spatialGrid,
            Team = Team.Enemy
        };

        parentNode.AddChild(creature);
        RegisterCreature(creature);

        var dataBus = GetNodeOrNull<SpaceSurvival.UI.CreatureDataBus>("/root/CreatureDataBus");
        Dictionary<Vector2I, CellData> blueprint = null;

        if (dataBus != null)
        {
            if (dataBus.DataToSpawn != null && dataBus.DataToSpawn.Count > 0)
            {
                blueprint = dataBus.DataToSpawn;
            }
            else
            {
                blueprint = dataBus.LoadBlueprint("player_creature");
            }
        }

        if (blueprint == null || blueprint.Count == 0)
        {
            blueprint = CreatureBuilder.CreateLargeBlueprint(5);
        }

        CreatureBuilder.BuildCreatureFromData(creature, blueprint, Cells, Springs, Constraints);

        Vector2 com = creature.GetCenterOfMass(Cells);
        Vector2 offset = localPosition - com;
        
        for (int i = 0; i < creature.CellIndices.Count; i++)
        {
            int idx = creature.CellIndices[i];
            Cells.Position[idx] += offset;
            Cells.PreviousPosition[idx] += offset;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        float clampedDelta = Mathf.Min((float)delta, 0.01666f);
        
        if (_creatures.Count == 0 || Grid == null || SDF == null) return;

        _profTimer += clampedDelta;
        bool shouldReport = _profTimer >= 1.0f;

        // --- STEP 1: Cell Orientations & Collision Buffer Capacity ---
        _profStopwatch.Restart();
        int totalCellCount = Cells.Count;
        if (_collisionCorrections.Length < Cells.Capacity)
        {
            _collisionCorrections = new Vector2[Cells.Capacity];
            _collisionDamage = new float[Cells.Capacity];
        }

        Parallel.For(0, _creatures.Count, c =>
        {
            _creatures[c].UpdateCellOrientations(Cells);
        });

        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            if (creature.IsPlayerControlled)
            {
                creature.ProcessPlayerWASDInput(Cells, clampedDelta);
            }
        }

        _timeGridClear = _profStopwatch.Elapsed.TotalMilliseconds;

        // --- STEP 2: Pure Substep Physical Simulation Loop ---
        int substeps = 4;
        float subDelta = clampedDelta / substeps;

        _timeSprings = 0;
        _timeCollisions = 0;
        _timeSDF = 0;
        _timePhysicsIntegration = 0;

        for (int s = 0; s < substeps; s++)
        {
            for (int c = 0; c < _creatures.Count; c++)
            {
                _creatures[c].ApplySteeringForces(Cells);
            }
            _forceManager.ApplyFluidDrag(Cells, totalCellCount, 1.0f);

            _profStopwatch.Restart();
            PhysicsSIMDKernels.IntegrateAndPredictParallelSIMD(Cells, totalCellCount, subDelta);
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];

                PhysicsSIMDKernels.ApplyRadialSpringForcesSIMD(
                    creature.SpringIndices, 
                    Springs, 
                    Cells, 
                    creature.GlobalStiffnessMultiplier, 
                    subDelta);

                PhysicsSIMDKernels.SolveAngularConstraintsSIMD(
                    creature.ConstraintIndices,
                    Constraints,
                    Cells,
                    creature.GlobalUnbendMultiplier,
                    subDelta);

                if (creature.EnableShapeMatching)
                {
                    PhysicsSIMDKernels.ApplyShapeMatchingSoA(
                        creature.Clusters, 
                        Cells, 
                        creature.ShapeMatchingWeight, 
                        subDelta);
                }
            });
            _timeSprings += _profStopwatch.Elapsed.TotalMilliseconds;

            _profStopwatch.Restart();
            _spatialGrid.Clear();
            _allSurfaceCellIndices.Clear();
            for (int i = 0; i < totalCellCount; i++)
            {
                if (Cells.IsSurfaceCell[i])
                {
                    _spatialGrid.RegisterCell(i, Cells.Position[i]);
                    _allSurfaceCellIndices.Add(i);
                }
            }

            const float collisionStiffness = 0.50f;
            const float spikeDamageRate = 8.0f;

            Parallel.For(0, _allSurfaceCellIndices.Count, indexA =>
            {
                int cellA = _allSurfaceCellIndices[indexA];
                Vector2 posA = Cells.Position[cellA];
                int parentA = Cells.ParentCreatureId[cellA];
                float radiusA = Cells.Radius[cellA];
                float wA = Cells.InvMass[cellA];
                CellType typeA = Cells.Type[cellA];

                Vector2 totalCorrectionA = Vector2.Zero;
                float totalDamageA = 0f;

                var (gridX, gridY) = _spatialGrid.GetGridCoords(posA);

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int hash = _spatialGrid.GetHash(gridX + dx, gridY + dy);
                        int cellB = _spatialGrid.CellHead[hash];

                        while (cellB != -1)
                        {
                            if (cellA != cellB && parentA != Cells.ParentCreatureId[cellB])
                            {
                                Vector2 axis = posA - Cells.Position[cellB];
                                float distSq = axis.LengthSquared();
                                float minDist = radiusA + Cells.Radius[cellB];

                                if (distSq < minDist * minDist && distSq > 0.0001f)
                                {
                                    float dist = MathF.Sqrt(distSq);
                                    Vector2 direction = axis / dist;
                                    float overlap = minDist - dist;

                                    float wB = Cells.InvMass[cellB];
                                    float wSum = wA + wB;

                                    if (wSum > 0f)
                                    {
                                        totalCorrectionA += direction * (overlap * collisionStiffness) * (wA / wSum);
                                    }

                                    if (Cells.Type[cellB] == CellType.Spike && typeA != CellType.Spike)
                                    {
                                        totalDamageA += spikeDamageRate * subDelta;
                                    }
                                }
                            }
                            cellB = _spatialGrid.CellNext[cellB];
                        }
                    }
                }

                _collisionCorrections[cellA] = totalCorrectionA;
                _collisionDamage[cellA] = totalDamageA;
            });

            for (int i = 0; i < _allSurfaceCellIndices.Count; i++)
            {
                int cell = _allSurfaceCellIndices[i];
                Vector2 corr = _collisionCorrections[cell];
                if (corr != Vector2.Zero)
                {
                    Cells.Position[cell] += corr;
                    _collisionCorrections[cell] = Vector2.Zero;
                }

                float dmg = _collisionDamage[cell];
                if (dmg > 0f)
                {
                    Cells.Health[cell] = MathF.Max(0f, Cells.Health[cell] - dmg);
                    Cells.DamageCooldownTimer[cell] = 2.0f;
                    _collisionDamage[cell] = 0f;
                }
            }
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            _profStopwatch.Restart();
            _forceManager.ResolveSDFWallCollisionsXPBD(Cells, totalCellCount, SDF, TileSize, subDelta);
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            PhysicsSIMDKernels.DeriveVelocitySIMD(Cells, totalCellCount, subDelta);

            // --- SPRING AXIS VELOCITY DAMPING PASS ---
            // Damps internal spring recoil oscillations without reducing overall swimming speed
            Parallel.For(0, _creatures.Count, c =>
            {
                PhysicsSIMDKernels.ApplySpringDampingSIMD(
                    _creatures[c].SpringIndices, 
                    Springs, 
                    Cells, 
                    subDelta,
                    dampingRate: 75.0f);
            });
        }

        // --- STEP 3: Debris Rotting Decay & System Updates ---
        _profStopwatch.Restart();
        _systemsManager.UpdateFrameSystems(
            Cells, 
            Springs, 
            _spatialGrid, 
            ambientTemperature: 20.0f, 
            clampedDelta, 
            _creatureByIdMap);

        // Debris Decay Pass
        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            if (creature.IsDebris)
            {
                creature.DebrisLifetimeTimer += clampedDelta;
                float decayDmg = creature.DebrisDecayRate * clampedDelta;

                for (int i = 0; i < creature.CellIndices.Count; i++)
                {
                    int cellIdx = creature.CellIndices[i];
                    Cells.Health[cellIdx] = MathF.Max(0f, Cells.Health[cellIdx] - decayDmg);
                }
            }
        }

        // Cell Destruction & Segmentation Check
        for (int c = _creatures.Count - 1; c >= 0; c--)
        {
            var creature = _creatures[c];
            bool cellDestroyed = false;

            for (int i = creature.CellIndices.Count - 1; i >= 0; i--)
            {
                int cellIdx = creature.CellIndices[i];
                if (Cells.Health[cellIdx] <= 0.001f)
                {
                    creature.RemoveCell(cellIdx, Cells, Springs, Constraints, Creatures);
                    cellDestroyed = true;
                }
            }

            if (cellDestroyed)
            {
                if (!creature.IsDebris)
                {
                    creature.CombatRegrowthTimer = 0f;
                }

                // Both living creatures AND debris chunks check for secondary segmentation!
                creature.CheckAndHandleSegmentation(Cells, Springs, Constraints, this);
                creature.RecalculateSurfaceFlags(Cells);
                creature.RecalculateLocalCurls(Cells);
            }

            if (!creature.IsDebris)
            {
                creature.RegrowBlueprintCells(Cells, Springs, clampedDelta);
            }

            if (creature.CellIndices.Count == 0)
            {
                _creatureByIdMap.Remove(creature.CreatureId);
                creature.QueueFree();
                _creatures.RemoveAt(c);
                continue;
            }
        }
        _timeSystems = _profStopwatch.Elapsed.TotalMilliseconds;

        if (shouldReport)
        {
            _profTimer = 0f;
            GD.Print($"=== SOFT-BODY PHYSICS ({_creatures.Count} Creatures/Debris | {totalCellCount} Cells) ===");
            GD.Print($"1. Setup & Steering    : {_timeGridClear:F2} ms");
            GD.Print($"2. XPBD Radial Springs : {_timeSprings:F2} ms");
            GD.Print($"3. Inter-Collisions    : {_timeCollisions:F2} ms");
            GD.Print($"4. SDF Wall Forces     : {_timeSDF:F2} ms");
            GD.Print($"5. Velocity Prediction : {_timePhysicsIntegration:F2} ms");
            GD.Print($"6a. C# Frame Systems   : {_timeSystems:F2} ms");
            GD.Print($"6b. MultiMesh Render   : {_timeRenderDraw:F2} ms");
            GD.Print($"TOTAL SUBSTEP SIM TIME : {(_timeSprings + _timeCollisions + _timeSDF + _timePhysicsIntegration):F2} ms");
            GD.Print("=================================================");
        }
    }

    public override void _Process(double delta)
    {
        _renderStopwatch.Restart();
        UpdateGlobalMultiMesh();
        _timeRenderDraw = _renderStopwatch.Elapsed.TotalMilliseconds;
    }

    private void UpdateGlobalMultiMesh()
    {
        if (_globalMultiMeshInstance == null || _globalMultiMeshInstance.Multimesh == null) return;
        var mm = _globalMultiMeshInstance.Multimesh;

        int totalCount = 0;
        for (int c = 0; c < _creatures.Count; c++)
        {
            totalCount += _creatures[c].CellIndices.Count;
        }

        if (totalCount == 0)
        {
            mm.VisibleInstanceCount = 0;
            return;
        }

        if (totalCount > mm.InstanceCount)
        {
            int newCapacity = Math.Max(256, mm.InstanceCount);
            while (newCapacity < totalCount) newCapacity *= 2;
            mm.InstanceCount = newCapacity;
        }

        mm.VisibleInstanceCount = totalCount;

        const int floatsPerInstance = 12;
        int requiredBufferSize = mm.InstanceCount * floatsPerInstance;
        if (_multimeshBuffer.Length != requiredBufferSize)
        {
            _multimeshBuffer = new float[requiredBufferSize];
        }

        Color rotColor = new Color(0.22f, 0.20f, 0.18f, 0.85f);
        Color heatGlowColor = new Color(1.0f, 0.35f, 0.05f);
        Color voltGlowColor = new Color(0.20f, 0.90f, 1.0f);

        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;

        int instanceIdx = 0;
        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            bool isDebris = creature.IsDebris;
            var cellIndices = creature.CellIndices;

            for (int i = 0; i < cellIndices.Count; i++)
            {
                int idx = cellIndices[i];
                int offset = instanceIdx * floatsPerInstance;
                instanceIdx++;

                Vector2 worldPos = Cells.Position[idx];
                float radius = Cells.Radius[idx];
                float diameter = radius * 2.0f;

                if (worldPos.X - radius < minX) minX = worldPos.X - radius;
                if (worldPos.Y - radius < minY) minY = worldPos.Y - radius;
                if (worldPos.X + radius > maxX) maxX = worldPos.X + radius;
                if (worldPos.Y + radius > maxY) maxY = worldPos.Y + radius;

                Color baseColor = CellProperties.Properties[Cells.Type[idx]].DrawColor;
                float health = Cells.Health[idx];

                if (isDebris)
                {
                    baseColor = baseColor.Lerp(rotColor, 1.0f - health);
                }

                // Desaturate and darken in RGB directly (avoids per-cell HSV conversions)
                float lum = baseColor.R * 0.299f + baseColor.G * 0.587f + baseColor.B * 0.114f;
                float brightness = 0.3f + 0.7f * health;
                float r = Mathf.Lerp(lum, baseColor.R, health) * brightness;
                float g = Mathf.Lerp(lum, baseColor.G, health) * brightness;
                float b = Mathf.Lerp(lum, baseColor.B, health) * brightness;
                Color healthColor = new Color(r, g, b, baseColor.A);

                float heatFactor = Mathf.Clamp((Cells.Temperature[idx] - 30f) / 140f, 0f, 1f);
                float voltFactor = Mathf.Clamp(Cells.Voltage[idx] / 20.0f, 0f, 1f);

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
        }

        mm.CustomAabb = new Aabb(
            new Vector3(minX, minY, -10f),
            new Vector3(MathF.Max(1f, maxX - minX), MathF.Max(1f, maxY - minY), 20f));

        RenderingServer.MultimeshSetBuffer(mm.GetRid(), _multimeshBuffer);
    }
}