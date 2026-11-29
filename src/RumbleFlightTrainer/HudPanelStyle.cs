using MelonLoader;

namespace RumbleFlightTrainer;

internal readonly record struct HudPanelStyle(float LineWidthScale, float LineOutlineThicknessMeters,
    float TextFontSize, float TextOutlineWidth)
{
    // Both panels use a 1.6 mm structure stroke at their original widths.
    private const float ReferenceStrokeMm = 1.6f;
    private static readonly HudFloatSetting LineThickness = new(2.4f, 0.8f, 3.2f);
    private static readonly HudFloatSetting LineOutline = new(1f, 0f, 4f);
    private static readonly HudFloatSetting FontSize = new(8f, 4f, 12f);
    private static readonly HudFloatSetting TextOutline = new(1f, 0f, HudTextOutline.MaximumRequestedWidth);
    private static readonly HudFloatSetting HitWarningOutline = new(1.6f, 0f, 4f);

    public float HitWarningOutlineThicknessMeters { get; init; } = 0f;

    public static HudPanelStyle Read(MelonPreferences_Category category, MelonLogger.Instance logger, bool ironBoots)
    {
        var style = new HudPanelStyle(
            category.ReadSlider("LineThicknessMm", LineThickness, 2,
                "Colored structure stroke in mm. Other strokes adjust proportionally.", logger,
                "LineWidthScale", ReferenceStrokeMm) / ReferenceStrokeMm,
            category.ReadSlider("LineOutlineThicknessMm", LineOutline, 2,
                "Black border on each side of a stroke in mm. Zero hides it.", logger,
                "LineOutlineThicknessMeters", 1000f) / 1000f,
            category.ReadSlider("TextFontSize", FontSize, 1,
                ironBoots ? "Font size of the angle and last contact labels." : "Font size of the contact and break status text.", logger),
            category.ReadSlider("TextOutlineWidth", TextOutline, 2,
                "Black text outline. Zero hides it.", logger));
        return ironBoots ? style : style with
        {
            HitWarningOutlineThicknessMeters = category.ReadSlider("HitWarningOutlineThicknessMm", HitWarningOutline, 2,
                "Warning border on each side of a predicted-hit stroke in mm. Zero hides it.", logger,
                "HitWarningOutlineThicknessMeters", 1000f) / 1000f
        };
    }
}
