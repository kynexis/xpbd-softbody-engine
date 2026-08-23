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

    private int _nextCreatureId = 1; // Unique ID counter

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

    public void SpawnCreature(Node2D parentNode, Vector2 localPosition)
    {
        var creature = new Creature
        {
            CreatureId = _nextCreatureId++, // Assign unique ID so collisions distinguish creatures!
            Name = $"Creature_{_creatures.Count}",
            CollisionGrid = _spatialGrid,
            Team = Team.Enemy
        };

        parentNode.AddChild(creature);
        _creatures.Add(creature);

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
        // Clamp delta to a maximum of 1/60th of a second (0.0166ms)
        // Prevents Godot physics spiral catch-up loops!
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
            // 2a. Steering Input
            for (int c = 0; c < _creatures.Count; c++)
            {
                var creature = _creatures[c];
                if (creature.IsPlayerControlled)
                {
                    creature.ProcessPlayerWASDInput(Cells);
                }
                creature.ApplySteeringForces(Cells);
            }

            // 2a-SIMD. Multi-Threaded SIMD Velocity & Position Prediction
            _profStopwatch.Restart();
            PhysicsSIMDKernels.IntegrateAndPredictParallelSIMD(Cells, totalCellCount, subDelta);
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2b. XPBD Internal Springs & Constraints (MULTI-THREADED + SIMD)
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];

                // 1. Radial Distance Springs (Per-Creature Parallel SIMD)
                PhysicsSIMDKernels.ApplyRadialSpringForcesSIMD(
                    creature.SpringIndices, 
                    Springs, 
                    Cells, 
                    creature.GlobalStiffnessMultiplier, 
                    subDelta);

                // 2. Angular Hinge Constraints (Per-Creature Parallel SIMD)
                PhysicsSIMDKernels.SolveAngularConstraintsSIMD(
                    creature.ConstraintIndices,
                    Constraints,
                    Cells,
                    creature.GlobalUnbendMultiplier,
                    subDelta);

                // 3. Ultra-Fast SoA 2D Shape Matching (Trig Hoisting + Precalculated Rest Offsets)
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

            // 2c. Inter-Creature Collisions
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

                                    // --- SPIKE CONTACT DAMAGE ---
                                    float spikeDamageRate = 8.0f; // Increased from 3.0f for punchy impact damage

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

            // 2d. SDF Environmental Wall Forces
            _profStopwatch.Restart();
            _forceManager.ApplyEnvironmentalForces(Cells, totalCellCount, SDF, Grid, TileSize, 1.0f);
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2e. Velocity Derivation
            PhysicsSIMDKernels.DeriveVelocitySIMD(Cells, totalCellCount, subDelta);
        }

        // --- STEP 3: System Updates & Segmentation ---
        _profStopwatch.Restart();
        _systemsManager.UpdateFrameSystems(Cells, Springs, ambientTemperature: 20.0f, clampedDelta);

        for (int c = _creatures.Count - 1; c >= 0; c--)
        {
            var creature = _creatures[c];
            bool cellDestroyed = false;

            // 1. Main body cells (processed immediately)
            for (int i = creature.CellIndices.Count - 1; i >= 0; i--)
            {
                int cellIdx = creature.CellIndices[i];
                if (Cells.Health[cellIdx] <= 0.001f)
                {
                    creature.RemoveCell(cellIdx, Cells, Springs, Constraints, Creatures);
                    cellDestroyed = true;
                }
            }

            // 2. Severed debris cells (Throttled max 15 per frame to prevent CPU spikes!)
            bool severedDestroyed = false;
            int debrisRemovedThisFrame = 0;
            int maxDebrisPerFrame = 15;

            for (int i = creature.SeveredCellIndices.Count - 1; i >= 0 && debrisRemovedThisFrame < maxDebrisPerFrame; i--)
            {
                int cellIdx = creature.SeveredCellIndices[i];
                if (Cells.Health[cellIdx] <= 0.001f)
                {
                    // Skip pair refresh inside loop
                    creature.RemoveSeveredCell(cellIdx, Cells, Springs, Constraints, Creatures, skipPairRefresh: true);
                    severedDestroyed = true;
                    debrisRemovedThisFrame++;
                }
            }

            // Refresh pairs ONCE after batch debris removal
            if (severedDestroyed)
            {
                creature.RefreshConnectedCellPairs(Springs);
            }

            if (cellDestroyed)
            {
                creature.CombatRegrowthTimer = 0f;
                creature.CheckAndHandleSegmentation(Cells, Springs, Creatures);
                creature.RecalculateSurfaceFlags(Cells);
                creature.RecalculateLocalCurls(Cells);
            }

            creature.RegrowBlueprintCells(Cells, Springs, clampedDelta);

            if (creature.CellIndices.Count == 0 && creature.SeveredCellIndices.Count == 0)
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
            GD.Print($"=== FULLY MULTI-THREADED XPBD SoA ({_creatures.Count} Creatures | {totalCellCount} Cells) ===");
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