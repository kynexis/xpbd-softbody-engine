using Godot;


public class PhysicsSpring
{
	public PhysicsCell CellA { get; private set; }
	public PhysicsCell CellB { get; private set; }
	public float RestingLength { get; private set; }
	public float BaseStiffness { get; private set; }

	public PhysicsSpring(PhysicsCell a, PhysicsCell b, float restingLength, float baseStiffness)
	{
		CellA = a;
		CellB = b;
		RestingLength = restingLength;
		BaseStiffness = baseStiffness; // Set the cached value
	}
}
