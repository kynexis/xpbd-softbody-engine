using Godot;
using SpaceSurvival.World;

namespace SpaceSurvival.Player;

public partial class MiningLaser : Node2D
{
    [Export] public float LaserRange { get; set; } = 450f;
    [Export] public float MiningDamagePerSec { get; set; } = 12f;

    private bool _isFiring = false;
    private Vector2 _beamStartPos;
    private Vector2 _beamEndPos;

    public override void _Ready()
    {
        ZIndex = 20; // Draw on top of world space objects
    }

    private SpaceWorld? FindSpaceWorld()
    {
        Node? current = this;
        while (current != null)
        {
            if (current is SpaceWorld world)
                return world;
            current = current.GetParent();
        }
        return GetTree().CurrentScene as SpaceWorld;
    }

    public override void _PhysicsProcess(double delta)
    {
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

        var spaceWorld = FindSpaceWorld();

        if (spaceWorld != null)
        {
            float maxDist = _beamStartPos.DistanceTo(_beamEndPos);
            float stepSize = 4f; // High precision sampling
            int totalSteps = Mathf.CeilToInt(maxDist / stepSize);

            bool hitFound = false;

            for (int i = 0; i <= totalSteps && !hitFound; i++)
            {
                Vector2 sampleWorldPos = _beamStartPos + dir * (i * stepSize);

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

        // Bright laser beam
        DrawLine(localStart, localEnd, new Color(1f, 0.2f, 0.1f, 0.8f), 5f);
        DrawLine(localStart, localEnd, Colors.White, 2f);

        // Impact spark
        DrawCircle(localEnd, 5f, Colors.Orange);
        DrawCircle(localEnd, 2.5f, Colors.Yellow);
    }
}