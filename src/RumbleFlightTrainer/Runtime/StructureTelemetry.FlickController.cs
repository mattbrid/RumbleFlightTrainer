using Il2CppInterop.Runtime.InteropTypes;
using Il2CppRUMBLE.MoveSystem;
using UnityEngine;

namespace RumbleFlightTrainer;

// Reconstructs each local flick's controller state after every step, for the prediction (FlickState, stepped by FlickControl).
// The game's own PID state fields are not usable in this build, so the integrals are rebuilt from every physics step since the
// cast began, as the Flick Display does. A missed step marks them unknown for the rest of the cast, because the game keeps
// integrating through the gap; the prediction then falls back to the fitted model for that part.
internal sealed partial class StructureTelemetry
{
    private readonly Dictionary<IntPtr, FlickController> flickControllers = new();

    private sealed class FlickController
    {
        public FlickController(Rigidbody body, bool startsCast)
        {
            Body = body;
            Known = startsCast;
        }

        public Rigidbody Body { get; }
        public bool Known { get; set; }
        public Vector3 PositionIntegral { get; set; }
        public Vector3 AngularIntegral { get; set; }
        public double FixedTime { get; set; }
        public Vector3 Line { get; set; }
        public Vector3 LineRate { get; set; }
        public float Yaw { get; set; }
        public float YawRate { get; set; }
        public bool HasHistory { get; set; }
        // The last steps' velocities, spins and prepared commands, for the contact estimate (oldest first, contiguous steps only).
        public List<FlickSample> Samples { get; } = new();
    }

    private readonly record struct FlickSample(double FixedTime, float Dt, System.Numerics.Vector3 Velocity, System.Numerics.Vector3 Spin,
        System.Numerics.Vector3 Command, System.Numerics.Vector3 TorqueLocal, System.Numerics.Quaternion Rotation,
        System.Numerics.Quaternion InertiaRotation, System.Numerics.Vector3 Inertia);

    // Steps in the contact estimate's window (0.2 s at the game's 0.02 s step, as the carry-over it replaces).
    private const int ContactWindowSteps = 10;

    public void ObserveFlickController(Il2CppObjectBase routine, ModifierRoutineBindings bindings, bool continues, bool startsCast)
    {
        if (!continues)
        {
            flickControllers.Remove(routine.Pointer);
            return;
        }
        var configuration = bindings.Configuration(routine);
        if (!IsLocalProcessor(bindings.Processor(routine)) && !IsLocalProcessor(configuration?.Processor))
            return;
        var closure = bindings.Display(routine);
        var structure = bindings.Structure(closure);
        var body = bindings.Body(closure);
        var left = bindings.LeftHand(closure);
        var right = bindings.RightHand(closure);
        var head = bindings.Head(routine);
        if (structure == null || body == null || left == null || right == null || head == null || body.isKinematic ||
            !tracked.TryGetValue(KeyFor(structure), out var entry) || entry.Destroyed)
        {
            flickControllers.Remove(routine.Pointer);
            return;
        }

        double fixedTime = Time.fixedTimeAsDouble;
        float dt = Time.fixedDeltaTime;
        if (!flickControllers.TryGetValue(routine.Pointer, out var cast) || cast.Body != body)
            flickControllers[routine.Pointer] = cast = new FlickController(body, startsCast);
        else if (fixedTime - cast.FixedTime > dt * 1.5 || fixedTime <= cast.FixedTime)
        {
            cast.Known = false;
            cast.Samples.Clear();
        }

        var modifier = bindings.Modifier<FlickModifier>(routine);
        var velocityPid = bindings.VelocityPid(routine);
        var angularPid = bindings.AngularPid(routine);
        float reach = bindings.Reach(closure), reachOffset = bindings.ReachOffset(closure);
        float headOffset = Convert.ToSingle(modifier.headOffset, System.Globalization.CultureInfo.InvariantCulture);
        float multiplier = Convert.ToSingle(modifier.TorqueMultiplier, System.Globalization.CultureInfo.InvariantCulture);
        Vector3 leftPosition = left.position, rightPosition = right.position;
        var goal = ModifierPathModel.ConstructPosition(Numerics(head.position), Numerics((leftPosition + rightPosition) * 0.5f),
            headOffset, reach, reachOffset);
        var transform = body.transform;
        var error = new Vector3(goal.X, goal.Y, goal.Z) - transform.position;
        Quaternion target = bindings.Target(routine);
        Quaternion rotation = transform.rotation;
        var angularError = FlickControl.ErrorDegrees(Numerics(rotation), Numerics(target));
        // The postfix samples are what the game used to prepare the next command, so they join the integrals now.
        cast.PositionIntegral += error * dt;
        cast.AngularIntegral += new Vector3(angularError.X, angularError.Y, angularError.Z) * dt;
        if (!Finite(cast.PositionIntegral) || !Finite(cast.AngularIntegral))
            cast.Known = false;

        var line = rightPosition - leftPosition;
        bool hasLine = line.sqrMagnitude > 1e-8f;
        line = hasLine ? line.normalized : cast.Line;
        float yaw = bindings.RootYaw(routine) ?? bindings.Chest(closure)?.eulerAngles.y ?? cast.Yaw;
        if (cast.HasHistory && hasLine)
        {
            float elapsed = (float)(fixedTime - cast.FixedTime);
            if (elapsed > 1e-4f && elapsed <= 0.1f)
            {
                var rate = FlickControl.LineRate(Numerics(cast.Line), Numerics(line), elapsed);
                cast.LineRate = 0.5f * cast.LineRate + 0.5f * new Vector3(rate.X, rate.Y, rate.Z);
                cast.YawRate = 0.5f * cast.YawRate + 0.5f * FlickControl.DeltaAngle(cast.Yaw, yaw) / elapsed;
            }
        }
        cast.Line = line;
        cast.Yaw = yaw;
        cast.HasHistory = hasLine;
        cast.FixedTime = fixedTime;

        bool positionGains = TryVectorGains(velocityPid, out var kp, out var ki, out var kd);
        bool angularGains = TryAngularControllerGains(angularPid, out var akp, out var aki, out var akd) && float.IsFinite(multiplier) &&
            multiplier > 0f;
        // The offset of the transform (the controller's reference point) from the center of mass, in body axes.
        var originOffset = Quaternion.Inverse(body.rotation) * (body.position - body.worldCenterOfMass);
        // What the velocity and spin changes over the window leave after the commands the game applied (each step applies the
        // command prepared on the step before): the push of contacts the prediction does not model. Zero in free air.
        float scalar = Convert.ToSingle(modifier.holdForceScalar, System.Globalization.CultureInfo.InvariantCulture);
        var velocity = Numerics(body.linearVelocity);
        var spin = Numerics(body.angularVelocity);
        var spinLocal = System.Numerics.Vector3.Transform(spin, System.Numerics.Quaternion.Conjugate(Numerics(rotation)));
        var command = positionGains ? FlickControl.PositionAcceleration(Numerics(error), velocity, Numerics(cast.PositionIntegral),
            Numerics(kp), Numerics(ki), Numerics(kd), scalar, dt) : System.Numerics.Vector3.Zero;
        var torque = angularGains ? FlickControl.TorqueLocal(angularError, Numerics(cast.AngularIntegral), spinLocal, Numerics(akp),
            Numerics(aki), Numerics(akd), body.mass, multiplier, dt) : System.Numerics.Vector3.Zero;
        cast.Samples.Add(new FlickSample(fixedTime, dt, velocity, spin, command, torque, Numerics(body.rotation),
            Numerics(body.inertiaTensorRotation), Numerics(body.inertiaTensor)));
        if (cast.Samples.Count > ContactWindowSteps + 1)
            cast.Samples.RemoveAt(0);
        var contact = System.Numerics.Vector3.Zero;
        var contactAngular = System.Numerics.Vector3.Zero;
        bool hasContact = cast.Samples.Count == ContactWindowSteps + 1 && positionGains && angularGains;
        if (hasContact)
        {
            var samples = cast.Samples;
            var applied = System.Numerics.Vector3.Zero;
            var turned = System.Numerics.Vector3.Zero;
            for (int j = 1; j < samples.Count; j++)
            {
                var step = samples[j];
                applied += samples[j - 1].Command * step.Dt;
                turned += FlickControl.AngularAcceleration(samples[j - 1].TorqueLocal, step.Rotation, step.InertiaRotation, step.Inertia) * step.Dt;
            }
            float span = (float)(samples[^1].FixedTime - samples[0].FixedTime);
            contact = (samples[^1].Velocity - samples[0].Velocity - applied) / span;
            contactAngular = (samples[^1].Spin - samples[0].Spin - turned) / span;
            hasContact = span > 0f && float.IsFinite(contact.LengthSquared()) && float.IsFinite(contactAngular.LengthSquared());
        }
        var state = new FlickState(Numerics(kp), Numerics(ki), Numerics(kd), Numerics(cast.PositionIntegral), cast.Known && positionGains,
            Numerics(akp), Numerics(aki), Numerics(akd), Numerics(cast.AngularIntegral), cast.Known && angularGains, multiplier,
            Numerics(line), Numerics(cast.LineRate), yaw, cast.YawRate, hasLine, Numerics(originOffset),
            hasContact ? contact : default, hasContact ? contactAngular : default, hasContact);
        entry.FlickController = (state, Numerics(target), fixedTime);
    }

    public void ResetFlickControllers() => flickControllers.Clear();

    private static bool TryVectorGains(Il2CppRUMBLE.Utilities.PIDControllerVelocity? controller, out Vector3 kp, out Vector3 ki, out Vector3 kd)
    {
        kp = ki = kd = Vector3.zero;
        try
        {
            // The replay of the game's command has been checked with every control term enabled.
            if (controller == null || (int)controller.activeControlModes != -1)
                return false;
            kp = controller.proportionalGain;
            ki = controller.integralGain;
            kd = controller.derivativeGain;
            return Finite(kp) && Finite(ki) && Finite(kd);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryAngularControllerGains(Il2CppRUMBLE.Utilities.PIDControllerAngularVelocity? controller, out Vector3 kp,
        out Vector3 ki, out Vector3 kd)
    {
        kp = ki = kd = Vector3.zero;
        try
        {
            if (controller == null || (int)controller.activeControlModes != -1)
                return false;
            kp = controller.proportionalGain;
            ki = controller.integralGain;
            kd = controller.derivativeGain;
            return Finite(kp) && Finite(ki) && Finite(kd);
        }
        catch
        {
            return false;
        }
    }

    private static System.Numerics.Quaternion Numerics(Quaternion value) => new(value.x, value.y, value.z, value.w);
}
