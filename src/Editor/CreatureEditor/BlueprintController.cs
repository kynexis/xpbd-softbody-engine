using Godot;
using System.Collections.Generic;
using System.Linq;
using SpaceSurvival.Physics;
using SpaceSurvival.UI;

namespace SpaceSurvival.Editor.CreatureEditor;

public partial class BlueprintController : Node2D
{
    private DrawingCanvas drawingCanvas;
    private Camera2D camera;
    private Dictionary<Vector2I, CellData> creatureData = new();
    private CellType currentBrushType = CellType.Basic;

    private EditorRoot editorRoot;
    private bool isSymmetryEnabled = false;
    private bool isDraggingHandle = false;
    private Vector2 symmetryHandleWorldPos = Vector2.Zero;
    private const float HandleRadius = 10.0f;
    private int brushRadius = 0;

    [Signal] public delegate void SymmetryModeDisabledEventHandler();

    public void SetBrushType(CellType type) => currentBrushType = type;
    public Dictionary<Vector2I, CellData> GetCreatureData() => creatureData;
    public void SetSymmetryMode(bool isEnabled) => isSymmetryEnabled = isEnabled;

    public void RotateBlueprint(bool clockwise)
    {
        if (isSymmetryEnabled)
        {
            isSymmetryEnabled = false;
            EmitSignal(nameof(SymmetryModeDisabled));
        }

        var rotatedCreatureData = new Dictionary<Vector2I, CellData>();

        foreach (CellData cell in creatureData.Values.ToList())
        {
            int q = cell.HexPosition.X;
            int r = cell.HexPosition.Y;
            int s = -q - r;

            Vector2I newHexPos = clockwise ? new Vector2I(-r, -s) : new Vector2I(-s, -q);
            rotatedCreatureData[newHexPos] = new CellData(newHexPos, cell.Type);
        }

        creatureData = rotatedCreatureData;
        drawingCanvas.CreatureData = this.creatureData;
    }

    public void SetBrushRadius(int radius)
    {
        this.brushRadius = radius;
        drawingCanvas.SetMouseGridRadius(radius);
    }

    public override void _Ready()
    {
        drawingCanvas = GetNode<DrawingCanvas>("DrawingCanvas");
        camera = GetNode<Camera2D>("Camera2D");
        
        var dataBus = GetNodeOrNull<CreatureDataBus>("/root/CreatureDataBus");
        if (dataBus != null && dataBus.DataToEdit != null && dataBus.DataToEdit.Count > 0)
        {
            this.creatureData = dataBus.DataToEdit;
            dataBus.DataToEdit = null;
        }

        drawingCanvas.CreatureData = this.creatureData;
        editorRoot = GetNodeOrNull<EditorRoot>("../../..");
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (isSymmetryEnabled && @event is InputEventMouseButton dragEvent && dragEvent.ButtonIndex == MouseButton.Left)
        {
            if (dragEvent.Pressed)
            {
                if (GetLocalMousePosition().DistanceTo(symmetryHandleWorldPos * DrawingCanvas.VisualScale) <= HandleRadius)
                {
                    isDraggingHandle = true;
                    GetViewport().SetInputAsHandled();
                    return;
                }
            }
            else
            {
                isDraggingHandle = false;
                SnapSymmetryHandle();
            }
        }

        if (editorRoot == null || !editorRoot.IsMouseInHexagon() || isDraggingHandle) return;

        if (@event is InputEventMouseButton wheelEvent)
        {
            if (wheelEvent.ButtonIndex == MouseButton.WheelUp)
            {
                camera.Zoom *= 0.9f;
                GetViewport().SetInputAsHandled();
            }
            if (wheelEvent.ButtonIndex == MouseButton.WheelDown)
            {
                camera.Zoom *= 1.1f;
                GetViewport().SetInputAsHandled();
            }
        }

        if (@event is InputEventMouseMotion motionEvent)
        {
            if (motionEvent.ButtonMask == MouseButtonMask.Middle)
            {
                camera.Position -= (motionEvent.Relative / camera.Zoom) / DrawingCanvas.VisualScale;
                GetViewport().SetInputAsHandled();
            }
        }
    }

    public override void _Process(double delta)
    {
        Vector2 logicalMousePos = GetLocalMousePosition() / DrawingCanvas.VisualScale;
        Vector2I hexCoord = HexGrid.WorldToHex(logicalMousePos);
        drawingCanvas.MouseHexCoord = hexCoord;

        if (isDraggingHandle)
        {
            symmetryHandleWorldPos = logicalMousePos;
        }

        drawingCanvas.IsSymmetryLineVisible = this.isSymmetryEnabled;
        drawingCanvas.SymmetryHandlePosition = this.isSymmetryEnabled ? this.symmetryHandleWorldPos : null;

        if (editorRoot != null && editorRoot.IsMouseInHexagon() && !isDraggingHandle)
        {
            if (Input.IsMouseButtonPressed(MouseButton.Left))
            {
                PlaceCell(hexCoord);
            }
            else if (Input.IsMouseButtonPressed(MouseButton.Right))
            {
                EraseCell(hexCoord);
            }
        }

        drawingCanvas.QueueRedraw();
    }

    private void PlaceCell(Vector2I centerHexCoord)
    {
        for (int q = -brushRadius; q <= brushRadius; q++)
        {
            for (int r = -brushRadius; r <= brushRadius; r++)
            {
                if (Mathf.Abs(q + r) > brushRadius) continue;

                Vector2I targetHex = centerHexCoord + new Vector2I(q, r);

                if (!creatureData.TryGetValue(targetHex, out var cell) || cell.Type != currentBrushType)
                {
                    creatureData[targetHex] = new CellData(targetHex, currentBrushType);
                }

                if (isSymmetryEnabled)
                {
                    Vector2 worldPos = HexGrid.HexToWorld(targetHex);
                    float symmetryAxisX = symmetryHandleWorldPos.X;
                    float distanceToAxis = worldPos.X - symmetryAxisX;
                    float mirroredX = symmetryAxisX - distanceToAxis;
                    Vector2 mirroredWorldPos = new Vector2(mirroredX, worldPos.Y);
                    Vector2I mirroredCoord = HexGrid.WorldToHex(mirroredWorldPos);

                    if (!creatureData.TryGetValue(mirroredCoord, out var mCell) || mCell.Type != currentBrushType)
                    {
                        creatureData[mirroredCoord] = new CellData(mirroredCoord, currentBrushType);
                    }
                }
            }
        }
    }

    private void EraseCell(Vector2I centerHexCoord)
    {
        for (int q = -brushRadius; q <= brushRadius; q++)
        {
            for (int r = -brushRadius; r <= brushRadius; r++)
            {
                if (Mathf.Abs(q + r) > brushRadius) continue;

                Vector2I targetHex = centerHexCoord + new Vector2I(q, r);
                
                creatureData.Remove(targetHex);

                if (isSymmetryEnabled)
                {
                    Vector2 worldPos = HexGrid.HexToWorld(targetHex);
                    float symmetryAxisX = symmetryHandleWorldPos.X;
                    float distanceToAxis = worldPos.X - symmetryAxisX;
                    float mirroredX = symmetryAxisX - distanceToAxis;
                    Vector2 mirroredWorldPos = new Vector2(mirroredX, worldPos.Y);
                    Vector2I mirroredCoord = HexGrid.WorldToHex(mirroredWorldPos);

                    creatureData.Remove(mirroredCoord);
                }
            }
        }
    }

    private void SnapSymmetryHandle()
    {
        Vector2 handlePos = symmetryHandleWorldPos;
        Vector2I containingHex = HexGrid.WorldToHex(handlePos);

        Vector2 centerOfContainingHex = HexGrid.HexToWorld(containingHex);
        float centerLineX = centerOfContainingHex.X;

        Vector2 centerOfRightHex = HexGrid.HexToWorld(containingHex + new Vector2I(1, 0));
        float rightEdgeX = (centerLineX + centerOfRightHex.X) / 2.0f;

        Vector2 centerOfLeftHex = HexGrid.HexToWorld(containingHex + new Vector2I(-1, 0));
        float leftEdgeX = (centerLineX + centerOfLeftHex.X) / 2.0f;

        float distToCenter = Mathf.Abs(handlePos.X - centerLineX);
        float distToLeft = Mathf.Abs(handlePos.X - leftEdgeX);
        float distToRight = Mathf.Abs(handlePos.X - rightEdgeX);

        float snappedX = centerLineX;
        if (distToLeft < distToCenter && distToLeft < distToRight) snappedX = leftEdgeX;
        else if (distToRight < distToCenter && distToRight < distToLeft) snappedX = rightEdgeX;

        symmetryHandleWorldPos = new Vector2(snappedX, handlePos.Y);
    }
}