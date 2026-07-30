using Godot;
using SpaceSurvival.Grid;

namespace SpaceSurvival.World;

[GlobalClass]
public partial class SpaceWorld : Node2D
{
    [Export] public int AsteroidCount { get; set; } = 8;
    [Export] public Texture2D? BackgroundTexture { get; set; }

    private ShipGridManager _ship = null!;

    public override void _Ready()
    {
        SetupStarfieldBackground();

        _ship = GetNodeOrNull<ShipGridManager>("ShipGridManager");
        if (_ship == null)
        {
            _ship = new ShipGridManager { Name = "ShipGridManager" };
            AddChild(_ship);
        }

        SpawnWorldAsteroids();
    }

    private void SetupStarfieldBackground()
    {
        Texture2D texture = BackgroundTexture ?? GD.Load<Texture2D>("res://assets/Backgrounds/Starfield_05-1024x1024.png");
        if (texture == null)
        {
            GD.PrintErr("[SpaceWorld] Failed to load starfield background texture!");
            return;
        }

        var parallax = new Parallax2D
        {
            Name = "StarfieldBackground",
            RepeatSize = new Vector2(texture.GetWidth(), texture.GetHeight()),
        
            // 10 = 10 tiles in each direction (21x21 grid = 21,504px x 21,504px)
            // Adjust higher if your camera zooms out even further!
            RepeatTimes = 10,
        
            // Parallax depth effect (scrolls at 30% camera speed)
            ScrollScale = new Vector2(0.3f, 0.3f),
        
            ZIndex = -100 // Keeps background behind world objects
        };

        var sprite = new Sprite2D
        {
            Texture = texture,
            Centered = false
        };

        parallax.AddChild(sprite);
        AddChild(parallax);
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
            float dist = rng.RandfRange(820f, 2820f);

            Vector2 asteroidHalfSize = new Vector2(asteroid.GridWidth * asteroid.TileSize * 0.5f, asteroid.GridHeight * asteroid.TileSize * 0.5f);
            Vector2 spawnPos = shipCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * dist - asteroidHalfSize;

            asteroid.GlobalPosition = spawnPos;
            asteroid.GenerateProcedural((int)rng.Randi());
        }
    }
}