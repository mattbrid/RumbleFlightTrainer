using Il2CppTMPro;
using UnityEngine;
using PanelOffset = System.Numerics.Vector3;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private readonly PanelOffset? xzLocationOffset;
    private readonly XzLocationStyle xzLocationStyle;
    private TextMeshPro? xzLocationLabel;
    private (float? X, float? Z) shownXzLocation;

    private void DrawXzLocation(PanelOffset offset, (float? X, float? Z) location)
    {
        if (xzLocationLabel is null)
        {
            xzLocationLabel = CreateHudLabel(instrumentAnchor, "X/Z location", new Vector2(12f, 6f),
                TextAlignmentOptions.Center, xzLocationStyle.ValueFontSize, xzLocationStyle.TextOutlineWidth);
            xzLocationLabel.transform.localPosition = ToUnity(offset);
            xzLocationLabel.color = ToColor(xzLocationStyle.TextColor);
            xzLocationLabel.enableWordWrapping = false;
        }
        else if (shownXzLocation == location)
            return;

        shownXzLocation = location;
        string text = $"X {HudSignedDecimal.Format(location.X)} m\nZ {HudSignedDecimal.Format(location.Z)} m";
        if (xzLocationLabel.text != text)
            xzLocationLabel.text = text;
    }
}
