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

    // UI Scale Setting (Default 1.35x for larger, easier-to-read editor bottom bar)
    [Export] public float UIScale { get; set; } = 1.35f;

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
    private byte _currentRotation = 0; // 0=0°, 1=90°, 2=180°, 3=270°
    private bool _isSymmetryActive = true;
    private float _symmetryAxisX = 16f;

    public override void _Ready()
    {
        Blueprint = new ShipBlueprint(GridWidth, GridHeight);

        CreateTileMapLayer();
        CreateOverlay();
        BuildEditorUI();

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
        
        _tileMap.Material = null;

        var texture = CreatePlaceholderTexture();
        var tileSet = new TileSet { TileSize = new Vector2I((int)TileSize, (int)TileSize) };
        var source = new TileSetAtlasSource
        {
            Texture = texture,
            TextureRegionSize = new Vector2I((int)TileSize, (int)TileSize)
        };

        for (int i = 0; i < 16; i++)
        {
            Vector2I atlasCoords = new Vector2I(i, 0);
            source.CreateTile(atlasCoords);

            int alt1 = source.CreateAlternativeTile(atlasCoords);
            var data1 = source.GetTileData(atlasCoords, alt1);
            data1.Transpose = true; data1.FlipV = true;

            int alt2 = source.CreateAlternativeTile(atlasCoords);
            var data2 = source.GetTileData(atlasCoords, alt2);
            data2.FlipH = true; data2.FlipV = true;

            int alt3 = source.CreateAlternativeTile(atlasCoords);
            var data3 = source.GetTileData(atlasCoords, alt3);
            data3.Transpose = true; data3.FlipH = true;
        }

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
            new Color(0.9f, 0.3f, 0.1f),        // 5: Thruster Engine
            new Color(0.8f, 0.2f, 0.5f),        // 6: Unused
            new Color(0.2f, 0.6f, 0.9f),        // 7: Unused
            new Color(0.9f, 0.8f, 0.2f),        // 8: Unused
            new Color(0.1f, 0.8f, 0.8f),        // 9: Pilot Seat
            new Color(0.45f, 0.38f, 0.3f),      // 10: Rock
            new Color(0.95f, 0.75f, 0.1f),      // 11: Ore
            new Color(0.1f, 0.7f, 0.3f),        // 12: Storage Container
            new Color(0.2f, 0.8f, 0.2f),        // 13: Battery
            new Color(0.2f, 0.4f, 0.8f),        // 14: Life Support
            new Color(0.9f, 0.1f, 0.8f),        // 15: Airlock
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
            SymmetryAxisX = _symmetryAxisX,
            CurrentRotation = _currentRotation
        };
        AddChild(_overlay);
    }

    private StyleBoxFlat CreateSciFiPanelStyle(Color borderColor, Color bgColor)
    {
        return new StyleBoxFlat
        {
            BgColor = bgColor,
            BorderWidthTop = (int)(2 * UIScale),
            BorderColor = borderColor,
            CornerRadiusTopLeft = (int)(8 * UIScale),
            CornerRadiusTopRight = (int)(8 * UIScale),
            ContentMarginLeft = (int)(16 * UIScale),
            ContentMarginRight = (int)(16 * UIScale),
            ContentMarginTop = (int)(12 * UIScale),
            ContentMarginBottom = (int)(12 * UIScale)
        };
    }

    private StyleBoxFlat CreateSciFiButtonStyle(Color accentColor, bool isHover = false)
    {
        return new StyleBoxFlat
        {
            BgColor = isHover ? accentColor.Darkened(0.55f) : new Color(0.06f, 0.1f, 0.16f, 0.88f),
            BorderWidthLeft = (int)(1 * UIScale),
            BorderWidthTop = (int)(1 * UIScale),
            BorderWidthRight = (int)(1 * UIScale),
            BorderWidthBottom = (int)(1 * UIScale),
            BorderColor = accentColor,
            CornerRadiusTopLeft = (int)(5 * UIScale),
            CornerRadiusTopRight = (int)(5 * UIScale),
            CornerRadiusBottomLeft = (int)(5 * UIScale),
            CornerRadiusBottomRight = (int)(5 * UIScale),
            ContentMarginLeft = (int)(14 * UIScale),
            ContentMarginRight = (int)(14 * UIScale),
            ContentMarginTop = (int)(8 * UIScale),
            ContentMarginBottom = (int)(8 * UIScale)
        };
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
        mainPanel.AddThemeStyleboxOverride("panel", CreateSciFiPanelStyle(Colors.Cyan, new Color(0.03f, 0.06f, 0.1f, 0.94f)));
        _uiCanvasLayer.AddChild(mainPanel);

        mainPanel.AnchorLeft = 0f;
        mainPanel.AnchorRight = 1f;
        mainPanel.AnchorTop = 1f;
        mainPanel.AnchorBottom = 1f;
        mainPanel.OffsetTop = -180f * UIScale;

        var vbox = new VBoxContainer();
        mainPanel.AddChild(vbox);

        var categoryRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddChild(categoryRow);

        var btnStruct = CreateStyledButton("[ Structure ]", Colors.Cyan);
        var btnFlight = CreateStyledButton("[ Flight & Power ]", Colors.Gold);
        var btnInterior = CreateStyledButton("[ Interior & Utility ]", Colors.SpringGreen);

        categoryRow.AddChild(btnStruct);
        categoryRow.AddChild(btnFlight);
        categoryRow.AddChild(btnInterior);

        var toolRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddChild(toolRow);

        _selectedTileLabel = new Label { Text = " Selected: Hull Armor (0°) " };
        _selectedTileLabel.AddThemeColorOverride("font_color", Colors.Cyan);
        _selectedTileLabel.AddThemeFontSizeOverride("font_size", (int)(13 * UIScale));

        _symmetryButton = CreateStyledButton(" Symmetry: ON (S) ", Colors.LightBlue);
        var applyButton = CreateStyledButton(" MAKE IT SO / APPLY (B) ", Colors.LawnGreen);

        _symmetryButton.Pressed += () => ToggleSymmetry();
        applyButton.Pressed += () => CloseEditorAndApply();

        toolRow.AddChild(_selectedTileLabel);
        toolRow.AddChild(_symmetryButton);
        toolRow.AddChild(applyButton);

        _paletteContainer = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        vbox.AddChild(_paletteContainer);

        btnStruct.Pressed += () => ShowCategoryStructure();
        btnFlight.Pressed += () => ShowCategoryFlight();
        btnInterior.Pressed += () => ShowCategoryInterior();

        ShowCategoryStructure();
    }

    private Button CreateStyledButton(string text, Color accentColor)
    {
        var btn = new Button { Text = text };
        btn.AddThemeStyleboxOverride("normal", CreateSciFiButtonStyle(accentColor, false));
        btn.AddThemeStyleboxOverride("hover", CreateSciFiButtonStyle(accentColor, true));
        btn.AddThemeColorOverride("font_color", Colors.White);
        btn.AddThemeFontSizeOverride("font_size", (int)(12 * UIScale));
        return btn;
    }

    private void ShowCategoryStructure()
    {
        ClearPaletteButtons();
        AddTileButton("Hull Armor", 1, Colors.Cyan);
        AddTileButton("Corridor", 2, Colors.Cyan);
        AddTileButton("Airlock Door", 15, Colors.Cyan);
        AddTileButton("Eraser (R-Click)", 0, Colors.OrangeRed);
    }

    private void ShowCategoryFlight()
    {
        ClearPaletteButtons();
        AddTileButton("Thruster Engine (R to Rotate)", 5, Colors.Gold);
        AddTileButton("Generator", 3, Colors.Gold);
        AddTileButton("Battery", 13, Colors.Gold);
    }

    private void ShowCategoryInterior()
    {
        ClearPaletteButtons();
        AddTileButton("Pilot Seat", 9, Colors.SpringGreen);
        AddTileButton("Storage Container", 12, Colors.SpringGreen);
        AddTileButton("Life Support", 14, Colors.SpringGreen);
        AddTileButton("Vent", 4, Colors.SpringGreen);
    }

    private void ClearPaletteButtons()
    {
        foreach (Node child in _paletteContainer.GetChildren())
        {
            child.QueueFree();
        }
    }

    private void AddTileButton(string name, ushort tileTypeId, Color categoryColor)
    {
        var btn = CreateStyledButton(name, categoryColor);
        btn.Pressed += () => SelectTileType(name, tileTypeId);
        _paletteContainer.AddChild(btn);
    }

    private void SelectTileType(string name, ushort tileTypeId)
    {
        _selectedTileTypeId = tileTypeId;
        UpdateTileLabel();
    }

    private void RotateSelectedTile()
    {
        _currentRotation = (byte)((_currentRotation + 1) % 4);
        _overlay.CurrentRotation = _currentRotation;
        _overlay.QueueRedraw();
        UpdateTileLabel();
    }

    private void UpdateTileLabel()
    {
        int deg = _currentRotation * 90;
        _selectedTileLabel.Text = $" Selected: Tile {_selectedTileTypeId} ({deg}°) [Press R to Rotate] ";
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

        if (globalMouse.Y < viewportHeight - (180f * UIScale))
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
            5 => GridTile.CreateThruster(_currentRotation),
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
                byte mirrorRotation = _currentRotation switch
                {
                    1 => 3,
                    3 => 1,
                    _ => _currentRotation
                };

                GridTile mirrorTile = tile;
                mirrorTile.Rotation = mirrorRotation;
                ApplyTileToBlueprint(mirroredX, y, mirrorTile);
            }
        }
    }

    private void ApplyTileToBlueprint(int x, int y, GridTile tile)
    {
        Blueprint.SetTile(x, y, tile);
        Vector2I coords = new Vector2I(x, y);

        if (tile.IsEmpty)
        {
            _tileMap.SetCell(coords, -1);
        }
        else
        {
            _tileMap.SetCell(coords, 0, new Vector2I(tile.TileTypeId, 0), alternativeTile: tile.Rotation);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.IsEcho())
        {
            if (keyEvent.Keycode == Key.S)
            {
                ToggleSymmetry();
            }
            else if (keyEvent.Keycode == Key.R)
            {
                RotateSelectedTile();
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