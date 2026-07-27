using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Grid;

namespace SpaceSurvival.Player;

public partial class PlayerController : Node2D
{
    [Export] public float MoveSpeed { get; set; } = 120f;
    [Export] public float Radius { get; set; } = 6f;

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

    private ShipGridManager _shipManager = null!;
    private Camera2D _camera = null!;
    private Vector2I? _currentPilotSeatCoords = null;

    public override void _Ready()
    {
        _shipManager = GetParent().GetParent<ShipGridManager>();
        _camera = _shipManager.GetNode<Camera2D>("ShipRigidBody/FlightCamera");

        Position = new Vector2(
            _shipManager.GridWidth * _shipManager.TileSize * 0.5f,
            _shipManager.GridHeight * _shipManager.TileSize * 0.5f + 20f
        );
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_shipManager == null || Engine.TimeScale == 0f) return;

        float floatDelta = (float)delta;

        UpdateCameraTarget(floatDelta);
        UpdateEnvironmentAndStats(floatDelta);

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

        // Close storage UI if player walks too far away from the container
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

        Vector2 inputDir = Vector2.Zero;
        if (Input.IsKeyPressed(Key.W)) inputDir.Y -= 1f;
        if (Input.IsKeyPressed(Key.S)) inputDir.Y += 1f;
        if (Input.IsKeyPressed(Key.A)) inputDir.X -= 1f;
        if (Input.IsKeyPressed(Key.D)) inputDir.X += 1f;

        if (inputDir.LengthSquared() > 0f)
        {
            inputDir = inputDir.Normalized();
            Vector2 desiredPos = Position + inputDir * MoveSpeed * floatDelta;
            Position = ResolveWallCollisions(Position, desiredPos);
        }

        QueueRedraw();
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

        // In vacuum if floating in space (IsEVA), on an empty tile, OR if ship Life Support is offline!
        bool lifeSupportFailed = !_shipManager.IsLifeSupportActive;
        IsInVacuum = IsEVA || !onShipTile || currentTile.IsEmpty || !currentTile.IsWalkable || lifeSupportFailed;

        if (IsInVacuum)
        {
            Oxygen = Mathf.Max(0f, Oxygen - 10f * delta);

            if (Oxygen <= 0f)
            {
                Health = Mathf.Max(0f, Health - 15f * delta);
            }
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

        if (tile.IsSolid || tile.TileTypeId == 15)
        {
            return currentPos;
        }

        if (tile.IsEmpty)
        {
            IsEVA = true;
            return targetPos;
        }

        if (tile.IsWalkable)
        {
            IsEVA = false;
            return targetPos;
        }

        return targetPos;
    }

    private bool IsWithinGrid(int x, int y)
    {
        return _shipManager != null && x >= 0 && x < _shipManager.GridWidth && y >= 0 && y < _shipManager.GridHeight;
    }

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
                _showStorageUI = false; // Close storage if Tab is pressed
                QueueRedraw();
                GetViewport().SetInputAsHandled();
            }
            else if (_showStorageUI && keyEvent.Keycode == Key.X)
            {
                // Quick Action: Press X to Deposit All Mined Ore into Storage!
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
            if (count > 0)
            {
                if (storageInv.AddItem(oreType, count))
                {
                    Inventory.RemoveItem(oreType, count);
                }
            }
        }

        QueueRedraw();
    }

    private void HandleObjectInteraction()
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(Position.X / tileSize);
        int gy = Mathf.FloorToInt(Position.Y / tileSize);

        // Close storage UI if currently open
        if (_showStorageUI)
        {
            _showStorageUI = false;
            _currentStorageCoords = null;
            return;
        }

        if (!IsEVA)
        {
            // 1. Check for Pilot Seat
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

            // 2. Check for Storage Container Interaction
            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int checkX = gx + dx;
                    int checkY = gy + dy;
                    if (IsWithinGrid(checkX, checkY))
                    {
                        var tile = _shipManager.Grid.GetTile(checkX, checkY);
                        if (tile.TileTypeId == 12) // Storage Container
                        {
                            _showStorageUI = true;
                            _showInventoryUI = false;
                            _currentStorageCoords = new Vector2I(checkX, checkY);
                            return;
                        }
                    }
                }
            }
        }

        // 3. Check for Airlock Interaction
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int checkX = gx + dx;
                int checkY = gy + dy;
                if (IsWithinGrid(checkX, checkY))
                {
                    var tile = _shipManager.Grid.GetTile(checkX, checkY);
                    if (tile.TileTypeId == 15) // Airlock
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
    }

    public override void _Draw()
    {
        if (_shipManager == null) return;

        Color playerColor = IsEVA ? Colors.Magenta : (IsPiloting ? Colors.Cyan : Colors.LawnGreen);
        DrawCircle(Vector2.Zero, Radius, playerColor);
        DrawCircle(Vector2.Zero, Radius * 0.5f, Colors.White);

        // Interaction Prompts
        if (!IsPiloting && !_showStorageUI)
        {
            float tileSize = _shipManager.TileSize;
            int gx = Mathf.FloorToInt(Position.X / tileSize);
            int gy = Mathf.FloorToInt(Position.Y / tileSize);

            bool nearSeat = false;
            bool nearAirlock = false;
            bool nearStorage = false;

            for (int dy = -1; dy <= 1; dy++)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    int checkX = gx + dx;
                    int checkY = gy + dy;
                    if (IsWithinGrid(checkX, checkY))
                    {
                        var tile = _shipManager.Grid.GetTile(checkX, checkY);
                        if (tile.IsPilotSeat) nearSeat = true;
                        if (tile.TileTypeId == 15) nearAirlock = true;
                        if (tile.TileTypeId == 12) nearStorage = true;
                    }
                }
            }

            if (nearSeat && !IsEVA)
            {
                DrawString(ThemeDB.FallbackFont, new Vector2(-12, -12), "[F] Pilot", HorizontalAlignment.Left, -1, 10, Colors.Yellow);
            }
            else if (nearStorage && !IsEVA)
            {
                DrawString(ThemeDB.FallbackFont, new Vector2(-22, -12), "[F] Storage", HorizontalAlignment.Left, -1, 10, Colors.SpringGreen);
            }
            else if (nearAirlock)
            {
                string prompt = IsEVA ? "[F] Board Ship" : "[F] Exit Airlock";
                DrawString(ThemeDB.FallbackFont, new Vector2(-20, -12), prompt, HorizontalAlignment.Left, -1, 10, Colors.Magenta);
            }
        }

        // HUD Status Bars (Health, Oxygen, Ship Power)
        Vector2 hudPos = new Vector2(-120, -110);
        
        // HP Bar
        DrawRect(new Rect2(hudPos, new Vector2(80, 7)), new Color(0.2f, 0.05f, 0.05f, 0.8f), filled: true);
        DrawRect(new Rect2(hudPos, new Vector2(80 * (Health / MaxHealth), 7)), Colors.Crimson, filled: true);
        DrawRect(new Rect2(hudPos, new Vector2(80, 7)), Colors.DarkRed, filled: false, width: 1f);
        DrawString(ThemeDB.FallbackFont, hudPos + new Vector2(85, 6), $"HP {(int)Health}", HorizontalAlignment.Left, -1, 8, Colors.White);

        // O2 Bar
        Vector2 o2Pos = hudPos + new Vector2(0, 10);
        Color o2Color = IsInVacuum ? Colors.OrangeRed : Colors.Cyan;
        DrawRect(new Rect2(o2Pos, new Vector2(80, 7)), new Color(0.05f, 0.15f, 0.2f, 0.8f), filled: true);
        DrawRect(new Rect2(o2Pos, new Vector2(80 * (Oxygen / MaxOxygen), 7)), o2Color, filled: true);
        DrawRect(new Rect2(o2Pos, new Vector2(80, 7)), Colors.DarkCyan, filled: false, width: 1f);
        
        string modeLabel = IsEVA ? "O2 [EVA VACUUM]" : (!_shipManager.IsLifeSupportActive ? "O2 [NO POWER/LS]" : "O2 [INTACT]");
        DrawString(ThemeDB.FallbackFont, o2Pos + new Vector2(85, 6), modeLabel, HorizontalAlignment.Left, -1, 8, o2Color);

        // Ship Power Bar
        Vector2 pwrPos = o2Pos + new Vector2(0, 10);
        float pwrRatio = _shipManager.MaxPowerCapacity > 0 ? _shipManager.StoredPower / _shipManager.MaxPowerCapacity : 0f;
        Color pwrColor = _shipManager.StoredPower > 10f ? Colors.Gold : Colors.Red;
        DrawRect(new Rect2(pwrPos, new Vector2(80, 7)), new Color(0.15f, 0.15f, 0.05f, 0.8f), filled: true);
        DrawRect(new Rect2(pwrPos, new Vector2(80 * pwrRatio, 7)), pwrColor, filled: true);
        DrawRect(new Rect2(pwrPos, new Vector2(80, 7)), Colors.DarkGoldenrod, filled: false, width: 1f);
        DrawString(ThemeDB.FallbackFont, pwrPos + new Vector2(85, 6), $"PWR {(int)_shipManager.StoredPower}/{(int)_shipManager.MaxPowerCapacity}", HorizontalAlignment.Left, -1, 8, pwrColor);

        // Tab Inventory Overlay
        if (_showInventoryUI && !_showStorageUI)
        {
            Vector2 uiOrigin = new Vector2(-60, -80);
            DrawRect(new Rect2(uiOrigin, new Vector2(120, 80)), new Color(0.05f, 0.08f, 0.12f, 0.85f), filled: true);
            DrawRect(new Rect2(uiOrigin, new Vector2(120, 80)), Colors.Cyan, filled: false, width: 1.5f);
            DrawString(ThemeDB.FallbackFont, uiOrigin + new Vector2(10, 15), "INVENTORY [TAB]", HorizontalAlignment.Left, -1, 9, Colors.Cyan);

            int yOffset = 30;
            for (int i = 0; i < Inventory.SlotCount && i < 4; i++)
            {
                var slot = Inventory.GetSlot(i);
                string text = slot.IsEmpty ? $"Slot {i + 1}: [Empty]" : $"{slot.Item} x{slot.Quantity}";
                DrawString(ThemeDB.FallbackFont, uiOrigin + new Vector2(10, yOffset), text, HorizontalAlignment.Left, -1, 8, slot.IsEmpty ? Colors.Gray : Colors.White);
                yOffset += 12;
            }
        }

        // Side-by-Side Storage Cargo UI Overlay
        if (_showStorageUI && _currentStorageCoords.HasValue)
        {
            var storageInv = _shipManager.GetStorageInventory(_currentStorageCoords.Value);

            // Left Box: Player Inventory
            Vector2 pOrigin = new Vector2(-130, -90);
            DrawRect(new Rect2(pOrigin, new Vector2(120, 100)), new Color(0.05f, 0.08f, 0.12f, 0.9f), filled: true);
            DrawRect(new Rect2(pOrigin, new Vector2(120, 100)), Colors.LawnGreen, filled: false, width: 1.5f);
            DrawString(ThemeDB.FallbackFont, pOrigin + new Vector2(8, 14), "PLAYER INVENTORY", HorizontalAlignment.Left, -1, 8, Colors.LawnGreen);

            int py = 28;
            for (int i = 0; i < Inventory.SlotCount && i < 5; i++)
            {
                var slot = Inventory.GetSlot(i);
                string text = slot.IsEmpty ? $"{i + 1}: [Empty]" : $"{i + 1}: {slot.Item} x{slot.Quantity}";
                DrawString(ThemeDB.FallbackFont, pOrigin + new Vector2(8, py), text, HorizontalAlignment.Left, -1, 8, slot.IsEmpty ? Colors.Gray : Colors.White);
                py += 13;
            }

            // Right Box: Ship Storage Container
            Vector2 sOrigin = new Vector2(10, -90);
            DrawRect(new Rect2(sOrigin, new Vector2(120, 100)), new Color(0.05f, 0.08f, 0.12f, 0.9f), filled: true);
            DrawRect(new Rect2(sOrigin, new Vector2(120, 100)), Colors.SpringGreen, filled: false, width: 1.5f);
            DrawString(ThemeDB.FallbackFont, sOrigin + new Vector2(8, 14), "SHIP STORAGE", HorizontalAlignment.Left, -1, 8, Colors.SpringGreen);

            int sy = 28;
            for (int i = 0; i < storageInv.SlotCount && i < 5; i++)
            {
                var slot = storageInv.GetSlot(i);
                string text = slot.IsEmpty ? $"[Empty]" : $"{slot.Item} x{slot.Quantity}";
                DrawString(ThemeDB.FallbackFont, sOrigin + new Vector2(8, sy), text, HorizontalAlignment.Left, -1, 8, slot.IsEmpty ? Colors.Gray : Colors.White);
                sy += 13;
            }

            // Transfer Prompt
            DrawString(ThemeDB.FallbackFont, new Vector2(-60, 20), "[X] DEPOSIT ALL ORE", HorizontalAlignment.Left, -1, 9, Colors.Yellow);
        }
    }
}