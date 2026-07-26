using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Grid;

namespace SpaceSurvival.Player;

public partial class PlayerController : Node2D
{
    [Export] public float MoveSpeed { get; set; } = 120f;
    [Export] public float Radius { get; set; } = 6f;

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
            Vector2 desiredPos = Position + inputDir * MoveSpeed * (float)delta;
            Position = ResolveWallCollisions(Position, desiredPos);
        }

        QueueRedraw();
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

        Color playerColor = IsPiloting ? Colors.Cyan : Colors.LawnGreen;
        DrawCircle(Vector2.Zero, Radius, playerColor);
        DrawCircle(Vector2.Zero, Radius * 0.5f, Colors.White);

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

        // Draw Tab Inventory UI Overlay
        if (_showInventoryUI)
        {
            Vector2 uiOrigin = new Vector2(-60, -100);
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