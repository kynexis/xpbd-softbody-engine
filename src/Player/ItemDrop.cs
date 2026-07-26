using Godot;

namespace SpaceSurvival.Player;

public partial class ItemDrop : Node2D
{
    [Export] public ItemType Item { get; set; } = ItemType.GoldOre;
    [Export] public int Quantity { get; set; } = 1;
    [Export] public float MagnetRadius { get; set; } = 90f;
    [Export] public float MagnetSpeed { get; set; } = 220f;

    private Vector2 _velocity;

    public override void _Ready()
    {
        ZIndex = 5;
        // Random drift speed upon drop creation
        var rng = new RandomNumberGenerator();
        rng.Randomize();
        float angle = rng.RandfRange(0f, Mathf.Tau);
        _velocity = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * rng.RandfRange(10f, 30f);
    }

    public override void _PhysicsProcess(double delta)
    {
        float floatDelta = (float)delta;
        Position += _velocity * floatDelta;
        _velocity = _velocity.Lerp(Vector2.Zero, floatDelta * 2f); // Friction dampening

        // Find Player for magnetic attraction
        var player = GetTree().Root.FindChild("PlayerController", recursive: true, owned: false) as PlayerController;

        if (player != null)
        {
            Vector2 playerWorldPos = player.GlobalPosition;
            float distToPlayer = GlobalPosition.DistanceTo(playerWorldPos);

            if (distToPlayer <= MagnetRadius)
            {
                // Pull smoothly toward player
                Vector2 pullDir = (playerWorldPos - GlobalPosition).Normalized();
                GlobalPosition = GlobalPosition.MoveToward(playerWorldPos, MagnetSpeed * floatDelta);

                // Collect into player inventory
                if (distToPlayer < 12f)
                {
                    if (player.Inventory.AddItem(Item, Quantity))
                    {
                        QueueFree(); // Absorbed into inventory!
                    }
                }
            }
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        Color gemColor = Item switch
        {
            ItemType.GoldOre => Colors.Gold,
            ItemType.RockChunk => new Color(0.6f, 0.5f, 0.4f),
            ItemType.IronIngot => Colors.LightGray,
            _ => Colors.Cyan
        };

        DrawCircle(Vector2.Zero, 4f, gemColor);
        DrawCircle(Vector2.Zero, 2f, Colors.White);
    }
}