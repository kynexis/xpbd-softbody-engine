using Godot;

// From: public class CreatureTuningData
// To: Inherit from Resource
public partial class CreatureTuningData : Resource
{
	// Add [Export] to EVERY property you want to see in the Inspector.
	[Export] public float RepulsionStrength { get; set; }
	[Export] public float WallRepulsionStrength { get; set; }
	[Export] public float WallDamping { get; set; }
	[Export] public float SpringDamping { get; set; }
	[Export] public float AngularSpringDamping { get; set; }
	[Export] public float AngularDrag { get; set; }
	[Export] public float WorldTemperature { get; set; }
	
	[Export] public float GlobalMassMultiplier { get; set; }
	[Export] public float GlobalRadiusMultiplier { get; set; }
	[Export] public float GlobalStiffnessMultiplier { get; set; }
	[Export] public float GlobalUnbendMultiplier { get; set; }
	[Export] public float GlobalSwimSpeedMultiplier { get; set; }
	[Export] public float GlobalTurnSpeedMultiplier { get; set; }
	[Export] public float GlobalDragMultiplier { get; set; }
}
