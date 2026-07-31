using Godot;

namespace SpaceSurvival.World;

[GlobalClass]
public partial class SpaceWorld : Node2D
{
    [Export] public Texture2D? BackgroundTexture { get; set; }

    private WorldGridManager _worldGrid = null!;
    private Camera2D _camera = null!;

    public override void _Ready()
    {
        SetupStarfieldBackground();

        _worldGrid = GetNodeOrNull<WorldGridManager>("WorldGridManager");
        if (_worldGrid == null)
        {
            _worldGrid = new WorldGridManager { Name = "WorldGridManager" };
            AddChild(_worldGrid);
        }

        SetupCamera();
    }

    private void SetupCamera()
    {
        _camera = new Camera2D
        {
            Name = "MainCamera",
            Enabled = true,
            Position = new Vector2(_worldGrid.GridWidth * _worldGrid.TileSize * 0.5f, _worldGrid.GridHeight * _worldGrid.TileSize * 0.5f),
            Zoom = new Vector2(1.2f, 1.2f)
        };
        AddChild(_camera);
    }

    private void SetupStarfieldBackground()
    {
        Texture2D texture = BackgroundTexture ?? GD.Load<Texture2D>("res://assets/Backgrounds/Starfield_05-1024x1024.png");
        if (texture == null) return;

        var parallax = new Parallax2D
        {
            Name = "StarfieldBackground",
            RepeatSize = new Vector2(texture.GetWidth(), texture.GetHeight()),
            RepeatTimes = 10,
            ScrollScale = new Vector2(0.3f, 0.3f),
            ZIndex = -100
        };

        var sprite = new Sprite2D
        {
            Texture = texture,
            Centered = false
        };

        parallax.AddChild(sprite);
        AddChild(parallax);
    }
}