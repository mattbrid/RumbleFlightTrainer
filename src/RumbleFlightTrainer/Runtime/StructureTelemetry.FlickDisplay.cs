using Il2CppInterop.Runtime.InteropTypes;
using Il2CppRUMBLE.MoveSystem;
using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class StructureTelemetry
{
    public bool ObserveFlickDisplay { get; init; }

    private readonly Dictionary<IntPtr, FlickCast> flickCasts = new();
    private long nextFlickCast;

    private sealed class FlickCast
    {
        public FlickCast(Structure structure, Rigidbody body, StructureKey key, long order, bool startsCast)
        {
            Structure = structure;
            Body = body;
            Key = key;
            Order = order;
            AngularEstimateValid = startsCast;
        }

        public Structure Structure { get; }
        public Rigidbody Body { get; }
        public StructureKey Key { get; }
        public long Order { get; }
        public FlickDisplay Display { get; } = new();
        public FlickDisplayFrame? Frame { get; set; }
        public Vector3 PositionErrorIntegral { get; set; }
        public Vector3 PreviousPositionError { get; set; }
        public float PreviousPositionDeltaTime { get; set; }
        public bool HasPreviousPositionError { get; set; }
        public bool PositionEstimateValid { get; set; } = true;
        public Vector3 AngularErrorIntegral { get; set; }
        public bool AngularEstimateValid { get; set; }
        public double FixedTime { get; set; }
        public double UpdatedAt { get; set; }
    }

    public bool IsFlickCastStart(Il2CppObjectBase routine, ModifierRoutineBindings bindings)
    {
        if (!bindings.HasTarget || flickCasts.ContainsKey(routine.Pointer))
            return false;
        // The iterator's target is zero before the game seeds it on the first MoveNext.
        var target = bindings.Target(routine);
        return Quaternion.Dot(target, target) == 0f;
    }

    public void ObserveFlickStep(Il2CppObjectBase routine, ModifierRoutineBindings bindings, bool continues, bool startsCast)
    {
        if (!continues)
        {
            flickCasts.Remove(routine.Pointer);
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
        if (structure == null || body == null || left == null || right == null || head == null || body.isKinematic)
        {
            flickCasts.Remove(routine.Pointer);
            return;
        }

        double fixedTime = Time.fixedTimeAsDouble;
        float dt = Time.fixedDeltaTime;
        float reach = bindings.Reach(closure);
        float reachOffset = bindings.ReachOffset(closure);
        float headOffset = bindings.Modifier<FlickModifier>(routine).headOffset;
        if (!float.IsFinite(dt) || dt <= 0f || !float.IsFinite(reach) || !float.IsFinite(reachOffset) || !float.IsFinite(headOffset))
        {
            flickCasts.Remove(routine.Pointer);
            return;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        if (!flickCasts.TryGetValue(routine.Pointer, out var cast) || cast.Body != body || cast.Structure != structure)
            flickCasts[routine.Pointer] = cast = new FlickCast(structure, body, KeyFor(structure), ++nextFlickCast, startsCast);
        else if (fixedTime - cast.FixedTime > dt * 1.5 || fixedTime < cast.FixedTime || now - cast.UpdatedAt > 0.12)
        {
            cast.Display.Reset();
            // The game keeps integrating through a missed observation. Do not present a partial replay as the full controller target.
            cast.PositionEstimateValid = false;
            cast.AngularEstimateValid = false;
        }
        else if (fixedTime - cast.FixedTime < dt * 0.5)
            cast.AngularEstimateValid = false;

        Vector3 leftPosition = left.position, rightPosition = right.position;
        var positionTarget = ModifierPathModel.ConstructPosition(ToNumerics(head.position),
            ToNumerics((leftPosition + rightPosition) * 0.5f), headOffset, reach, reachOffset);
        Vector3 geometricTarget = new(positionTarget.X, positionTarget.Y, positionTarget.Z);
        Vector3 currentError = geometricTarget - body.transform.position;
        Vector3 shift = Vector3.zero;
        Vector3 effectiveTarget = geometricTarget;
        bool hasEffectivePosition = cast.PositionEstimateValid;
        if (hasEffectivePosition)
        {
            if (!TryPositionGains(routine, bindings, out var kp, out var ki, out var kd))
            {
                cast.PositionEstimateValid = hasEffectivePosition = false;
            }
            else
            {
                // MoveNext applies the command prepared on the previous step, so accumulate that prior step's error here.
                if (cast.HasPreviousPositionError)
                    cast.PositionErrorIntegral += cast.PreviousPositionError * cast.PreviousPositionDeltaTime;
                if (TryEffectivePositionShift(cast.PositionErrorIntegral, kp, ki, kd, dt, out shift))
                    effectiveTarget += shift;
                else
                    cast.PositionEstimateValid = hasEffectivePosition = false;
            }
        }
        cast.PreviousPositionError = currentError;
        cast.PreviousPositionDeltaTime = dt;
        cast.HasPreviousPositionError = true;
        Quaternion target = bindings.Target(routine);
        Quaternion effectiveRotation = EstimateFlickRotation(cast, routine, bindings, target, body.transform.rotation, dt);
        cast.Frame = cast.Display.Sample(cast.Key, leftPosition, rightPosition, target, effectiveRotation, body.rotation, body.worldCenterOfMass,
            geometricTarget, effectiveTarget, shift, hasEffectivePosition);
        cast.FixedTime = fixedTime;
        cast.UpdatedAt = now;
    }

    public IReadOnlyList<FlickDisplayFrame> ReadFlickDisplays()
    {
        if (flickCasts.Count == 0)
            return Array.Empty<FlickDisplayFrame>();

        double now = Time.realtimeSinceStartupAsDouble;
        double fixedTime = Time.fixedTimeAsDouble;
        double staleAfter = Time.fixedDeltaTime * 2.5;
        foreach (var pending in flickCasts.ToArray())
        {
            var cast = pending.Value;
            if (now - cast.UpdatedAt > 0.12 || fixedTime - cast.FixedTime > staleAfter ||
                cast.Structure == null || cast.Body == null || !cast.Structure.gameObject.activeInHierarchy)
                flickCasts.Remove(pending.Key);
        }
        var latestByStructure = new Dictionary<StructureKey, (long Order, FlickDisplayFrame Frame)>();
        foreach (var cast in flickCasts.Values)
        {
            if (cast.Frame is not { } frame || latestByStructure.TryGetValue(cast.Key, out var prior) && prior.Order >= cast.Order)
                continue;
            latestByStructure[cast.Key] = (cast.Order, frame);
        }
        return latestByStructure.Values.OrderBy(item => item.Order).Select(item => item.Frame).ToArray();
    }

    private void ClearFlickDisplay(Structure structure)
    {
        if (flickCasts.Count == 0)
            return;
        foreach (var pair in flickCasts.ToArray())
            if (pair.Value.Structure == structure)
                flickCasts.Remove(pair.Key);
    }

    public void ResetFlickDisplay() => flickCasts.Clear();

    private static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

    private static Quaternion EstimateFlickRotation(FlickCast cast, Il2CppObjectBase routine, ModifierRoutineBindings bindings,
        Quaternion target, Quaternion body, float dt)
    {
        if (!cast.AngularEstimateValid)
            return target;
        if (!FlickDisplay.ValidRotation(target) || !FlickDisplay.ValidRotation(body) ||
            !TryAngularGains(routine, bindings, out var kp, out var ki))
        {
            cast.AngularEstimateValid = false;
            return target;
        }

        // The postfix target prepares the next command. Include this sample in its integral.
        Vector3 error = SignedEuler(Quaternion.Inverse(body) * target);
        cast.AngularErrorIntegral += error * dt;
        if (!Finite(cast.AngularErrorIntegral))
        {
            cast.AngularEstimateValid = false;
            return target;
        }

        // Freeze the integral and solve for zero torque at zero spin.
        Vector3 integralControl = Vector3.Scale(ki, cast.AngularErrorIntegral);
        Vector3 balanceError = new(-integralControl.x / kp.x, -integralControl.y / kp.y, -integralControl.z / kp.z);
        if (!Finite(balanceError) || Mathf.Abs(balanceError.x) > 90f ||
            Mathf.Abs(balanceError.y) > 180f || Mathf.Abs(balanceError.z) > 180f)
            return target;

        Quaternion balance = Quaternion.Euler(balanceError);
        // Near an Euler singularity the requested components may have no solution on the game's branch.
        if ((SignedEuler(balance) - balanceError).sqrMagnitude > 0.05f * 0.05f)
            return target;
        return target * Quaternion.Inverse(balance);
    }

    private static Vector3 SignedEuler(Quaternion rotation)
    {
        Vector3 euler = rotation.eulerAngles;
        return new(Mathf.DeltaAngle(0f, euler.x), Mathf.DeltaAngle(0f, euler.y), Mathf.DeltaAngle(0f, euler.z));
    }

    private static bool TryAngularGains(Il2CppObjectBase routine, ModifierRoutineBindings bindings, out Vector3 kp, out Vector3 ki)
    {
        kp = ki = Vector3.zero;
        try
        {
            var controller = bindings.AngularPid(routine);
            // The replay has been validated with all angular control terms enabled.
            if (controller == null || (int)controller.activeControlModes != -1)
                return false;
            kp = controller.proportionalGain;
            ki = controller.integralGain;
            return Finite(kp) && Finite(ki) && kp.x != 0f && kp.y != 0f && kp.z != 0f;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryPositionGains(Il2CppObjectBase routine, ModifierRoutineBindings bindings,
        out Vector3 kp, out Vector3 ki, out Vector3 kd)
    {
        kp = ki = kd = Vector3.zero;
        try
        {
            var controller = bindings.VelocityPid(routine);
            if (controller == null)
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

    // The position PID's integral acts like a goal offset. This solves for the zero-velocity equilibrium of the game's
    // P/I/D control expression, using its live gains rather than assuming a fixed game tuning.
    private static bool TryEffectivePositionShift(Vector3 errorIntegral, Vector3 kp, Vector3 ki, Vector3 kd, float dt,
        out Vector3 shift)
    {
        shift = Vector3.zero;
        if (!Finite(errorIntegral) || !Finite(kp) || !Finite(ki) || !Finite(kd) || !float.IsFinite(dt) || dt <= 0f)
            return false;
        for (int axis = 0; axis < 3; axis++)
        {
            float p = kp[axis], i = ki[axis], d = kd[axis] * dt;
            float denominator = p * (1f - d) + d;
            float numerator = i * errorIntegral[axis] * (1f - d);
            if (Mathf.Abs(denominator) < 1e-6f)
            {
                if (Mathf.Abs(numerator) > 1e-6f)
                    return false;
                shift[axis] = 0f;
                continue;
            }
            shift[axis] = numerator / denominator;
        }
        return Finite(shift);
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 value) => new(value.x, value.y, value.z);
}
