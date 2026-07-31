using Godot;

namespace SpaceSurvival.Core;

// An enum to represent all the different types of cells we can place.
public enum CellType
{
	Basic, 
	Heart, 
	Spike, 
	Jet,
	AbilityTrigger,
	Seeker,
	HeatPump,
	Lightning
}

public class CellData
{
	public Vector2I HexPosition { get; private set; }
	public CellType Type { get; set; }

	public CellData(Vector2I hexPosition, CellType type)
	{
		HexPosition = hexPosition;
		Type = type;
	}
}
