using System.Numerics;

namespace RumbleFlightTrainer;

// Pitch and bank of the structure face you stand on, against world vertical, in the Slip Ball travel frame.
// Forward (the travel frame's up) and right (normal x forward) lie in the face plane. Then
//   pitch = asin(forward . worldUp)                       nose up positive: the face rises ahead of you
//   bank  = atan2(-(right . worldUp), normal . worldUp)   right side low positive; beyond +/-90 the face is upside down
// These are the aircraft Euler angles of a body whose x is right, y is forward and z is the face normal. A level face gives 0 and 0.
internal readonly record struct SlipBallAttitude(float PitchDegrees, float BankDegrees)
{
    private const float RadiansToDegrees = 180f / MathF.PI;

    public static SlipBallAttitude? From(Vector3 unitNormal, Vector3 forward)
    {
        var right = Vector3.Cross(unitNormal, forward);
        float pitch = MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)) * RadiansToDegrees;
        // atan2(0, 0) is 0, so a forward pointing straight up or down (a wall you travel up) gives bank 0, not NaN.
        float bank = MathF.Atan2(-right.Y, unitNormal.Y) * RadiansToDegrees;
        return float.IsFinite(pitch) && float.IsFinite(bank) ? new SlipBallAttitude(pitch, bank) : null;
    }
}

// What the pitch ladder and bank scale show: the attitude, the direction of travel in the world (in the face or support plane), whether
// it comes from the contact-impulse fallback, and the structure for the marker's color (null in the fallback).
internal readonly record struct FaceAttitudeReading(SlipBallAttitude Attitude, Vector3 Travel, bool Fallback, StructureKey? Structure);

// Shared by the pitch ladder and the bank scale. The box face path uses the Slip Ball sample (the face under your feet, its travel
// frame, frozen during Last contact). Without a box face (ball, rocks), or while several structures carry you at once, the support
// normal from the summed contact impulses (SlipBallSupportNormal) stands in for the face, in its own travel frame.
internal sealed class FaceAttitudeTracker
{
    private readonly SlipBallTravelFrame faceFrame = new();
    private readonly SlipBallTravelFrame supportFrame = new();

    public FaceAttitudeReading? Update(SlipBallDisplay? display, SlipBallSupport? support, Vector3 headForward, float deltaSeconds)
    {
        FaceAttitudeReading? fallback = null;
        if (support is { } held && supportFrame.Update(held.Normal, held.PlayerVelocity, headForward, deltaSeconds) is { } supportUp &&
            SlipBallAttitude.From(held.Normal, supportUp) is { } supportAttitude)
            fallback = new FaceAttitudeReading(supportAttitude, supportUp, true, null);
        else if (support is null)
            supportFrame.Reset();

        FaceAttitudeReading? face = null;
        bool retained = false;
        if (display is { Sample: var sample, Retained: var kept } && SlipBallMath.FaceNormal(sample) is { } normal)
        {
            retained = kept;
            // A retained (Last contact) face keeps its last orientation.
            var up = retained ? faceFrame.Up : faceFrame.Update(normal, sample.PlayerVelocity, headForward, deltaSeconds);
            if (up is { } faceUp && SlipBallMath.ViewAxes(normal, faceUp, faceUp) is { } axes &&
                SlipBallAttitude.From(normal, axes.Up) is { } faceAttitude)
                face = new FaceAttitudeReading(faceAttitude, axes.Up, false, sample.Structure);
        }
        else
            faceFrame.Reset();

        // The impulse direction averages several supports, while a box face is only one of them.
        bool useFallback = fallback is not null && (face is null || !retained && support is { Structures: > 1 });
        return useFallback ? fallback : face;
    }

    public void Reset()
    {
        faceFrame.Reset();
        supportFrame.Reset();
    }
}

// The pitch ladder: level rungs at signed world elevations on a sphere around the eye, in the horizon's yaw frame (x right, y up,
// z forward, centered on head yaw). Like the horizon, every point of a rung lies at its elevation, so the ladder stays true at any
// head pitch or roll. Each rung has two halves either side of a center gap, a short tip toward the horizon at each outer end, and
// is dashed below the horizon.
internal static class PitchLadderGeometry
{
    // Degrees between rungs (fixed since 2026-12-03; it was a setting).
    public const float SpacingDegrees = 10f;
    public static readonly HudFloatSetting WidthDegrees = new(15f, 4f, 90f);
    public static readonly HudFloatSetting MarkerSizeDegrees = new(3f, 1f, 10f);
    public const float GapFraction = 0.35f;
    public const float TipDegrees = 1.2f;
    public const int DashesPerHalf = 3;
    // Fraction of each dash period that is drawn.
    public const float DashFill = 0.6f;
    public const int SegmentsPerStroke = 6;

    // Rung elevations, spacing apart, excluding 0 (the horizon instrument's line) and stopping short of the zenith and nadir.
    public static float[] Elevations(float spacingDegrees)
    {
        float spacing = Math.Clamp(float.IsFinite(spacingDegrees) ? spacingDegrees : SpacingDegrees, 1f, 90f);
        var list = new List<float>();
        for (int i = 1; i * spacing < 90f - 1e-3f; i++)
        {
            list.Add(i * spacing);
            list.Add(-i * spacing);
        }
        list.Sort();
        return list.ToArray();
    }

    public static Vector3 Direction(float azimuthDegrees, float elevationDegrees)
    {
        float az = azimuthDegrees * MathF.PI / 180f, el = elevationDegrees * MathF.PI / 180f;
        return new Vector3(MathF.Cos(el) * MathF.Sin(az), MathF.Sin(el), MathF.Cos(el) * MathF.Cos(az));
    }

    // The strokes of one rung: each a polyline on the sphere of `distance`. Positive rungs have one stroke per half, negative rungs
    // DashesPerHalf dashes per half, then one tip per outer end.
    public static List<Vector3[]> Rung(float elevationDegrees, float widthDegrees, float distance)
    {
        float half = widthDegrees / 2f;
        float gap = half * GapFraction;
        bool dashed = elevationDegrees < 0f;
        var strokes = new List<Vector3[]>();
        foreach (float side in new[] { -1f, 1f })
        {
            int dashes = dashed ? DashesPerHalf : 1;
            float period = (half - gap) / dashes;
            for (int d = 0; d < dashes; d++)
            {
                float from = gap + period * d;
                float to = from + period * (dashed ? DashFill : 1f);
                var points = new Vector3[SegmentsPerStroke + 1];
                for (int i = 0; i <= SegmentsPerStroke; i++)
                    points[i] = distance * Direction(side * (from + (to - from) * i / SegmentsPerStroke), elevationDegrees);
                strokes.Add(points);
            }
            // The tip points toward the horizon.
            float tipEnd = elevationDegrees - MathF.Sign(elevationDegrees) * TipDegrees;
            strokes.Add(new[] { distance * Direction(side * half, elevationDegrees), distance * Direction(side * half, tipEnd) });
        }
        return strokes;
    }

    public static readonly HudFloatSetting VisibleRungs = new(3f, 0f, 17f);

    // The rungs to draw: the `count` slots nearest `pitchDegrees` among the multiples of the spacing (0 included as a slot, so the
    // horizon counts toward the three), then 0 dropped because the Horizon instrument draws it. Count 0 (or less) means the full ladder.
    // Near the ends the nearest slots are all on one side, so the selection stops at the last rung.
    public static float[] VisibleElevations(float pitchDegrees, float spacingDegrees, int count)
    {
        var rungs = Elevations(spacingDegrees);
        if (count <= 0)
            return rungs;
        float pitch = float.IsFinite(pitchDegrees) ? Math.Clamp(pitchDegrees, -90f, 90f) : 0f;
        return rungs.Append(0f).OrderBy(slot => MathF.Abs(slot - pitch)).ThenBy(slot => slot).Take(count)
            .Where(slot => slot != 0f).OrderBy(slot => slot).ToArray();
    }

    // The ladder (rungs and marker) shows only with a reading: a box face or the impulse fallback, including the Last contact hold.
    public static bool ShowLadder(bool hasReading) => hasReading;

    // The ladder's yaw in degrees: Travel centers it on the travel direction (flattened), View on the head's forward; Travel without a
    // reading also follows the head. A direction too close to vertical keeps the previous yaw.
    public static float LadderYaw(SlipBallFaceOrientation orientation, Vector3? travel, Vector3 headForward, float previousYaw)
    {
        var direction = orientation == SlipBallFaceOrientation.Travel && travel is { } t ? t : headForward;
        return direction.X * direction.X + direction.Z * direction.Z > 0.0025f
            ? MathF.Atan2(direction.X, direction.Z) * 180f / MathF.PI : previousYaw;
    }

    // Azimuth of a world direction relative to the ladder's yaw, wrapped to (-180, 180].
    public static float RelativeAzimuth(Vector3 worldDirection, float ladderYawDegrees)
    {
        float bearing = MathF.Atan2(worldDirection.X, worldDirection.Z) * 180f / MathF.PI;
        float relative = bearing - ladderYawDegrees;
        relative = (relative % 360f + 360f) % 360f;
        return relative > 180f ? relative - 360f : relative;
    }

    // The face marker: a center dot and two wings, at the travel azimuth (clamped to the ladder's half width) and at elevation = face
    // pitch, rolled by face bank (right bank turns the right wing down). Points are in the ladder's yaw frame.
    public static (Vector3 Center, Vector3[] LeftWing, Vector3[] RightWing, bool Clamped) Marker(float relativeAzimuthDegrees,
        SlipBallAttitude attitude, float widthDegrees, float sizeDegrees, float distance)
    {
        float half = widthDegrees / 2f;
        bool clamped = MathF.Abs(relativeAzimuthDegrees) > half;
        float azimuth = Math.Clamp(relativeAzimuthDegrees, -half, half);
        float elevation = Math.Clamp(attitude.PitchDegrees, -89.9f, 89.9f);
        float az = azimuth * MathF.PI / 180f, el = elevation * MathF.PI / 180f;
        var center = distance * Direction(azimuth, elevation);
        var right = new Vector3(MathF.Cos(az), 0f, -MathF.Sin(az));
        var up = new Vector3(-MathF.Sin(el) * MathF.Sin(az), MathF.Cos(el), -MathF.Sin(el) * MathF.Cos(az));
        var (sin, cos) = MathF.SinCos(attitude.BankDegrees * MathF.PI / 180f);
        var wing = right * cos - up * sin;
        var drop = -(up * cos + right * sin);
        float size = distance * MathF.Tan(sizeDegrees * MathF.PI / 180f);
        // Each wing: from beside the dot out to the tip, then a short drop (the classic gull-wing aircraft symbol).
        Vector3[] Wing(float side) => new[]
        {
            center + wing * (side * size * 0.35f), center + wing * (side * size), center + wing * (side * size) + drop * (size * 0.3f),
        };
        return (center, Wing(-1f), Wing(1f), clamped);
    }
}

// The bank scale: an arc, concave up, whose lowest point is the instrument origin (x right, y up, panel metres). Angle 0 is the
// bottom; a positive angle (right bank, right side low) lies to the right. Ticks point outward, away from the arc's center.
internal static class BankScaleGeometry
{
    public static readonly float[] TickDegrees = { -60f, -45f, -30f, -20f, -10f, 0f, 10f, 20f, 30f, 45f, 60f };
    public const float MaxDegrees = 60f;
    public const float ArcDegrees = 65f;
    public static readonly HudFloatSetting RadiusMeters = new(0.20f, 0.05f, 0.5f);
    public const float LongTick = 0.012f;
    public const float ShortTick = 0.007f;

    public static Vector2 Point(float degrees, float radius, float radialOffset = 0f)
    {
        float a = degrees * MathF.PI / 180f;
        var center = new Vector2(0f, radius);
        return center + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * (radius + radialOffset);
    }

    public static Vector2[] Arc(float radius, int segments = 48)
    {
        var points = new Vector2[segments + 1];
        for (int i = 0; i <= segments; i++)
            points[i] = Point(-ArcDegrees + 2f * ArcDegrees * i / segments, radius);
        return points;
    }

    public static (Vector2 Inner, Vector2 Outer) Tick(float degrees, float radius)
    {
        float length = MathF.Abs(degrees) % 30f == 0f ? LongTick : ShortTick;
        return (Point(degrees, radius), Point(degrees, radius, length));
    }

    // The pointer: an arrowhead just inside the arc pointing at it, at the bank angle clamped to +/-60 degrees.
    public static (Vector2[] Arrow, bool Clamped) Pointer(float bankDegrees, float radius)
    {
        bool clamped = MathF.Abs(bankDegrees) > MaxDegrees;
        float angle = Math.Clamp(float.IsFinite(bankDegrees) ? bankDegrees : 0f, -MaxDegrees, MaxDegrees);
        var tip = Point(angle, radius, -0.003f);
        var baseCenter = Point(angle, radius, -0.015f);
        var along = Point(angle + 1f, radius) - Point(angle - 1f, radius);
        along = Vector2.Normalize(along) * 0.006f;
        return (new[] { baseCenter - along, tip, baseCenter + along, baseCenter - along }, clamped);
    }
}
