using Il2CppRUMBLE.Environment;
using UnityEngine;

namespace RumbleFlightTrainer;

// Ground and boundary heights for the elevation markers. Nothing here runs unless the markers are enabled.
internal sealed partial class StructureTelemetry
{
    private const int ElevationLogLimit = 12;
    private double groundReadAt = double.NegativeInfinity;
    private Vector3 groundReadFeet;
    private float? groundY;
    private BoundaryProbe? boundaryProbe;
    private int elevationLogs;

    private readonly record struct BoundaryProbe(IntPtr Boundary, Vector3 Position, Quaternion Rotation, Vector3 Scale,
        (int X, int Z) Cell, float? Lower, float? Upper);

    // World Y of the ground under the feet and of the player boundary's lower and upper edges at the rider's X/Z.
    // `bodyPosition` is the physics body's world position and serves as the interior point for the boundary probe.
    public (float? Ground, float? Lower, float? Upper) ReadElevations(double nowSeconds, Vector3? bodyPosition, bool ground, bool bounds)
    {
        float? groundHeight = ground ? ReadGroundHeight(nowSeconds) : null;
        (float? Lower, float? Upper) limits = bounds && bodyPosition is { } position ? ReadBoundaryLimits(position) : default;
        return (groundHeight, limits.Lower, limits.Upper);
    }

    // The nearest static or kinematic surface under PlayerVR's feet, skipping structures, the player's dynamic bodies and
    // hitboxes (the predicted-path floor filter). A missing feet anchor or a ray miss gives an unknown ground.
    private float? ReadGroundHeight(double nowSeconds)
    {
        Vector3 feet;
        try
        {
            var vr = controller == null ? null : controller.PlayerVR;
            if (vr == null)
                return groundY = null;
            feet = vr.GetFeetPosition();
        }
        catch
        {
            return groundY = null;
        }
        if (!float.IsFinite(feet.x) || !float.IsFinite(feet.y) || !float.IsFinite(feet.z))
            return groundY = null;

        bool moved = (feet - groundReadFeet).sqrMagnitude > ElevationMarkers.GroundMoveMeters * ElevationMarkers.GroundMoveMeters;
        if (!moved && nowSeconds >= groundReadAt && nowSeconds - groundReadAt < ElevationMarkers.GroundIntervalSeconds)
            return groundY;

        groundReadAt = nowSeconds;
        groundReadFeet = feet;
        // Start just above the feet so a floor the feet rest on is still below the ray's origin.
        var hit = ReadFloorHit(feet + Vector3.up * 0.05f);
        groundY = hit?.Floor.Height;
        return groundY;
    }

    // Probes SceneBoundary.CurrentActivePlayerSceneBoundary straight up and down from the body with the game's own Contains test.
    // The result is reused while the rider stays in the same cell and the boundary is the same object with the same transform.
    private (float? Lower, float? Upper) ReadBoundaryLimits(Vector3 bodyPosition)
    {
        if (!float.IsFinite(bodyPosition.x) || !float.IsFinite(bodyPosition.y) || !float.IsFinite(bodyPosition.z))
            return default;
        SceneBoundary? boundary;
        try
        {
            boundary = SceneBoundary.CurrentActivePlayerSceneBoundary;
        }
        catch
        {
            boundary = null;
        }
        if (boundary == null)
        {
            boundaryProbe = null;
            return default;
        }

        var transform = boundary.transform;
        var cell = ElevationMarkers.ProbeCell(bodyPosition.x, bodyPosition.z);
        var current = new BoundaryProbe(boundary.Pointer, transform.position, transform.rotation, transform.lossyScale, cell, null, null);
        if (boundaryProbe is { } cached && cached with { Lower = null, Upper = null } == current &&
            (cached.Lower.HasValue || cached.Upper.HasValue))
            return (cached.Lower, cached.Upper);

        float x = bodyPosition.x, z = bodyPosition.z;
        bool Contains(float y)
        {
            try
            {
                return boundary.Contains(new Vector3(x, y, z));
            }
            catch
            {
                return false;
            }
        }
        float? upper = ElevationMarkers.FindLimit(bodyPosition.y, 1, Contains);
        float? lower = ElevationMarkers.FindLimit(bodyPosition.y, -1, Contains);
        bool changed = boundaryProbe is not { } previous || previous.Boundary != current.Boundary ||
            !SameLimit(previous.Lower, lower) || !SameLimit(previous.Upper, upper);
        boundaryProbe = current with { Lower = lower, Upper = upper };
        // Record what was measured so a session in each map can verify the limits. Only changes are logged, and only the first few.
        if (changed && elevationLogs < ElevationLogLimit)
        {
            elevationLogs++;
            TrainerLog.Info(FormattableString.Invariant(
                $"Elevation markers: player scene boundary '{boundary.name}' ({boundary.boundaryType}) at x {x:0.0}, z {z:0.0}: lower {Describe(lower)}, upper {Describe(upper)}."));
        }
        return (lower, upper);

        static bool SameLimit(float? a, float? b) => a.HasValue == b.HasValue && (a is not { } left || MathF.Abs(left - b!.Value) < 0.05f);
        static string Describe(float? y) => y is { } value ? FormattableString.Invariant($"y {value:0.00}") : "not found";
    }
}
