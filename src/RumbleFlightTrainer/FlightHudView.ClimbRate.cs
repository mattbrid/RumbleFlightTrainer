using Il2CppTMPro;
using UnityEngine;
using PanelOffset = System.Numerics.Vector3;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private readonly PanelOffset? climbRateOffset;
    private readonly ClimbRateStyle climbRateStyle;
    private TextMeshPro? climbRateValue;
    private TextMeshPro? climbRateUnit;
    private Vector2 climbRateUnitSize;
    private float? shownClimbRate;

    private void DrawClimbRate(PanelOffset offset, float? metresPerSecond)
    {
        if (climbRateValue is null)
        {
            climbRateValue = CreateClimbRate(offset);
            SetClimbRateText(FighterClimbRate.Format(null));
        }

        if (shownClimbRate != metresPerSecond)
        {
            shownClimbRate = metresPerSecond;
            string text = FighterClimbRate.Format(metresPerSecond);
            if (climbRateValue.text != text)
                SetClimbRateText(text);
        }
    }

    private TextMeshPro CreateClimbRate(PanelOffset offset)
    {
        var panel = Child(instrumentAnchor, "Climb/sink rate").transform;
        panel.localPosition = ToUnity(offset);
        float smallestSize = climbRateStyle.ShowCaption || climbRateStyle.ShowUnits
            ? MathF.Min(climbRateStyle.ValueFontSize, climbRateStyle.UnitFontSize)
            : climbRateStyle.ValueFontSize;
        var value = Label("Vertical speed", climbRateStyle.ValueFontSize);
        if (climbRateStyle.ShowCaption)
        {
            var caption = Label("Climb/sink caption", climbRateStyle.UnitFontSize);
            caption.text = "Climb/Sink";
            float separation = (MeasureTapeText(value, "+8.8").y + MeasureTapeText(caption, caption.text).y) / 2f;
            caption.transform.localPosition = Vector3.up * (separation + 0.003f);
        }
        if (climbRateStyle.ShowUnits)
        {
            climbRateUnit = Label("Climb/sink unit", climbRateStyle.UnitFontSize);
            climbRateUnit.text = "m/s";
            climbRateUnitSize = MeasureTapeText(climbRateUnit, climbRateUnit.text);
        }
        return value;

        TextMeshPro Label(string name, float fontSize)
        {
            var label = CreateHudLabel(panel, name, new Vector2(8f, 2f), TextAlignmentOptions.Center,
                fontSize, climbRateStyle.TextOutlineWidth, smallestSize);
            label.color = ToColor(climbRateStyle.TextColor);
            label.enableWordWrapping = false;
            return label;
        }
    }

    private void SetClimbRateText(string text)
    {
        var value = climbRateValue!;
        value.text = text;
        if (climbRateUnit is { } unit)
        {
            const float gap = 0.006f;
            var valueSize = MeasureTapeText(value, text);
            // Center the complete reading on the anchor and keep the units next to the last digit.
            PlaceReadoutLabel(value, valueSize, -(gap + climbRateUnitSize.x) / 2f);
            PlaceReadoutLabel(unit, climbRateUnitSize, (valueSize.x + gap) / 2f);
        }
    }
}
