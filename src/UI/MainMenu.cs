using Godot;

namespace SpaceSurvival.UI;

public partial class MainMenu : Control
{
    [Export(PropertyHint.File, "*.tscn")] private string _gameWorldScenePath = "res://src/Main.tscn";
    [Export(PropertyHint.File, "*.tscn")] private string _creatureEditorScenePath = "res://src/Editor/CreatureEditor/CreatureEditor.tscn";

    private Button _playButton;
    private Button _editorButton;
    private Button _quitButton;

    public override void _Ready()
    {
        _playButton = GetNodeOrNull<Button>("%PlayButton");
        _editorButton = GetNodeOrNull<Button>("%EditorButton");
        _quitButton = GetNodeOrNull<Button>("%QuitButton");

        if (_playButton != null)
            _playButton.Pressed += OnPlayButtonPressed;

        if (_editorButton != null)
            _editorButton.Pressed += OnEditorButtonPressed;

        if (_quitButton != null)
            _quitButton.Pressed += OnQuitButtonPressed;
    }

    private void OnPlayButtonPressed()
    {
        SwitchScene(_gameWorldScenePath);
    }

    private void OnEditorButtonPressed()
    {
        SwitchScene(_creatureEditorScenePath);
    }

    private void OnQuitButtonPressed()
    {
        GetTree().Quit();
    }

    private void SwitchScene(string scenePath)
    {
        if (string.IsNullOrEmpty(scenePath))
        {
            GD.PrintErr("[MainMenu] Scene path is null or empty.");
            return;
        }

        Error error = GetTree().ChangeSceneToFile(scenePath);
        if (error != Error.Ok)
        {
            GD.PrintErr($"[MainMenu] Failed to load scene at '{scenePath}'. Error code: {error}");
        }
    }
}