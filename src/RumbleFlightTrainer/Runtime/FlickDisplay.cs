using UnityEngine;

namespace RumbleFlightTrainer;

internal readonly record struct FlickAxis(Vector3 Direction, Vector3 Tick);

internal readonly record struct FlickDisplayFrame(StructureKey Structure, Vector3 Left, Vector3 Right, Vector3 Center, Vector3 PositionTarget,
    Vector3 EffectivePositionTarget, Vector3 PositionShift, bool HasEffectivePosition,
    FlickAxis Hand, FlickAxis Target, FlickAxis Body, float? Cycle, Vector3 AxisDriftDegrees);

internal sealed class FlickDisplay
{
    private const float MinimumSeparation = 0.02f;
    private const float Antipodal = -0.995f;
    private const float MinimumProjectedTick = 0.15f;
    private const float MaximumHandJump = 0.4f;

    private Vector3 initialLine, initialTick, axisLocal, tickLocal, lastLeft, lastRight;
    private bool hasReference;
    private Twist targetTwist;

    public void Reset()
    {
        hasReference = false;
        targetTwist = default;
    }

    public FlickDisplayFrame? Sample(StructureKey structure, Vector3 left, Vector3 right, Quaternion target,
        Quaternion effectiveRotation, Quaternion body, Vector3 center, Vector3 positionTarget,
        Vector3 effectivePositionTarget, Vector3 positionShift, bool hasEffectivePosition)
    {
        Vector3 difference = right - left;
        float separation = difference.magnitude;
        if (!float.IsFinite(separation) || separation < MinimumSeparation || !Finite(center) || !Finite(positionTarget) ||
            hasEffectivePosition && (!Finite(effectivePositionTarget) || !Finite(positionShift)) ||
            !ValidRotation(target) || !ValidRotation(body))
        {
            Reset();
            return null;
        }

        Vector3 line = difference / separation;
        bool jumped = hasReference &&
            ((left - lastLeft).sqrMagnitude > MaximumHandJump * MaximumHandJump ||
             (right - lastRight).sqrMagnitude > MaximumHandJump * MaximumHandJump);
        if (jumped)
        {
            Reset();
            return null;
        }

        if (!hasReference)
        {
            initialLine = line;
            Vector3 up = Mathf.Abs(Vector3.Dot(line, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right;
            initialTick = Vector3.ProjectOnPlane(up, line).normalized;
            var inverseTarget = Quaternion.Inverse(target);
            axisLocal = inverseTarget * initialLine;
            tickLocal = inverseTarget * initialTick;
            hasReference = true;
        }
        lastLeft = left;
        lastRight = right;

        bool antipodal = Vector3.Dot(initialLine, line) <= Antipodal;
        Vector3 reference = antipodal ? Vector3.ProjectOnPlane(initialTick, line).normalized :
            Quaternion.FromToRotation(initialLine, line) * initialTick;
        // Cycle and axis drift describe the game's stored rotation before the angular integral shifts its balance.
        var storedAxis = Axis(target);
        float? cycle = MeasureCycle(storedAxis.Tick, line, reference, antipodal);
        Vector3 drift = RotationVector(Quaternion.FromToRotation(line, storedAxis.Direction));
        if (antipodal)
            Reset();

        return new FlickDisplayFrame(structure, left, right, center, positionTarget, effectivePositionTarget, positionShift, hasEffectivePosition,
            new FlickAxis(line, reference), Axis(effectiveRotation), Axis(body), cycle, drift);
    }

    private FlickAxis Axis(Quaternion rotation) => new(rotation * axisLocal, rotation * tickLocal);

    private float? MeasureCycle(Vector3 tick, Vector3 line, Vector3 reference, bool antipodal)
    {
        Vector3 projected = Vector3.ProjectOnPlane(tick, line);
        if (antipodal || projected.sqrMagnitude < MinimumProjectedTick * MinimumProjectedTick)
        {
            targetTwist = default;
            return null;
        }

        float signed = Mathf.Atan2(Vector3.Dot(line, Vector3.Cross(reference, projected)),
            Vector3.Dot(reference, projected)) * Mathf.Rad2Deg;
        return targetTwist.Append(signed);
    }

    private static Vector3 RotationVector(Quaternion rotation)
    {
        Vector3 vector = new(rotation.x, rotation.y, rotation.z);
        float length = vector.magnitude;
        if (length < 1e-6f)
            return Vector3.zero;
        float angle = 2f * Mathf.Atan2(length, Mathf.Max(0f, rotation.w)) * Mathf.Rad2Deg;
        return vector * (angle / length);
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
    internal static bool ValidRotation(Quaternion value) =>
        Mathf.Abs(value.x * value.x + value.y * value.y + value.z * value.z + value.w * value.w - 1f) < 0.01f;

    private struct Twist
    {
        private float? previous;
        private float total;

        public float Append(float signed)
        {
            total = previous is { } wrapped ? total + Mathf.DeltaAngle(wrapped, signed) : signed;
            previous = signed;
            return total;
        }
    }
}
