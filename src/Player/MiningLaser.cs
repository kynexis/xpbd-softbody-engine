using Godot;
using SpaceSurvival.Grid;
using SpaceSurvival.World;
using SpaceSurvival.Physics;

namespace SpaceSurvival.Player;

public partial class MiningLaser : Node2D
{
    [Export] public float LaserRange { get; set; } = 450f;
    [Export] public float MiningDamagePerSec { get; set; } = 45f;
    [Export] public float LaserHeatPerSec { get; set; } = 40000f;

    private bool _isFiring = false;
    private Vector2 _beamStartPos;
    private Vector2 _beamEndPos;
    private PlayerController _player = null!;
    private ShipGridManager _shipManager = null!;
    private RigidBody2D _rigidBody = null!;

    public override void _Ready()
    {
        ZIndex = 20;
        _player = GetParent<PlayerController>();
        _rigidBody = _player.GetParent<RigidBody2D>();
        _shipManager = _rigidBody.GetParent<ShipGridManager>();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Engine.TimeScale == 0f || _player == null || _player.IsPiloting)
        {
            _isFiring = false;
            QueueRedraw();
            return;
        }

        _isFiring = Input.IsMouseButtonPressed(MouseButton.Left);

        if (!_isFiring)
        {
            QueueRedraw();
            return;
        }

        _beamStartPos = GlobalPosition;
        Vector2 mouseWorld = GetGlobalMousePosition();
        Vector2 dir = (mouseWorld - _beamStartPos).Normalized();
        _beamEndPos = _beamStartPos + dir * LaserRange;

        var spaceWorld = GetTree().CurrentScene as SpaceWorld ?? GetTree().Root.GetNodeOrNull<SpaceWorld>("SpaceWorld");

        float maxDist = _beamStartPos.DistanceTo(_beamEndPos);
        float stepSize = 3f;
        int totalSteps = Mathf.CeilToInt(maxDist / stepSize);

        bool hitFound = false;

        for (int i = 1; i <= totalSteps && !hitFound; i++)
        {
            Vector2 sampleWorldPos = _beamStartPos + dir * (i * stepSize);

            // 1. Check Creature Soft-Body Cells
            if (_shipManager != null && _shipManager.PhysicsManager != null)
            {
                var creatures = _shipManager.PhysicsManager.Creatures;
                Vector2 sampleShipLocal = _rigidBody.ToLocal(sampleWorldPos);

                for (int c = 0; c < creatures.Count && !hitFound; c++)
                {
                    var creature = creatures[c];
                    for (int j = 0; j < creature.Cells.Count; j++)
                    {
                        var cell = creature.Cells[j];
                        float distSq = sampleShipLocal.DistanceSquaredTo(cell.Position);
                        float hitRadius = cell.Radius;

                        if (distSq <= hitRadius * hitRadius)
                        {
                            // Pump thermal energy into the cell!
                            float heatAmount = (LaserHeatPerSec / cell.Properties.HeatCapacity) * (float)delta;
                            cell.Temperature += heatAmount;
                            cell.DamageCooldownTimer = 2.5f; // Delay biomass regrowth

                            _beamEndPos = sampleWorldPos;
                            hitFound = true;
                            break;
                        }
                    }
                }
            }

            if (hitFound) break;

            // 2. Check Ship Structure Tiles
            if (_rigidBody != null && _shipManager != null)
            {
                Vector2 shipLocal = _rigidBody.ToLocal(sampleWorldPos);
                int sgx = Mathf.FloorToInt(shipLocal.X / _shipManager.TileSize);
                int sgy = Mathf.FloorToInt(shipLocal.Y / _shipManager.TileSize);

                if (_shipManager.Grid.IsInBounds(sgx, sgy))
                {
                    var shipTile = _shipManager.Grid.GetTile(sgx, sgy);

                    if (!shipTile.IsEmpty && shipTile.TileTypeId != 2)
                    {
                        _beamEndPos = sampleWorldPos;
                        hitFound = true;
                        break;
                    }
                }
            }

            // 3. Check Asteroid Tiles
            if (spaceWorld != null)
            {
                foreach (Node child in spaceWorld.GetChildren())
                {
                    if (child is Asteroid asteroid)
                    {
                        if (asteroid.DamageTileAtWorldPos(sampleWorldPos, MiningDamagePerSec * (float)delta, out Vector2 hitTileWorld))
                        {
                            _beamEndPos = hitTileWorld;
                            hitFound = true;
                            break;
                        }
                    }
                }
            }
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!_isFiring) return;

        Vector2 localStart = ToLocal(_beamStartPos);
        Vector2 localEnd = ToLocal(_beamEndPos);

        DrawLine(localStart, localEnd, new Color(1f, 0.2f, 0.1f, 0.8f), 5f);
        DrawLine(localStart, localEnd, Colors.White, 2f);

        DrawCircle(localEnd, 5f, Colors.Orange);
        DrawCircle(localEnd, 2.5f, Colors.Yellow);
    }
}