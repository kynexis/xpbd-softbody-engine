using Godot;

namespace SpaceSurvival.Editor;

/// <summary>
/// Renders grid lines, hover cursor previews, and symmetry indicators over the editor.
/// </summary>
public partial class EditorOverlay : Node2D
{
    public int GridWidth { get; set; } = 32;
    public int GridHeight { get; set; } = 32;
    public float TileSize { get; set; } = 16f;

    public Vector2I MouseGridPos { get; set; } = new Vector2I(-1, -1);
    public bool ShowSymmetry { get; set; } = false;
    public float SymmetryAxisX { get; set; } = 16f; // Grid column X

    public override void _Draw()
    {
        float totalWidth = GridWidth * TileSize;
        float totalHeight = GridHeight * TileSize;

        // 1. Draw Grid Lines
        Color gridColor = new Color(1f, 1f, 1f, 0.1f);
        for (int x = 0; x <= GridWidth; x++)
        {
            float posX = x * TileSize;
            DrawLine(new Vector2(posX, 0), new Vector2(posX, totalHeight), gridColor, 1f);
        }
        for (int y = 0; y <= GridHeight; y++)
        {
            float posY = y * TileSize;
            DrawLine(new Vector2(0, posY), new Vector2(totalWidth, posY), gridColor, 1f);
        }

        // 2. Draw Symmetry Axis
        if (ShowSymmetry)
        {
            float axisPx = SymmetryAxisX * TileSize;
            Color symColor = new Color(0.2f, 0.8f, 1f, 0.6f);
            DrawLine(new Vector2(axisPx, 0), new Vector2(axisPx, totalHeight), symColor, 2f);
        }

        // 3. Draw Mouse Hover Preview Box
        if (MouseGridPos.X >= 0 && MouseGridPos.X < GridWidth &&
            MouseGridPos.Y >= 0 && MouseGridPos.Y < GridHeight)
        {
            Rect2 hoverRect = new Rect2(MouseGridPos.X * TileSize, MouseGridPos.Y * TileSize, TileSize, TileSize);
            DrawRect(hoverRect, new Color(0f, 1f, 0.5f, 0.3f), filled: true);
            DrawRect(hoverRect, Colors.Lime, filled: false, width: 1.5f);

            // Draw Mirrored Hover Preview if Symmetry is active
            if (ShowSymmetry)
            {
                int mirroredX = Mathf.RoundToInt(2 * SymmetryAxisX - MouseGridPos.X - 1);
                if (mirroredX >= 0 && mirroredX < GridWidth)
                {
                    Rect2 mirrorRect = new Rect2(mirroredX * TileSize, MouseGridPos.Y * TileSize, TileSize, TileSize);
                    DrawRect(mirrorRect, new Color(0.2f, 0.8f, 1f, 0.3f), filled: true);
                    DrawRect(mirrorRect, Colors.Cyan, filled: false, width: 1.5f);
                }
            }
        }
    }
}