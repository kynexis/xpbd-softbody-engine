using Godot;

namespace SpaceSurvival.Creatures.Physics;

public class PhysicsSpring
{
    public PhysicsCell CellA { get; private set; }
    public PhysicsCell CellB { get; private set; }
    public float RestingLength { get; private set; }
    public float BaseStiffness { get; private set; }
    public float BlueprintAngle { get; private set; }
    public float Maturity { get; set; } = 1.0f; // 1.0 = Full stiffness, < 1.0 = Warm-up phase

    public PhysicsSpring(PhysicsCell a, PhysicsCell b, float restingLength, float baseStiffness, float maturity = 1.0f)
    {
        CellA = a;
        CellB = b;
        RestingLength = restingLength;
        BaseStiffness = baseStiffness;
        Maturity = maturity;

        Vector2 blueprintVec = b.LocalBlueprintPosition - a.LocalBlueprintPosition;
        BlueprintAngle = blueprintVec.Angle();
    }
}


