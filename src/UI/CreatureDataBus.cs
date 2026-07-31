using Godot;
using System.Collections.Generic;
using System.Text.Json;
using SpaceSurvival.Core;

namespace SpaceSurvival.UI;

public partial class CreatureDataBus : Node
{
    public Dictionary<Vector2I, CellData> DataToSpawn { get; set; } = new();
    public Dictionary<Vector2I, CellData> DataToEdit { get; set; } = new();

    [Export] public CreatureTuningData TuningData { get; set; }

    /// <summary>
    /// Saves a creature blueprint to user storage (user://blueprints/{fileName}.json)
    /// </summary>
    public bool SaveBlueprint(string fileName, Dictionary<Vector2I, CellData> blueprint)
    {
        try
        {
            var dtoDict = new Dictionary<string, int>();
            foreach (var kvp in blueprint)
            {
                string key = $"{kvp.Key.X},{kvp.Key.Y}";
                dtoDict[key] = (int)kvp.Value.Type;
            }

            string json = JsonSerializer.Serialize(dtoDict);
            
            using var dir = DirAccess.Open("user://");
            if (!dir.DirExists("blueprints"))
            {
                dir.MakeDir("blueprints");
            }

            using var file = FileAccess.Open($"user://blueprints/{fileName}.json", FileAccess.ModeFlags.Write);
            file.StoreString(json);
            GD.Print($"Saved blueprint: user://blueprints/{fileName}.json");
            return true;
        }
        catch (System.Exception ex)
        {
            GD.PrintErr($"Failed to save blueprint: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Loads a creature blueprint from user storage (user://blueprints/{fileName}.json)
    /// </summary>
    public Dictionary<Vector2I, CellData> LoadBlueprint(string fileName)
    {
        var result = new Dictionary<Vector2I, CellData>();
        string path = $"user://blueprints/{fileName}.json";

        if (!FileAccess.FileExists(path))
        {
            GD.PrintErr($"Blueprint file not found: {path}");
            return result;
        }

        try
        {
            using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
            string json = file.GetAsText();

            var dtoDict = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
            if (dtoDict == null) return result;

            foreach (var kvp in dtoDict)
            {
                string[] parts = kvp.Key.Split(',');
                int q = int.Parse(parts[0]);
                int r = int.Parse(parts[1]);
                Vector2I hexPos = new Vector2I(q, r);
                CellType type = (CellType)kvp.Value;

                result[hexPos] = new CellData(hexPos, type);
            }
        }
        catch (System.Exception ex)
        {
            GD.PrintErr($"Failed to load blueprint: {ex.Message}");
        }

        return result;
    }
}