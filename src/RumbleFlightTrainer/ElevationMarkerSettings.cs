using System.Numerics;
using MelonLoader;

namespace RumbleFlightTrainer;

internal readonly record struct ElevationMarkerStyle(bool Show, bool ShowGround, Vector3 OffsetMeters,
    float BarLengthMeters, HudRgb LineColor, float LineThicknessMeters, float LineOutlineThicknessMeters)
{
    public float HalfLength => BarLengthMeters / 2f;
    public float OutlinedStrokeWidth => LineThicknessMeters + 2f * LineOutlineThicknessMeters;
}

// The elevation markers' settings group on the Altitude tab. Every key starts with "Elevation" (apart from the
// ShowElevationMarkers switch) so the group can share the tab with the altitude tape's own keys.
internal static class ElevationMarkerSettings
{
    // Default panel position on the instrument anchor, just right of the altitude tape (0.42 m) and its tick labels, so the two
    // can be shown together. The "you" arrow reaches about 0.025 m left of the bar.
    public static readonly Vector3 PanelAnchor = new(0.51f, 0.10f, 0f);

    public static ElevationMarkerStyle Read(MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        bool show = Switch("ShowElevationMarkers", false,
            "Show the elevation markers: a bar from the map's lower to upper bound, a tick for the ground under you and an arrow for you.");
        bool showGround = Switch("ElevationShowGround", true, "Mark the ground under your feet.");
        var offset = new Vector3(
            category.ReadOffset("ElevationOffsetX", ElevationMarkers.Offset, "Move the markers right in metres."),
            category.ReadOffset("ElevationOffsetY", ElevationMarkers.Offset, "Move the markers up in metres."),
            category.ReadOffset("ElevationOffsetZ", ElevationMarkers.DepthOffset, "Move the markers farther from the headset in metres."));
        float length = category.ReadStepper("ElevationBarLengthMeters", ElevationMarkers.BarLength,
            "Physical height of the elevation bar in metres.", logger);
        var lineColor = Color("ElevationLineColor", "Color of the bar and markers as #RRGGBB.");
        float lineWidth = Thickness("ElevationLineThicknessMm", FlightInstrumentStyle.LineThickness, "Colored stroke width in mm.");
        float lineOutline = Thickness("ElevationLineOutlineThicknessMm", FlightInstrumentStyle.LineOutline,
            "Black outline on each side of a stroke in mm. Zero hides it.");
        return new ElevationMarkerStyle(show, showGround, offset, length, lineColor, lineWidth, lineOutline);

        bool Switch(string key, bool baked, string description)
        {
            var entry = category.Entry(key, baked, description);
            entry.DefaultValue = baked;
            return entry.Value;
        }

        HudRgb Color(string key, string description)
        {
            var fallback = FlightInstrumentStyle.Color;
            var entry = category.Entry(key, fallback.ToString(), description);
            entry.DefaultValue = fallback.ToString();
            if (HudRgb.TryParse(entry.Value, out var color))
                return color;
            logger.Warning($"[{category.Identifier}] {key} expects #RRGGBB. Using {fallback}.");
            return fallback;
        }

        float Thickness(string key, HudFloatSetting metres, string description) =>
            category.ReadSlider(key, new HudFloatSetting(metres.Default * 1000f, metres.Minimum * 1000f, metres.Maximum * 1000f),
                2, description, logger) / 1000f;
    }
}
