using Godot;
using System.Collections.Generic;
using SpaceSurvival.Physics;

namespace SpaceSurvival.Editor.CreatureEditor;

public partial class DrawingCanvas : Node2D
{
    public Dictionary<Vector2I, CellData> CreatureData { get; set; }
    public Vector2I? MouseHexCoord { get; set; }
    public bool IsSymmetryLineVisible { get; set; } = false;
    public Vector2? SymmetryHandlePosition { get; set; }
    public const float VisualScale = 8.0f;

    private int mouseGridDrawRadius = 3;
    private Camera2D camera;

    public void SetMouseGridRadius(int radius)
    {
        mouseGridDrawRadius = radius + 1;
    }

    public override void _Ready()
    {
        camera = GetParent().GetNode<Camera2D>("Camera2D");
    }

    public override void _Draw()
    {
        if (CreatureData == null) return;

        var hexesToDraw = new HashSet<Vector2I>();

        // 1. Add hexes for existing cells and neighbor padding
        foreach (var hex in CreatureData.Keys)
        {
            hexesToDraw.Add(hex);
            hexesToDraw.Add(hex + new Vector2I(1, 0));
            hexesToDraw.Add(hex + new Vector2I(-1, 0));
            hexesToDraw.Add(hex + new Vector2I(0, 1));
            hexesToDraw.Add(hex + new Vector2I(0, -1));
            hexesToDraw.Add(hex + new Vector2I(1, -1));
            hexesToDraw.Add(hex + new Vector2I(-1, 1));
        }

        // 2. Add hexes around mouse brush
        if (MouseHexCoord.HasValue)
        {
            for (int q = -mouseGridDrawRadius; q <= mouseGridDrawRadius; q++)
            {
                for (int r = -mouseGridDrawRadius; r <= mouseGridDrawRadius; r++)
                {
                    if (Mathf.Abs(q + r) <= mouseGridDrawRadius)
                    {
                        hexesToDraw.Add(MouseHexCoord.Value + new Vector2I(q, r));
                    }
                }
            }
        }

        // 3. Draw grid lines
        foreach (var hexCoord in hexesToDraw)
        {
            DrawHexOutline(hexCoord, new Color(1, 1, 1, 0.2f), VisualScale);
        }

        // 4. Draw Dashed Symmetry Line
        if (IsSymmetryLineVisible && SymmetryHandlePosition.HasValue)
        {
            DrawSymmetryLine(SymmetryHandlePosition.Value.X, VisualScale);
            DrawCircle(SymmetryHandlePosition.Value * VisualScale, 8.0f, new Color(1, 1, 1, 0.8f));
        }

        // 5. Draw cell circles using CellProperties
        foreach (CellData cell in CreatureData.Values)
        {
            Vector2 center = HexGrid.HexToWorld(cell.HexPosition) * VisualScale;
            float radius = HexGrid.HexSize * 0.8f * VisualScale;
            
            Color color = CellProperties.Properties.TryGetValue(cell.Type, out var props) 
                ? props.DrawColor 
                : Colors.White;

            DrawCircle(center, radius, color);
        }
    }

    private void DrawSymmetryLine(float axisX, float scale)
    {
        if (camera == null) return;
        Rect2 visibleRect = GetViewportRect();
        float topY = (camera.Position.Y - (visibleRect.Size.Y / 2 / camera.Zoom.Y));
        float bottomY = (camera.Position.Y + (visibleRect.Size.Y / 2 / camera.Zoom.Y));
        float dashLength = 10.0f;
        float gapLength = 8.0f;
        Color dashColor = new Color(1, 1, 1, 0.5f);
        float currentY = topY;

        while (currentY < bottomY)
        {
            Vector2 startPoint = new Vector2(axisX * scale, currentY);
            Vector2 endPoint = new Vector2(axisX * scale, currentY + dashLength);
            DrawLine(startPoint, endPoint, dashColor, 1.0f);
            currentY += dashLength + gapLength;
        }
    }

    private void DrawHexOutline(Vector2I hexCoord, Color color, float scale)
    {
        Vector2 center = HexGrid.HexToWorld(hexCoord) * scale;
        Vector2[] corners = new Vector2[6];
        for (int i = 0; i < 6; i++)
        {
            float angle = Mathf.DegToRad(60 * i - 30);
            corners[i] = center + new Vector2(HexGrid.HexSize * scale, 0).Rotated(angle);
        }
        for (int i = 0; i < 6; i++)
        {
            DrawLine(corners[i], corners[(i + 1) % 6], color, 1.0f);
        }
    }
}