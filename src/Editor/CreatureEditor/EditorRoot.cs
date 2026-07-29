using Godot;
using SpaceSurvival.Physics;
using SpaceSurvival.UI;

namespace SpaceSurvival.Editor.CreatureEditor;

public partial class EditorRoot : Control
{
    [Export(PropertyHint.File, "*.tscn")] private string mainScenePath = "res://src/World/SpaceWorld.tscn";

    private BlueprintController blueprintController;
    private ColorRect hexagonMask;
    private ShaderMaterial hexagonMaterial;
    private const float HexagonScale = 1.0f;
    private CheckButton symmetryButton;

    private void _on_brush_size_slider_value_changed(float value)
    {
        blueprintController.SetBrushRadius((int)value);
    }

    public override void _Ready()
    {
        blueprintController = GetNode<BlueprintController>("%BlueprintController");
        hexagonMask = GetNode<ColorRect>("%HexagonMask");
        symmetryButton = GetNode<CheckButton>("%SymmetryButton");

        if (hexagonMask.Material is ShaderMaterial shaderMat)
        {
            hexagonMaterial = shaderMat;
            hexagonMaterial.SetShaderParameter("scale", HexagonScale);
        }

        blueprintController.SymmetryModeDisabled += _on_blueprint_controller_symmetry_mode_disabled;
    }

    public override void _Process(double delta)
    {
        if (hexagonMaterial != null)
        {
            hexagonMaterial.SetShaderParameter("node_size", hexagonMask.Size);
        }
    }

    public bool IsMouseInHexagon()
    {
        if (hexagonMask == null) return true;
        Rect2 rect = hexagonMask.GetGlobalRect();
        Vector2 mousePos = GetGlobalMousePosition();

        if (!rect.HasPoint(mousePos)) return false;

        Vector2 nodeSize = hexagonMask.Size;
        Vector2 uv = (mousePos - rect.Position) / rect.Size;
        Vector2 centeredUv = uv - new Vector2(0.5f, 0.5f);

        if (nodeSize.Y > 0.0f) centeredUv.X *= nodeSize.X / nodeSize.Y;
        centeredUv *= HexagonScale;

        Vector2 p = centeredUv.Abs();
        float hexDist = Mathf.Max(p.X * 0.866025f + p.Y * 0.5f, p.Y);

        return hexDist <= 0.45f;
    }

    private void _on_rotate_left_button_pressed() => blueprintController.RotateBlueprint(clockwise: false);
    private void _on_rotate_right_button_pressed() => blueprintController.RotateBlueprint(clockwise: true);

    private void _on_blueprint_controller_symmetry_mode_disabled()
    {
        if (symmetryButton != null) symmetryButton.ButtonPressed = false;
    }

    // --- Cell Palette Buttons ---
    private void _on_basic_button_pressed() => blueprintController.SetBrushType(CellType.Basic);
    private void _on_heart_button_pressed() => blueprintController.SetBrushType(CellType.Heart);
    private void _on_spike_button_pressed() => blueprintController.SetBrushType(CellType.Spike);
    private void _on_jet_button_pressed() => blueprintController.SetBrushType(CellType.Jet);
    private void _on_ability_trigger_button_pressed() => blueprintController.SetBrushType(CellType.AbilityTrigger);
    private void _on_seeker_button_pressed() => blueprintController.SetBrushType(CellType.Seeker);
    private void _on_heat_pump_button_pressed() => blueprintController.SetBrushType(CellType.HeatPump);
    private void _on_lightning_button_pressed() => blueprintController.SetBrushType(CellType.Lightning);

    private void _on_symmetry_button_toggled(bool isEnabled)
    {
        blueprintController.SetSymmetryMode(isEnabled);
    }

    private void _on_spawn_creature_button_pressed()
    {
        if (string.IsNullOrEmpty(mainScenePath))
        {
            GD.PrintErr("Main Scene Path has not been set in Inspector for EditorRoot!");
            return;
        }

        var dataBus = GetNodeOrNull<CreatureDataBus>("/root/CreatureDataBus");
        if (dataBus != null)
        {
            var data = blueprintController.GetCreatureData();
            dataBus.DataToSpawn = data;
            
            // Auto-save blueprint to user storage
            dataBus.SaveBlueprint("current_creature", data);
        }

        GetTree().ChangeSceneToFile(mainScenePath);
    }
}