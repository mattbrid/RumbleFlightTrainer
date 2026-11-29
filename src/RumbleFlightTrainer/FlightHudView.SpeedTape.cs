using Il2CppTMPro;
using UnityEngine;
using PanelOffset = System.Numerics.Vector3;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private const float MinorTickWidth = 0.011f;
    private const float MajorTickWidth = 0.024f;
    private readonly PanelOffset? speedTapeOffset;
    private readonly SpeedTapeStyle speedTapeStyle;
    private SpeedTapePanel? speedTape;

    private sealed record SpeedTapePanel(Transform Root, HudLine[] Ticks, TextMeshPro[] Labels, SpeedReadout Readout)
    {
        public double? ShownSpeed { get; set; }
    }

    private sealed record SpeedReadout(HudLine? Border, TextMeshPro Value, TextMeshPro Unit, Vector2 CompactValueSize, Vector2 UnitSize)
    {
        public Vector2 ValueSize { get; set; }
    }

    private void DrawSpeedTape(PanelOffset offset, double? speedMps)
    {
        var panel = speedTape ??= CreateSpeedTape();
        panel.Root.localPosition = ToUnity(offset);
        if (panel.ShownSpeed == speedMps)
            return;
        panel.ShownSpeed = speedMps;

        DrawSpeedReadout(panel.Readout, FighterSpeedTape.FormatIndex(speedMps));
        int labelsUsed = 0;
        for (int slot = 0; slot < panel.Ticks.Length; slot++)
        {
            var line = panel.Ticks[slot];
            var tick = speedMps is { } speed ? FighterSpeedTape.GetTick(speed, slot, speedTapeStyle.MetresPerTick) : null;
            line.Enabled = tick.HasValue;
            if (tick is not { } mark)
                continue;

            line.Transform.localPosition = new Vector3(0, mark.Y, 0);
            line.SetPosition(0, Vector3.left * (mark.Major ? MajorTickWidth : MinorTickWidth));
            if (!mark.Major)
                continue;

            var label = panel.Labels[labelsUsed++];
            label.transform.localPosition = new Vector3(-0.067f - speedTapeStyle.OutlinedStrokeWidth / 2f, mark.Y, -0.002f);
            SetTapeText(label, FighterSpeedTape.FormatTick(mark.SpeedMps));
            if (!label.gameObject.activeSelf)
                label.gameObject.SetActive(true);
        }
        for (int i = labelsUsed; i < panel.Labels.Length; i++)
            panel.Labels[i].gameObject.SetActive(false);
    }

    private SpeedTapePanel CreateSpeedTape()
    {
        var panel = Child(instrumentAnchor, "Speed tape").transform;
        Material? lineColor = null;
        var ticks = Array.Empty<HudLine>();
        var labels = Array.Empty<TextMeshPro>();
        if (speedTapeStyle.ShowScale)
        {
            float halfHeight = speedTapeStyle.HalfLength;
            TapeLine("Upper scale cap", new(-0.016f, halfHeight, 0), new(0, halfHeight, 0));
            TapeLine("Lower scale cap", new(-0.016f, -halfHeight, 0), new(0, -halfHeight, 0));
            if (speedTapeStyle.DrawScaleLine)
                TapeLine("Vertical scale line", new(0, halfHeight, 0), new(0, -halfHeight, 0));

            ticks = new HudLine[FighterSpeedTape.TickCount];
            for (int i = 0; i < ticks.Length; i++)
            {
                ticks[i] = TapeLine("Speed tick", Vector3.left * MinorTickWidth, Vector3.zero);
                ticks[i].Enabled = false;
            }
            labels = new TextMeshPro[FighterSpeedTape.MajorLabelCount];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] = SpeedLabel("Speed tick value", 3.4f, speedTapeStyle.TickFontSize, TextAlignmentOptions.Right);
                labels[i].gameObject.SetActive(false);
            }
        }

        HudLine? border = null;
        if (speedTapeStyle.ShowBox)
        {
            border = TapeLine("Speed readout box");
            border.PositionCount = 4;
            border.Loop = true;
        }
        const string units = "m/s";
        var value = SpeedLabel("Current speed", 4.9f, speedTapeStyle.ValueFontSize, TextAlignmentOptions.Right);
        var unit = SpeedLabel("Speed unit", 4.9f, speedTapeStyle.UnitFontSize, TextAlignmentOptions.Left);
        var readout = new SpeedReadout(border, value, unit, MeasureCompactSpeedValue(value), MeasureTapeText(unit, units));
        float boxLeft = SizeSpeedReadout(readout, readout.CompactValueSize);
        if (speedTapeStyle.DrawConnector)
            TapeLine("Speed index connector", Vector3.zero, new(boxLeft, 0, 0));
        value.text = FighterSpeedTape.FormatIndex(null);
        unit.text = units;
        return new SpeedTapePanel(panel, ticks, labels, readout);

        // Draw every black backing below every colored stroke so connected lines have a single silhouette.
        HudLine TapeLine(string name, params Vector3[] points) =>
            Line(panel, name, lineColor ??= ColorMaterial(hitbox.shader, ToColor(speedTapeStyle.LineColor)),
                speedTapeStyle.LineThicknessMeters, speedTapeStyle.LineOutlineThicknessMeters,
                DrawOrder.InstrumentLines, points);

        TextMeshPro SpeedLabel(string name, float width, float fontSize, TextAlignmentOptions alignment)
        {
            var label = CreateHudLabel(panel, name, new Vector2(width, 2f), alignment,
                fontSize, speedTapeStyle.TextOutlineWidth, speedTapeStyle.SmallestFontSize);
            label.color = ToColor(speedTapeStyle.TextColor);
            label.enableWordWrapping = false;
            return label;
        }
    }

    private void DrawSpeedReadout(SpeedReadout readout, string text)
    {
        if (readout.Value.text == text)
            return;

        Vector2 size = readout.CompactValueSize;
        if (text.Length > FighterSpeedTape.CompactReadoutLength)
            size = Vector2.Max(size, MeasureTapeText(readout.Value, text));
        if (size != readout.ValueSize)
            SizeSpeedReadout(readout, size);
        readout.Value.text = text;
    }

    private float SizeSpeedReadout(SpeedReadout readout, Vector2 valueSize)
    {
        readout.ValueSize = valueSize;
        var box = FighterSpeedTape.FitReadout(new(valueSize.x, valueSize.y), new(readout.UnitSize.x, readout.UnitSize.y),
            speedTapeStyle.OutlinedStrokeWidth);
        if (readout.Border is { } border)
        {
            border.SetPosition(0, new(box.Left, box.HalfHeight, 0));
            border.SetPosition(1, new(box.Right, box.HalfHeight, 0));
            border.SetPosition(2, new(box.Right, -box.HalfHeight, 0));
            border.SetPosition(3, new(box.Left, -box.HalfHeight, 0));
        }
        PlaceReadoutLabel(readout.Value, valueSize, box.ValueX);
        PlaceReadoutLabel(readout.Unit, readout.UnitSize, box.UnitX);
        return box.Left;
    }

    private static Color32 ToColor(HudRgb rgb) => new(rgb.R, rgb.G, rgb.B, 255);

    private static Vector2 MeasureCompactSpeedValue(TextMeshPro label)
    {
        // Reserve a stable width through 99.9 m/s. Longer formatted readings can expand the box.
        Vector2 digitSize = Vector2.zero;
        foreach (char digit in "0123456789")
            digitSize = Vector2.Max(digitSize, MeasureTapeText(label, digit.ToString()));
        var point = MeasureTapeText(label, ".");
        var numberSize = new Vector2(FighterSpeedTape.CompactReadoutDigits * digitSize.x + point.x, Mathf.Max(digitSize.y, point.y));
        return Vector2.Max(numberSize, MeasureTapeText(label, FighterSpeedTape.FormatIndex(null)));
    }

    private static Vector2 MeasureTapeText(TextMeshPro label, string value) =>
        label.GetPreferredValues(value) * label.transform.localScale.x;

    private static void PlaceReadoutLabel(TextMeshPro label, Vector2 size, float centreX)
    {
        label.rectTransform.sizeDelta = size / label.transform.localScale.x;
        label.transform.localPosition = new Vector3(centreX, 0, -0.002f);
    }

    private static void SetTapeText(TextMeshPro label, string value)
    {
        if (label.text != value)
            label.text = value;
    }
}
