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

        // --- STEP 1: Spatial Grid & High-Level Game Logic (ONCE per frame) ---
        _profStopwatch.Restart();
        _spatialGrid.Clear();

        Vector2 targetPos = TargetPlayer != null ? TargetPlayer.Position : Vector2.Zero;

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
                }
            }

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
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                creature.ApplySteeringForces();

                var cells = creature.Cells;
                for (int i = 0; i < cells.Count; i++)
                {
                    cells[i].IntegrateVelocity(subDelta);
                }
            });
            _timePhysicsIntegration += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2b. XPBD Internal Springs
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                creature.forceManager.ApplyRadialSpringForces(creature, subDelta);
            });
            _timeSprings += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2c. Inter-Creature & Player Collisions
            _profStopwatch.Restart();
            if (s == 0)
            {
                for (int c = 0; c < _creatures.Count; c++)
                {
                    _creatures[c].forceManager.ApplyCollisionForces(_creatures[c]);
                }
            }

            if (TargetPlayer != null)
            {
                for (int c = 0; c < _creatures.Count; c++)
                {
                    ApplyPlayerCreatureCollisions(_creatures[c], TargetPlayer);
                }
            }
            _timeCollisions += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2d. SDF Environmental Wall Forces
            _profStopwatch.Restart();
            Parallel.For(0, _creatures.Count, c =>
            {
                _creatures[c].forceManager.ApplyEnvironmentalForces(_creatures[c], SDF, Grid, TileSize);
            });
            _timeSDF += _profStopwatch.Elapsed.TotalMilliseconds;

            // 2e. Velocity Derivation & Position Integration
            Parallel.For(0, _creatures.Count, c =>
            {
                var creature = _creatures[c];
                var cells = creature.Cells;
                for (int i = 0; i < cells.Count; i++)
                {
                    cells[i].UpdateVelocityFromPosition(subDelta);
                }

                // Drift severed cells with momentum
                var severed = creature.SeveredCells;
                for (int i = 0; i < severed.Count; i++)
                {
                    severed[i].IntegrateVelocity(subDelta);
                }
            });
        }

        // --- STEP 3: System Updates, Segmentation Check & Long-Term Regrowth ---
        _profStopwatch.Restart();
        for (int c = _creatures.Count - 1; c >= 0; c--)
        {
            var creature = _creatures[c];
            creature.systemsManager.UpdateFrameSystems(creature, ambientTemperature: 20.0f, false, (float)delta);

            bool cellDestroyed = false;

            // Destroy dead or fully withered severed cells
            for (int i = creature.Cells.Count - 1; i >= 0; i--)
            {
                var cell = creature.Cells[i];
                if (cell.Health <= 0f)
                {
                    creature.RemoveCell(cell);
                    cellDestroyed = true;
                }
            }

            // Run graph split detection if cells died
            if (cellDestroyed)
            {
                creature.CheckAndHandleSegmentation();
            }

            // Long-term out-of-combat blueprint regrowth (~25s)
            creature.RegrowBlueprintCells((float)delta);

            // Despawn empty creatures
            if (creature.Cells.Count == 0)
            {
                creature.QueueFree();
                _creatures.RemoveAt(c);
                continue;
            }

            creature.UpdateRenderInstances();
        }

        _timeOrientations = _profStopwatch.Elapsed.TotalMilliseconds;

        // --- STEP 4: Profiling Console Report ---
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

    private void ApplyPlayerCreatureCollisions(Creature creature, Node2D playerNode)
    {
        if (playerNode is not SpaceSurvival.Player.PlayerController player) return;

        Vector2 playerPos = player.Position;
        float playerRadius = player.Radius;

        for (int i = 0; i < creature.Cells.Count; i++)
        {
            var cell = creature.Cells[i];
            if (!cell.IsSurfaceCell) continue;

            Vector2 axis = playerPos - cell.Position;
            float distSq = axis.LengthSquared();
            float minDist = playerRadius + cell.Radius;

            if (distSq < minDist * minDist && distSq > 0.0001f)
            {
                float dist = Mathf.Sqrt(distSq);
                Vector2 dir = axis / dist;
                float overlap = minDist - dist;

                player.Position += dir * overlap * 0.5f;
                cell.Position -= dir * overlap * 0.5f;

                if (creature.Team == Team.Enemy)
                {
                    player.Health = Mathf.Max(0f, player.Health - 0.08f);
                }
            }
        }
    }
}