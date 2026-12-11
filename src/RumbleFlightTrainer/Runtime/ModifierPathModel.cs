using System.Numerics;

namespace RumbleFlightTrainer;

internal enum ModifierKind { Hold, Flick }

// The live inputs of one hold or flick step. Hand is the operating hand for a hold and the midpoint of both
// hands for a flick. ForceScale is the configured force relative to the fitted value, and GroundScale is the same for
// a hold on the floor. TargetRotation is the flick's rotation target.
// The velocities come from successive steps and let the prediction carry on the current hand motion.
// Reach (n), ReachOffset (n2) and HeadOffset are the game's own values for this structure's mass, read from the running hold or flick
// (zero when they could not be read, which selects the fitted constants). Kp, Ki and Kd are the game's velocity PID gains for this
// structure; with them the spring and damper follow the game's own formula (see SpringPerKg). BreakSpeed and GroundedBreakSpeed are the
// hold's VelocityTreshold and GroundedVelocityTreshold (zero when not read, which selects the fixed 8 m/s).
internal readonly record struct ModifierDrive(ModifierKind Kind, Vector3 Head, Vector3 Hand, float ForceScale,
    Vector3 HeadVelocity = default, Vector3 HandVelocity = default, float GroundScale = 0.6f,
    Quaternion? TargetRotation = null, float Reach = 0f, float ReachOffset = 0f, float HeadOffset = 0f,
    float Kp = 0f, float Ki = 0f, float Kd = 0f, float BreakSpeed = 0f, float GroundedBreakSpeed = 0f,
    FlickState? Controller = null);

// A flick's controller state, for stepping the game's own controllers (FlickControl) instead of the fitted spring and torque.
// Gains are the live PID vectors. Integral and AngularIntegral are the controllers' accumulated errors reconstructed from every
// physics step since the cast began, including the current step; Has* is false when a step was missed, since the game keeps
// integrating through a gap. HandLine is the unit left-to-right hand direction, HandLineRate its turning (rad/s, world), Yaw the
// chest yaw the game uses (degrees) and YawRate its change (deg/s). OriginOffset is the body transform's position relative to
// the center of mass, in body axes: the position controller measures its error from the transform, not the center of mass.
// ContactAcceleration and ContactAngularAcceleration are what the body's velocity and spin changes over the last 0.2 s leave after
// the controllers' own commands: contacts the prediction cannot see (zero in free air). They replace the generic carry-over.
internal readonly record struct FlickState(Vector3 Kp, Vector3 Ki, Vector3 Kd, Vector3 Integral, bool HasIntegral,
    Vector3 AngularKp, Vector3 AngularKi, Vector3 AngularKd, Vector3 AngularIntegral, bool HasAngular, float TorqueMultiplier,
    Vector3 HandLine, Vector3 HandLineRate, float Yaw, float YawRate, bool HasHandLine, Vector3 OriginOffset = default,
    Vector3 ContactAcceleration = default, Vector3 ContactAngularAcceleration = default, bool HasContactAcceleration = false);

// The player's capsule, assumed to stand still. Contact ends the predicted path.
internal readonly record struct PlayerCapsule(Vector3 Center, float HalfLength = 0.6125f, float Radius = 0.225f);

internal readonly record struct ModifierPath(float? HoldBreakSeconds, float? PlayerContactSeconds);

// A spring-damper fitted to two recorded Gym sessions (about 28,000 local hold and flick steps, airborne, a 300 kg
// RockCube and a 150 kg Ball). The structure is pulled toward a point on the ray from the head through the hand
// and damped by its own velocity. Both gains scale with mass, so they are stored per kilogram.
// Not modelled: grounded holds (a joint), torque and rotation, collisions with terrain, other structures and the
// player's arms, and any change in the player's own motion.
internal static class ModifierPathModel
{
    public const float StepSeconds = 0.02f;
    public const float Gravity = 9.81f;
    // Hold: ForcePercentage 2500, kp 1, kd 9. Per kg: 44 (cube) and 49 (ball) for the spring, 7.8 and 7.5 for the damper.
    public const float HoldSpringPerKg = 45f;
    public const float HoldDampingPerKg = 7.7f;
    public const float HoldReach = 3.46f;
    // Flick: holdForceScalar 1000, kp 1, ki 0.1, kd 7. The spring is 20 and 19 per kg. The damper is 2.9 and 1.9.
    public const float FlickSpringPerKg = 20f;
    public const float FlickDampingPerKg = 2.4f;
    public const float FlickReach = 3.70f;
    // The fitted vertical offset of the target. The game also adds counter gravity (mass × g) to the force.
    public const float TargetLift = 0.36f;
    // HoldModifier.VelocityTreshold. In the traces every hold ended on the first step with speed above it.
    public const float HoldBreakSpeed = 8f;
    // Hand and head motion fades out with this time constant. It halves the 0.5 s hold error in the recorded data.
    public const float HandMotionSeconds = 0.3f;
    // A cube touched the capsule when its center was within 0.225 m plus 1.1 times its mean bounds extent of the capsule's axis.
    public const float ContactExtentScale = 1.1f;

    // How far a velocity measured now carries in `seconds` when it fades with HandMotionSeconds.
    public static float Travel(float seconds) => HandMotionSeconds * (1f - MathF.Exp(-seconds / HandMotionSeconds));

    public static Vector3 Target(ModifierDrive drive, float seconds = 0f)
    {
        float travel = Travel(seconds);
        var head = drive.Head + drive.HeadVelocity * travel;
        var hand = drive.Hand + drive.HandVelocity * travel;
        if (drive.Reach > 0f)
            return ConstructPosition(head, hand, drive.HeadOffset, drive.Reach, drive.ReachOffset);
        float reach = drive.Kind == ModifierKind.Hold ? HoldReach : FlickReach;
        return head + reach * (hand - head) + new Vector3(0f, TargetLift, 0f);
    }

    // The game's ConstructHoldPosition. For Flick, hand is the midpoint and both reach values are mass dependent.
    public static Vector3 ConstructPosition(Vector3 head, Vector3 hand, float headOffset, float reach, float reachOffset)
    {
        var origin = head + new Vector3(0f, headOffset, 0f);
        var toHand = hand - origin;
        float length = toHand.Length();
        var along = length > 1e-5f ? toHand / length : Vector3.Zero;
        return origin + reach * toHand + 0.5f * reachOffset * along;
    }

    public static bool BreaksAt(ModifierKind kind, float speed) => kind == ModifierKind.Hold && speed > HoldBreakSpeed;

    // The game ends a hold when the body's speed reaches the modifier's VelocityTreshold (GroundedVelocityTreshold while it holds a grounded
    // structure). The values come from the running modifier; without them the fixed 8 m/s applies.
    public static bool BreaksAt(in ModifierDrive drive, float speed, bool grounded)
    {
        if (drive.Kind != ModifierKind.Hold)
            return false;
        float limit = grounded && drive.GroundedBreakSpeed > 0f ? drive.GroundedBreakSpeed
            : drive.BreakSpeed > 0f ? drive.BreakSpeed : HoldBreakSpeed;
        return speed >= limit;
    }

    // The game applies force = control x ForcePercentage x dt through AddForceNetworked in force mode Force, with control = mass x (kp x
    // error - kd x dt x velocity), so per kilogram the spring is kp x ForcePercentage x dt and the damper kd x ForcePercentage x dt^2. The
    // calibration factors scale the formula to the recorded data (the derivative's exact scaling in the game is not resolved).
    // Scored offline on recorded Gym sessions (two to choose the factors, two held out): the formula for hold and for both dampers (factor 1)
    // is neutral to slightly better; a flick spring 1.4 times the formula lowered the held-out median error at 0.4 s by 13 percent for single
    // structures and 21 percent for balls, and the 90th percentile by 20 percent overall, without a real regression.
    internal static bool UseRecordedGains = true;
    internal static float HoldSpringCalibration = 1f, FlickSpringCalibration = 1.4f;
    internal static float HoldDampingCalibration = 1f, FlickDampingCalibration = 1f;

    public static float SpringPerKg(in ModifierDrive drive, float scale)
    {
        bool hold = drive.Kind == ModifierKind.Hold;
        if (UseRecordedGains && drive.Kp > 0f)
            return drive.Kp * (hold ? 2500f : 1000f) * StepSeconds * scale * (hold ? HoldSpringCalibration : FlickSpringCalibration);
        return (hold ? HoldSpringPerKg : FlickSpringPerKg) * scale;
    }

    public static float DampingPerKg(in ModifierDrive drive, float scale)
    {
        bool hold = drive.Kind == ModifierKind.Hold;
        if (UseRecordedGains && drive.Kd > 0f)
            return drive.Kd * (hold ? 2500f : 1000f) * StepSeconds * StepSeconds * scale * (hold ? HoldDampingCalibration : FlickDampingCalibration);
        return (hold ? HoldDampingPerKg : FlickDampingPerKg) * scale;
    }

    public static float? Simulate(ModifierDrive drive, Vector3 center, Vector3 velocity, float mass, float seconds,
        Span<Vector3> offsets) =>
        Simulate(stackalloc[] { drive }, center, velocity, mass, seconds, offsets, null, 0f).HoldBreakSeconds;

    // Offsets from the starting center of mass at evenly spaced times. A hold and a flick can act together and their
    // accelerations add. A hold stops at 8 m/s. After that, and for a released structure, the structure coasts.
    public static ModifierPath Simulate(ReadOnlySpan<ModifierDrive> drives, Vector3 center, Vector3 velocity, float mass,
        float seconds, Span<Vector3> offsets, PlayerCapsule? capsule, float contactExtent)
    {
        var position = center;
        float time = 0f;
        float? broke = null;
        float? contact = null;
        float threshold = capsule is { } c ? c.Radius + ContactExtentScale * contactExtent : 0f;
        bool outside = capsule is { } start && Distance(start, position) >= threshold;
        var last = center;
        for (int i = 0; i < offsets.Length; i++)
        {
            float until = offsets.Length > 1 ? seconds * i / (offsets.Length - 1) : 0f;
            while (contact is null && time + 1e-6f < until)
            {
                float step = MathF.Min(StepSeconds, until - time);
                var acceleration = new Vector3(0f, -Gravity, 0f);
                foreach (var drive in drives)
                {
                    if (drive.Kind == ModifierKind.Hold && broke is not null)
                        continue;
                    bool hold = drive.Kind == ModifierKind.Hold;
                    float spring = SpringPerKg(drive, drive.ForceScale);
                    float damping = DampingPerKg(drive, drive.ForceScale);
                    // Counter gravity cancels weight, so only the spring and damper accelerate the structure.
                    acceleration += spring * (Target(drive, time) - position) - damping * velocity +
                        new Vector3(0f, Gravity, 0f);
                    if (BreaksAt(drive, velocity.Length(), false))
                        broke ??= time;
                }
                velocity += acceleration * step;
                position += velocity * step;
                time += step;
                if (capsule is { } body && threshold > 0f)
                {
                    float distance = Distance(body, position);
                    if (distance >= threshold)
                        outside = true;
                    else if (outside)
                        contact = time;
                }
            }
            last = position;
            offsets[i] = last - center;
        }
        return new ModifierPath(broke, contact);
    }

    private static float Distance(PlayerCapsule capsule, Vector3 point)
    {
        float y = Math.Clamp(point.Y - capsule.Center.Y, -capsule.HalfLength, capsule.HalfLength);
        return (point - new Vector3(capsule.Center.X, capsule.Center.Y + y, capsule.Center.Z)).Length();
    }
}
