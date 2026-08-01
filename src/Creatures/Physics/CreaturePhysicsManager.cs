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
    private readonly List<PhysicsCell> _allSurfaceCells = new(); // Flat list for multi-threaded collisions

    public WorldGridData Grid { get; private set; } = null!;
    public WorldSDFData SDF { get; private set; } = null!;
    public float TileSize { get; set; } = 16f;

    public IReadOnlyList<Creature> Creatures => _creatures;

    // Profiling Metrics
    private readonly Stopwatch _profStopwatch = new Stopwatch();
    private float _profTimer = 0f;
    private double _timeGridClear = 0;
    private double _timeSprings = 0;
    private double _timeCollisions = 0;
    private double _timeSDF = 0;
    private double _timePhysicsIntegration = 0;
    private double _timeOrientations = 0;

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

        CreatureBuilder.BuildCreatureFromData(creature, blueprint);

        Vector2 com = creature.GetCenterOfMass();
        Vector2 offset = localPosition - com;
        foreach (var cell in creature.Cells)
        {
            cell.Position += offset;
            cell.PreviousPosition += offset;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_creatures.Count == 0 || Grid == null || SDF == null) return;

        _profTimer += (float)delta;
        bool shouldReport = _profTimer >= 1.0f;

        // --- STEP 1: Spatial Grid & Surface Cell Setup ---
        _profStopwatch.Restart();
        _spatialGrid.Clear();
        _allSurfaceCells.Clear();

        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            if (creature.Cells.Count == 0) continue;

            var creatureCells = creature.Cells;
            for (int i = 0; i < creatureCells.Count; i++)
            {
                if (creatureCells[i].IsSurfaceCell)
                {
                    _spatialGrid.RegisterCell(creatureCells[i]);
                    _allSurfaceCells.Add(creatureCells[i]);
                }
            }

            creature.UpdateCellOrientations();
        }

        _timeGridClear = _profStopwatch.Elapsed.TotalMilliseconds;

        // --- STEP 2: Pure Substep Physical Simulation Loop ---
        int substeps = 4;
        float subDelta = (float)delta / substeps;

        _timeSprings = 0;
        _timeCollisions = 0;
        _timeSDF = 0;
        _timePhysicsIntegration = 0;

        for (int s = 0; s < substeps; s++)
        {
            // 2a. Steering & Velocity Prediction (Parallel)
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                if (creature.IsPlayerControlled)
                {
                    creature.ProcessPlayerWASDInput();
                }
                creature.ApplySteeringForces();
                
                var cells = creature.Cells;
                for (int i = 0; i < cells.Count; i++)
                {
                    cells[i].IntegrateVelocity(subDelta);
                }
            });
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2b. XPBD Internal Springs (Parallel)
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                creature.forceManager.ApplyRadialSpringForces(creature, subDelta);
            });
            _timeSprings += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2c. Inter-Creature Collisions (NOW FULLY MULTI-THREADED O(N) SWEEP)
            _profStopwatch.Restart();
            Parallel.For(0, _allSurfaceCells.Count, i =>
            {
                var cellA = _allSurfaceCells[i];
                var nearbyCells = _spatialGrid.GetNearbyCells(cellA);

                for (int j = 0; j < nearbyCells.Count; j++)
                {
                    var cellB = nearbyCells[j];

                    // Process pair ONLY if cellB belongs to a DIFFERENT creature
                    // and cellA.ID < cellB.ID (prevents duplicate checks & thread race conditions)
                    if (cellB == null || cellA.ParentCreature == cellB.ParentCreature || cellA.ID >= cellB.ID)
                        continue;

                    Vector2 axis = cellA.Position - cellB.Position;
                    float distanceSq = axis.LengthSquared();
                    if (distanceSq < 0.0001f) continue;

                    float minDistance = cellA.Radius + cellB.Radius;
                    float minDistanceSq = minDistance * minDistance;

                    if (distanceSq < minDistanceSq)
                    {
                        float distance = Mathf.Sqrt(distanceSq);
                        Vector2 direction = axis / distance;
                        float overlap = minDistance - distance;

                        float wA = 1f / cellA.Mass;
                        float wB = 1f / cellB.Mass;
                        float wSum = wA + wB;

                        if (wSum > 0f)
                        {
                            float collisionStiffness = 0.50f;
                            Vector2 correctionA = direction * (overlap * collisionStiffness) * (wA / wSum);
                            Vector2 correctionB = direction * (overlap * collisionStiffness) * (wB / wSum);

                            // Modify Position ONLY (XPBD rule)
                            cellA.Position += correctionA;
                            cellB.Position -= correctionB;
                        }
                    }
                }
            });
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2d. SDF Environmental Wall Forces (Parallel)
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                _creatures[c].forceManager.ApplyEnvironmentalForces(_creatures[c], SDF, Grid, TileSize);
            });
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2e. Velocity Derivation (Parallel)
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                var cells = creature.Cells;
                for (int i = 0; i < cells.Count; i++)
                {
                    cells[i].UpdateVelocityFromPosition(subDelta);
                }

                var severed = creature.SeveredCells;
                for (int i = 0; i < severed.Count; i++)
                {
                    severed[i].IntegrateVelocity(subDelta);
                }
            });
        }

        // --- STEP 3: System Updates & Segmentation ---
        _profStopwatch.Restart();
        for (int c = _creatures.Count - 1; c >= 0; c--)
        {
            var creature = _creatures[c];
            creature.systemsManager.UpdateFrameSystems(creature, ambientTemperature: 20.0f, false, (float)delta);

            bool cellDestroyed = false;

            for (int i = creature.Cells.Count - 1; i >= 0; i--)
            {
                var cell = creature.Cells[i];
                if (cell.Health <= 0f)
                {
                    creature.RemoveCell(cell);
                    cellDestroyed = true;
                }
            }

            if (cellDestroyed)
            {
                creature.CheckAndHandleSegmentation();
            }

            creature.RegrowBlueprintCells((float)delta);

            if (creature.Cells.Count == 0)
            {
                creature.QueueFree();
                _creatures.RemoveAt(c);
                continue;
            }

            creature.UpdateRenderInstances();
        }

        _timeOrientations = _profStopwatch.Elapsed.TotalMilliseconds;

        if (shouldReport)
        {
            _profTimer = 0f;
            int totalCells = _creatures.Count > 0 ? _creatures.Count * _creatures[0].Cells.Count : 0;
            GD.Print($"=== FULLY MULTI-THREADED XPBD ({_creatures.Count} Creatures | {totalCells} Cells) ===");
            GD.Print($"1. Setup & Steering    : {_timeGridClear:F2} ms");
            GD.Print($"2. XPBD Radial Springs : {_timeSprings:F2} ms");
            GD.Print($"3. Inter-Collisions    : {_timeCollisions:F2} ms");
            GD.Print($"4. SDF Wall Forces     : {_timeSDF:F2} ms");
            GD.Print($"5. Velocity Prediction : {_timePhysicsIntegration:F2} ms");
            GD.Print($"6. Frame Systems/Draw  : {_timeOrientations:F2} ms");
            GD.Print($"TOTAL SUBSTEP SIM TIME : {(_timeSprings + _timeCollisions + _timeSDF + _timePhysicsIntegration):F2} ms");
            GD.Print("=================================================");
        }
    }
}