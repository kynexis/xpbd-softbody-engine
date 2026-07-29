using Godot;

namespace SpaceSurvival.UI;

public partial class MainMenu : Control
{
    [Export(PropertyHint.File, "*.tscn")] private string gameWorldScenePath = "res://src/World/SpaceWorld.tscn";
    [Export(PropertyHint.File, "*.tscn")] private string creatureEditorScenePath = "res://src/Editor/CreatureEditor/CreatureEditor.tscn";

    private Button _playButton;
    private Button _editorButton;
    private Button _quitButton;

    public override void _Ready()
    {
        _playButton = GetNode<Button>("%PlayButton");
        _editorButton = GetNode<Button>("%EditorButton");
        _quitButton = GetNode<Button>("%QuitButton");

        _playButton.Pressed += OnPlayButtonPressed;
        _editorButton.Pressed += OnEditorButtonPressed;
        _quitButton.Pressed += OnQuitButtonPressed;
    }

    private void OnPlayButtonPressed()
    {
        if (string.IsNullOrEmpty(gameWorldScenePath)) return;
        GetTree().ChangeSceneToFile(gameWorldScenePath);
    }

    private void OnEditorButtonPressed()
    {
        if (string.IsNullOrEmpty(creatureEditorScenePath)) return;
        GetTree().ChangeSceneToFile(creatureEditorScenePath);
    }

    private void OnQuitButtonPressed()
    {
        GetTree().Quit();
    }
}