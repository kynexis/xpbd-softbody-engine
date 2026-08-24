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

        // --- STEP 1: Spatial Grid & Surface Cell Setup ---
        _profStopwatch.Restart();
        _spatialGrid.Clear();
        _allSurfaceCellIndices.Clear();

        int totalCellCount = Cells.Count;
        for (int i = 0; i < totalCellCount; i++)
        {
            if (Cells.IsSurfaceCell[i])
            {
                _spatialGrid.RegisterCell(i, Cells.Position[i]);
                _allSurfaceCellIndices.Add(i);
            }
        }

        Parallel.For(0, _creatures.Count, c =>
        {
            _creatures[c].UpdateCellOrientations(Cells);
        });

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
                var creature = _creatures[c];
                if (creature.IsPlayerControlled)
                {
                    creature.ProcessPlayerWASDInput(Cells);
                }
                creature.ApplySteeringForces(Cells);
            }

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
            Parallel.For(0, _allSurfaceCellIndices.Count, indexA =>
            {
                int cellA = _allSurfaceCellIndices[indexA];
                Vector2 posA = Cells.Position[cellA];
                int parentA = Cells.ParentCreatureId[cellA];
                float radiusA = Cells.Radius[cellA];
                float wA = Cells.InvMass[cellA];
                
                var (gridX, gridY) = _spatialGrid.GetGridCoords(posA);

                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int hash = _spatialGrid.GetHash(gridX + dx, gridY + dy);
                        int cellB = _spatialGrid.CellHead[hash];

                        while (cellB != -1)
                        {
                            if (cellA < cellB && parentA != Cells.ParentCreatureId[cellB])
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
                                        float collisionStiffness = 0.50f;
                                        Vector2 correctionA = direction * (overlap * collisionStiffness) * (wA / wSum);
                                        Vector2 correctionB = direction * (overlap * collisionStiffness) * (wB / wSum);

                                        Cells.Position[cellA] += correctionA;
                                        Cells.Position[cellB] -= correctionB;
                                    }

                                    float spikeDamageRate = 8.0f;

                                    if (Cells.Type[cellA] == CellType.Spike && Cells.Type[cellB] != CellType.Spike)
                                    {
                                        float dmg = spikeDamageRate * subDelta;
                                        Cells.Health[cellB] = MathF.Max(0f, Cells.Health[cellB] - dmg);
                                        Cells.DamageCooldownTimer[cellB] = 2.0f;
                                    }

                                    if (Cells.Type[cellB] == CellType.Spike && Cells.Type[cellA] != CellType.Spike)
                                    {
                                        float dmg = spikeDamageRate * subDelta;
                                        Cells.Health[cellA] = MathF.Max(0f, Cells.Health[cellA] - dmg);
                                        Cells.DamageCooldownTimer[cellA] = 2.0f;
                                    }
                                }
                            }
                            cellB = _spatialGrid.CellNext[cellB];
                        }
                    }
                }
            });
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            _profStopwatch.Restart();
            _forceManager.ApplyEnvironmentalForces(Cells, totalCellCount, SDF, Grid, TileSize, 1.0f);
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
                    dampingCoeff: 0.15f);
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
                creature.QueueFree();
                _creatures.RemoveAt(c);
                continue;
            }
        }
        _timeSystems = _profStopwatch.Elapsed.TotalMilliseconds;

        // --- STEP 4: Render Instance Transfers ---
        _profStopwatch.Restart();
        for (int c = 0; c < _creatures.Count; c++)
        {
            _creatures[c].UpdateRenderInstances(Cells);
        }
        _timeRenderDraw = _profStopwatch.Elapsed.TotalMilliseconds;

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
}