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

        // 1. Environmental Oxygen & Health Check
        UpdateEnvironmentAndStats(floatDelta);

        // 2. Lock to seat if piloting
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

        // 3. Movement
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

        // Check if player is standing on an intact pressurized ship tile
        bool onShipTile = IsWithinGrid(gx, gy);
        GridTile currentTile = onShipTile ? _shipManager.Grid.GetTile(gx, gy) : GridTile.Empty;

        // In vacuum if floating outside ship bounds or standing on a destroyed/empty tile
        IsInVacuum = !onShipTile || currentTile.IsEmpty || !currentTile.IsWalkable;

        if (IsInVacuum)
        {
            // Deplete oxygen in vacuum
            Oxygen = Mathf.Max(0f, Oxygen - 10f * delta);

            // Choke / Suffocate if out of oxygen
            if (Oxygen <= 0f)
            {
                Health = Mathf.Max(0f, Health - 15f * delta);
            }
        }
        else
        {
            // Refill oxygen inside pressurized ship corridors
            Oxygen = Mathf.Min(MaxOxygen, Oxygen + 25f * delta);
        }
    }

    private Vector2 ResolveWallCollisions(Vector2 currentPos, Vector2 targetPos)
    {
        float tileSize = _shipManager.TileSize;
        int gx = Mathf.FloorToInt(targetPos.X / tileSize);
        int gy = Mathf.FloorToInt(targetPos.Y / tileSize);

        if (!IsWithinGrid(gx, gy)) return currentPos;

        var tile = _shipManager.Grid.GetTile(gx, gy);

        if (tile.IsSolid || !tile.IsWalkable)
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
                TogglePilotingState();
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

    private void TogglePilotingState()
    {
        if (IsPiloting)
        {
            IsPiloting = false;
            _currentPilotSeatCoords = null;
        }
        else
        {
            float tileSize = _shipManager.TileSize;
            int gx = Mathf.FloorToInt(Position.X / tileSize);
            int gy = Mathf.FloorToInt(Position.Y / tileSize);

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
                            IsPiloting = true;
                            _currentPilotSeatCoords = new Vector2I(checkX, checkY);
                            return;
                        }
                    }
                }
            }
        }
    }

    public override void _Draw()
    {
        if (_shipManager == null) return;

        // 1. Draw Player Character
        Color playerColor = IsPiloting ? Colors.Cyan : Colors.LawnGreen;
        DrawCircle(Vector2.Zero, Radius, playerColor);
        DrawCircle(Vector2.Zero, Radius * 0.5f, Colors.White);

        // 2. Draw Interaction Prompt
        if (!IsPiloting)
        {
            float tileSize = _shipManager.TileSize;
            int gx = Mathf.FloorToInt(Position.X / tileSize);
            int gy = Mathf.FloorToInt(Position.Y / tileSize);

            bool nearSeat = false;
            for (int dy = -1; dy <= 1 && !nearSeat; dy++)
            {
                for (int dx = -1; dx <= 1 && !nearSeat; dx++)
                {
                    int checkX = gx + dx;
                    int checkY = gy + dy;
                    if (IsWithinGrid(checkX, checkY) && _shipManager.Grid.GetTile(checkX, checkY).IsPilotSeat)
                    {
                        nearSeat = true;
                    }
                }
            }

            if (nearSeat)
            {
                DrawString(ThemeDB.FallbackFont, new Vector2(-12, -12), "[F] Pilot", HorizontalAlignment.Left, -1, 10, Colors.Yellow);
            }
        }

        // 3. Draw Player HUD (Health & Oxygen Bars)
        Vector2 hudPos = new Vector2(-120, -110);
        
        // Health Bar
        DrawRect(new Rect2(hudPos, new Vector2(80, 8)), new Color(0.2f, 0.05f, 0.05f, 0.8f), filled: true);
        DrawRect(new Rect2(hudPos, new Vector2(80 * (Health / MaxHealth), 8)), Colors.Crimson, filled: true);
        DrawRect(new Rect2(hudPos, new Vector2(80, 8)), Colors.DarkRed, filled: false, width: 1f);
        DrawString(ThemeDB.FallbackFont, hudPos + new Vector2(85, 7), $"HP {(int)Health}", HorizontalAlignment.Left, -1, 8, Colors.White);

        // Oxygen Bar
        Vector2 o2Pos = hudPos + new Vector2(0, 12);
        Color o2Color = IsInVacuum ? Colors.OrangeRed : Colors.Cyan;
        DrawRect(new Rect2(o2Pos, new Vector2(80, 8)), new Color(0.05f, 0.15f, 0.2f, 0.8f), filled: true);
        DrawRect(new Rect2(o2Pos, new Vector2(80 * (Oxygen / MaxOxygen), 8)), o2Color, filled: true);
        DrawRect(new Rect2(o2Pos, new Vector2(80, 8)), Colors.DarkCyan, filled: false, width: 1f);
        DrawString(ThemeDB.FallbackFont, o2Pos + new Vector2(85, 7), IsInVacuum ? "O2 [VACUUM]" : "O2 [INTACT]", HorizontalAlignment.Left, -1, 8, o2Color);

        // 4. Draw Tab Inventory UI Overlay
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