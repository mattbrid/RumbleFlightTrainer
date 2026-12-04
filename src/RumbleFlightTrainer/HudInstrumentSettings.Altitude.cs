using MelonLoader;

namespace RumbleFlightTrainer;

// Settings of the Altitude tab, [RumbleFlightTrainer_Instrument_altitude]. HudInstrumentSettings.Read registers the tab's Enabled
// switch, then the switches below, then the shared OffsetX/Y/Z placement, then the tuning values below. The elevation markers'
// group (ElevationMarkerSettings, keys prefixed Elevation/ShowElevationMarkers) is read after these, so it follows the tape.
internal readonly record struct AltitudeSwitches(bool ShowBox, bool ShowScale, bool ShowScaleLine);

internal static class AltitudeSettings
{
    public static AltitudeSwitches ReadSwitches(MelonPreferences_Category category) => new(
        category.Entry("ShowBox", true, "Draw the box around the current altitude and units.").Value,
        category.Entry("ShowScale", true, "Show the scrolling ticks and scale labels.").Value,
        category.Entry("ShowScaleLine", true, "Show the vertical line when the scale is visible.").Value);

    public static AltitudeTapeStyle ReadStyle(MelonPreferences_Category category, AltitudeSwitches switches,
        MelonLogger.Instance logger)
    {
        return new AltitudeTapeStyle(
            LineColor: Color("LineColor", "Color of the tape lines as #RRGGBB."),
            LineThicknessMeters: Thickness("LineThicknessMm", FlightInstrumentStyle.LineThickness, "Colored stroke width in mm."),
            LineOutlineThicknessMeters: Thickness("LineOutlineThicknessMm", FlightInstrumentStyle.LineOutline,
                "Black outline on each side of a stroke in mm. Zero hides it."),
            LengthMeters: category.ReadStepper("LengthMeters", FighterAltitudeTape.Length,
                "Physical height of the scrolling scale in metres.", logger),
            TextColor: Color("TextColor", "Color of altitude, units and tick labels as #RRGGBB."),
            ValueFontSize: Number("ValueFontSize", FlightInstrumentStyle.ValueFont, "Font size of the current altitude.", 1),
            UnitFontSize: Number("UnitFontSize", FlightInstrumentStyle.UnitFont, "Font size of the unit.", 1),
            TickFontSize: Number("TickFontSize", FlightInstrumentStyle.TickFont, "Font size of the numbers beside the scale ticks.", 1),
            TextOutlineWidth: Number("TextOutlineWidth", FlightInstrumentStyle.TextOutline,
                "Black outline for all altitude labels. Zero hides it.", 2),
            ShowBox: switches.ShowBox, ShowScale: switches.ShowScale, ShowScaleLine: switches.ShowScaleLine);

        HudRgb Color(string key, string description)
        {
            var fallback = FlightInstrumentStyle.Color;
            var entry = category.Entry(key, fallback.ToString(), description);
            if (HudRgb.TryParse(entry.Value, out var color))
                return color;
            logger.Warning($"[{category.Identifier}] {key} expects #RRGGBB. Using {fallback}.");
            return fallback;
        }

        float Number(string key, HudFloatSetting setting, string description, int sliderDecimals) =>
            category.ReadSlider(key, setting, sliderDecimals, description, logger);

        float Thickness(string key, HudFloatSetting metres, string description) =>
            category.ReadSlider(key, new HudFloatSetting(metres.Default * 1000f, metres.Minimum * 1000f, metres.Maximum * 1000f),
                2, description, logger) / 1000f;
    }
}
