using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private const float ElevationCapHalfWidth = 0.012f;
    private const float ElevationGroundHalfWidth = 0.018f;
    private const float ElevationPointerGap = 0.005f;
    private const float ElevationPointerLength = 0.016f;
    private const float ElevationPointerHalfHeight = 0.008f;

    private readonly ElevationMarkerStyle elevationStyle;
    private ElevationPanel? elevationPanel;

    // No text: the caps are the map's upper and lower bounds, the wide tick is the ground and the arrow on the left is you.
    private sealed record ElevationPanel(Transform Root, HudLine Bar, HudLine UpperCap, HudLine LowerCap, HudLine Ground,
        HudLine Pointer)
    {
        public ElevationHeights? Shown { get; set; }
    }

    // `heights` are world Y values. The bar draws only when both bounds are known; without them the panel is hidden.
    private void DrawElevationMarkers(ElevationHeights heights)
    {
        var panel = elevationPanel ??= CreateElevationPanel();
        var relative = heights.RelativeTo(altitudeDatum);
        if (!elevationStyle.ShowGround)
            relative = relative with { Ground = null };
        if (panel.Shown == relative)
            return;
        panel.Shown = relative;

        bool bar = relative.HasRange;
        panel.Bar.Enabled = panel.UpperCap.Enabled = panel.LowerCap.Enabled = bar;
        if (!bar)
        {
            panel.Ground.Enabled = panel.Pointer.Enabled = false;
            return;
        }

        float lower = relative.Lower!.Value, upper = relative.Upper!.Value, half = elevationStyle.HalfLength;
        float? groundY = ElevationMarkers.BarPosition(relative.Ground, lower, upper, half);
        panel.Ground.Enabled = groundY.HasValue;
        if (groundY is { } ground)
            panel.Ground.Transform.localPosition = new Vector3(0, ground, 0);

        float? playerY = ElevationMarkers.BarPosition(relative.Player, lower, upper, half);
        panel.Pointer.Enabled = playerY.HasValue;
        if (playerY is { } player)
            panel.Pointer.Transform.localPosition = new Vector3(0, player, 0);
    }

    private ElevationPanel CreateElevationPanel()
    {
        var root = Child(instrumentAnchor, "Elevation markers").transform;
        root.localPosition = ToUnity(ElevationMarkerSettings.PanelAnchor + elevationStyle.OffsetMeters);
        Material? lineColor = null;
        float half = elevationStyle.HalfLength;
        float stroke = elevationStyle.OutlinedStrokeWidth / 2f;

        var bar = MarkerLine("Elevation bar", new(0, half, 0), new(0, -half, 0));
        var upperCap = MarkerLine("Upper bound", new(-ElevationCapHalfWidth, half, 0), new(ElevationCapHalfWidth, half, 0));
        var lowerCap = MarkerLine("Lower bound", new(-ElevationCapHalfWidth, -half, 0), new(ElevationCapHalfWidth, -half, 0));
        var ground = MarkerLine("Ground", new(-ElevationGroundHalfWidth, 0, 0), new(ElevationGroundHalfWidth, 0, 0));
        // A triangle on the left of the bar, toward the altitude tape, pointing right at your height.
        float tipX = -(stroke + ElevationPointerGap);
        var pointer = MarkerLine("You", new(tipX, 0, 0), new(tipX - ElevationPointerLength, ElevationPointerHalfHeight, 0),
            new(tipX - ElevationPointerLength, -ElevationPointerHalfHeight, 0));
        pointer.Loop = true;

        foreach (var line in new[] { bar, upperCap, lowerCap, ground, pointer })
            line.Enabled = false;
        return new ElevationPanel(root, bar, upperCap, lowerCap, ground, pointer);

        HudLine MarkerLine(string name, params Vector3[] points) =>
            Line(root, name, lineColor ??= ColorMaterial(hitbox.shader, ToColor(elevationStyle.LineColor)),
                elevationStyle.LineThicknessMeters, elevationStyle.LineOutlineThicknessMeters, DrawOrder.InstrumentLines, points);
    }
}
