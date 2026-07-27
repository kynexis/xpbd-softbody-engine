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

    // UI Controls
    private CanvasLayer _uiCanvasLayer = null!;
    private HBoxContainer _paletteContainer = null!;
    private Button _symmetryButton = null!;
    private Label _selectedTileLabel = null!;

    private ushort _selectedTileTypeId = 1;
    private bool _isSymmetryActive = true;
    private float _symmetryAxisX = 16f;

    public override void _Ready()
    {
        Blueprint = new ShipBlueprint(GridWidth, GridHeight);

        CreateTileMapLayer();
        CreateOverlay();
        BuildEditorUI();

        // Default to hidden
        SetEditorVisible(false);
    }

    public void SetEditorVisible(bool visible)
    {
        Visible = visible;
        ProcessMode = visible ? ProcessModeEnum.Always : ProcessModeEnum.Disabled;

        if (_uiCanvasLayer != null)
        {
            _uiCanvasLayer.Visible = visible;
        }
    }

    private ShipGridManager? GetShipGridManager()
    {
        return GetParent()?.GetParent() as ShipGridManager ?? GetParent() as ShipGridManager;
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

        for (int i = 0; i < 16; i++)
            source.CreateTile(new Vector2I(i, 0));

        tileSet.AddSource(source, 0);
        _tileMap.TileSet = tileSet;
        AddChild(_tileMap);
    }

    private ImageTexture CreatePlaceholderTexture()
    {
        int tileSize = (int)TileSize;
        int cols = 16;
        var image = Image.CreateEmpty(cols * tileSize, tileSize, false, Image.Format.Rgba8);

        var colors = new Color[]
        {
            new Color(0.1f, 0.1f, 0.15f, 0f),  // 0: transparent
            new Color(0.4f, 0.45f, 0.55f),      // 1: hull
            new Color(0.3f, 0.35f, 0.4f),       // 2: corridor
            new Color(0.6f, 0.5f, 0.2f),        // 3: generator
            new Color(0.2f, 0.5f, 0.3f),        // 4: vent
            new Color(0.9f, 0.3f, 0.1f),        // 5: Main Thruster
            new Color(0.8f, 0.2f, 0.5f),        // 6: Reverse Thruster
            new Color(0.2f, 0.6f, 0.9f),        // 7: Strafe Thruster
            new Color(0.9f, 0.8f, 0.2f),        // 8: RCS Thruster
            new Color(0.1f, 0.8f, 0.8f),        // 9: Pilot Seat
            new Color(0.45f, 0.38f, 0.3f),      // 10: Rock
            new Color(0.95f, 0.75f, 0.1f),      // 11: Ore
            new Color(0.1f, 0.7f, 0.3f),        // 12: Storage Container (Teal/Emerald)
            new Color(0.2f, 0.8f, 0.2f),        // 13: Battery (Bright Green)
            new Color(0.2f, 0.4f, 0.8f),        // 14: Life Support (Royal Blue)
            new Color(0.9f, 0.1f, 0.8f),        // 15: Airlock Door (Bright Magenta)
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

    private void BuildEditorUI()
    {
        _uiCanvasLayer = new CanvasLayer 
        { 
            Name = "EditorUICanvas",
            Layer = 100
        };
        AddChild(_uiCanvasLayer);

        var mainPanel = new PanelContainer();
        _uiCanvasLayer.AddChild(mainPanel);

        mainPanel.AnchorLeft = 0f;
        mainPanel.AnchorRight = 1f;
        mainPanel.AnchorTop = 1f;
        mainPanel.AnchorBottom = 1f;
        mainPanel.OffsetTop = -135f;
        mainPanel.OffsetBottom = 0f;
        mainPanel.OffsetLeft = 0f;
        mainPanel.OffsetRight = 0f;

        var vbox = new VBoxContainer();
        mainPanel.AddChild(vbox);

        // --- Row 1: Category Selection Tabs ---
        var categoryRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddChild(categoryRow);

        var btnStruct = new Button { Text = "  [ Structure ]  " };
        var btnFlight = new Button { Text = "  [ Flight & Power ]  " };
        var btnInterior = new Button { Text = "  [ Interior & Utility ]  " };

        categoryRow.AddChild(btnStruct);
        categoryRow.AddChild(btnFlight);
        categoryRow.AddChild(btnInterior);

        // --- Row 2: Selected Tool Label & Action Controls ---
        var toolRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddChild(toolRow);

        _selectedTileLabel = new Label { Text = " Selected: Hull Armor (1) " };
        _symmetryButton = new Button { Text = " Symmetry: ON (S) " };
        var applyButton = new Button { Text = " APPLY (B) " };

        _symmetryButton.Pressed += () => ToggleSymmetry();
        applyButton.Pressed += () => CloseEditorAndApply();

        toolRow.AddChild(_selectedTileLabel);
        toolRow.AddChild(_symmetryButton);
        toolRow.AddChild(applyButton);

        // --- Row 3: Tile Palette Buttons ---
        _paletteContainer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddChild(_paletteContainer);

        btnStruct.Pressed += () => ShowCategoryStructure();
        btnFlight.Pressed += () => ShowCategoryFlight();
        btnInterior.Pressed += () => ShowCategoryInterior();

        ShowCategoryStructure();
    }

    private void ShowCategoryStructure()
    {
        ClearPaletteButtons();
        AddTileButton("Hull Armor", 1);
        AddTileButton("Corridor", 2);
        AddTileButton("Airlock Door", 15);
        AddTileButton("Eraser (R-Click)", 0);
    }

    private void ShowCategoryFlight()
    {
        ClearPaletteButtons();
        AddTileButton("Main Thruster", 5);
        AddTileButton("Reverse Thruster", 6);
        AddTileButton("Strafe Thruster", 7);
        AddTileButton("RCS Steering", 8);
        AddTileButton("Generator", 3);
        AddTileButton("Battery (Capacity)", 13);
    }

    private void ShowCategoryInterior()
    {
        ClearPaletteButtons();
        AddTileButton("Pilot Seat", 9);
        AddTileButton("Storage Container", 12);
        AddTileButton("Life Support", 14);
        AddTileButton("Vent", 4);
    }

    private void ClearPaletteButtons()
    {
        foreach (Node child in _paletteContainer.GetChildren())
        {
            child.QueueFree();
        }
    }

    private void AddTileButton(string name, ushort tileTypeId)
    {
        var btn = new Button { Text = name };
        btn.Pressed += () => SelectTileType(name, tileTypeId);
        _paletteContainer.AddChild(btn);
    }

    private void SelectTileType(string name, ushort tileTypeId)
    {
        _selectedTileTypeId = tileTypeId;
        _selectedTileLabel.Text = $" Selected: {name} ({tileTypeId}) ";
    }

    private void ToggleSymmetry()
    {
        _isSymmetryActive = !_isSymmetryActive;
        _overlay.ShowSymmetry = _isSymmetryActive;
        _symmetryButton.Text = _isSymmetryActive ? " Symmetry: ON (S) " : " Symmetry: OFF (S) ";
        _overlay.QueueRedraw();
    }

    private void CloseEditorAndApply()
    {
        var shipManager = GetShipGridManager();
        if (shipManager != null)
        {
            shipManager.ToggleBuildMode();
        }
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
        if (!Visible) return;

        Vector2 mousePos = GetLocalMousePosition();
        int gx = Mathf.FloorToInt(mousePos.X / TileSize);
        int gy = Mathf.FloorToInt(mousePos.Y / TileSize);

        _overlay.MouseGridPos = new Vector2I(gx, gy);
        _overlay.QueueRedraw();

        Vector2 globalMouse = GetViewport().GetMousePosition();
        float viewportHeight = GetViewportRect().Size.Y;

        if (globalMouse.Y < viewportHeight - 135f)
        {
            if (Input.IsMouseButtonPressed(MouseButton.Left))
            {
                PlaceTileAt(gx, gy, _selectedTileTypeId);
            }
            else if (Input.IsMouseButtonPressed(MouseButton.Right))
            {
                PlaceTileAt(gx, gy, 0);
            }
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
            12 => GridTile.CreateStorage(),
            13 => GridTile.CreateBattery(),
            14 => GridTile.CreateLifeSupport(),
            15 => GridTile.CreateAirlock(),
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
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.IsEcho())
        {
            if (keyEvent.Keycode == Key.S)
            {
                ToggleSymmetry();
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