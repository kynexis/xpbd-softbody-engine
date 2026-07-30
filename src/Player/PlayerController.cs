using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Grid;

namespace SpaceSurvival.Player;

public partial class PlayerController : Node2D
{
    [Export] public float MoveSpeed { get; set; } = 120f;
    [Export] public float Radius { get; set; } = 6f;

    // UI Scale Setting (Default 1.35x for modern resolutions)
    [Export] public float UIScale { get; set; } = 1.35f;

    // Survival Stats
    public float MaxHealth { get; set; } = 100f;
    public float Health { get; set; } = 100f;
    public float MaxOxygen { get; set; } = 100f;
    public float Oxygen { get; set; } = 100f;

    public bool IsInVacuum { get; private set; } = false;
    public bool IsPiloting { get; private set; } = false;
    public bool IsEVA { get; private set; } = false;
    public Inventory Inventory { get; } = new Inventory(12);

    private float _userZoomFactor = 1.5f;
    private bool _showInventoryUI = false;
    private bool _showStorageUI = false;
    private Vector2I? _currentStorageCoords = null;

    private RigidBody2D _rigidBody = null!;
    private ShipGridManager _shipManager = null!;
    private Camera2D _camera = null!;
    private Vector2I? _currentPilotSeatCoords = null;

    // --- UI Control Hierarchy ---
    private CanvasLayer _uiCanvasLayer = null!;
    private PanelContainer _hudPanel = null!;
    private ProgressBar _hpBar = null!;
    private Label _hpLabel = null!;
    private ProgressBar _o2Bar = null!;
    private Label _o2Label = null!;
    private ProgressBar _pwrBar = null!;
    private Label _pwrLabel = null!;

    private PanelContainer _promptPanel = null!;
    private Label _promptLabel = null!;

    private PanelContainer _inventoryModal = null!;
    private VBoxContainer _inventoryListContainer = null!;

    private PanelContainer _storageModal = null!;
    private VBoxContainer _playerStorageList = null!;
    private VBoxContainer _containerStorageList = null!;

    public override void _Ready()
    {
        _rigidBody = GetParent<RigidBody2D>();
        _shipManager = _rigidBody.GetParent<ShipGridManager>();
        _camera = _rigidBody.GetNode<Camera2D>("FlightCamera");

        Position = new Vector2(
            _shipManager.GridWidth * _shipManager.TileSize * 0.5f,
            _shipManager.GridHeight * _shipManager.TileSize * 0.5f + 20f
        );

        BuildSciFiUI();
    }

    #region Programmatic Sci-Fi UI Construction
    private void BuildSciFiUI()
    {
        _uiCanvasLayer = new CanvasLayer { Name = "PlayerUICanvas", Layer = 90 };
        AddChild(_uiCanvasLayer);

        BuildHUD();
        BuildInteractionPrompt();
        BuildTabInventoryModal();
        BuildStorageCargoModal();
    }

    private StyleBoxFlat CreateDarkFrameStyle(Color borderColor, Color bgColor, int cornerRadius = 6, int borderWidth = 2)
    {
        return new StyleBoxFlat
        {
            BgColor = bgColor,
            BorderWidthLeft = (int)(borderWidth * UIScale),
            BorderWidthTop = (int)(borderWidth * UIScale),
            BorderWidthRight = (int)(borderWidth * UIScale),
            BorderWidthBottom = (int)(borderWidth * UIScale),
            BorderColor = borderColor,
            CornerRadiusTopLeft = (int)(cornerRadius * UIScale),
            CornerRadiusTopRight = (int)(cornerRadius * UIScale),
            CornerRadiusBottomLeft = (int)(cornerRadius * UIScale),
            CornerRadiusBottomRight = (int)(cornerRadius * UIScale),
            ContentMarginLeft = (int)(10 * UIScale),
            ContentMarginRight = (int)(10 * UIScale),
            ContentMarginTop = (int)(8 * UIScale),
            ContentMarginBottom = (int)(8 * UIScale)
        };
    }

    private void BuildHUD()
    {
        _hudPanel = new PanelContainer();
        _hudPanel.AddThemeStyleboxOverride("panel", CreateDarkFrameStyle(new Color(0.1f, 0.7f, 0.9f, 0.8f), new Color(0.04f, 0.07f, 0.12f, 0.85f)));
        _hudPanel.Position = new Vector2(20 * UIScale, 20 * UIScale);
        _hudPanel.CustomMinimumSize = new Vector2(280 * UIScale, 120 * UIScale);
        _uiCanvasLayer.AddChild(_hudPanel);

        var vbox = new VBoxContainer();
        _hudPanel.AddChild(vbox);

        var titleLabel = new Label { Text = "SUIT & SHIP SYSTEMS" };
        titleLabel.AddThemeColorOverride("font_color", Colors.Cyan);
        titleLabel.AddThemeFontSizeOverride("font_size", (int)(12 * UIScale));
        vbox.AddChild(titleLabel);

        // HP Row
        var hpRow = new HBoxContainer();
        vbox.AddChild(hpRow);
        _hpBar = CreateCustomProgressBar(Colors.Crimson, new Color(0.2f, 0.05f, 0.05f));
        _hpLabel = new Label { Text = "HP 100/100" };
        _hpLabel.AddThemeFontSizeOverride("font_size", (int)(11 * UIScale));
        _hpLabel.CustomMinimumSize = new Vector2(120 * UIScale, 0);
        hpRow.AddChild(_hpBar);
        hpRow.AddChild(_hpLabel);

        // O2 Row
        var o2Row = new HBoxContainer();
        vbox.AddChild(o2Row);
        _o2Bar = CreateCustomProgressBar(Colors.Cyan, new Color(0.05f, 0.15f, 0.2f));
        _o2Label = new Label { Text = "O2 100%" };
        _o2Label.AddThemeFontSizeOverride("font_size", (int)(11 * UIScale));
        _o2Label.CustomMinimumSize = new Vector2(120 * UIScale, 0);
        o2Row.AddChild(_o2Bar);
        o2Row.AddChild(_o2Label);

        // PWR Row
        var pwrRow = new HBoxContainer();
        vbox.AddChild(pwrRow);
        _pwrBar = CreateCustomProgressBar(Colors.Gold, new Color(0.15f, 0.15f, 0.05f));
        _pwrLabel = new Label { Text = "PWR 0/0" };
        _pwrLabel.AddThemeFontSizeOverride("font_size", (int)(11 * UIScale));
        _pwrLabel.CustomMinimumSize = new Vector2(120 * UIScale, 0);
        pwrRow.AddChild(_pwrBar);
        pwrRow.AddChild(_pwrLabel);
    }

    private ProgressBar CreateCustomProgressBar(Color fillColor, Color bgColor)
    {
        var pb = new ProgressBar
        {
            CustomMinimumSize = new Vector2(120 * UIScale, 16 * UIScale),
            ShowPercentage = false,
            MinValue = 0,
            MaxValue = 100
        };

        var fillStyle = new StyleBoxFlat
        {
            BgColor = fillColor,
            CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3
        };

        var bgStyle = new StyleBoxFlat
        {
            BgColor = bgColor,
            BorderWidthLeft = 1, BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
            BorderColor = fillColor.Darkened(0.5f),
            CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3
        };

        pb.AddThemeStyleboxOverride("fill", fillStyle);
        pb.AddThemeStyleboxOverride("background", bgStyle);
        return pb;
    }

    private void BuildInteractionPrompt()
    {
        _promptPanel = new PanelContainer();
        _promptPanel.AddThemeStyleboxOverride("panel", CreateDarkFrameStyle(Colors.Gold, new Color(0.08f, 0.08f, 0.02f, 0.92f), cornerRadius: 4, borderWidth: 1));
        _promptPanel.Visible = false;
        _uiCanvasLayer.AddChild(_promptPanel);

        _promptLabel = new Label { Text = "[F] Interact" };
        _promptLabel.AddThemeColorOverride("font_color", Colors.Yellow);
        _promptLabel.AddThemeFontSizeOverride("font_size", (int)(12 * UIScale));
        _promptPanel.AddChild(_promptLabel);
    }

    private void BuildTabInventoryModal()
    {
        _inventoryModal = new PanelContainer();
        _inventoryModal.AddThemeStyleboxOverride("panel", CreateDarkFrameStyle(Colors.Cyan, new Color(0.04f, 0.08f, 0.14f, 0.94f)));
        _inventoryModal.CustomMinimumSize = new Vector2(260 * UIScale, 260 * UIScale);
        _inventoryModal.AnchorLeft = 0.5f;
        _inventoryModal.AnchorRight = 0.5f;
        _inventoryModal.AnchorTop = 0.5f;
        _inventoryModal.AnchorBottom = 0.5f;
        _inventoryModal.OffsetLeft = -130 * UIScale;
        _inventoryModal.OffsetTop = -130 * UIScale;
        _inventoryModal.OffsetRight = 130 * UIScale;
        _inventoryModal.OffsetBottom = 130 * UIScale;
        _inventoryModal.Visible = false;
        _uiCanvasLayer.AddChild(_inventoryModal);

        var vbox = new VBoxContainer();
        _inventoryModal.AddChild(vbox);

        var title = new Label { Text = "SUIT INVENTORY [TAB]" };
        title.AddThemeColorOverride("font_color", Colors.Cyan);
        title.AddThemeFontSizeOverride("font_size", (int)(13 * UIScale));
        vbox.AddChild(title);

        _inventoryListContainer = new VBoxContainer();
        vbox.AddChild(_inventoryListContainer);
    }

    private void BuildStorageCargoModal()
    {
        _storageModal = new PanelContainer();
        _storageModal.AddThemeStyleboxOverride("panel", CreateDarkFrameStyle(Colors.SpringGreen, new Color(0.03f, 0.08f, 0.06f, 0.95f)));
        _storageModal.CustomMinimumSize = new Vector2(520 * UIScale, 280 * UIScale);
        _storageModal.AnchorLeft = 0.5f;
        _storageModal.AnchorRight = 0.5f;
        _storageModal.AnchorTop = 0.5f;
        _storageModal.AnchorBottom = 0.5f;
        _storageModal.OffsetLeft = -260 * UIScale;
        _storageModal.OffsetTop = -140 * UIScale;
        _storageModal.OffsetRight = 260 * UIScale;
        _storageModal.OffsetBottom = 140 * UIScale;
        _storageModal.Visible = false;
        _uiCanvasLayer.AddChild(_storageModal);

        var vbox = new VBoxContainer();
        _storageModal.AddChild(vbox);

        var columns = new HBoxContainer();
        vbox.AddChild(columns);

        var playerCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        columns.AddChild(playerCol);
        var pHeader = new Label { Text = "PLAYER CARGO" };
        pHeader.AddThemeColorOverride("font_color", Colors.LawnGreen);
        pHeader.AddThemeFontSizeOverride("font_size", (int)(12 * UIScale));
        playerCol.AddChild(pHeader);
        _playerStorageList = new VBoxContainer();
        playerCol.AddChild(_playerStorageList);

        var containerCol = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        columns.AddChild(containerCol);
        var cHeader = new Label { Text = "SHIP STORAGE" };
        cHeader.AddThemeColorOverride("font_color", Colors.SpringGreen);
        cHeader.AddThemeFontSizeOverride("font_size", (int)(12 * UIScale));
        containerCol.AddChild(cHeader);
        _containerStorageList = new VBoxContainer();
        containerCol.AddChild(_containerStorageList);

        var depositBtn = new Button { Text = "  [X] DEPOSIT ALL MINED ORE  " };
        depositBtn.AddThemeStyleboxOverride("normal", CreateDarkFrameStyle(Colors.Yellow, new Color(0.2f, 0.18f, 0.02f, 0.9f), 4, 1));
        depositBtn.AddThemeColorOverride("font_color", Colors.Yellow);
        depositBtn.AddThemeFontSizeOverride("font_size", (int)(11 * UIScale));
        depositBtn.Pressed += () => DepositAllOreToCurrentStorage();
        vbox.AddChild(depositBtn);
    }
    #endregion

    public override void _PhysicsProcess(double delta)
    {
        if (_shipManager == null || Engine.TimeScale == 0f) return;

        float floatDelta = (float)delta;

        UpdateCameraTarget(floatDelta);
        UpdateEnvironmentAndStats(floatDelta);
        UpdateUIRenderer();

        if (IsPiloting)
        {
            if (_currentPilotSeatCoords.HasValue)
            {
                float tileSize = _shipManager.TileSize;
                Position = new Vector2(
                    (_currentPilotSeatCoords.Value.X + 0.5f) * tileSize,
                    (_currentPilotSeatCoords.Value.Y + 0.5f) * tileSize
                );
            }
            return;
        }

        if (_showStorageUI && _currentStorageCoords.HasValue)
        {
            float tileSize = _shipManager.TileSize;
            Vector2 containerWorld = new Vector2((_currentStorageCoords.Value.X + 0.5f) * tileSize, (_currentStorageCoords.Value.Y + 0.5f) * tileSize);
            if (Position.DistanceTo(containerWorld) > tileSize * 3.5f)
            {
                _showStorageUI = false;
                _currentStorageCoords = null;
            }
        }

        // 1. Gather screen-space direction from keys
        Vector2 inputDir = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W)) inputDir.Y -= 1f;
        if (Input.IsKeyPressed(Key.S)) inputDir.Y += 1f;
        if (Input.IsKeyPressed(Key.A)) inputDir.X -= 1f;
        if (Input.IsKeyPressed(Key.D)) inputDir.X += 1f;

        if (inputDir.LengthSquared() > 0f)
        {
            inputDir = inputDir.Normalized();

            // 2. Convert screen-space input direction into local ship coordinate space
            Vector2 localInputDir = inputDir.Rotated(-_rigidBody.Rotation);

            Vector2 desiredPos = Position + localInputDir * MoveSpeed * floatDelta;
            Position = ResolveWallCollisions(Position, desiredPos);
        }

        QueueRedraw();
    }

    private void UpdateUIRenderer()
    {
        _hpBar.Value = Health;
        _hpLabel.Text = $"HP {(int)Health}/{(int)MaxHealth}";

        _o2Bar.Value = Oxygen;
        if (IsInVacuum)
        {
            _o2Label.Text = $"O2 {(int)Oxygen}% [VACUUM]";
            _o2Label.AddThemeColorOverride("font_color", Colors.OrangeRed);
        }
        else
        {
            _o2Label.Text = $"O2 {(int)Oxygen}% [INTACT]";
            _o2Label.AddThemeColorOverride("font_color", Colors.Cyan);
        }

        float pwrRatio = _shipManager.MaxPowerCapacity > 0 ? (_shipManager.StoredPower / _shipManager.MaxPowerCapacity) * 100f : 0f;
        _pwrBar.Value = pwrRatio;
        _pwrLabel.Text = $"PWR {(int)_shipManager.StoredPower}/{(int)_shipManager.MaxPowerCapacity} kW";

        UpdateWorldAnchoredInteractionPrompt();

        _inventoryModal.Visible = _showInventoryUI && !_showStorageUI;
        if (_inventoryModal.Visible)
        {
            RefreshInventoryListContainer(_inventoryListContainer, Inventory, 6);
        }

        _storageModal.Visible = _showStorageUI && _currentStorageCoords.HasValue;
        if (_storageModal.Visible)
        {
            RefreshInventoryListContainer(_playerStorageList, Inventory, 6);
            var storageInv = _shipManager.GetStorageInventory(_currentStorageCoords!.Value);
            RefreshInventoryListContainer(_containerStorageList, storageInv, 6);
        }
    }

    private void RefreshInventoryListContainer(VBoxContainer container, Inventory inv, int maxDisplaySlots)
    {
        foreach (Node child in container.GetChildren())
        {
            child.QueueFree();
        }

        for (int i = 0; i < inv.SlotCount && i < maxDisplaySlots; i++)
        {
            var slot = inv.GetSlot(i);
            var slotLabel = new Label();
            if (slot.IsEmpty)
            {
                slotLabel.Text = $"Slot {i + 1}: [ Empty ]";
                slotLabel.AddThemeColorOverride("font_color", Colors.DimGray);
            }
            else
            {
                slotLabel.Text = $"Slot {i + 1}: {slot.Item} x{slot.Quantity}";
                slotLabel.AddThemeColorOverride("font_color", Colors.White);
            }
            slotLabel.AddThemeFontSizeOverride("font_size", (int)(11 * UIScale));
            container.AddChild(slotLabel);
        }
    }

    /// <summary>
    /// Anchors crisp, styled UI prompt panel over the target tile in dynamic moving ship space.
    /// </summary>
    private void UpdateWorldAnchoredInteractionPrompt()
    {
        if (IsPiloting || _showStorageUI)
        {
            _promptPanel.Visible = false;
            return;
        }

        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(Position.X / tileSize);
        int gy = Mathf.FloorToInt(Position.Y / tileSize);

        string promptText = string.Empty;
        Vector2 targetTileRigidBodyLocal = Vector2.Zero;

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int checkX = gx + dx;
                int checkY = gy + dy;
                if (IsWithinGrid(checkX, checkY))
                {
                    var tile = _shipManager.Grid.GetTile(checkX, checkY);
                    if (tile.IsPilotSeat)
                    {
                        promptText = "[F] Mount Pilot Seat";
                        targetTileRigidBodyLocal = new Vector2((checkX + 0.5f) * tileSize, (checkY + 0.5f) * tileSize);
                        break;
                    }
                    else if (tile.TileTypeId == 12)
                    {
                        promptText = "[F] Open Storage Cargo";
                        targetTileRigidBodyLocal = new Vector2((checkX + 0.5f) * tileSize, (checkY + 0.5f) * tileSize);
                        break;
                    }
                    else if (tile.TileTypeId == 15)
                    {
                        promptText = IsEVA ? "[F] Board Ship Airlock" : "[F] Exit to Space Walk";
                        targetTileRigidBodyLocal = new Vector2((checkX + 0.5f) * tileSize, (checkY + 0.5f) * tileSize);
                        break;
                    }
                }
            }
            if (!string.IsNullOrEmpty(promptText)) break;
        }

        if (!string.IsNullOrEmpty(promptText))
        {
            _promptLabel.Text = promptText;
            _promptPanel.Visible = true;
            _promptPanel.ResetSize();

            // Transform the tile coordinate on _rigidBody directly into Canvas screen coordinates!
            Vector2 screenPos = _rigidBody.GetGlobalTransformWithCanvas() * targetTileRigidBodyLocal;

            // Center UI prompt right over the target tile on screen
            _promptPanel.Position = screenPos - new Vector2(_promptPanel.Size.X * 0.5f, _promptPanel.Size.Y + (16f * UIScale));
        }
        else
        {
            _promptPanel.Visible = false;
        }
    }

    private void UpdateCameraTarget(float delta)
    {
        if (_camera == null) return;

        float tileSize = _shipManager.TileSize;
        Vector2 shipCenterLocal = new Vector2(_shipManager.GridWidth * tileSize * 0.5f, _shipManager.GridHeight * tileSize * 0.5f);

        Vector2 targetCamPos = IsPiloting ? shipCenterLocal : Position;
        Vector2 targetZoom = new Vector2(_userZoomFactor, _userZoomFactor);

        _camera.Position = _camera.Position.Lerp(targetCamPos, delta * 8f);
        _camera.Zoom = _camera.Zoom.Lerp(targetZoom, delta * 5f);
    }

    private void UpdateEnvironmentAndStats(float delta)
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(Position.X / tileSize);
        int gy = Mathf.FloorToInt(Position.Y / tileSize);

        bool onShipTile = IsWithinGrid(gx, gy);
        GridTile currentTile = onShipTile ? _shipManager.Grid.GetTile(gx, gy) : GridTile.Empty;

        bool lifeSupportFailed = !_shipManager.IsLifeSupportActive;
        IsInVacuum = IsEVA || !onShipTile || currentTile.IsEmpty || !currentTile.IsWalkable || lifeSupportFailed;

        if (IsInVacuum)
        {
            Oxygen = Mathf.Max(0f, Oxygen - 10f * delta);
            if (Oxygen <= 0f) Health = Mathf.Max(0f, Health - 15f * delta);
        }
        else
        {
            Oxygen = Mathf.Min(MaxOxygen, Oxygen + 25f * delta);
        }
    }

    private Vector2 ResolveWallCollisions(Vector2 currentPos, Vector2 targetPos)
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(targetPos.X / tileSize);
        int gy = Mathf.FloorToInt(targetPos.Y / tileSize);

        if (!IsWithinGrid(gx, gy))
        {
            IsEVA = true;
            return targetPos;
        }

        var tile = _shipManager.Grid.GetTile(gx, gy);
        if (tile.IsSolid || tile.TileTypeId == 15) return currentPos;
        if (tile.IsEmpty) { IsEVA = true; return targetPos; }
        if (tile.IsWalkable) { IsEVA = false; return targetPos; }

        return targetPos;
    }

    private bool IsWithinGrid(int x, int y)
        => _shipManager != null && x >= 0 && x < _shipManager.GridWidth && y >= 0 && y < _shipManager.GridHeight;

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton wheelEvent && wheelEvent.Pressed)
        {
            if (wheelEvent.ButtonIndex == MouseButton.WheelUp)
            {
                _userZoomFactor = Mathf.Clamp(_userZoomFactor * 1.15f, 0.4f, 4.0f);
                GetViewport().SetInputAsHandled();
            }
            else if (wheelEvent.ButtonIndex == MouseButton.WheelDown)
            {
                _userZoomFactor = Mathf.Clamp(_userZoomFactor * 0.85f, 0.4f, 4.0f);
                GetViewport().SetInputAsHandled();
            }
        }

        if (@event is InputEventKey keyEvent && keyEvent.Pressed && !keyEvent.IsEcho())
        {
            if (keyEvent.Keycode == Key.F)
            {
                HandleObjectInteraction();
                GetViewport().SetInputAsHandled();
            }
            else if (keyEvent.Keycode == Key.Tab)
            {
                _showInventoryUI = !_showInventoryUI;
                _showStorageUI = false;
                GetViewport().SetInputAsHandled();
            }
            else if (_showStorageUI && keyEvent.Keycode == Key.X)
            {
                DepositAllOreToCurrentStorage();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void DepositAllOreToCurrentStorage()
    {
        if (!_currentStorageCoords.HasValue) return;

        var storageInv = _shipManager.GetStorageInventory(_currentStorageCoords.Value);
        ItemType[] ores = { ItemType.GoldOre, ItemType.RockChunk, ItemType.IronIngot };

        foreach (var oreType in ores)
        {
            int count = Inventory.GetItemCount(oreType);
            if (count > 0 && storageInv.AddItem(oreType, count))
            {
                Inventory.RemoveItem(oreType, count);
            }
        }
    }

    private void HandleObjectInteraction()
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(Position.X / tileSize);
        int gy = Mathf.FloorToInt(Position.Y / tileSize);

        if (_showStorageUI)
        {
            _showStorageUI = false;
            _currentStorageCoords = null;
            return;
        }

        if (!IsEVA)
        {
            if (IsPiloting)
            {
                IsPiloting = false;
                _currentPilotSeatCoords = null;
                return;
            }

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int checkX = gx + dx;
                    int checkY = gy + dy;
                    if (IsWithinGrid(checkX, checkY) && _shipManager.Grid.GetTile(checkX, checkY).IsPilotSeat)
                    {
                        IsPiloting = true;
                        _currentPilotSeatCoords = new Vector2I(checkX, checkY);
                        return;
                    }
                }
            }

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int checkX = gx + dx;
                    int checkY = gy + dy;
                    if (IsWithinGrid(checkX, checkY) && _shipManager.Grid.GetTile(checkX, checkY).TileTypeId == 12)
                    {
                        _showStorageUI = true;
                        _showInventoryUI = false;
                        _currentStorageCoords = new Vector2I(checkX, checkY);
                        return;
                    }
                }
            }
        }

        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int checkX = gx + dx;
                int checkY = gy + dy;
                if (IsWithinGrid(checkX, checkY) && _shipManager.Grid.GetTile(checkX, checkY).TileTypeId == 15)
                {
                    Vector2 airlockCenter = new Vector2((checkX + 0.5f) * tileSize, (checkY + 0.5f) * tileSize);
                    Vector2 shipCenter = new Vector2(_shipManager.GridWidth * 0.5f * tileSize, _shipManager.GridHeight * 0.5f * tileSize);
                    Vector2 outwardDir = (airlockCenter - shipCenter).Normalized();

                    if (!IsEVA)
                    {
                        IsEVA = true;
                        Position = airlockCenter + outwardDir * (tileSize * 1.5f);
                    }
                    else
                    {
                        IsEVA = false;
                        Position = airlockCenter - outwardDir * (tileSize * 1.5f);
                    }
                    return;
                }
            }
        }
    }

    public override void _Draw()
    {
        if (_shipManager == null) return;

        Color playerColor = IsEVA ? Colors.Magenta : (IsPiloting ? Colors.Cyan : Colors.LawnGreen);
        DrawCircle(Vector2.Zero, Radius, playerColor);
        DrawCircle(Vector2.Zero, Radius * 0.5f, Colors.White);
    }
}