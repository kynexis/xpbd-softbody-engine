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
    public bool IsEVA { get; private set; } = false; // Space Walking state
    public Inventory Inventory { get; } = new Inventory(12);

    private bool _showInventoryUI = false;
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

    private void UpdateEnvironmentAndStats(float delta)
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(Position.X / tileSize);
        int gy = Mathf.FloorToInt(Position.Y / tileSize);

        bool onShipTile = IsWithinGrid(gx, gy);
        GridTile currentTile = onShipTile ? _shipManager.Grid.GetTile(gx, gy) : GridTile.Empty;

        // In vacuum if floating in space (IsEVA) or standing on a destroyed/empty tile
        IsInVacuum = IsEVA || !onShipTile || currentTile.IsEmpty || !currentTile.IsWalkable;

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

        // In EVA / Space Walking mode, player can float outside grid bounds in open space
        if (IsEVA)
        {
            if (!IsWithinGrid(gx, gy)) return targetPos; // Free float in deep space!

            var spaceTile = _shipManager.Grid.GetTile(gx, gy);
            if (spaceTile.IsSolid) return currentPos; // Blocked by solid hull armor or asteroid rock

            return targetPos;
        }

        // Inside ship interior mode
        if (!IsWithinGrid(gx, gy)) return currentPos;

        var interiorTile = _shipManager.Grid.GetTile(gx, gy);

        if (interiorTile.IsSolid || !interiorTile.IsWalkable)
        {
            Vector2 slideX = new Vector2(targetPos.X, currentPos.Y);
            int gxX = Mathf.FloorToInt(slideX.X / tileSize);
            int gyX = Mathf.FloorToInt(slideX.Y / tileSize);
            if (IsWithinGrid(gxX, gyX) && _shipManager.Grid.GetTile(gxX, gyX).IsWalkable && !_shipManager.Grid.GetTile(gxX, gyX).IsSolid)
                return slideX;

            Vector2 slideY = new Vector2(currentPos.X, targetPos.Y);
            int gxY = Mathf.FloorToInt(slideY.X / tileSize);
            int gyY = Mathf.FloorToInt(slideY.Y / tileSize);
            if (IsWithinGrid(gxY, gyY) && _shipManager.Grid.GetTile(gxY, gyY).IsWalkable && !_shipManager.Grid.GetTile(gxY, gyY).IsSolid)
                return slideY;

            return currentPos;
        }

        return targetPos;
    }

    private bool IsWithinGrid(int x, int y)
    {
        return _shipManager != null && x >= 0 && x < _shipManager.GridWidth && y >= 0 && y < _shipManager.GridHeight;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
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
                QueueRedraw();
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void HandleObjectInteraction()
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(Position.X / tileSize);
        int gy = Mathf.FloorToInt(Position.Y / tileSize);

        // 1. Check for Pilot Seat interaction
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
        }

        // 2. Check for Airlock / EVA Space Walk interaction
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                int checkX = gx + dx;
                int checkY = gy + dy;
                if (IsWithinGrid(checkX, checkY))
                {
                    var tile = _shipManager.Grid.GetTile(checkX, checkY);
                    if (tile.TileTypeId == 15) // Airlock Tile
                    {
                        IsEVA = !IsEVA; // Toggle between Space Walking and Interior Walking!

                        if (IsEVA)
                        {
                            // Step slightly outside the airlock into space
                            Vector2 airlockCenter = new Vector2((checkX + 0.5f) * tileSize, (checkY + 0.5f) * tileSize);
                            Vector2 shipCenter = new Vector2(_shipManager.GridWidth * 0.5f * tileSize, _shipManager.GridHeight * 0.5f * tileSize);
                            Vector2 pushOutDir = (airlockCenter - shipCenter).Normalized();
                            Position = airlockCenter + pushOutDir * (tileSize * 1.5f);
                        }
                        else
                        {
                            // Step inside airlock corridor
                            Position = new Vector2((checkX + 0.5f) * tileSize, (checkY + 0.5f) * tileSize);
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

        // Draw Player Character (Magenta when in EVA Space Walk, Cyan when Piloting, Green when Interior)
        Color playerColor = IsEVA ? Colors.Magenta : (IsPiloting ? Colors.Cyan : Colors.LawnGreen);
        DrawCircle(Vector2.Zero, Radius, playerColor);
        DrawCircle(Vector2.Zero, Radius * 0.5f, Colors.White);

        // Draw Interaction Prompts
        if (!IsPiloting)
        {
            float tileSize = _shipManager.TileSize;
            int gx = Mathf.FloorToInt(Position.X / tileSize);
            int gy = Mathf.FloorToInt(Position.Y / tileSize);

            bool nearSeat = false;
            bool nearAirlock = false;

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
                    }
                }
            }

            if (nearSeat && !IsEVA)
            {
                DrawString(ThemeDB.FallbackFont, new Vector2(-12, -12), "[F] Pilot", HorizontalAlignment.Left, -1, 10, Colors.Yellow);
            }
            else if (nearAirlock)
            {
                string prompt = IsEVA ? "[F] Board Ship" : "[F] Exit Airlock";
                DrawString(ThemeDB.FallbackFont, new Vector2(-20, -12), prompt, HorizontalAlignment.Left, -1, 10, Colors.Magenta);
            }
        }

        // Draw Player HUD (Health & Oxygen)
        Vector2 hudPos = new Vector2(-120, -110);
        DrawRect(new Rect2(hudPos, new Vector2(80, 8)), new Color(0.2f, 0.05f, 0.05f, 0.8f), filled: true);
        DrawRect(new Rect2(hudPos, new Vector2(80 * (Health / MaxHealth), 8)), Colors.Crimson, filled: true);
        DrawRect(new Rect2(hudPos, new Vector2(80, 8)), Colors.DarkRed, filled: false, width: 1f);
        DrawString(ThemeDB.FallbackFont, hudPos + new Vector2(85, 7), $"HP {(int)Health}", HorizontalAlignment.Left, -1, 8, Colors.White);

        Vector2 o2Pos = hudPos + new Vector2(0, 12);
        Color o2Color = IsInVacuum ? Colors.OrangeRed : Colors.Cyan;
        DrawRect(new Rect2(o2Pos, new Vector2(80, 8)), new Color(0.05f, 0.15f, 0.2f, 0.8f), filled: true);
        DrawRect(new Rect2(o2Pos, new Vector2(80 * (Oxygen / MaxOxygen), 8)), o2Color, filled: true);
        DrawRect(new Rect2(o2Pos, new Vector2(80, 8)), Colors.DarkCyan, filled: false, width: 1f);
        string modeLabel = IsEVA ? "O2 [EVA VACUUM]" : (IsInVacuum ? "O2 [VACUUM]" : "O2 [INTACT]");
        DrawString(ThemeDB.FallbackFont, o2Pos + new Vector2(85, 7), modeLabel, HorizontalAlignment.Left, -1, 8, o2Color);

        // Draw Tab Inventory UI Overlay
        if (_showInventoryUI)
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
    }
}