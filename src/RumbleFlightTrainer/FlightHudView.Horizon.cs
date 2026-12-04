using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private readonly bool showHorizon;
    private readonly HorizonStyle horizonStyle;
    private HorizonPanel? horizonPanel;

    // Two halves so the line can leave a gap straight ahead.
    private sealed record HorizonPanel(Transform Root, HudLine? Left, HudLine? Right)
    {
        public float YawDegrees { get; set; }
    }

    private void DrawHorizon(Transform headset)
    {
        var panel = horizonPanel ??= CreateHorizonPanel();
        // The arc is centered on the eye and kept level. It turns with the head's yaw so it stays in front of you; looking
        // straight up or down keeps the last yaw.
        Vector3 forward = headset.forward;
        if (forward.x * forward.x + forward.z * forward.z > 0.0025f)
            panel.YawDegrees = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        panel.Root.SetPositionAndRotation(headset.position, Quaternion.Euler(0f, panel.YawDegrees, 0f));
    }

    private HorizonPanel CreateHorizonPanel()
    {
        var panel = Child(root.transform, "Artificial horizon").transform;
        var color = ColorMaterial(hitbox.shader, ToColor(horizonStyle.LineColor));
        float scale = FighterHorizon.StrokeScale(horizonStyle.DistanceMeters);
        return new HorizonPanel(panel, Half("Horizon left", left: true), Half("Horizon right", left: false));

        HudLine? Half(string name, bool left)
        {
            var points = FighterHorizon.HalfArc(horizonStyle.DistanceMeters, horizonStyle.ArcDegrees, horizonStyle.CenterGapDegrees,
                left);
            if (points is null)
                return null;
            var unityPoints = new Vector3[points.Length];
            for (int i = 0; i < points.Length; i++)
                unityPoints[i] = ToUnity(points[i]);
            // Lowest HUD draw order, so every other HUD element draws over it. Its material ignores depth like the rest of the
            // HUD, and its renderers opt out of occlusion culling, so world geometry never hides it.
            return Line(panel, name, color, horizonStyle.LineWidth * scale, horizonStyle.LineOutlineWidth * scale,
                DrawOrder.Wireframe, unityPoints);
        }
    }
}
