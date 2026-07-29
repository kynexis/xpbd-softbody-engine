using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Godot;
using SpaceSurvival.Core;

namespace SpaceSurvival.Physics;

public partial class CreaturePhysicsManager : Node
{
    private readonly List<Creature> _creatures = new();
    private readonly SpatialGrid _spatialGrid = new SpatialGrid(8);

    public ShipGridData Grid { get; private set; } = null!;
    public ShipSDFData SDF { get; private set; } = null!;
    public float TileSize { get; set; } = 16f;
    public Node2D? TargetPlayer { get; set; }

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

    public void Initialize(ShipGridData grid, ShipSDFData sdf, float tileSize, Node2D? targetPlayer)
    {
        Grid = grid;
        SDF = sdf;
        TileSize = tileSize;
        TargetPlayer = targetPlayer;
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
            // 1. Check in-memory spawn data from editor
            if (dataBus.DataToSpawn != null && dataBus.DataToSpawn.Count > 0)
            {
                blueprint = dataBus.DataToSpawn;
            }
            // 2. Otherwise load saved player_creature.json from user storage
            else
            {
                blueprint = dataBus.LoadBlueprint("player_creature");
            }
        }

        // 3. Fallback to default hex grid if no saved file exists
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

        // --- STEP 1: Spatial Grid & High-Level Game Logic (ONCE per frame) ---
        _profStopwatch.Restart();
        _spatialGrid.Clear();

        Vector2 targetPos = TargetPlayer != null ? TargetPlayer.Position : Vector2.Zero;

        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            if (creature.Cells.Count == 0) continue;

            // 1a. Register ONLY surface cells into Spatial Grid
            var creatureCells = creature.Cells;
            for (int i = 0; i < creatureCells.Count; i++)
            {
                if (creatureCells[i].IsSurfaceCell)
                {
                    _spatialGrid.RegisterCell(creatureCells[i]);
                }
            }

            // 1b. Update Cell Orientations & Steering Target ONCE per frame
            creature.UpdateCellOrientations();
            creature.UpdateAISteering(targetPos);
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
            // 2a. Apply Steering & Velocity Prediction
            _profStopwatch.Restart();
            for (int c = 0; c < _creatures.Count; c++)
            {
                var creature = _creatures[c];
                creature.ApplySteeringForces();

                for (int i = 0; i < creature.Cells.Count; i++)
                {
                    creature.Cells[i].IntegrateVelocity(subDelta);
                }
            }
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2b. XPBD Internal Springs (Parallelized across CPU threads)
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                creature.forceManager.ApplyRadialSpringForces(creature, subDelta);
            });
            _timeSprings += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2c. Inter-Creature Collisions (Subsampled to Substep 0 ONLY - 120Hz)
            _profStopwatch.Restart();
            if (s == 0)
            {
                for (int c = 0; c < _creatures.Count; c++)
                {
                    _creatures[c].forceManager.ApplyCollisionForces(_creatures[c]);
                }
            }
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2d. SDF Environmental Wall Forces
            _profStopwatch.Restart();
            for (int c = 0; c < _creatures.Count; c++)
            {
                _creatures[c].forceManager.ApplyEnvironmentalForces(_creatures[c], SDF, Grid, TileSize);
            }
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2e. Velocity Derivation
            for (int c = 0; c < _creatures.Count; c++)
            {
                var creature = _creatures[c];
                for (int i = 0; i < creature.Cells.Count; i++)
                {
                    creature.Cells[i].UpdateVelocityFromPosition(subDelta);
                }
            }
        }

        // --- STEP 3: System Updates & GPU MultiMesh Buffer Update ---
        _profStopwatch.Restart();
        for (int c = 0; c < _creatures.Count; c++)
        {
            var creature = _creatures[c];
            creature.systemsManager.UpdateFrameSystems(creature, ambientTemperature: 20.0f, false, (float)delta);
            creature.UpdateRenderInstances();
        }

        _timeOrientations = _profStopwatch.Elapsed.TotalMilliseconds;

        if (shouldReport)
        {
            _profTimer = 0f;
            int totalCells = _creatures.Count > 0 ? _creatures.Count * _creatures[0].Cells.Count : 0;
            GD.Print($"=== OPTIMIZED XPBD PROFILER ({_creatures.Count} Creatures | {totalCells} Cells) ===");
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