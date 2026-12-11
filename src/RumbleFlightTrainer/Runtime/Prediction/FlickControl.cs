using System.Numerics;

namespace RumbleFlightTrainer;

// The game's Flick controllers, written out so the prediction can step them (RUMBLE 0.6, Steam build 26984129; replays of the
// recorded steps match the game's force to 0.002 N and its torque to 0.0005 N·m at the median, see docs/game-physics-notes.md).
//
// Position (PIDControllerVelocity, world axes, componentwise):
//   e = goal - bodyTransformPosition;  integral += e * dt;  pAndI = kp e + ki integral
//   control = pAndI + kd dt (e - v - pAndI);  force = mass * holdForceScalar * dt * control  (+ counter gravity)
// The integral is the plastic deformation: blocked error builds a correction that shifts the balance point off the goal.
//
// Rotation (PIDControllerAngularVelocity, body axes, degrees for the error and rad/s for the spin):
//   err = signedEuler(inverse(body) * target);  integral += err * dt;  control = kp err + ki integral - kd spinLocal
//   torqueLocal = control * dt * mass * TorqueMultiplier, applied with AddRelativeTorque in force mode Force.
//
// Target: each step the game turns the stored target by the change of the left-to-right hand line, taken in the chest-yaw frame,
// rebuilt from the swing's Unity Euler angles in a different order, then by the change of chest yaw about world up.
internal static class FlickControl
{
    private const float Degrees = 180f / MathF.PI;
    private const float Radians = MathF.PI / 180f;

    // The acceleration (per kilogram) of the game's flick position command, without gravity or counter gravity.
    // `scale` is holdForceScalar (1,000 in the sampled settings) times the force scale relative to it.
    public static Vector3 PositionAcceleration(Vector3 error, Vector3 velocity, Vector3 integral, Vector3 kp, Vector3 ki, Vector3 kd,
        float scale, float dt)
    {
        var pAndI = kp * error + ki * integral;
        var control = pAndI + kd * dt * (error - velocity - pAndI);
        return scale * dt * control;
    }

    // The body-frame torque of the game's flick angular command, in N·m.
    public static Vector3 TorqueLocal(Vector3 errorDegrees, Vector3 integral, Vector3 spinLocal, Vector3 kp, Vector3 ki, Vector3 kd,
        float mass, float multiplier, float dt) =>
        (kp * errorDegrees + ki * integral - kd * spinLocal) * (dt * mass * multiplier);

    // The world angular acceleration a body-frame torque gives a rigidbody with principal moments `inertia` whose principal axes are
    // turned by `inertiaRotation` in the body (Rigidbody.inertiaTensor and inertiaTensorRotation).
    public static Vector3 AngularAcceleration(Vector3 torqueLocal, Quaternion rotation, Quaternion inertiaRotation, Vector3 inertia)
    {
        if (inertia.X <= 0f || inertia.Y <= 0f || inertia.Z <= 0f)
            return Vector3.Zero;
        var principal = Quaternion.Normalize(inertiaRotation);
        var inPrincipal = Vector3.Transform(torqueLocal, Quaternion.Conjugate(principal)) / inertia;
        return Vector3.Transform(Vector3.Transform(inPrincipal, principal), Quaternion.Normalize(rotation));
    }

    // Unity's eulerAngles (Z, then X, then Y), each wrapped to -180..180 as Mathf.DeltaAngle(0, angle) does. Degrees.
    public static Vector3 SignedEuler(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        float x = MathF.Asin(Math.Clamp(2f * (q.W * q.X - q.Y * q.Z), -1f, 1f));
        float y = MathF.Atan2(2f * (q.X * q.Z + q.W * q.Y), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float z = MathF.Atan2(2f * (q.X * q.Y + q.W * q.Z), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(x, y, z) * Degrees;
    }

    public static Vector3 ErrorDegrees(Quaternion body, Quaternion target) =>
        SignedEuler(Quaternion.Conjugate(Quaternion.Normalize(body)) * Quaternion.Normalize(target));

    public static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * Radians);

    // The hand line in the chest-yaw frame, as the game stores it in `direction`.
    public static Vector3 LocalDirection(Vector3 handLine, float yawDegrees) =>
        Vector3.Transform(handLine, Yaw(-yawDegrees));

    // One step of the game's target update. `previous` is the stored local direction from the previous step; returns the new target.
    public static Quaternion Advance(Quaternion target, Vector3 previous, float previousYaw, Vector3 current, float yaw)
    {
        float dot = Vector3.Dot(previous, current);
        // The shortest swing has no unique axis for opposite lines; the game's result there is not modelled, so keep the target.
        if (dot < -0.9999f)
            return target;
        var swing = Quaternion.Normalize(new Quaternion(Vector3.Cross(previous, current), 1f + dot));
        var euler = SignedEuler(swing) * Radians;
        var delta = Quaternion.CreateFromAxisAngle(Vector3.UnitX, euler.X) *
                    Quaternion.CreateFromAxisAngle(Vector3.UnitY, euler.Y) *
                    Quaternion.CreateFromAxisAngle(Vector3.UnitZ, euler.Z);
        var root = Yaw(yaw);
        float turn = DeltaAngle(previousYaw, yaw);
        return Quaternion.Normalize(Yaw(turn) * root * delta * Quaternion.Conjugate(root) * target);
    }

    // Mathf.DeltaAngle: the shortest signed difference in degrees.
    public static float DeltaAngle(float from, float to)
    {
        float delta = (to - from) % 360f;
        if (delta < 0f)
            delta += 360f;
        if (delta > 180f)
            delta -= 360f;
        return delta;
    }

    // Rotates a unit vector by an angular displacement (rad), for carrying on the hand line's turning.
    public static Vector3 Turn(Vector3 direction, Vector3 rotation)
    {
        float angle = rotation.Length();
        if (angle < 1e-7f)
            return direction;
        return Vector3.Normalize(Vector3.Transform(direction, Quaternion.CreateFromAxisAngle(rotation / angle, angle)));
    }

    // The angular velocity (rad/s, world) that turns `from` into `to` over `seconds`, about their common perpendicular.
    public static Vector3 LineRate(Vector3 from, Vector3 to, float seconds)
    {
        var axis = Vector3.Cross(from, to);
        float sine = axis.Length();
        if (sine < 1e-7f || seconds <= 0f)
            return Vector3.Zero;
        float angle = MathF.Atan2(sine, Vector3.Dot(from, to));
        return axis / sine * (angle / seconds);
    }
}
