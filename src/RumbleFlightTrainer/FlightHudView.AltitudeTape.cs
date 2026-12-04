using Il2CppTMPro;
using UnityEngine;
using PanelOffset = System.Numerics.Vector3;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private readonly PanelOffset? altitudeOffset;
    private readonly AltitudeTapeStyle altitudeStyle;
    // Chosen when the HUD is built for a scene and kept while the rider moves.
    private readonly AltitudeDatum altitudeDatum = AltitudeDatum.WorldOrigin;
    private AltitudeTapePanel? altitudeTape;

    private sealed record AltitudeTapePanel(Transform Root, HudLine[] Ticks, TextMeshPro[] Labels, AltitudeReadout Readout)
    {
        public float? ShownAltitude { get; set; }
    }

    private sealed record AltitudeReadout(HudLine? Border, TextMeshPro Value, TextMeshPro Unit, Vector2 CompactValueSize,
        Vector2 UnitSize)
    {
        public Vector2 ValueSize { get; set; }
    }

    // Height of the local physics body above the datum, from the same fresh motion sample as speed and climb.
    private float? AltitudeOf(HudMotionSample? motion) =>
        motion is { } sample ? altitudeDatum.Height(sample.BodyWorldPose.Position.Y) : null;

    private void DrawAltitudeTape(PanelOffset offset, float? altitudeMeters)
    {
        var panel = altitudeTape ??= CreateAltitudeTape();
        panel.Root.localPosition = ToUnity(offset);
        if (panel.ShownAltitude == altitudeMeters)
            return;
        panel.ShownAltitude = altitudeMeters;

        DrawAltitudeReadout(panel.Readout, FighterAltitudeTape.FormatIndex(altitudeMeters));
        int labelsUsed = 0;
        for (int slot = 0; slot < panel.Ticks.Length; slot++)
        {
            var line = panel.Ticks[slot];
            var tick = altitudeMeters is { } altitude
                ? FighterAltitudeTape.GetTick(altitude, slot, altitudeStyle.MetresPerTick) : null;
            line.Enabled = tick.HasValue;
            if (tick is not { } mark)
                continue;

            line.Transform.localPosition = new Vector3(0, mark.Y, 0);
            line.SetPosition(0, Vector3.right * (mark.Major ? MajorTickWidth : MinorTickWidth));
            if (!mark.Major || labelsUsed >= panel.Labels.Length)
                continue;

            var label = panel.Labels[labelsUsed++];
            label.transform.localPosition = new Vector3(0.067f + altitudeStyle.OutlinedStrokeWidth / 2f, mark.Y, -0.002f);
            SetTapeText(label, FighterAltitudeTape.FormatTick(mark.AltitudeMeters));
            if (!label.gameObject.activeSelf)
                label.gameObject.SetActive(true);
        }
        for (int i = labelsUsed; i < panel.Labels.Length; i++)
            panel.Labels[i].gameObject.SetActive(false);
    }

    private AltitudeTapePanel CreateAltitudeTape()
    {
        var panel = Child(instrumentAnchor, "Altitude tape").transform;
        Material? lineColor = null;
        var ticks = Array.Empty<HudLine>();
        var labels = Array.Empty<TextMeshPro>();
        float halfHeight = altitudeStyle.HalfLength;
        if (altitudeStyle.ShowScale)
        {
            TapeLine("Upper scale cap", new(0.016f, halfHeight, 0), new(0, halfHeight, 0));
            TapeLine("Lower scale cap", new(0.016f, -halfHeight, 0), new(0, -halfHeight, 0));
            if (altitudeStyle.DrawScaleLine)
                TapeLine("Vertical scale line", new(0, halfHeight, 0), new(0, -halfHeight, 0));

            ticks = new HudLine[FighterAltitudeTape.TickCount];
            for (int i = 0; i < ticks.Length; i++)
            {
                ticks[i] = TapeLine("Altitude tick", Vector3.right * MinorTickWidth, Vector3.zero);
                ticks[i].Enabled = false;
            }
            labels = new TextMeshPro[FighterAltitudeTape.MajorLabelCount];
            for (int i = 0; i < labels.Length; i++)
            {
                labels[i] = AltitudeLabel("Altitude tick value", 3.4f, altitudeStyle.TickFontSize, TextAlignmentOptions.Left);
                labels[i].gameObject.SetActive(false);
            }
        }

        HudLine? border = null;
        if (altitudeStyle.ShowBox)
        {
            border = TapeLine("Altitude readout box");
            border.PositionCount = 4;
            border.Loop = true;
        }
        const string units = "m";
        var value = AltitudeLabel("Current altitude", 4.9f, altitudeStyle.ValueFontSize, TextAlignmentOptions.Right);
        var unit = AltitudeLabel("Altitude unit", 4.9f, altitudeStyle.UnitFontSize, TextAlignmentOptions.Left);
        var readout = new AltitudeReadout(border, value, unit, MeasureCompactAltitudeValue(value), MeasureTapeText(unit, units));
        float boxRight = SizeAltitudeReadout(readout, readout.CompactValueSize);
        if (altitudeStyle.DrawConnector)
            TapeLine("Altitude index connector", Vector3.zero, new(boxRight, 0, 0));
        value.text = FighterAltitudeTape.FormatIndex(null);
        unit.text = units;
        return new AltitudeTapePanel(panel, ticks, labels, readout);

        // Draw every black backing below every colored stroke so connected lines have a single silhouette.
        HudLine TapeLine(string name, params Vector3[] points) =>
            Line(panel, name, lineColor ??= ColorMaterial(hitbox.shader, ToColor(altitudeStyle.LineColor)),
                altitudeStyle.LineThicknessMeters, altitudeStyle.LineOutlineThicknessMeters,
                DrawOrder.InstrumentLines, points);

        TextMeshPro AltitudeLabel(string name, float width, float fontSize, TextAlignmentOptions alignment)
        {
            var label = CreateHudLabel(panel, name, new Vector2(width, 2f), alignment,
                fontSize, altitudeStyle.TextOutlineWidth, altitudeStyle.SmallestFontSize);
            label.color = ToColor(altitudeStyle.TextColor);
            label.enableWordWrapping = false;
            return label;
        }
    }

    private static Vector2 MeasureCompactAltitudeValue(TextMeshPro label)
    {
        // Reserve a stable width through -99.9 m, like the speed readout. Longer readings can expand the box.
        Vector2 digitSize = Vector2.zero;
        foreach (char digit in "0123456789")
            digitSize = Vector2.Max(digitSize, MeasureTapeText(label, digit.ToString()));
        var point = MeasureTapeText(label, ".");
        var minus = MeasureTapeText(label, "-");
        var numberSize = new Vector2(FighterAltitudeTape.CompactReadoutDigits * digitSize.x + point.x + minus.x,
            Mathf.Max(digitSize.y, Mathf.Max(point.y, minus.y)));
        return Vector2.Max(numberSize, MeasureTapeText(label, FighterAltitudeTape.FormatIndex(null)));
    }

    private void DrawAltitudeReadout(AltitudeReadout readout, string text)
    {
        if (readout.Value.text == text)
            return;

        Vector2 size = readout.CompactValueSize;
        if (text.Length > FighterAltitudeTape.CompactReadoutLength)
            size = Vector2.Max(size, MeasureTapeText(readout.Value, text));
        if (size != readout.ValueSize)
            SizeAltitudeReadout(readout, size);
        readout.Value.text = text;
    }

    // Returns the box's right edge, where the connector from the scale line ends.
    private float SizeAltitudeReadout(AltitudeReadout readout, Vector2 valueSize)
    {
        readout.ValueSize = valueSize;
        var box = FighterAltitudeTape.FitReadout(new(valueSize.x, valueSize.y), new(readout.UnitSize.x, readout.UnitSize.y),
            altitudeStyle.OutlinedStrokeWidth);
        if (readout.Border is { } border)
        {
            border.SetPosition(0, new(box.Left, box.HalfHeight, 0));
            border.SetPosition(1, new(box.Right, box.HalfHeight, 0));
            border.SetPosition(2, new(box.Right, -box.HalfHeight, 0));
            border.SetPosition(3, new(box.Left, -box.HalfHeight, 0));
        }
        PlaceReadoutLabel(readout.Value, valueSize, box.ValueX);
        PlaceReadoutLabel(readout.Unit, readout.UnitSize, box.UnitX);
        return box.Right;
    }
}
