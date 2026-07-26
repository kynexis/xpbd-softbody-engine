using Godot;
using SpaceSurvival.Grid;

namespace SpaceSurvival.World;

[GlobalClass]
public partial class SpaceWorld : Node2D
{
    [Export] public int AsteroidCount { get; set; } = 8;

    private ShipGridManager _ship = null!;

    public override void _Ready()
    {
        _ship = GetNodeOrNull<ShipGridManager>("ShipGridManager");
        if (_ship == null)
        {
            _ship = new ShipGridManager { Name = "ShipGridManager" };
            AddChild(_ship);
        }

        SpawnWorldAsteroids();
    }

    private void SpawnWorldAsteroids()
    {
        var rng = new RandomNumberGenerator();
        rng.Randomize();

        Vector2 shipCenter = new Vector2(_ship.GridWidth * _ship.TileSize * 0.5f, _ship.GridHeight * _ship.TileSize * 0.5f);

        for (int i = 0; i < AsteroidCount; i++)
        {
            var asteroid = new Asteroid
            {
                Name = $"Asteroid_{i}",
                GridWidth = rng.RandiRange(18, 28),
                GridHeight = rng.RandiRange(18, 28)
            };

            AddChild(asteroid);

            float angle = (Mathf.Tau / AsteroidCount) * i + rng.RandfRange(-0.15f, 0.15f);
            float dist = rng.RandfRange(320f, 520f); // Spawns outside the ship clear zone

            Vector2 asteroidHalfSize = new Vector2(asteroid.GridWidth * asteroid.TileSize * 0.5f, asteroid.GridHeight * asteroid.TileSize * 0.5f);
            Vector2 spawnPos = shipCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * dist - asteroidHalfSize;

            asteroid.GlobalPosition = spawnPos;
            asteroid.GenerateProcedural((int)rng.Randi());
        }
    }
}