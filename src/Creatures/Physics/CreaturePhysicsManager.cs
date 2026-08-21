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
    private readonly SpatialGrid _spatialGrid = new SpatialGrid(8);
    private readonly List<int> _allSurfaceCellIndices = new(); 

    // Central Data Stores (Structure of Arrays)
    public CellDataStore Cells { get; } = new CellDataStore(16384);
    public SpringDataStore Springs { get; } = new SpringDataStore(65536);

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

        CreatureBuilder.BuildCreatureFromData(creature, blueprint, Cells, Springs);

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

        for (int c = 0; c < _creatures.Count; c++)
        {
            _creatures[c].UpdateCellOrientations(Cells);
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
            // 2a. Steering & Velocity Prediction (Parallel)
            _profStopwatch.Restart();
            
            for (int c = 0; c < _creatures.Count; c++)
            {
                var creature = _creatures[c];
                if (creature.IsPlayerControlled)
                {
                    creature.ProcessPlayerWASDInput(Cells);
                }
                creature.ApplySteeringForces(Cells);
            }

            Parallel.For(0, totalCellCount, i =>
            {
                if (Cells.Mass[i] <= 0f) return;

                Cells.Velocity[i] += Cells.Acceleration[i] * subDelta;
                Cells.Acceleration[i] = Vector2.Zero;
                Cells.Velocity[i] *= 0.999f;

                Cells.PreviousPosition[i] = Cells.Position[i];
                Cells.Position[i] += Cells.Velocity[i] * subDelta;
            });
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2b. XPBD Internal Springs & Angular Constraints
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];

                // 1. Radial Distance Springs
                _forceManager.ApplyRadialSpringForces(creature.SpringIndices, Springs, Cells, creature.GlobalStiffnessMultiplier, subDelta);

                // 2. Angular Hinge Constraints
                _forceManager.SolveAngularConstraints(creature.AngularConstraints, Cells, creature.GlobalUnbendMultiplier, subDelta);

                // 3. 2D PBD Shape Matching
                if (creature.EnableShapeMatching)
                {
                    for (int cl = 0; cl < creature.LocalClusters.Count; cl++)
                    {
                        _forceManager.ApplyShapeMatching(creature.LocalClusters[cl], Cells, creature.ShapeMatchingWeight, subDelta);
                    }
                }
            });
            _timeSprings += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2c. Inter-Creature Collisions (MULTI-THREADED SWEEP OVER SURFACE CELL INDICES)
            _profStopwatch.Restart();
            Parallel.For(0, _allSurfaceCellIndices.Count, indexA =>
            {
                int cellA = _allSurfaceCellIndices[indexA];
                var nearbyIndices = _spatialGrid.GetNearbyCells(Cells.Position[cellA]);

                for (int j = 0; j < nearbyIndices.Count; j++)
                {
                    int cellB = nearbyIndices[j];

                    if (cellA >= cellB || Cells.ParentCreatureId[cellA] == Cells.ParentCreatureId[cellB])
                        continue;

                    Vector2 axis = Cells.Position[cellA] - Cells.Position[cellB];
                    float distanceSq = axis.LengthSquared();
                    if (distanceSq < 0.0001f) continue;

                    float minDistance = Cells.Radius[cellA] + Cells.Radius[cellB];
                    float minDistanceSq = minDistance * minDistance;

                    if (distanceSq < minDistanceSq)
                    {
                        float distance = Mathf.Sqrt(distanceSq);
                        Vector2 direction = axis / distance;
                        float overlap = minDistance - distance;

                        float wA = Cells.InvMass[cellA];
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
                    }
                }
            });
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2d. SDF Environmental Wall Forces
            _profStopwatch.Restart();
            _forceManager.ApplyEnvironmentalForces(Cells, totalCellCount, SDF, Grid, TileSize, 1.0f);
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2e. Velocity Derivation
            Parallel.For(0, totalCellCount, i =>
            {
                if (subDelta > 0.00001f)
                {
                    Cells.Velocity[i] = (Cells.Position[i] - Cells.PreviousPosition[i]) / subDelta;
                }
            });
        }

        // --- STEP 3: System Updates & Segmentation ---
        _profStopwatch.Restart();
        _systemsManager.UpdateFrameSystems(Cells, Springs, ambientTemperature: 20.0f, clampedDelta);

        for (int c = _creatures.Count - 1; c >= 0; c--)
        {
            var creature = _creatures[c];
            bool cellDestroyed = false;

            for (int i = creature.CellIndices.Count - 1; i >= 0; i--)
            {
                int cellIdx = creature.CellIndices[i];
                if (Cells.Health[cellIdx] <= 0f)
                {
                    creature.RemoveCell(cellIdx, Cells, Springs, Creatures);
                    cellDestroyed = true;
                }
            }

            if (cellDestroyed)
            {
                creature.CheckAndHandleSegmentation(Cells, Springs);
                creature.RecalculateSurfaceFlags(Cells);
                creature.RecalculateLocalCurls(Cells);
            }

            creature.RegrowBlueprintCells(Cells, Springs, clampedDelta);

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