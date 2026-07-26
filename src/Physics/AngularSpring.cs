using Godot;

public class AngularSpring
{
	public PhysicsCell CellA { get; private set; }
	public PhysicsCell CellB { get; private set; }
	public PhysicsCell CellC { get; private set; }
	public float BaseStiffness { get; private set; }
	public float RestingAngle { get; private set; }

	// The constructor now accepts the correct, pre-calculated resting angle.
	public AngularSpring(PhysicsCell a, PhysicsCell b, PhysicsCell c, float stiffness, float restingAngle)
	{
		CellA = a;
		CellB = b;
		CellC = c;
		BaseStiffness = stiffness;
		// We no longer calculate the angle here. We trust the value that is passed in.
		RestingAngle = restingAngle;
	}
}
