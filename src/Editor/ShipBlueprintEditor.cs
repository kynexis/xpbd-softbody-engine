using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Grid;

namespace SpaceSurvival.Editor;

[GlobalClass]
public partial class ShipBlueprintEditor : Node2D
{
    [Export] public int GridWidth { get; set; } = 32;
    [Export] public int GridHeight { get; set; } = 32;
    [Export] public float TileSize { get; set; } = 16f;

    public ShipBlueprint Blueprint { get; private set; } = null!;
    public Camera2D? TargetCamera { get; set; }

    private TileMapLayer _tileMap = null!;
    private EditorOverlay _overlay = null!;

    private ushort _selectedTileTypeId = 1;
    private bool _isSymmetryActive = true;
    private float _symmetryAxisX = 16f;

    public override void _Ready()
    {
        Blueprint = new ShipBlueprint(GridWidth, GridHeight);

        CreateTileMapLayer();
        CreateOverlay();
    }

    private void CreateTileMapLayer()
    {
        _tileMap = new TileMapLayer { Name = "EditorTileMap" };

        var texture = CreatePlaceholderTexture();
        var tileSet = new TileSet { TileSize = new Vector2I((int)TileSize, (int)TileSize) };
        var source = new TileSetAtlasSource
        {
            Texture = texture,
            TextureRegionSize = new Vector2I((int)TileSize, (int)TileSize)
        };

        for (int i = 0; i < 10; i++)
            source.CreateTile(new Vector2I(i, 0));

        tileSet.AddSource(source, 0);
        _tileMap.TileSet = tileSet;
        AddChild(_tileMap);
    }

    private ImageTexture CreatePlaceholderTexture()
    {
        int tileSize = (int)TileSize;
        int cols = 10;
        var image = Image.CreateEmpty(cols * tileSize, tileSize, false, Image.Format.Rgba8);

        var colors = new Color[]
        {
            new Color(0.1f, 0.1f, 0.15f, 0f),  // 0: transparent
            new Color(0.4f, 0.45f, 0.55f),      // 1: hull
            new Color(0.3f, 0.35f, 0.4f),       // 2: corridor
            new Color(0.6f, 0.5f, 0.2f),        // 3: generator
            new Color(0.2f, 0.5f, 0.3f),        // 4: vent
            new Color(0.9f, 0.3f, 0.1f),        // 5: Main Thruster (Orange)
            new Color(0.8f, 0.2f, 0.5f),        // 6: Reverse Thruster (Pink)
            new Color(0.2f, 0.6f, 0.9f),        // 7: Strafe Thruster (Blue)
            new Color(0.9f, 0.8f, 0.2f),        // 8: RCS Thruster (Yellow)
            new Color(0.1f, 0.8f, 0.8f),        // 9: Pilot Seat / Cockpit (Cyan)
        };

        for (int i = 0; i < cols; i++)
        {
            for (int y = 0; y < tileSize; y++)
                for (int x = 0; x < tileSize; x++)
                    image.SetPixel(i * tileSize + x, y, colors[i]);
        }

        return ImageTexture.CreateFromImage(image);
    }

    private void CreateOverlay()
    {
        _overlay = new EditorOverlay
        {
            GridWidth = GridWidth,
            GridHeight = GridHeight,
            TileSize = TileSize,
            ShowSymmetry = _isSymmetryActive,
            SymmetryAxisX = _symmetryAxisX
        };
        AddChild(_overlay);
    }

    public void LoadFromShipManager(ShipGridManager shipManager)
    {
        Blueprint.Clear();
        _tileMap.Clear();

        for (int y = 0; y < shipManager.GridHeight; y++)
        {
            for (int x = 0; x < shipManager.GridWidth; x++)
            {
                var tile = shipManager.Grid.GetTile(x, y);
                if (!tile.IsEmpty)
                {
                    ApplyTileToBlueprint(x, y, tile);
                }
            }
        }
    }

    public override void _Process(double delta)
    {
        Vector2 mousePos = GetLocalMousePosition();
        int gx = Mathf.FloorToInt(mousePos.X / TileSize);
        int gy = Mathf.FloorToInt(mousePos.Y / TileSize);

        _overlay.MouseGridPos = new Vector2I(gx, gy);
        _overlay.QueueRedraw();

        if (Input.IsMouseButtonPressed(MouseButton.Left))
        {
            PlaceTileAt(gx, gy, _selectedTileTypeId);
        }
        else if (Input.IsMouseButtonPressed(MouseButton.Right))
        {
            PlaceTileAt(gx, gy, 0);
        }
    }

    private void PlaceTileAt(int x, int y, ushort tileTypeId)
    {
        if (x < 0 || x >= GridWidth || y < 0 || y >= GridHeight) return;

        GridTile tile = tileTypeId switch
        {
            1 => GridTile.CreateHull(),
            2 => GridTile.CreateCorridor(),
            3 => GridTile.CreateGenerator(),
            4 => GridTile.CreateVent(),
            5 => GridTile.CreateThrusterMain(),
            6 => GridTile.CreateThrusterReverse(),
            7 => GridTile.CreateThrusterStrafe(),
            8 => GridTile.CreateRCS(),
            9 => GridTile.CreatePilotSeat(),
            _ => GridTile.Empty
        };

        ApplyTileToBlueprint(x, y, tile);

        if (_isSymmetryActive)
        {
            int mirroredX = Mathf.RoundToInt(2 * _symmetryAxisX - x - 1);
            if (mirroredX >= 0 && mirroredX < GridWidth)
            {
                ApplyTileToBlueprint(mirroredX, y, tile);
            }
        }
    }

    private void ApplyTileToBlueprint(int x, int y, GridTile tile)
    {
        Blueprint.SetTile(x, y, tile);
        Vector2I coords = new Vector2I(x, y);

        if (tile.IsEmpty)
            _tileMap.SetCell(coords, -1);
        else
            _tileMap.SetCell(coords, 0, new Vector2I(tile.TileTypeId, 0));
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed)
        {
            if (keyEvent.Keycode == Key.Key1) _selectedTileTypeId = 1;
            if (keyEvent.Keycode == Key.Key2) _selectedTileTypeId = 2;
            if (keyEvent.Keycode == Key.Key3) _selectedTileTypeId = 3;
            if (keyEvent.Keycode == Key.Key4) _selectedTileTypeId = 4;
            if (keyEvent.Keycode == Key.Key5) _selectedTileTypeId = 5;
            if (keyEvent.Keycode == Key.Key6) _selectedTileTypeId = 6;
            if (keyEvent.Keycode == Key.Key7) _selectedTileTypeId = 7;
            if (keyEvent.Keycode == Key.Key8) _selectedTileTypeId = 8;
            if (keyEvent.Keycode == Key.Key9) _selectedTileTypeId = 9; // Pilot Seat
            if (keyEvent.Keycode == Key.S)
            {
                _isSymmetryActive = !_isSymmetryActive;
                _overlay.ShowSymmetry = _isSymmetryActive;
                _overlay.QueueRedraw();
            }
        }

        if (@event is InputEventMouseMotion motionEvent && motionEvent.ButtonMask == MouseButtonMask.Middle)
        {
            if (TargetCamera != null)
            {
                TargetCamera.Position -= motionEvent.Relative / TargetCamera.Zoom;
            }
        }
    }

    public void ApplyToShipManager(ShipGridManager shipManager)
    {
        shipManager.Grid.ClearAll();

        foreach (var (pos, tile) in Blueprint.GetAllTiles())
        {
            shipManager.Grid.SetTile(pos.X, pos.Y, tile);
        }

        shipManager.SDF.RecalculateFull(shipManager.Grid);
        shipManager.SyncVisuals();
    }
}