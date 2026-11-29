using Il2CppTMPro;
using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private const float HeadingRadius = 0.84f;
    private const float HeadingHeight = 0.15f;
    private const float MajorHeadingTickHeight = 0.026f;
    private const float HeadingLabelGap = 0.006f;
    private const int HeadingTickInterval = 5;
    private const int HeadingNumberInterval = 15;

    private readonly bool showHeadingTape;
    private readonly HeadingTapeStyle headingStyle;
    private float HeadingDepth => HeadingRadius + headingStyle.OffsetZ;
    private float? headingBearing;
    private HeadingPanel? headingPanel;

    private sealed record HeadingPanel(Transform Root, TextMeshPro Index, HudLine[] Ticks,
        TextMeshPro[] Numbers, float NumberHeight, TextMeshPro[] Directions, float DirectionHeight, float HalfSpan);

    private void DrawHeading(Transform headset, Vector3 forward)
    {
        bool firstDraw = headingPanel is null;
        var panel = headingPanel ??= CreateHeadingPanel();
        panel.Root.SetPositionAndRotation(headset.position + headset.up * headingStyle.OffsetY, headset.rotation);

        float? bearing = FighterHeading.Bearing(forward.x, forward.z, headingBearing);
        if (!firstDraw && bearing == headingBearing)
            return;
        headingBearing = bearing;
        SetTapeText(panel.Index, bearing is not { } value ? "—" :
            showHeadingTape ? FighterHeading.Format(value) : FighterHeading.Direction(value));

        int firstTick = FirstMark(bearing, HeadingTickInterval, panel.HalfSpan);
        for (int i = 0; i < panel.Ticks.Length; i++)
        {
            int mark = firstTick + i * HeadingTickInterval;
            var tick = panel.Ticks[i];
            tick.Enabled = PlaceMark(tick.Transform, bearing, mark, HeadingHeight, panel.HalfSpan);
            if (tick.Enabled)
                tick.SetPosition(1, Vector3.up * (mark % HeadingNumberInterval == 0 ? MajorHeadingTickHeight : 0.014f));
        }

        DrawLabels(panel.Numbers, HeadingNumberInterval, panel.NumberHeight, FighterHeading.Format);
        DrawLabels(panel.Directions, FighterHeading.DirectionInterval, panel.DirectionHeight, FighterHeading.Direction);

        void DrawLabels(TextMeshPro[] labels, int interval, float height, Func<float, string> format)
        {
            int first = FirstMark(bearing, interval, panel.HalfSpan);
            for (int i = 0; i < labels.Length; i++)
            {
                var label = labels[i];
                int mark = first + i * interval;
                bool visible = PlaceMark(label.transform, bearing, mark, height, panel.HalfSpan);
                if (visible)
                    SetTapeText(label, format(FighterHeading.WrapDegrees(mark)));
                if (label.gameObject.activeSelf != visible)
                    label.gameObject.SetActive(visible);
            }
        }
    }

    private static int FirstMark(float? bearing, int interval, float halfSpan) =>
        Mathf.CeilToInt((bearing.GetValueOrDefault() - halfSpan) / interval) * interval;

    private bool PlaceMark(Transform mark, float? bearing, int degrees, float height, float halfSpan)
    {
        if (bearing is not { } value || Mathf.Abs(degrees - value) > halfSpan)
            return false;

        // Project the bearing onto a plane at the configured depth. In automatic mode,
        // a mark's visual angle from the center equals its bearing offset at level gaze.
        float x = FighterHeading.MarkX(degrees - value, halfSpan, headingStyle.WidthMeters / 2f);
        mark.localPosition = new Vector3(x, height, HeadingDepth);
        return true;
    }

    private HeadingPanel CreateHeadingPanel()
    {
        var panel = Child(root.transform, "Heading instruments").transform;
        var ticks = Array.Empty<HudLine>();
        var numbers = Array.Empty<TextMeshPro>();
        var directions = Array.Empty<TextMeshPro>();
        float numberHeight = HeadingHeight + 0.064f;
        float directionHeight = 0f;
        var compassStyle = headingStyle.Compass;
        float halfSpan = FighterHeading.HalfSpan(headingStyle.WidthMeters / 2f, HeadingDepth, headingStyle.AngularSpanDegrees);
        float smallestFont = Mathf.Min(headingStyle.Text.ValueSize, headingStyle.TickSize);
        var index = showHeadingTape
            ? Label("Current heading", headingStyle.Text, headingStyle.Text.ValueSize, smallestFont)
            : Label("Current direction", compassStyle, compassStyle.ValueSize, compassStyle.ValueSize);
        index.transform.localPosition = new Vector3(0f, HeadingHeight - 0.075f, HeadingDepth);
        if (showHeadingTape)
        {
            var lineColor = ColorMaterial(hitbox.shader, ToColor(headingStyle.LineColor));
            var tip = new Vector3(0f, HeadingHeight - 0.012f, HeadingDepth - 0.003f);
            TapeLine("Heading index", tip + new Vector3(-0.012f, -0.018f, 0f), tip,
                tip + new Vector3(0.012f, -0.018f, 0f));

            ticks = new HudLine[MarkCount(HeadingTickInterval)];
            for (int i = 0; i < ticks.Length; i++)
                ticks[i] = TapeLine("Heading tick", Vector3.zero, Vector3.up);
            numbers = new TextMeshPro[MarkCount(HeadingNumberInterval)];
            for (int i = 0; i < numbers.Length; i++)
                numbers[i] = Label("Heading tick value", headingStyle.Text, headingStyle.TickSize, smallestFont);
            var numberExtents = MeasureRow(numbers[0], HeadingNumberInterval, FighterHeading.Format,
                headingStyle.Text.OutlineWidth, smallestFont);
            float tickTop = HeadingHeight + MajorHeadingTickHeight + headingStyle.LineWidth / 2f + headingStyle.LineOutlineWidth;
            numberHeight = Mathf.Max(numberHeight, tickTop + HeadingLabelGap - numberExtents.Bottom);

            if (headingStyle.ShowCompassLabels)
            {
                directions = new TextMeshPro[MarkCount(FighterHeading.DirectionInterval)];
                for (int i = 0; i < directions.Length; i++)
                    directions[i] = Label("Compass direction", compassStyle, compassStyle.ValueSize, compassStyle.ValueSize);
                var compassExtents = MeasureRow(directions[0], FighterHeading.DirectionInterval, FighterHeading.Direction,
                    compassStyle.OutlineWidth, compassStyle.ValueSize);
                directionHeight = numberHeight + numberExtents.Top + HeadingLabelGap - compassExtents.Bottom;
            }

            HudLine TapeLine(string name, params Vector3[] points) =>
                Line(panel, name, lineColor, headingStyle.LineWidth, headingStyle.LineOutlineWidth, DrawOrder.InstrumentLines, points);
        }

        return new HeadingPanel(panel, index, ticks, numbers, numberHeight, directions, directionHeight, halfSpan);

        int MarkCount(int interval) => Mathf.FloorToInt(2f * halfSpan / interval) + 1;

        TextMeshPro Label(string name, HeadingTextStyle style, float fontSize, float outlineFontSize)
        {
            var label = CreateHudLabel(panel, name, new Vector2(14f, 5f), TextAlignmentOptions.Center,
                fontSize, style.OutlineWidth, outlineFontSize);
            label.color = ToColor(style.Color);
            label.enableWordWrapping = false;
            return label;
        }
    }

    private static (float Bottom, float Top) MeasureRow(TextMeshPro label, int interval, Func<float, string> format,
        float outlineWidth, float smallestFont)
    {
        float bottom = float.PositiveInfinity;
        float top = float.NegativeInfinity;
        float scale = label.transform.localScale.y;
        for (int degrees = 0; degrees < 360; degrees += interval)
        {
            label.text = format(degrees);
            label.ForceMeshUpdate();
            var bounds = label.textBounds;
            bottom = Mathf.Min(bottom, bounds.min.y * scale);
            top = Mathf.Max(top, bounds.max.y * scale);
        }
        label.text = string.Empty;
        float backing = HudTextOutline.BackingRadiusMeters(outlineWidth, smallestFont);
        return (bottom - backing, top + backing);
    }
}
