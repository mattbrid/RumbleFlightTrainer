using System.Numerics;
using MelonLoader;

namespace RumbleFlightTrainer;

// The Pitch Ladder and Bank Angle tabs. Until 2026-12-03 both lived on one Pitch & Bank tab, section
// [RumbleFlightTrainer_Instrument_pitchBank], with keys prefixed PitchLadder... and BankAngle...; a saved value there seeds the new
// key once (a value already saved in the new section wins) and the old keys are then deleted, so the old section empties.
// Orientation: Travel centers the ladder on your direction of travel (the face's travel frame), View on your head's yaw.
// VisibleRungs: how many of the slots nearest the face pitch to show (0 = the full ladder). Rungs are always 10 degrees apart.
internal readonly record struct PitchLadderStyle(bool Enabled, float DistanceMeters, float WidthDegrees,
    float MarkerSizeDegrees, bool ShowLabels, HudRgb LineColor, float LineWidth, float LineOutlineWidth, float LabelFontSize,
    float TextOutlineWidth, SlipBallFaceOrientation Orientation = SlipBallFaceOrientation.Travel, int VisibleRungs = 3);

internal readonly record struct BankAngleStyle(bool Enabled, Vector3 OffsetMeters, float RadiusMeters, HudRgb LineColor,
    float LineWidth, float LineOutlineWidth);

internal static class PitchBankSettings
{
    public const string LegacySection = "RumbleFlightTrainer_Instrument_pitchBank";

    // Values saved on the old shared tab, read once. Each read deletes the old key.
    private sealed class Legacy
    {
        private readonly MelonPreferences_Category? category;
        public bool Changed { get; private set; }

        public Legacy(MelonPreferences_Category? category) => this.category = category;

        public T Take<T>(string oldKey, T fallback)
        {
            if (category is null)
                return fallback;
            var entry = category.GetEntry<T>(oldKey) ?? category.CreateEntry(oldKey, fallback, is_hidden: true, dont_save_default: true);
            T value = entry.Value;
            Changed |= category.DeleteEntry(oldKey);
            return value;
        }

        public void Drop(string oldKey) => Take(oldKey, 0f);

        public void Save()
        {
            if (Changed)
                category!.SaveToFile(printmsg: false);
        }
    }

    public static PitchLadderStyle ReadLadder(MelonPreferences_Category category, MelonPreferences_Category? legacyCategory,
        MelonLogger.Instance logger)
    {
        var legacy = new Legacy(legacyCategory);
        bool enabled = Switch(category, "Enabled", legacy.Take("PitchLadderEnabled", false),
            "Show the pitch ladder while you touch a structure: the rungs nearest the pitch of the face you stand on and a marker at its pitch and bank, in your direction of travel.", defaultValue: false);
        var orientationMenu = TrainerSettingsMenu.CreateDropdown(new[] { ("Travel", "Travel"), ("View", "View") }, logger);
        string oldOrientation = legacy.Take("PitchLadderOrientation", nameof(SlipBallFaceOrientation.Travel));
        var orientationEntry = category.GetEntry<string>("Orientation") ?? category.CreateEntry("Orientation", oldOrientation,
            display_name: "Orientation",
            description: "Travel centers the ladder on your direction of travel along the face; View centers it on where you face.",
            validator: orientationMenu?.Validator);
        orientationEntry.DefaultValue = nameof(SlipBallFaceOrientation.Travel);
        var orientation = Enum.TryParse<SlipBallFaceOrientation>(orientationEntry.Value, true, out var parsed)
            ? parsed : SlipBallFaceOrientation.Travel;
        int visible = (int)MathF.Round(category.ReadSlider("VisibleRungs", PitchLadderGeometry.VisibleRungs, 0,
            "How many rungs to show: those nearest the face's pitch, counting the horizon as one. Zero shows the full ladder.", logger,
            initialValue: legacy.Take("PitchLadderVisibleRungs", PitchLadderGeometry.VisibleRungs.Default)));
        float distance = category.ReadSlider("DistanceMeters", FighterHorizon.DistanceMeters, 1,
            "Distance of the ladder from the headset in metres. Its strokes scale with distance so they look the same.", logger,
            initialValue: legacy.Take("PitchLadderDistanceMeters", FighterHorizon.DistanceMeters.Default));
        // The spacing setting was removed: rungs are always 10 degrees apart.
        legacy.Drop("PitchLadderRungSpacingDegrees");
        float width = category.ReadSlider("RungWidthDegrees", PitchLadderGeometry.WidthDegrees, 0,
            "Width of each rung in degrees. In View mode the marker stays within this width.", logger,
            initialValue: legacy.Take("PitchLadderRungWidthDegrees", PitchLadderGeometry.WidthDegrees.Default));
        float marker = category.ReadSlider("MarkerSizeDegrees", PitchLadderGeometry.MarkerSizeDegrees, 1,
            "Half width of the face marker's wings in degrees.", logger,
            initialValue: legacy.Take("PitchLadderMarkerSizeDegrees", PitchLadderGeometry.MarkerSizeDegrees.Default));
        bool labels = Switch(category, "ShowLabels", legacy.Take("PitchLadderShowLabels", true),
            "Show the rung angles beside the rungs.");
        var color = Color(category, "LineColor", legacy.Take("PitchLadderLineColor", FlightInstrumentStyle.Color.ToString()),
            "Color of the ladder rungs and labels as #RRGGBB.", logger);
        float line = Millimetres(category, "LineThicknessMm", FlightInstrumentStyle.LineThickness,
            "Rung stroke width in mm, as it would look at 0.84 m.", logger, legacy.Take("PitchLadderLineThicknessMm", float.NaN));
        float outline = Millimetres(category, "LineOutlineThicknessMm", FlightInstrumentStyle.LineOutline,
            "Black outline on each side of the rungs in mm, as it would look at 0.84 m. Zero hides it.", logger,
            legacy.Take("PitchLadderLineOutlineThicknessMm", float.NaN));
        float font = category.ReadSlider("LabelFontSize", FlightInstrumentStyle.TickFont, 1,
            "Font size of the rung labels, as it would look at 0.84 m.", logger,
            initialValue: legacy.Take("PitchLadderLabelFontSize", FlightInstrumentStyle.TickFont.Default));
        float textOutline = category.ReadSlider("TextOutlineWidth", FlightInstrumentStyle.TextOutline, 2,
            "Black outline of the rung labels. Zero hides it.", logger,
            initialValue: legacy.Take("PitchLadderTextOutlineWidth", FlightInstrumentStyle.TextOutline.Default));
        legacy.Save();
        return new PitchLadderStyle(enabled, distance, width, marker, labels, color, line, outline, font, textOutline, orientation, visible);
    }

    public static BankAngleStyle ReadBank(MelonPreferences_Category category, MelonPreferences_Category? legacyCategory,
        MelonLogger.Instance logger)
    {
        var legacy = new Legacy(legacyCategory);
        bool enabled = Switch(category, "Enabled", legacy.Take("BankAngleEnabled", false),
            "Show the bank scale below the HUD center while you touch a structure: an arc with a pointer at the bank of the face you stand on. Right side low points right.", defaultValue: false);
        var offset = new Vector3(
            Offset(category, "OffsetX", legacy.Take("BankAngleOffsetX", 0f),
                "Move the bank scale right by this many metres. Use a negative value to move left."),
            Offset(category, "OffsetY", legacy.Take("BankAngleOffsetY", 0f),
                "Move the bank scale up by this many metres. Use a negative value to move down."),
            Offset(category, "OffsetZ", legacy.Take("BankAngleOffsetZ", 0f),
                "Move the bank scale farther away by this many metres. Use a negative value to move closer."));
        float radius = category.ReadSlider("RadiusMeters", BankScaleGeometry.RadiusMeters, 2, "Radius of the bank arc in metres.", logger,
            initialValue: legacy.Take("BankAngleRadiusMeters", BankScaleGeometry.RadiusMeters.Default));
        var color = Color(category, "LineColor", legacy.Take("BankAngleLineColor", FlightInstrumentStyle.Color.ToString()),
            "Color of the bank arc, ticks and pointer as #RRGGBB.", logger);
        float line = Millimetres(category, "LineThicknessMm", FlightInstrumentStyle.LineThickness, "Stroke width in mm.", logger,
            legacy.Take("BankAngleLineThicknessMm", float.NaN));
        float outline = Millimetres(category, "LineOutlineThicknessMm", FlightInstrumentStyle.LineOutline,
            "Black outline on each side of a stroke in mm. Zero hides it.", logger, legacy.Take("BankAngleLineOutlineThicknessMm", float.NaN));
        legacy.Save();
        return new BankAngleStyle(enabled, offset, radius, color, line, outline);
    }

    // `initial` is used only when the key is not saved yet (MelonPreferences then keeps the saved value).
    private static bool Switch(MelonPreferences_Category category, string key, bool initial, string description, bool defaultValue = true)
    {
        var entry = category.Entry(key, initial, description);
        entry.DefaultValue = defaultValue;
        return entry.Value;
    }

    private static float Offset(MelonPreferences_Category category, string key, float initial, string description)
    {
        var entry = category.Entry(key, float.IsFinite(initial) ? initial : 0f, description);
        entry.DefaultValue = 0f;
        return float.IsFinite(entry.Value) ? entry.Value : 0f;
    }

    private static HudRgb Color(MelonPreferences_Category category, string key, string initial, string description,
        MelonLogger.Instance logger)
    {
        var fallback = FlightInstrumentStyle.Color;
        var entry = category.Entry(key, initial, description);
        entry.DefaultValue = fallback.ToString();
        if (HudRgb.TryParse(entry.Value, out var parsed))
            return parsed;
        logger.Warning($"[{category.Identifier}] {key} expects #RRGGBB. Using {fallback}.");
        return fallback;
    }

    private static float Millimetres(MelonPreferences_Category category, string key, HudFloatSetting metres, string description,
        MelonLogger.Instance logger, float initialMm) =>
        category.ReadSlider(key, new HudFloatSetting(metres.Default * 1000f, metres.Minimum * 1000f, metres.Maximum * 1000f), 2,
            description, logger, initialValue: float.IsFinite(initialMm) ? initialMm : null) / 1000f;
}
