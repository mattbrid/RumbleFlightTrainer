using Il2CppTMPro;
using UnityEngine;

namespace RumbleFlightTrainer;

// Pitch & Bank: the pitch ladder (world-referenced rungs like the horizon, with a marker at the face's pitch and bank in the
// direction of travel) and the bank scale (an arc below the HUD center with a pointer at the face's bank). Both read the same
// FaceAttitudeTracker: the box face under your feet, or the contact-impulse fallback, which turns the marker grey.
internal sealed partial class FlightHudView
{
    private readonly PitchLadderStyle pitchLadderStyle;
    private readonly BankAngleStyle bankAngleStyle;
    private readonly bool showPitchLadder;
    private readonly bool showBankAngle;
    private readonly FaceAttitudeTracker faceAttitude = new();
    private PitchLadderPanel? pitchLadderPanel;
    private BankScalePanel? bankScalePanel;
    private Material? attitudeGrey;

    private sealed record PitchLadderPanel(Transform Root, HudLine MarkerDot, HudLine MarkerLeft, HudLine MarkerRight,
        Dictionary<float, GameObject> Rungs)
    {
        public float YawDegrees { get; set; }
        public string ShownRungs { get; set; } = "";
    }

    private sealed record BankScalePanel(GameObject Root, HudLine Pointer);

    private void DrawPitchAndBank(Transform headset, SlipBallDisplay? face, SlipBallSupport? support)
    {
        if (!showPitchLadder && !showBankAngle)
            return;
        var f = headset.forward;
        var reading = faceAttitude.Update(face, support, new System.Numerics.Vector3(f.x, f.y, f.z), Time.deltaTime);
        Material? markerColor = null;
        if (reading is { } shown)
            markerColor = shown.Fallback || shown.Structure is not { } key ? attitudeGrey ??= ColorMaterial(hitbox.shader,
                new Color(0.55f, 0.55f, 0.55f)) : StructureMaterialOrFallback(key);
        if (showPitchLadder)
            DrawPitchLadder(headset, reading, markerColor);
        if (showBankAngle)
            DrawBankScale(reading);
    }

    private Material StructureMaterialOrFallback(StructureKey key)
    {
        int fallback = (int)(unchecked((uint)key.PoolGeneration) % structureMaterials.Length);
        return structureMaterials[structureColors.TryGetValue(key, out int index) ? index : fallback];
    }

    private void DrawPitchLadder(Transform headset, FaceAttitudeReading? reading, Material? markerColor)
    {
        var panel = pitchLadderPanel ??= CreatePitchLadderPanel();
        var style = pitchLadderStyle;
        // Like the bank scale and the Slip Ball, the ladder shows only while you touch a structure (or during the Last contact hold).
        bool touching = PitchLadderGeometry.ShowLadder(reading is not null);
        if (panel.Root.gameObject.activeSelf != touching)
            panel.Root.gameObject.SetActive(touching);
        if (!touching)
            return;
        // Like the horizon: centered on the eye and kept level. Travel mode turns it to your direction of travel (the face's eased travel
        // frame, flattened); View mode, and Travel without a face, turn it with the head's yaw. A vertical direction keeps the last yaw.
        Vector3 forward = headset.forward;
        panel.YawDegrees = PitchLadderGeometry.LadderYaw(style.Orientation, reading?.Travel,
            new System.Numerics.Vector3(forward.x, forward.y, forward.z), panel.YawDegrees);
        panel.Root.SetPositionAndRotation(headset.position, Quaternion.Euler(0f, panel.YawDegrees, 0f));

        // Only the rungs nearest the face pitch (level without a face).
        var shown = PitchLadderGeometry.VisibleElevations(reading?.Attitude.PitchDegrees ?? 0f, PitchLadderGeometry.SpacingDegrees, style.VisibleRungs);
        string key = string.Join(",", shown);
        if (key != panel.ShownRungs)
        {
            panel.ShownRungs = key;
            foreach (var (elevation, rung) in panel.Rungs)
            {
                bool on = Array.IndexOf(shown, elevation) >= 0;
                if (rung.activeSelf != on)
                    rung.SetActive(on);
            }
        }

        bool visible = reading is not null;
        panel.MarkerDot.Enabled = panel.MarkerLeft.Enabled = panel.MarkerRight.Enabled = visible;
        if (reading is not { } current)
            return;
        // In Travel mode the travel bearing is the ladder's center, so this is about 0 there.
        float azimuth = PitchLadderGeometry.RelativeAzimuth(current.Travel, panel.YawDegrees);
        var (center, left, right, _) = PitchLadderGeometry.Marker(azimuth, current.Attitude, style.WidthDegrees,
            style.MarkerSizeDegrees, style.DistanceMeters);
        var along = ToUnity(right[0] - left[0]).normalized * (0.0004f * FighterHorizon.StrokeScale(style.DistanceMeters));
        panel.MarkerDot.SetPosition(0, ToUnity(center) - along);
        panel.MarkerDot.SetPosition(1, ToUnity(center) + along);
        for (int i = 0; i < left.Length; i++)
        {
            panel.MarkerLeft.SetPosition(i, ToUnity(left[i]));
            panel.MarkerRight.SetPosition(i, ToUnity(right[i]));
        }
        panel.MarkerDot.Material = panel.MarkerLeft.Material = panel.MarkerRight.Material = markerColor!;
    }

    private PitchLadderPanel CreatePitchLadderPanel()
    {
        var style = pitchLadderStyle;
        var panel = Child(root.transform, "Pitch ladder").transform;
        var color = ColorMaterial(hitbox.shader, ToColor(style.LineColor));
        float scale = FighterHorizon.StrokeScale(style.DistanceMeters);
        float width = style.LineWidth * scale, outline = style.LineOutlineWidth * scale;
        var rungs = new Dictionary<float, GameObject>();
        foreach (float elevation in PitchLadderGeometry.Elevations(PitchLadderGeometry.SpacingDegrees))
        {
            var rung = Child(panel, $"Rung {elevation:0}");
            rungs[elevation] = rung;
            foreach (var stroke in PitchLadderGeometry.Rung(elevation, style.WidthDegrees, style.DistanceMeters))
            {
                var points = new Vector3[stroke.Length];
                for (int i = 0; i < stroke.Length; i++)
                    points[i] = ToUnity(stroke[i]);
                // The horizon's draw order, so the rest of the HUD draws over the ladder.
                Line(rung.transform, "Stroke", color, width, outline, DrawOrder.Wireframe, points);
            }
            if (style.ShowLabels)
            {
                var label = CreateHudLabel(rung.transform, $"Rung label {elevation:0}", new Vector2(8f, 4f), TextAlignmentOptions.Left,
                    style.LabelFontSize, style.TextOutlineWidth);
                label.text = FormattableString.Invariant($"{elevation:0}");
                label.color = ToColor(style.LineColor);
                label.rectTransform.pivot = new Vector2(0f, 0.5f);
                var direction = ToUnity(PitchLadderGeometry.Direction(style.WidthDegrees / 2f + 1.5f, elevation));
                label.transform.localPosition = direction * style.DistanceMeters;
                label.transform.localRotation = Quaternion.LookRotation(direction, Vector3.up);
                label.transform.localScale *= scale;
            }
        }
        var placeholder = ColorMaterial(hitbox.shader, Color.white);
        var dot = Line(panel, "Face marker dot", placeholder, 0.0055f * scale, outline, DrawOrder.LiveRim, Vector3.zero, Vector3.one);
        var left = Line(panel, "Face marker left wing", placeholder, width * 1.2f, outline, DrawOrder.LiveRim,
            Vector3.zero, Vector3.zero, Vector3.zero);
        var right = Line(panel, "Face marker right wing", placeholder, width * 1.2f, outline, DrawOrder.LiveRim,
            Vector3.zero, Vector3.zero, Vector3.zero);
        return new PitchLadderPanel(panel, dot, left, right, rungs);
    }

    private void DrawBankScale(FaceAttitudeReading? reading)
    {
        var panel = bankScalePanel ??= CreateBankScalePanel();
        bool visible = reading is not null;
        if (panel.Root.activeSelf != visible)
            panel.Root.SetActive(visible);
        if (reading is not { } shown)
            return;
        var (arrow, _) = BankScaleGeometry.Pointer(shown.Attitude.BankDegrees, bankAngleStyle.RadiusMeters);
        SetDiagramPath(panel.Pointer, arrow);
    }

    private BankScalePanel CreateBankScalePanel()
    {
        var style = bankAngleStyle;
        var panel = Child(instrumentAnchor, "Bank angle");
        var origin = HudInstrumentCatalog.BankAngle.PanelAnchor.GetValueOrDefault() + style.OffsetMeters;
        panel.transform.localPosition = ToUnity(origin);
        var color = ColorMaterial(hitbox.shader, ToColor(style.LineColor));
        var arc = BankScaleGeometry.Arc(style.RadiusMeters);
        var arcPoints = new Vector3[arc.Length];
        for (int i = 0; i < arc.Length; i++)
            arcPoints[i] = DiagramPoint(arc[i]);
        Line(panel.transform, "Bank arc", color, style.LineWidth, style.LineOutlineWidth, DrawOrder.InstrumentLines, arcPoints);
        foreach (float tick in BankScaleGeometry.TickDegrees)
        {
            var (inner, outer) = BankScaleGeometry.Tick(tick, style.RadiusMeters);
            Line(panel.transform, $"Bank tick {tick:0}", color, style.LineWidth, style.LineOutlineWidth, DrawOrder.InstrumentLines,
                DiagramPoint(inner), DiagramPoint(outer));
        }
        var pointer = Line(panel.transform, "Bank pointer", color, style.LineWidth, style.LineOutlineWidth, DrawOrder.InstrumentLines,
            Vector3.zero, Vector3.zero, Vector3.zero, Vector3.zero);
        panel.SetActive(false);
        return new BankScalePanel(panel, pointer);
    }
}
