using System.Globalization;
using System.Numerics;

namespace RumbleFlightTrainer;

[Flags]
internal enum HudInstrumentInputs { None = 0, PlayerMotion = 1 }

internal sealed record HudInstrumentDefinition(string Id, string DisplayName, Vector3? PanelAnchor, HudInstrumentInputs Inputs)
{
    public string PreferenceSection => $"RumbleFlightTrainer_Instrument_{Id}";
    public Vector3? PanelPosition(HudInstrumentOptions options) =>
        options.Enabled ? PanelAnchor + options.OffsetMeters : null;
}

internal readonly record struct HudInstrumentOptions(bool Enabled, Vector3 OffsetMeters);

internal readonly record struct HudFloatSetting(float Default, float Minimum, float Maximum)
{
    public bool Accepts(float value) => value >= Minimum && value <= Maximum;
}

internal static class HudInstrumentCatalog
{
    public static readonly HudInstrumentDefinition Speed = new("speed", "Speed", new Vector3(-0.42f, 0.10f, 0), HudInstrumentInputs.PlayerMotion);

    public static readonly HudInstrumentDefinition ClimbRate = new("climbRate", "Climb/Sink",
        new Vector3(0.43f, -0.175f, 0), HudInstrumentInputs.PlayerMotion);

    // Mirrors the speed tape on the right of the HUD, above Climb/Sink. Its Enabled switch and placement belong to the tape;
    // the elevation markers on the same tab have their own switch and offsets.
    public static readonly HudInstrumentDefinition Altitude = new("altitude", "Altitude",
        new Vector3(0.42f, 0.10f, 0), HudInstrumentInputs.PlayerMotion);

    public static readonly HudInstrumentDefinition XzLocation = new("xzLocation", "X/Z Location",
        new Vector3(-0.38f, -0.16f, 0), HudInstrumentInputs.PlayerMotion);

    public static readonly HudInstrumentDefinition Heading = new("heading", "Heading", null, HudInstrumentInputs.None);

    // Drawn from the headset pose alone, so it needs no motion sample.
    public static readonly HudInstrumentDefinition Horizon = new("artificialHorizon", "Horizon", null, HudInstrumentInputs.None);

    // Flight Path holds the path prediction (paths, projections and impact copies). Velocity holds the velocity reticles.
    public static readonly HudInstrumentDefinition FlightPath = new("flightPath", "Flight Path", null, HudInstrumentInputs.PlayerMotion);

    public static readonly HudInstrumentDefinition Velocity = new("velocity", "Velocity", null, HudInstrumentInputs.PlayerMotion);

    // Pitch and bank of the face you stand on (or the contact-impulse fallback), each on its own tab. The ladder is drawn in the world
    // like the horizon; the bank scale sits below the HUD center, under the physics HUD and above the bottom readouts.
    public static readonly HudInstrumentDefinition PitchLadder = new("pitchLadder", "Pitch", null, HudInstrumentInputs.None);

    public static readonly HudInstrumentDefinition BankAngle = new("bankAngle", "Bank", new Vector3(0f, -0.185f, 0f),
        HudInstrumentInputs.None);

    // Tab order. The tapes (Speed, Heading, Altitude) sit together, ahead of the Horizon.
    public static IReadOnlyList<HudInstrumentDefinition> Definitions { get; } =
        Array.AsReadOnly(new[] { FlightPath, Speed, Heading, Altitude, Horizon, PitchLadder, BankAngle, ClimbRate, XzLocation, Velocity });
}

internal static class FighterHeading
{
    public const float MinimumHorizontalSquared = 0.0025f;
    public const int DirectionInterval = 45;
    public static readonly HudFloatSetting WidthMeters = new(1.00f, 0.35f, 1.50f);
    public static readonly HudFloatSetting AngularSpanDegrees = new(0f, 0f, 140f);
    // Default placement offsets. Offsets have no range: any saved value is kept.
    public const float VerticalOffset = 0f;
    public const float DepthOffset = 0f;

    public static float HalfSpan(float halfWidth, float depth, float angularSpan) =>
        angularSpan > 0f ? angularSpan / 2f : MathF.Atan2(halfWidth, depth) * (180f / MathF.PI);

    public static float MarkX(float deltaDegrees, float halfSpan, float halfWidth) =>
        halfWidth * MathF.Tan(deltaDegrees * (MathF.PI / 180f)) / MathF.Tan(halfSpan * (MathF.PI / 180f));
    private static readonly string[] Directions = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

    public static float? Bearing(float x, float z, float? previous) =>
        float.IsFinite(x) && float.IsFinite(z) && x * x + z * z > MinimumHorizontalSquared
            ? Wrap(MathF.Atan2(x, z) * (180f / MathF.PI)) : previous;

    public static int WrapDegrees(int degrees) => (degrees % 360 + 360) % 360;

    public static string Format(float bearing) =>
        WrapDegrees((int)MathF.Floor(bearing + 0.5f)).ToString(CultureInfo.InvariantCulture) + "°";

    public static string Direction(float bearing) =>
        Directions[(int)MathF.Floor((bearing + DirectionInterval / 2f) / DirectionInterval) % Directions.Length];

    private static float Wrap(float bearing)
    {
        float wrapped = bearing < 0f ? bearing + 360f : bearing;
        return wrapped >= 360f ? 0f : wrapped;
    }
}

internal static class FighterFlightPath
{
    public const float ShowAboveMetersPerSecond = 0.25f;
    public const float HideBelowMetersPerSecond = 0.15f;
    public const float MaxGazeAngleDegrees = 45f;
    public static readonly HudFloatSetting DistanceMeters = new(5f, 1f, 20f);
    private const float ReferenceDistanceMeters = 1f;
    public static readonly HudFloatSetting HeldSeconds = new(1f, 0f, 5f);
    public static readonly HudFloatSetting HeldSizeMeters = new(0.021f, 0.01f, 0.08f);
    public static readonly HudFloatSetting PathSeconds = new(1f, 0.2f, 3f);
    public const int PathSamples = 24;
    public static readonly HudFloatSetting ProjectionInterval = new(0.5f, 0.1f, 1f);
    public static readonly HudFloatSetting PredictionTicks = new(1f, 1f, 5f);
    public static readonly HudFloatSetting ProjectionOpacity = new(0.5f, 0.05f, 1f);
    public static readonly HudFloatSetting ProjectionLineScale = new(3f, 1f, 10f);
    public static readonly HudFloatSetting ProjectionOutlineScale = new(2f, 0f, 10f);
    public static readonly HudFloatSetting PathThickness = new(0.002f, 0.0005f, 0.008f);
    public static readonly HudFloatSetting PathOutline = new(0.0005f, 0f, 0.004f);
    public const float PhysicsHudRadiusMeters = 0.25f;
    public static readonly HudFloatSetting SizeMeters = new(0.03f, 0.01f, 0.08f);

    // Size and stroke are defined at 1 m. Scale them with distance so the marker keeps its apparent size.
    public static float ApparentScale(float distanceMeters) => distanceMeters / ReferenceDistanceMeters;

    // Unit world direction of travel, or null when the velocity is missing or not finite.
    public static Vector3? Direction(Vec3 velocity)
    {
        var (x, y, z) = velocity;
        if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
            return null;
        double length = Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
        return length > 0 ? new Vector3((float)(x / length), (float)(y / length), (float)(z / length)) : null;
    }

    // Start above 0.25 m/s and keep showing until the speed falls below 0.15 m/s.
    public static bool IsMoving(double? speedMetersPerSecond, bool wasShown) =>
        speedMetersPerSecond is { } speed && (wasShown ? speed >= HideBelowMetersPerSecond : speed > ShowAboveMetersPerSecond);

    // Offsets from the starting center of mass at evenly spaced times. Uses the same motion model as the hit warning:
    // gravity while airborne, the observed hold or flick push for its short forecast, then coasting.
    public static void SamplePath(HitWarningMotion motion, float seconds, Span<Vector3> offsets)
    {
        for (int i = 0; i < offsets.Length; i++)
            offsets[i] = motion.Displacement(offsets.Length > 1 ? seconds * i / (offsets.Length - 1) : 0f);
    }

    // A hold or flick step keeps its structure on the HUD for this long after the last observed step.
    public static bool HeldRecently(double nowSeconds, double? lastStepSeconds, double retainSeconds) =>
        lastStepSeconds is { } last && nowSeconds >= last && nowSeconds - last <= retainSeconds;

    // Drawn only in the part of the view both eyes share. This also hides it behind the wearer.
    public static bool InView(Vector3 direction, Vector3 gazeForward) =>
        Vector3.Dot(direction, gazeForward) >= MathF.Cos(MaxGazeAngleDegrees * (MathF.PI / 180f));
}

internal static class FighterClimbRate
{
    public static string Format(float? metresPerSecond) => HudSignedDecimal.Format(metresPerSecond);
}

internal static class HudSignedDecimal
{
    public static string Format(float? value)
    {
        if (value is not { } number || !float.IsFinite(number))
            return "—";

        double rounded = Math.Round(number, 1);
        if (rounded == 0)
            return "0.0";

        string magnitude = Math.Abs(rounded).ToString(Math.Abs(rounded) < 1000 ? "F1" : "0.0E+0",
            CultureInfo.InvariantCulture);
        return (rounded > 0 ? "+" : "-") + magnitude;
    }
}

internal readonly record struct HudMotionSample(long Tick, TraceStamp Stamp, Pose BodyWorldPose, Vec3 LinearVelocityWorld)
{
    public const double MaxAgeSeconds = 0.25;

    public bool IsFresh(double now) => now >= Stamp.TimeSeconds && now - Stamp.TimeSeconds <= MaxAgeSeconds;

    public float? ClimbMetersPerSecond => float.IsFinite(LinearVelocityWorld.Y) ? LinearVelocityWorld.Y : null;

    public (float? X, float? Z) WorldLocationMeters
    {
        get
        {
            var (x, _, z) = BodyWorldPose.Position;
            return (float.IsFinite(x) ? x : null, float.IsFinite(z) ? z : null);
        }
    }

    public double? SpeedMetersPerSecond
    {
        get
        {
            var (x, y, z) = LinearVelocityWorld;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z))
                return null;
            return Math.Sqrt((double)x * x + (double)y * y + (double)z * z);
        }
    }
}
