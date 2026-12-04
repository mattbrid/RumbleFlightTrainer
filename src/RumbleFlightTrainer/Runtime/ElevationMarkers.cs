namespace RumbleFlightTrainer;

// World heights for the elevation markers, each null when unknown. Player is the physics body's Y, Ground the nearest
// qualifying surface under the feet, Lower and Upper the edges of the game's player scene boundary at the rider's X/Z.
internal readonly record struct ElevationHeights(float? Player, float? Ground, float? Lower, float? Upper)
{
    // The bar needs a valid range: both limits known, finite and in order.
    public bool HasRange => Lower is { } lower && Upper is { } upper && float.IsFinite(lower) && float.IsFinite(upper) && upper > lower;

    // Heights relative to the datum the altitude tape uses. Unknown and nonfinite values stay unknown.
    public ElevationHeights RelativeTo(AltitudeDatum datum) =>
        new(datum.Height(Player), datum.Height(Ground), datum.Height(Lower), datum.Height(Upper));
}

internal static class ElevationMarkers
{
    public static readonly HudFloatSetting BarLength = new(0.30f, 0.10f, 0.60f);
    // Default placement offsets. Offsets have no range: any saved value is kept.
    public const float Offset = 0f;
    public const float DepthOffset = 0f;

    // Ground is read again at most this often, or sooner when the feet move this far.
    public const double GroundIntervalSeconds = 0.1;
    public const float GroundMoveMeters = 0.25f;

    // Boundary probing: step out from an interior point, doubling, then bisect to this precision.
    public const float ProbeFirstStepMeters = 1f;
    public const float ProbeReachMeters = 2048f;
    public const float ProbePrecisionMeters = 0.01f;
    // Probed limits are reused while the rider stays inside the same cell of this size and the boundary is unchanged.
    public const float ProbeCellMeters = 1f;

    // Position of a height along a bar of the given half length, centered on the range's midpoint. Values outside the
    // range are held at the nearest end. Null without a valid range or value.
    public static float? BarPosition(float? value, float lower, float upper, float halfLength)
    {
        if (value is not { } y || !float.IsFinite(y) || !float.IsFinite(lower) || !float.IsFinite(upper) || upper <= lower)
            return null;
        float t = Math.Clamp((y - lower) / (upper - lower), 0f, 1f);
        return (2f * t - 1f) * halfLength;
    }

    // The farthest height from `start` along `direction` (+1 up, -1 down) that is still inside the volume, found by doubling steps
    // and then bisection. Null when `start` is outside or the volume does not end within reach. `contains` is the game's inside test.
    public static float? FindLimit(float start, int direction, Func<float, bool> contains)
    {
        if (!float.IsFinite(start) || direction is not (1 or -1) || !contains(start))
            return null;

        float inside = 0f;
        float step = ProbeFirstStepMeters;
        float outside;
        while (true)
        {
            if (step > ProbeReachMeters)
                return null;
            if (!contains(start + direction * step))
            {
                outside = step;
                break;
            }
            inside = step;
            step *= 2f;
        }
        while (outside - inside > ProbePrecisionMeters)
        {
            float middle = (inside + outside) / 2f;
            if (contains(start + direction * middle))
                inside = middle;
            else
                outside = middle;
        }
        return start + direction * inside;
    }

    // Cell coordinates for reusing a probed limit.
    public static (int X, int Z) ProbeCell(float x, float z) =>
        ((int)MathF.Floor(x / ProbeCellMeters), (int)MathF.Floor(z / ProbeCellMeters));
}
