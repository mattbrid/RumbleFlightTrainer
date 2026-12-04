using System.Numerics;

namespace RumbleFlightTrainer;

// The 0° world-elevation line, drawn as a level arc of a circle around the headset at eye height, centered on the head's yaw.
// Every point of a horizontal circle centered on the eye lies at 0° elevation, so the arc projects onto the true horizon at any
// head pitch or roll, and the headset's own view clips it. Nothing has to be clipped or reprojected per frame.
internal static class FighterHorizon
{
    // Distance of the circle from the headset. Strokes are scaled by distance / ReferenceDepthMeters so the line keeps the same
    // apparent thickness as the other instruments, which are drawn at the default HUD plane.
    public const float ReferenceDepthMeters = 0.84f;
    public static readonly HudFloatSetting DistanceMeters = new(10f, 1f, 100f);
    // Capped near the human horizontal field of view (about 210°): a wider arc would only draw where nobody can see it.
    public static readonly HudFloatSetting ArcDegrees = new(15f, 1f, 210f);
    public static readonly HudFloatSetting CenterGapDegrees = new(5f, 0f, 90f);
    // Segments per half arc. The chords stay in the horizontal plane through the eye, so their count only affects smoothness.
    public const int HalfSegments = 48;

    public static float StrokeScale(float distanceMeters) => distanceMeters / ReferenceDepthMeters;

    // One half of the arc in the panel's yaw frame (x right, z forward), from the edge of the centered gap out to half the arc
    // width. `left` mirrors it across the forward axis. With no gap the two halves meet straight ahead. Null when the gap
    // swallows the arc.
    public static Vector3[]? HalfArc(float distanceMeters, float arcDegrees, float gapDegrees, bool left)
    {
        float to = Math.Clamp(arcDegrees, 0f, 360f) / 2f * MathF.PI / 180f;
        float from = Math.Clamp(gapDegrees, 0f, 360f) / 2f * MathF.PI / 180f;
        if (from >= to)
            return null;
        var points = new Vector3[HalfSegments + 1];
        for (int i = 0; i <= HalfSegments; i++)
        {
            float angle = from + (to - from) * i / HalfSegments;
            points[i] = new Vector3((left ? -1f : 1f) * distanceMeters * MathF.Sin(angle), 0f, distanceMeters * MathF.Cos(angle));
        }
        return points;
    }
}
