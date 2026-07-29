using Godot;
using SpaceSurvival.Physics;
using SpaceSurvival.UI;

namespace SpaceSurvival.Editor.CreatureEditor;

public partial class EditorRoot : Control
{
    [Export(PropertyHint.File, "*.tscn")] private string mainScenePath = "res://Main.tscn";
    [Export(PropertyHint.File, "*.tscn")] private string mainMenuScenePath = "res://src/UI/MainMenu.tscn";

    private BlueprintController blueprintController;
    private ColorRect hexagonMask;
    private ShaderMaterial hexagonMaterial;
    private const float HexagonScale = 1.0f;
    private CheckButton symmetryButton;

    public override void _Ready()
    {
        blueprintController = GetNodeOrNull<BlueprintController>("%BlueprintController");
        hexagonMask = GetNodeOrNull<ColorRect>("%HexagonMask");
        symmetryButton = GetNodeOrNull<CheckButton>("%SymmetryButton");

        if (hexagonMask != null && hexagonMask.Material is ShaderMaterial shaderMat)
        {
            hexagonMaterial = shaderMat;
            hexagonMaterial.SetShaderParameter("scale", HexagonScale);
        }

        if (blueprintController != null)
        {
            blueprintController.SymmetryModeDisabled += _on_blueprint_controller_symmetry_mode_disabled;
        }

        // --- Native Godot C# Event Connections ---
        BindPressed("%RotateLeftButton", _on_rotate_left_button_pressed);
        BindPressed("%RotateRightButton", _on_rotate_right_button_pressed);
        BindPressed("%SpawnButton", _on_spawn_creature_button_pressed);
        BindPressed("%SpawnCreatureButton", _on_spawn_creature_button_pressed);
        BindPressed("%SaveButton", _on_save_blueprint_button_pressed);
        BindPressed("%BackButton", _on_back_to_menu_button_pressed);

        // Sliders & CheckButtons
        var slider = GetNodeOrNull<Range>("%BrushSizeSlider");
        if (slider != null) slider.ValueChanged += (double val) => _on_brush_size_slider_value_changed((float)val);

        if (symmetryButton != null) symmetryButton.Toggled += _on_symmetry_button_toggled;

        // Palette Buttons
        BindPressed("%BasicButton", _on_basic_button_pressed);
        BindPressed("%HeartButton", _on_heart_button_pressed);
        BindPressed("%SpikeButton", _on_spike_button_pressed);
        BindPressed("%JetButton", _on_jet_button_pressed);
        BindPressed("%AbilityTriggerButton", _on_ability_trigger_button_pressed);
        BindPressed("%SeekerButton", _on_seeker_button_pressed);
        BindPressed("%HeatPumpButton", _on_heat_pump_button_pressed);
        BindPressed("%LightningButton", _on_lightning_button_pressed);
    }

    private void BindPressed(string nodePath, System.Action method)
    {
        var button = GetNodeOrNull<Button>(nodePath);
        if (button != null)
        {
            button.Pressed += method;
        }
    }

    public override void _Process(double delta)
    {
        if (hexagonMaterial != null && hexagonMask != null)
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

    private void _on_brush_size_slider_value_changed(float value) => blueprintController?.SetBrushRadius((int)value);
    private void _on_rotate_left_button_pressed() => blueprintController?.RotateBlueprint(clockwise: false);
    private void _on_rotate_right_button_pressed() => blueprintController?.RotateBlueprint(clockwise: true);

    private void _on_blueprint_controller_symmetry_mode_disabled()
    {
        if (symmetryButton != null) symmetryButton.ButtonPressed = false;
    }

    // --- Cell Palette Callbacks ---
    private void _on_basic_button_pressed() => blueprintController?.SetBrushType(CellType.Basic);
    private void _on_heart_button_pressed() => blueprintController?.SetBrushType(CellType.Heart);
    private void _on_spike_button_pressed() => blueprintController?.SetBrushType(CellType.Spike);
    private void _on_jet_button_pressed() => blueprintController?.SetBrushType(CellType.Jet);
    private void _on_ability_trigger_button_pressed() => blueprintController?.SetBrushType(CellType.AbilityTrigger);
    private void _on_seeker_button_pressed() => blueprintController?.SetBrushType(CellType.Seeker);
    private void _on_heat_pump_button_pressed() => blueprintController?.SetBrushType(CellType.HeatPump);
    private void _on_lightning_button_pressed() => blueprintController?.SetBrushType(CellType.Lightning);

    private void _on_symmetry_button_toggled(bool isEnabled) => blueprintController?.SetSymmetryMode(isEnabled);

    private void _on_save_blueprint_button_pressed()
    {
        var dataBus = GetNodeOrNull<CreatureDataBus>("/root/CreatureDataBus");
        if (dataBus != null && blueprintController != null)
        {
            var data = blueprintController.GetCreatureData();
            dataBus.SaveBlueprint("player_creature", data);
            GD.Print("Saved blueprint to user://blueprints/player_creature.json");
        }
    }

    private void _on_back_to_menu_button_pressed()
    {
        if (!string.IsNullOrEmpty(mainMenuScenePath))
        {
            GetTree().ChangeSceneToFile(mainMenuScenePath);
        }
    }

    private void _on_spawn_creature_button_pressed()
    {
        if (string.IsNullOrEmpty(mainScenePath))
        {
            GD.PrintErr("Main Scene Path has not been set in Inspector for EditorRoot!");
            return;
        }

        var dataBus = GetNodeOrNull<CreatureDataBus>("/root/CreatureDataBus");
        if (dataBus != null && blueprintController != null)
        {
            var data = blueprintController.GetCreatureData();
            dataBus.DataToSpawn = data;
            dataBus.SaveBlueprint("player_creature", data);
        }

        GetTree().ChangeSceneToFile(mainScenePath);
    }
}