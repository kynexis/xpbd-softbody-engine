using Godot;
using SpaceSurvival.Core;
using SpaceSurvival.Grid;
using SpaceSurvival.Player;

namespace SpaceSurvival.Ship;

public partial class ShipController : Node
{
    private ShipGridManager _shipManager = null!;
    private RigidBody2D _rigidBody = null!;
    private PlayerController? _player = null;

    public override void _Ready()
    {
        _shipManager = GetParent<ShipGridManager>();
        _rigidBody = _shipManager.GetNode<RigidBody2D>("ShipRigidBody");
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_rigidBody == null || _shipManager == null || Engine.TimeScale == 0f) return;

        if (_player == null)
            _player = _shipManager.GetNodeOrNull<PlayerController>("ShipRigidBody/PlayerController");

        // ONLY allow flight controls if player is sitting in the Pilot Seat!
        if (_player == null || !_player.IsPiloting) return;

        ShipGridData.ThrustCapabilities thrust = _shipManager.Grid.GetThrustCapabilities();

        float forwardInput = 0f;
        if (Input.IsKeyPressed(Key.W)) forwardInput += 1f;
        if (Input.IsKeyPressed(Key.S)) forwardInput -= 1f;

        float turnInput = 0f;
        if (Input.IsKeyPressed(Key.D)) turnInput += 1f;
        if (Input.IsKeyPressed(Key.A)) turnInput -= 1f;

        float strafeInput = 0f;
        if (Input.IsKeyPressed(Key.E)) strafeInput += 1f;
        if (Input.IsKeyPressed(Key.Q)) strafeInput -= 1f;

        bool isBraking = Input.IsKeyPressed(Key.Space);

        // 1. Local Directional Forces
        Vector2 localForce = Vector2.Zero;

        if (forwardInput > 0f) localForce += new Vector2(0, -forwardInput * thrust.ForwardPower);
        else if (forwardInput < 0f) localForce += new Vector2(0, -forwardInput * thrust.ReversePower);

        if (strafeInput > 0f) localForce += new Vector2(strafeInput * thrust.StrafeRightPower, 0);
        else if (strafeInput < 0f) localForce += new Vector2(strafeInput * thrust.StrafeLeftPower, 0);

        Vector2 globalForce = localForce.Rotated(_rigidBody.Rotation);
        _rigidBody.ApplyCentralForce(globalForce);

        // 2. Steering Torque
        if (turnInput != 0f)
        {
            _rigidBody.ApplyTorque(turnInput * thrust.TurnPower);
        }

        // 3. Inertial Space Brake
        if (isBraking)
        {
            _rigidBody.LinearVelocity = _rigidBody.LinearVelocity.Lerp(Vector2.Zero, (float)delta * 10f);
            _rigidBody.AngularVelocity = Mathf.Lerp(_rigidBody.AngularVelocity, 0f, (float)delta * 10f);

            if (_rigidBody.LinearVelocity.LengthSquared() < 0.1f)
                _rigidBody.LinearVelocity = Vector2.Zero;

            if (Mathf.Abs(_rigidBody.AngularVelocity) < 0.001f)
                _rigidBody.AngularVelocity = 0f;
        }
    }
}