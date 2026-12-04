using MelonLoader;

namespace RumbleFlightTrainer;

internal readonly record struct HorizonStyle(HudRgb LineColor, float LineWidth, float LineOutlineWidth,
    float DistanceMeters, float ArcDegrees, float CenterGapDegrees)
{
    // Called after the tab's Enabled switch, so the menu lists visibility first, then placement, then line style.
    public static HorizonStyle Read(MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        float distance = category.ReadSlider("DistanceMeters", FighterHorizon.DistanceMeters, 1,
            "Distance of the horizon line from the headset in metres. Its thickness scales with distance so it looks the same.",
            logger);
        float arc = category.ReadSlider("ArcDegrees", FighterHorizon.ArcDegrees, 0,
            "Width of the horizon arc in degrees, centered on where you face.", logger);
        float gap = category.ReadSlider("CenterGapDegrees", FighterHorizon.CenterGapDegrees, 0,
            "Gap in the line straight ahead, in degrees. Zero draws a solid line.", logger);
        var color = ReadColor("LineColor", "Color of the horizon line as #RRGGBB.");
        float line = ReadMillimetres("LineThicknessMm", FlightInstrumentStyle.LineThickness,
            "Colored stroke width in mm, as it would look at 0.84 m.");
        float outline = ReadMillimetres("LineOutlineThicknessMm", FlightInstrumentStyle.LineOutline,
            "Black outline on each side of the line in mm, as it would look at 0.84 m. Zero hides it.");
        return new HorizonStyle(color, line, outline, distance, arc, gap);

        HudRgb ReadColor(string key, string description)
        {
            var fallback = FlightInstrumentStyle.Color;
            var entry = category.Entry(key, fallback.ToString(), description);
            entry.DefaultValue = fallback.ToString();
            if (HudRgb.TryParse(entry.Value, out var parsed))
                return parsed;
            logger.Warning($"[{category.Identifier}] {key} expects #RRGGBB. Using {fallback}.");
            return fallback;
        }

        float ReadMillimetres(string key, HudFloatSetting metres, string description) =>
            category.ReadSlider(key, new HudFloatSetting(metres.Default * 1000f, metres.Minimum * 1000f,
                metres.Maximum * 1000f), 2, description, logger) / 1000f;
    }
}
