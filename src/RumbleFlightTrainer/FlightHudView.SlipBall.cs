using Il2CppTMPro;
using UnityEngine;

namespace RumbleFlightTrainer;

// Slip Ball: a top-down view of the box face under your feet, turned so your direction of travel points up (see
// SlipBallTravelFrame). Shows the face outline in the structure's color, the feet, their drift over the face, and two
// inclinometer-style slip balls: sideways (horizontal tube below) and overrun (vertical tube to the left, up is
// forward). Each ball is your slip velocity over the face on that axis; a trend arrow from the ball shows where the relative
// acceleration is taking it. The face's pitch and bank are separate flight instruments (pitchLadder, bankAngle).
// Optional: a dim ghost of the face where the holds pull the structure.
internal sealed partial class FlightHudView
{
    // Slip ball tubes, in panel metres: half length, inner radius, gap from the face area to the tube's center line, ball diameter.
    // The gap was 0.018 until the 2026-12-01 layout change.
    private const float SlipTubeHalfLength = 0.045f;
    private const float SlipTubeRadius = 0.0065f;
    private const float SlipTubeGap = 0.025f;
    private const float SlipBallDiameter = 0.0095f;

    private SlipBallPanel? slipBallPanel;
    private SlipBallSample? shownSlipBall;
    private readonly SlipBallTravelFrame slipBallFrame = new();
    // View orientation of the face diagram: the same easing and hold, fed no velocity so it always follows head forward.
    private readonly SlipBallTravelFrame slipBallViewFrame = new();
    private Material? slipBallGrey;

    private sealed record SlipBallPanel(GameObject Root, HudLine TravelMarker, HudLine Face, HudLine Ghost, HudLine Feet,
        HudLine Drift, HudLine Arrowhead, SlipTube Sideways, SlipTube Overrun, TextMeshPro LastContact);

    private sealed record SlipTube(GameObject Root, HudLine Ball, Material BallMaterial, HudLine Trend, HudLine TrendHead,
        Vector3 Center, Vector3 Axis);

    // Ball color by safety: 1 (center) green, 0.5 yellow, 0 (at the stop) red.
    private static Color SlipBallColor(float safety) => safety < 0.5f
        ? Color.Lerp(IronBootsRed, IronBootsYellow, safety * 2f)
        : Color.Lerp(IronBootsYellow, IronBootsGreen, (safety - 0.5f) * 2f);

    private void DrawSlipBall(Transform headset, Vector3 defaultHudPosition, System.Numerics.Vector3 offset, SlipBallDisplay? frame)
    {
        var f = headset.forward;
        var forward = new System.Numerics.Vector3(f.x, f.y, f.z);
        SlipBallDiagram? diagram = null;
        bool retained = false, newSample = false;
        SlipBallSample? sample = null;
        if (frame is { Sample: var current, Retained: var kept })
        {
            sample = current;
            retained = kept;
            // The travel frame eases every rendered frame; a retained diagram keeps its last orientation.
            newSample = !ReferenceEquals(shownSlipBall, current);
            bool viewOriented = slipBallOptions.FaceOrientation == SlipBallFaceOrientation.View;
            if (!retained && SlipBallMath.FaceNormal(current) is { } normal)
            {
                slipBallFrame.Update(normal, current.PlayerVelocity, forward, Time.deltaTime);
                if (viewOriented)
                    slipBallViewFrame.Update(normal, System.Numerics.Vector3.Zero, forward, Time.deltaTime);
            }
            var preferredUp = slipBallFrame.Up ?? forward;
            System.Numerics.Vector3? diagramUp = viewOriented ? slipBallViewFrame.Up ?? forward : null;
            diagram = SlipBallMath.Build(current, preferredUp, slipBallFrame.Up, slipBallOptions, diagramUp);
            shownSlipBall = current;
        }
        else
        {
            shownSlipBall = null;
            slipBallFrame.Reset();
            slipBallViewFrame.Reset();
        }

        if (diagram is null || sample is null)
        {
            if (slipBallPanel is { } hidden && hidden.Root.activeSelf)
                hidden.Root.SetActive(false);
            return;
        }

        var panel = slipBallPanel ??= CreateSlipBallPanel();
        var position = defaultHudPosition + headset.right * offset.X + headset.up * offset.Y + headset.forward * offset.Z;
        panel.Root.transform.SetPositionAndRotation(position, headset.rotation);

        {
            SetDiagramPath(panel.Face, diagram.Face);
            panel.Ghost.Enabled = diagram.Ghost is not null;
            if (diagram.Ghost is { } ghost)
                SetDiagramPath(panel.Ghost, ghost);
            SetDiagramDot(panel.Feet, diagram.Feet);
            panel.Drift.SetPosition(0, DiagramPoint(diagram.Feet));
            panel.Drift.SetPosition(1, DiagramPoint(diagram.DriftTip));
            panel.Drift.Enabled = diagram.ShowDrift;
            SetDiagramPath(panel.Arrowhead, diagram.Arrowhead);
            panel.Arrowhead.Enabled = diagram.ShowDrift;
            // View orientation: a small chevron just outside the face area points along your travel.
            panel.TravelMarker.Enabled = diagram.TravelMarker is not null;
            if (diagram.TravelMarker is { } travel)
            {
                float half = SlipBallMath.PanelSize * 0.5f;
                var side = new System.Numerics.Vector2(-travel.Y, travel.X);
                var tip = travel * (half + 0.012f);
                var back = travel * (half + 0.005f);
                panel.TravelMarker.SetPosition(0, DiagramPoint(back + side * 0.005f));
                panel.TravelMarker.SetPosition(1, DiagramPoint(tip));
                panel.TravelMarker.SetPosition(2, DiagramPoint(back - side * 0.005f));
            }

            DrawSlipTube(panel.Sideways, slipBallOptions.ShowSidewaysBall, diagram.Sideways, diagram.SidewaysAcceleration);
            DrawSlipTube(panel.Overrun, slipBallOptions.ShowOverrunBall, diagram.Overrun, diagram.OverrunAcceleration);

            if (newSample)
            {
                int fallbackColor = (int)(unchecked((uint)sample.Structure.PoolGeneration) % structureMaterials.Length);
                int index = structureColors.TryGetValue(sample.Structure, out int assigned) ? assigned : fallbackColor;
                panel.Face.Material = structureMaterials[index];
                panel.Ghost.Material = dimStructureMaterials[index];
            }
            if (panel.LastContact.gameObject.activeSelf != retained)
                panel.LastContact.gameObject.SetActive(retained);
        }

        if (!panel.Root.activeSelf)
            panel.Root.SetActive(true);
    }

    // The ball sits at the slip deflection along the tube, colored green near the center, yellow, then red at the stop. The trend
    // arrow runs from the ball's edge to where the relative acceleration would take the ball in TrendArrowSeconds; it is hidden
    // without an acceleration reading (the first step after landing), below MinTrendAcceleration, or when it stays inside the ball.
    private void DrawSlipTube(SlipTube tube, bool show, float slip, float? acceleration)
    {
        if (tube.Root.activeSelf != show)
            tube.Root.SetActive(show);
        if (!show)
            return;

        float travel = SlipTubeHalfLength - SlipTubeRadius;
        float fullScale = slipBallOptions.FullScaleMps;
        float deflection = SlipBallMath.BallDeflection(slip, fullScale);
        var ball = tube.Center + tube.Axis * (deflection * travel);
        SetSlipBall(tube.Ball, ball);
        tube.BallMaterial.SetColor("_Color", SlipBallColor(1f - MathF.Abs(deflection)));

        float radius = SlipBallDiameter * 0.5f;
        float? aim = SlipBallMath.TrendDeflection(slip, acceleration, fullScale, slipBallOptions.TrendArrowSeconds);
        bool trend = aim is { } reach && MathF.Abs(reach - deflection) * travel > radius + 0.002f;
        tube.Trend.Enabled = tube.TrendHead.Enabled = trend;
        if (!trend)
            return;
        float target = aim!.Value;
        float direction = MathF.Sign(target - deflection);
        var tip = tube.Center + tube.Axis * (target * travel);
        var start = ball + tube.Axis * (direction * radius);
        tube.Trend.SetPosition(0, start);
        tube.Trend.SetPosition(1, tip);
        var across = new Vector3(-tube.Axis.y, tube.Axis.x, 0);
        float head = MathF.Min(0.004f, (target - deflection) * direction * travel - radius);
        var fork = tip - tube.Axis * (direction * head);
        tube.TrendHead.SetPosition(0, fork + across * (head * 0.7f));
        tube.TrendHead.SetPosition(1, tip);
        tube.TrendHead.SetPosition(2, fork - across * (head * 0.7f));
    }

    private static void SetSlipBall(HudLine ball, Vector3 center)
    {
        ball.SetPosition(0, center + Vector3.left * 0.0002f);
        ball.SetPosition(1, center + Vector3.right * 0.0002f);
    }

    private SlipBallPanel CreateSlipBallPanel()
    {
        var panel = Child(anchor, "Slip Ball panel");
        panel.transform.localScale = Vector3.one * slipBallStyle.Scale;
        slipBallGrey ??= ColorMaterial(hitbox.shader, new Color(0.45f, 0.45f, 0.45f));
        var transform = panel.transform;
        var face = PanelLine(transform, "Face outline", structureMaterials[0], 0.0016f, DrawOrder.Wireframe);
        face.Loop = true;
        var ghost = PanelLine(transform, "Hold target ghost", dimStructureMaterials[0], 0.0010f, DrawOrder.Wireframe);
        ghost.Loop = true;
        var drift = PanelLine(transform, "Drift", hitbox, 0.0022f, DrawOrder.StructurePush, Vector3.zero, Vector3.one);
        var arrowhead = PanelLine(transform, "Drift arrowhead", hitbox, 0.0022f, DrawOrder.StructurePush);
        var feet = PanelLine(transform, "Feet", hitbox, 0.0055f, DrawOrder.LiveRim, Vector3.zero, Vector3.one);
        var travelMarker = PanelLine(transform, "Travel direction", hitbox, 0.0012f, DrawOrder.InstrumentLines,
            Vector3.zero, Vector3.zero, Vector3.zero);
        travelMarker.Enabled = false;

        float half = SlipBallMath.PanelSize * 0.5f;
        float offset = half + SlipTubeGap;
        var sideways = CreateSlipTube(transform, "Sideways slip ball", new Vector3(0, -offset, 0), Vector3.right);
        var overrun = CreateSlipTube(transform, "Overrun slip ball", new Vector3(-offset, 0, 0), Vector3.up);

        var last = CreateHudLabel(transform, "Last contact", new Vector2(28f, 4f), TextAlignmentOptions.Center,
            slipBallStyle.TextFontSize, slipBallStyle.TextOutlineWidth);
        last.text = "Last contact";
        last.transform.localPosition = new Vector3(0, half + 0.016f, -0.004f);
        last.gameObject.SetActive(false);
        return new SlipBallPanel(panel, travelMarker, face, ghost, feet, drift, arrowhead, sideways, overrun, last);
    }

    // A straight tube (a capsule outline) with two center ticks a ball's width apart, the ball and its trend arrow.
    private SlipTube CreateSlipTube(Transform parent, string name, Vector3 center, Vector3 axis)
    {
        var root = Child(parent, name);
        var transform = root.transform;
        var across = new Vector3(-axis.y, axis.x, 0);
        float straight = SlipTubeHalfLength - SlipTubeRadius;
        const int capSegments = 10;
        var outline = new Vector3[2 * (capSegments + 1)];
        for (int i = 0; i <= capSegments; i++)
        {
            float angle = Mathf.PI * i / capSegments;
            var around = across * Mathf.Cos(angle) + axis * Mathf.Sin(angle);
            outline[i] = center + axis * straight + around * SlipTubeRadius;
            outline[capSegments + 1 + i] = center - axis * straight - around * SlipTubeRadius;
        }
        var tube = PanelLine(transform, "Tube", slipBallGrey!, 0.0009f, DrawOrder.Wireframe, outline);
        tube.Loop = true;
        float tick = SlipBallDiameter * 0.5f + 0.0012f;
        foreach (float side in new[] { -1f, 1f })
            PanelLine(transform, "Center tick", hitbox, 0.0007f, DrawOrder.Wireframe,
                center + axis * (side * tick) - across * SlipTubeRadius, center + axis * (side * tick) + across * SlipTubeRadius);

        var material = ColorMaterial(hitbox.shader, IronBootsGreen);
        // The ball's width is its diameter, not scaled by the line thickness setting, so it always fits the tube.
        var ball = Line(transform, "Ball", material, SlipBallDiameter, slipBallStyle.LineOutlineThicknessMeters,
            DrawOrder.LiveRim, center, center);
        var trend = PanelLine(transform, "Trend arrow", hitbox, 0.0012f, DrawOrder.Text, center, center);
        var trendHead = PanelLine(transform, "Trend arrowhead", hitbox, 0.0012f, DrawOrder.Text, center, center, center);
        return new SlipTube(root, ball, material, trend, trendHead, center, axis);
    }

    private HudLine PanelLine(Transform parent, string name, Material material, float width, DrawOrder order,
        params Vector3[] points) => Line(parent, name, material, width * slipBallStyle.LineWidthScale,
            slipBallStyle.LineOutlineThicknessMeters, order, points);
}
