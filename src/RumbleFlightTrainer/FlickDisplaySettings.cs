using MelonLoader;

namespace RumbleFlightTrainer;

// The Flick tab. The indicators always draw at their world positions (the Physics HUD placement was removed on 2026-12-03: the axes
// were too small to read there).
internal readonly record struct FlickDisplayStyle(bool ShowHandReferenceAxis, bool ShowControllerTargetAxes,
    bool ShowStructureOrientationAxes, bool ShowTargetConnectors, bool ShowHudReadout,
    float LineWidthScale, float LineOutlineThicknessMeters)
{
    // The controller target axes (and their roll ticks) are outlined in the inverse of their structure's color (FlickOutlineColor), so
    // they read apart from the axes painted on the structure, which keep the black outline.
    public float TargetOutlineThicknessMeters { get; init; } = TargetOutline.Default / 1000f;

    private static readonly HudFloatSetting TargetOutline = new(1.5f, 0f, 4f);
    private const float ReferenceAxisWidthMm = 7f;
    private static readonly HudFloatSetting LineThickness = new(10.5f, 3.5f, 21f);
    private static readonly HudFloatSetting LineOutline = new(1f, 0f, 4f);

    public static FlickDisplayStyle Read(MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        // Settings removed from this tab (with their saved types). Their saved values are dropped on load.
        category.Entry("InPhysicsHud", false, "Removed.", is_hidden: true);
        category.Entry("TargetAxesOutlineColor", string.Empty, "Removed.", is_hidden: true);
        bool removed = category.DeleteEntry("InPhysicsHud") | category.DeleteEntry("TargetAxesOutlineColor");
        var style = new FlickDisplayStyle(
            category.Entry("ShowHandReferenceAxis", false,
                "Show the player-colored hand reference at Flick's geometric destination.").Value,
            category.Entry("ShowControllerTargetAxes", true,
                "Show each structure's palette-colored Flick target with its position and orientation adjusted by the controller's accumulated error.").Value,
            category.Entry("ShowStructureOrientationAxes", true,
                "Show each Flicked structure's current orientation at its center of mass.").Value,
            category.Entry("ShowTargetConnectors", false,
                "Show a dimmed structure-color line from each geometric target to its integral-shifted position.").Value,
            category.Entry("ShowHudReadout", false,
                "Show cycle, target-axis drift and integral position shift for the most recently Flicked structure at the bottom of your view.").Value,
            category.ReadSlider("LineThicknessMm", LineThickness, 1,
                "Target axis stroke width in mm. The hand, body, roll tick and shift connector widths scale with it.", logger) /
                ReferenceAxisWidthMm,
            category.ReadSlider("LineOutlineThicknessMm", LineOutline, 1,
                "Black border on each side of Flick display lines in mm. Zero hides it.", logger) / 1000f)
        {
            TargetOutlineThicknessMeters = category.ReadSlider("TargetAxesOutlineThicknessMm", TargetOutline, 1,
                "Border on each side of the controller target axes and their roll ticks in mm, in the inverse of the structure's color. Zero hides it.",
                logger) / 1000f,
        };
        if (removed)
            category.SaveToFile(printmsg: false);
        return style;
    }
}
