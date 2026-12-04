using System.Numerics;
using MelonLoader;

namespace RumbleFlightTrainer;

internal readonly record struct ClimbRateStyle(HudRgb TextColor, float ValueFontSize, float UnitFontSize, float TextOutlineWidth,
    bool ShowCaption, bool ShowUnits);

internal readonly record struct XzLocationStyle(HudRgb TextColor, float ValueFontSize, float TextOutlineWidth);

internal readonly record struct FlightPathStyle(bool ShowPredictedPath, float PredictedPathSeconds,
    float PathWidth, float PathOutlineWidth, bool ShowPlayerProjections, bool ShowStructureProjections, float ProjectionIntervalSeconds,
    float ProjectionLineScale, float ProjectionOutlineScale, float ProjectionOpacity, int PredictionIntervalTicks = 1)
{
    // Either kind of projection switches the periodic copies on.
    public bool ShowProjections => ShowPlayerProjections || ShowStructureProjections;
}

// Held-structure paths from the Flight Path tab. Colors come from each structure's physics HUD color. HoldSeconds is the
// tracking window for held and flicked structures, which the held velocity circles share.
internal readonly record struct HeldStructureStyle(bool ShowPredictedPath, float PredictedPathSeconds,
    float PathWidth, float PathOutlineWidth, float HoldSeconds, bool InPhysicsHud);

// The Velocity tab: your velocity reticle and the circles on held structures' velocity. They always draw in the world, never
// in the physics HUD, and no Flight Path setting changes them.
internal readonly record struct VelocityReticleStyle(HudRgb LineColor, float LineWidth, float LineOutlineWidth, float SizeMeters,
    float DistanceMeters, bool ShowReticle, float HeldLineWidth, float HeldLineOutlineWidth, float HeldSizeMeters,
    float HeldDistanceMeters, bool HeldShowReticle);

internal readonly record struct HeadingTextStyle(HudRgb Color, float ValueSize, float OutlineWidth);
internal readonly record struct HeadingTapeStyle(HeadingTextStyle Text, float TickSize, HudRgb LineColor,
    float LineWidth, float LineOutlineWidth, bool ShowCompassLabels, HeadingTextStyle Compass,
    float OffsetY, float OffsetZ, float WidthMeters, float AngularSpanDegrees);

internal sealed class HudInstrumentSettings
{
    private readonly Dictionary<HudInstrumentDefinition, HudInstrumentOptions> options;

    private HudInstrumentSettings(Dictionary<HudInstrumentDefinition, HudInstrumentOptions> options,
        HudInstrumentInputs requiredInputs, SpeedTapeStyle speedTape, ClimbRateStyle climbRate, XzLocationStyle xzLocation,
        HeadingTapeStyle heading, FlightPathStyle flightPath, HeldStructureStyle held, VelocityReticleStyle velocity,
        AltitudeTapeStyle altitude, HorizonStyle horizon, ElevationMarkerStyle elevation, PitchLadderStyle pitchLadder,
        BankAngleStyle bankAngle)
    {
        PitchLadder = pitchLadder;
        BankAngle = bankAngle;
        this.options = options;
        RequiredInputs = requiredInputs;
        SpeedTape = speedTape;
        ClimbRate = climbRate;
        XzLocation = xzLocation;
        Heading = heading;
        FlightPath = flightPath;
        Held = held;
        Velocity = velocity;
        Altitude = altitude;
        Horizon = horizon;
        Elevation = elevation;
    }

    public HudInstrumentInputs RequiredInputs { get; }
    public SpeedTapeStyle SpeedTape { get; }
    public ClimbRateStyle ClimbRate { get; }
    public XzLocationStyle XzLocation { get; }
    public HeadingTapeStyle Heading { get; }
    public FlightPathStyle FlightPath { get; }
    public HeldStructureStyle Held { get; }
    public VelocityReticleStyle Velocity { get; }
    public HorizonStyle Horizon { get; }
    public AltitudeTapeStyle Altitude { get; }
    public ElevationMarkerStyle Elevation { get; }
    public PitchLadderStyle PitchLadder { get; }
    public BankAngleStyle BankAngle { get; }

    public HudInstrumentOptions Get(HudInstrumentDefinition definition) => options[definition];

    public static HudInstrumentSettings Read(TrainerPreferences preferences, MelonLogger.Instance logger, Vector3? legacyMainOffset)
    {
        var values = new Dictionary<HudInstrumentDefinition, HudInstrumentOptions>();
        var inputs = HudInstrumentInputs.None;
        var speedTape = SpeedTapeStyle.Default;
        ClimbRateStyle climbRate = default;
        XzLocationStyle xzLocation = default;
        HeadingTapeStyle heading = default;
        FlightPathStyle flightPath = default;
        HeldStructureStyle held = default;
        HorizonStyle horizon = default;
        AltitudeTapeStyle altitude = default;
        ElevationMarkerStyle elevation = default;
        PitchLadderStyle pitchLadder = default;
        BankAngleStyle bankAngle = default;

        // The Flight Path tab used to hold the velocity reticles too, with one Enabled switch and a ShowHeldStructures switch over
        // both features. The reticle settings now live on the Velocity tab, and the two features no longer share a switch. Saved
        // values of the moved settings carry over, and a user who had either old switch off keeps the matching features off.
        var oldPath = preferences.Instruments[HudInstrumentCatalog.FlightPath];
        var movedKeys = new List<string>();
        T Old<T>(string key, T fallback)
        {
            movedKeys.Add(key);
            return oldPath.Entry(key, fallback, "Moved to the Velocity tab.", is_hidden: true).Value;
        }
        bool oldEnabled = Old("Enabled", true);
        bool oldHeldShow = Old("ShowHeldStructures", true);
        string oldLineColor = Old("LineColor", FlightInstrumentStyle.Color.ToString());
        float oldLineMm = Old("LineThicknessMm", FlightInstrumentStyle.LineThickness.Default * 1000f);
        float oldOutlineMm = Old("LineOutlineThicknessMm", FlightInstrumentStyle.LineOutline.Default * 1000f);
        float oldSize = Old("SizeMeters", FighterFlightPath.SizeMeters.Default);
        float oldDistance = Old("DistanceMeters", FighterFlightPath.DistanceMeters.Default);
        bool oldReticle = Old("ShowReticle", false);
        float oldHeldLineMm = Old("HeldLineThicknessMm", FlightInstrumentStyle.LineThickness.Default * 1000f);
        float oldHeldOutlineMm = Old("HeldLineOutlineThicknessMm", FlightInstrumentStyle.LineOutline.Default * 1000f);
        float oldHeldSize = Old("HeldSizeMeters", FighterFlightPath.HeldSizeMeters.Default);
        float oldHeldDistance = Old("HeldDistanceMeters", FighterFlightPath.DistanceMeters.Default);
        bool oldHeldReticle = Old("HeldShowReticle", false);
        // ShowProjections was one switch for the copies of you and of the structures. It now seeds both new switches once.
        movedKeys.Add("ShowProjections");
        bool oldProjections = oldPath.Entry("ShowProjections", false,
            "Replaced by ShowPlayerProjections and ShowStructureProjections.", is_hidden: true).Value;
        bool migrated = false;
        bool showReticle = false, showPredictedPath = false, showPlayerProjections = false, showStructureProjections = false;
        bool heldShowReticle = false, heldShowPredictedPath = false;
        float predictedSeconds = 0f, pathWidth = 0f, pathOutline = 0f, projectionInterval = 0f, projectionLineScale = 0f,
            projectionOutlineScale = 0f, projectionOpacity = 0f, predictionTicks = 1f;
        float heldPredictedSeconds = 0f, heldPathWidth = 0f, heldPathOutline = 0f, heldSeconds = 0f;
        bool inPhysicsHud = false;
        HudRgb reticleColor = default;
        float reticleWidth = 0f, reticleOutline = 0f, reticleSize = 0f, reticleDistance = 0f;
        float heldWidth = 0f, heldOutline = 0f, heldSize = 0f, heldDistance = 0f;
        foreach (var definition in HudInstrumentCatalog.Definitions)
        {
            var category = preferences.Instruments[definition];
            // The Pitch Ladder and Bank Angle tabs are read in PitchBankSettings.cs.
            if (definition == HudInstrumentCatalog.PitchLadder)
            {
                pitchLadder = PitchBankSettings.ReadLadder(category, preferences.LegacyPitchBank, logger);
                values.Add(definition, new HudInstrumentOptions(pitchLadder.Enabled, Vector3.Zero));
                continue;
            }
            if (definition == HudInstrumentCatalog.BankAngle)
            {
                bankAngle = PitchBankSettings.ReadBank(category, preferences.LegacyPitchBank, logger);
                values.Add(definition, new HudInstrumentOptions(bankAngle.Enabled, bankAngle.OffsetMeters));
                continue;
            }
            bool removedLegacyColor = false;
            bool isSpeed = definition == HudInstrumentCatalog.Speed;
            bool isXzLocation = definition == HudInstrumentCatalog.XzLocation;
            bool isHeading = definition == HudInstrumentCatalog.Heading;
            bool isFlightPath = definition == HudInstrumentCatalog.FlightPath;
            bool isVelocity = definition == HudInstrumentCatalog.Velocity;
            bool isAltitude = definition == HudInstrumentCatalog.Altitude;
            // Flight Path and Velocity have no switch of their own: each feature on them has its own. Altitude's Enabled switch
            // belongs to the tape; the elevation markers on that tab read their own switch below.
            bool hasSwitch = !isFlightPath && !isVelocity;
            bool enabled = !hasSwitch || ReadSwitch(category, "Enabled", false, false, "Show this instrument when the flight HUD is on.");
            bool isClimbRate = definition == HudInstrumentCatalog.ClimbRate;
            bool showCaption = isClimbRate && category.Entry("ShowCaption", true,
                "Show the Climb/Sink caption above the value.").Value;
            bool showUnits = isClimbRate && category.Entry("ShowUnits", true,
                "Show m/s beside the value.").Value;
            if (isSpeed)
            {
                speedTape = speedTape with
                {
                    ShowBox = category.Entry("ShowBox", SpeedTapeStyle.DefaultShowBox,
                        description: "Draw the box around the current speed and units.").Value,
                    ShowScale = category.Entry("ShowScale", SpeedTapeStyle.DefaultShowScale,
                        description: "Show the scrolling ticks and scale labels.").Value,
                    ShowScaleLine = category.Entry("ShowScaleLine", SpeedTapeStyle.DefaultShowScaleLine,
                        description: "Show the vertical line when the scale is visible.").Value
                };
            }

            // The Altitude tab's own settings live in HudInstrumentSettings.Altitude.cs.
            var altitudeSwitches = isAltitude ? AltitudeSettings.ReadSwitches(category) : default;

            Vector3 offset = definition.PanelAnchor.HasValue ? ReadPlacement(category, definition, legacyMainOffset) : Vector3.Zero;
            if (hasSwitch)
                values.Add(definition, new HudInstrumentOptions(enabled, offset));
            if (isSpeed)
            {
                speedTape = speedTape with
                {
                    LineColor = ReadColor("LineColor", "Color of the tape lines as #RRGGBB."),
                    LineThicknessMeters = ReadThickness("LineThickness", FlightInstrumentStyle.LineThickness,
                        "Colored stroke width in mm."),
                    LineOutlineThicknessMeters = ReadThickness("LineOutlineThickness", FlightInstrumentStyle.LineOutline,
                        "Black outline on each side of a stroke in mm. Zero hides it."),
                    LengthMeters = category.ReadStepper("LengthMeters", FighterSpeedTape.Length,
                        "Physical height of the scrolling scale in metres.", logger),
                    TextColor = ReadColor("TextColor", "Color of speed, units and tick labels as #RRGGBB."),
                    ValueFontSize = ReadNumber("ValueFontSize", FlightInstrumentStyle.ValueFont, "Font size of the current speed.", 1),
                    UnitFontSize = ReadNumber("UnitFontSize", FlightInstrumentStyle.UnitFont, "Font size of m/s.", 1),
                    TickFontSize = ReadNumber("TickFontSize", FlightInstrumentStyle.TickFont, "Font size of the numbers beside the scale ticks.", 1),
                    TextOutlineWidth = ReadNumber("TextOutlineWidth", FlightInstrumentStyle.TextOutline,
                        "Black outline for all speed labels. Zero hides it.", 2)
                };
            }
            if (isAltitude)
                altitude = AltitudeSettings.ReadStyle(category, altitudeSwitches, logger);
            if (isClimbRate)
            {
                climbRate = new ClimbRateStyle(
                    ReadColor("TextColor", "Color of the climb/sink readout as #RRGGBB."),
                    ReadNumber("ValueFontSize", FlightInstrumentStyle.ValueFont, "Font size of the vertical speed.", 1),
                    ReadNumber("UnitFontSize", FlightInstrumentStyle.UnitFont, "Font size of the caption and units.", 1),
                    ReadNumber("TextOutlineWidth", FlightInstrumentStyle.TextOutline, "Black text outline. Zero hides it.", 2),
                    showCaption, showUnits);
            }
            if (isXzLocation)
            {
                xzLocation = new XzLocationStyle(
                    ReadColor("TextColor", "Color of the X/Z coordinates as #RRGGBB."),
                    ReadNumber("ValueFontSize", FlightInstrumentStyle.ValueFont, "Font size of the X/Z coordinates.", 1),
                    ReadNumber("TextOutlineWidth", FlightInstrumentStyle.TextOutline, "Black text outline. Zero hides it.", 2));
            }
            if (isHeading)
            {
                var legacy = preferences.Category("RumbleFlightTrainer_Instrument_compassLabels", "Compass labels", isHidden: true);
                bool showCompass = ReadSwitch(category, "ShowCompassLabels", Legacy("Enabled", false), false,
                    "Show compass directions with the tape or the nearest direction when the tape is off.");
                float offsetY = category.ReadOffset("OffsetY", FighterHeading.VerticalOffset, "Move up or down in metres.");
                float offsetZ = category.ReadOffset("OffsetZ", FighterHeading.DepthOffset,
                    "Move farther from or closer to the headset in metres.");
                float width = category.ReadStepper("WidthMeters", FighterHeading.WidthMeters,
                    "Physical width of the scrolling scale in metres.", logger);
                var oldWidth = category.Entry("WidthDegrees", 60f, "Previous angular width.", is_hidden: true).Value;
                float span = category.ReadSlider("AngularSpanDegrees", FighterHeading.AngularSpanDegrees, 0,
                    "Total bearing span in degrees. Zero derives it from width and depth.", logger,
                    initialValue: oldWidth == 60f ? 0f : oldWidth);
                var lineColor = ReadColor("LineColor", "Color of heading ticks and index as #RRGGBB.");
                float lineWidth = ReadThickness("LineThickness", FlightInstrumentStyle.LineThickness, "Colored stroke width in mm.");
                float lineOutline = ReadThickness("LineOutlineThickness", FlightInstrumentStyle.LineOutline,
                    "Black outline on each side of a stroke in mm. Zero hides it.");
                heading = new HeadingTapeStyle(new HeadingTextStyle(
                    ReadColor("TextColor", "Color of the degree labels as #RRGGBB."),
                    ReadNumber("ValueFontSize", FlightInstrumentStyle.ValueFont, "Font size of the current heading.", 1),
                    ReadNumber("TextOutlineWidth", FlightInstrumentStyle.TextOutline, "Black degree label outline. Zero hides it.", 2)),
                    ReadNumber("TickFontSize", FlightInstrumentStyle.TickFont, "Font size of the degree scale labels.", 1),
                    lineColor, lineWidth, lineOutline, showCompass, new HeadingTextStyle(
                        ReadColor("CompassTextColor", "Color of the compass directions as #RRGGBB.",
                            Legacy("TextColor", FlightInstrumentStyle.Color.ToString())),
                        category.ReadSlider("CompassFontSize", FlightInstrumentStyle.TickFont, 1,
                            "Font size of the compass directions.", logger, initialValue: Legacy("ValueFontSize", FlightInstrumentStyle.TickFont.Default)),
                        category.ReadSlider("CompassTextOutlineWidth", FlightInstrumentStyle.TextOutline, 2,
                            "Black compass text outline. Zero hides it.", logger,
                            initialValue: Legacy("TextOutlineWidth", FlightInstrumentStyle.TextOutline.Default))),
                    offsetY, offsetZ, width, span);

                T Legacy<T>(string key, T fallback) => legacy.Entry(key, fallback, "", is_hidden: true).Value;
            }
            if (definition == HudInstrumentCatalog.Horizon)
                horizon = HorizonStyle.Read(category, logger);
            if (isFlightPath)
            {
                showPredictedPath = ReadSwitch(category, "ShowPredictedPath", false, false,
                    "Draw a line along your predicted path, assuming gravity and your current velocity.");
                if (!oldEnabled)
                    showPredictedPath = TurnOff("ShowPredictedPath");
                predictedSeconds = ReadNumber("PredictedPathSeconds", FighterFlightPath.PathSeconds,
                    "Seconds of motion the predicted path covers.", 1);
                pathWidth = ReadThickness("PathLineThickness", FighterFlightPath.PathThickness,
                    "Stroke width of the predicted path in mm.");
                pathOutline = ReadThickness("PathLineOutlineThickness", FighterFlightPath.PathOutline,
                    "Black outline on each side of the predicted path in mm. Zero hides it.");
                // Two independent switches for the wireframe copies. A saved ShowProjections seeds both (your capsule copy only where your
                // path line was on, as it was drawn before the split).
                showPlayerProjections = ReadSwitch(category, "ShowPlayerProjections", oldProjections && showPredictedPath, false,
                    "Draw wireframe copies of your capsule along your predicted path. They appear in the physics HUD only (in the world they would block the view).");
                if (!oldEnabled)
                    showPlayerProjections = TurnOff("ShowPlayerProjections");
                showStructureProjections = ReadSwitch(category, "ShowStructureProjections", oldProjections, false,
                    "Draw wireframe copies of each held, flicked or coasting structure along its predicted path. A small cross marks where a structure touches you.");
                if (!oldEnabled)
                    showStructureProjections = TurnOff("ShowStructureProjections");
                projectionInterval = ReadNumber("ProjectionIntervalSeconds", FighterFlightPath.ProjectionInterval,
                    "Seconds between projected copies.", 2);
                projectionLineScale = ReadNumber("ProjectionLineScale", FighterFlightPath.ProjectionLineScale,
                    "Multiplier on the predicted-path stroke width for projection lines drawn in the world. The physics HUD ignores it.", 1);
                projectionOutlineScale = ReadNumber("ProjectionOutlineScale", FighterFlightPath.ProjectionOutlineScale,
                    "Multiplier on the predicted-path outline width for projection lines drawn in the world.", 1);
                projectionOpacity = ReadNumber("ProjectionOpacity", FighterFlightPath.ProjectionOpacity,
                    "Opacity of the wireframe projections, outline included. 1 is solid.", 2);
                predictionTicks = ReadNumber("PredictionIntervalTicks", FighterFlightPath.PredictionTicks,
                    "Physics ticks between runs of the path and projection prediction (1 to 5). 1 runs it every tick. Higher values save time; the paths keep following you but change shape less often.", 0);
                heldShowPredictedPath = ReadSwitch(category, "HeldShowPredictedPath", false, false,
                    "Draw a line along each held structure's predicted path.");
                if (!oldEnabled || !oldHeldShow)
                    heldShowPredictedPath = TurnOff("HeldShowPredictedPath");
                heldPredictedSeconds = ReadNumber("HeldPredictedPathSeconds", FighterFlightPath.PathSeconds,
                    "Seconds of motion each held structure's predicted path covers.", 1);
                heldPathWidth = ReadThickness("HeldPathLineThickness", FighterFlightPath.PathThickness,
                    "Stroke width of held-structure predicted paths in mm.");
                heldPathOutline = ReadThickness("HeldPathLineOutlineThickness", FighterFlightPath.PathOutline,
                    "Black outline on each side of a held-structure path in mm. Zero hides it.");
                heldSeconds = ReadNumber("HeldStructureSeconds", FighterFlightPath.HeldSeconds,
                    "Seconds a structure stays after the hold or flick ends, for its path, its velocity circle and its outline in the physics HUD. Zero hides it at once.", 1);
                inPhysicsHud = ReadInPhysicsHud();
            }
            if (isVelocity)
            {
                reticleColor = ReadColor("LineColor", "Color of the velocity reticle as #RRGGBB.", oldLineColor);
                reticleWidth = ReadThickness("LineThickness", FlightInstrumentStyle.LineThickness, "Colored stroke width in mm.", oldLineMm);
                reticleOutline = ReadThickness("LineOutlineThickness", FlightInstrumentStyle.LineOutline,
                    "Black outline on each side of a stroke in mm. Zero hides it.", oldOutlineMm);
                reticleSize = ReadNumber("SizeMeters", FighterFlightPath.SizeMeters,
                    "Radius of the reticle's circle in metres, measured at 1 m. The reticle keeps this apparent size at any distance.", 3, oldSize);
                reticleDistance = ReadNumber("DistanceMeters", FighterFlightPath.DistanceMeters,
                    "Distance from your body to the reticle in metres.", 1, oldDistance);
                showReticle = ReadSwitch(category, "ShowReticle", oldReticle && oldEnabled, false,
                    "Draw the circle-and-wings reticle on your velocity.");
                heldWidth = ReadThickness("HeldLineThickness", FlightInstrumentStyle.LineThickness,
                    "Stroke width of held-structure circles in mm.", oldHeldLineMm);
                heldOutline = ReadThickness("HeldLineOutlineThickness", FlightInstrumentStyle.LineOutline,
                    "Black outline on each side of a held-structure circle in mm. Zero hides it.", oldHeldOutlineMm);
                heldSize = ReadNumber("HeldSizeMeters", FighterFlightPath.HeldSizeMeters,
                    "Radius of held-structure circles in metres, measured at 1 m.", 3, oldHeldSize);
                heldDistance = ReadNumber("HeldDistanceMeters", FighterFlightPath.DistanceMeters,
                    "Distance from a held structure to its circle in metres.", 1, oldHeldDistance);
                heldShowReticle = ReadSwitch(category, "HeldShowReticle", oldHeldReticle && oldEnabled && oldHeldShow, false,
                    "Draw a circle on each held structure's velocity. It always draws in the world, never in the physics HUD.");
            }
            if (isAltitude)
            {
                // After the tape's settings, so the markers' group follows the tape on the tab. The tab's Enabled (in `values`)
                // stays the tape's; the markers need the motion sample too, so either one requests it.
                elevation = ElevationMarkerSettings.Read(category, logger);
                if (elevation.Show)
                    inputs |= definition.Inputs;
            }
            if (hasSwitch && enabled)
                inputs |= definition.Inputs;
            if (removedLegacyColor)
                category.SaveToFile(printmsg: false);

            // Renamed from HeldInPhysicsHud because it now covers your own path and the projections too.
            bool ReadInPhysicsHud()
            {
                var legacy = category.GetEntry<bool>("HeldInPhysicsHud");
                var entry = category.Entry("InPhysicsHud", legacy?.Value ?? true,
                    "Draw the predicted paths and projections in the scaled physics HUD around your capsule instead of in the world.");
                entry.DefaultValue = true;
                bool value = entry.Value;
                if (legacy is not null)
                    removedLegacyColor |= category.DeleteEntry("HeldInPhysicsHud");
                return value;
            }

            HudRgb ReadColor(string key, string description, string? initial = null)
            {
                var fallback = FlightInstrumentStyle.Color;
                var entry = category.Entry(key, initial ?? fallback.ToString(), description);
                entry.DefaultValue = fallback.ToString();
                if (isSpeed && legacyMainOffset.HasValue)
                {
                    // A named preset previously took priority over the stored hex value.
                    string legacyKey = key + "Preset";
                    var legacy = category.CreateEntry(legacyKey, string.Empty, is_hidden: true, dont_save_default: true);
                    if (HudRgb.FromLegacyPreset(legacy.Value) is { } chosen)
                        entry.Value = entry.EditedValue = chosen.ToString();
                    removedLegacyColor |= category.DeleteEntry(legacyKey);
                }
                if (HudRgb.TryParse(entry.Value, out var color))
                    return color;
                logger.Warning($"[{definition.PreferenceSection}] {key} expects #RRGGBB. Using {fallback}.");
                return fallback;
            }

            float ReadNumber(string key, HudFloatSetting setting, string description, int sliderDecimals, float? initial = null) =>
                category.ReadSlider(key, setting, sliderDecimals, description, logger, initialValue: initial);

            // `initial` is a saved value in mm that moved here from another tab. Without it the older key in metres is honoured.
            float ReadThickness(string key, HudFloatSetting metres, string description, float? initial = null) =>
                category.ReadSlider(key + "Mm", new HudFloatSetting(metres.Default * 1000f,
                    metres.Minimum * 1000f, metres.Maximum * 1000f), 2, description, logger,
                    initial is null ? key + "Meters" : null, 1000f, initial) / 1000f;

            // A switch whose default is baked in. `initial` is what a first run starts from (a migrated value).
            static bool ReadSwitch(MelonPreferences_Category owner, string key, bool initial, bool baked, string description)
            {
                var entry = owner.Entry(key, initial, description);
                entry.DefaultValue = baked;
                return entry.Value;
            }

            bool TurnOff(string key)
            {
                var entry = category.GetEntry<bool>(key)!;
                entry.Value = entry.EditedValue = false;
                return false;
            }
        }

        // Retire the settings that moved or were removed, and keep the file in step so the migration runs once.
        foreach (var key in movedKeys)
            migrated |= oldPath.DeleteEntry(key);
        if (migrated)
            oldPath.SaveToFile(printmsg: false);

        bool pathOn = showPredictedPath || heldShowPredictedPath || showPlayerProjections || showStructureProjections;
        bool reticleOn = showReticle || heldShowReticle;
        values.Add(HudInstrumentCatalog.FlightPath, new HudInstrumentOptions(pathOn, Vector3.Zero));
        values.Add(HudInstrumentCatalog.Velocity, new HudInstrumentOptions(reticleOn, Vector3.Zero));
        if (pathOn)
            inputs |= HudInstrumentCatalog.FlightPath.Inputs;
        if (reticleOn)
            inputs |= HudInstrumentCatalog.Velocity.Inputs;
        flightPath = new FlightPathStyle(showPredictedPath, predictedSeconds, pathWidth, pathOutline, showPlayerProjections, showStructureProjections, projectionInterval, projectionLineScale,
            projectionOutlineScale, projectionOpacity, Math.Clamp((int)MathF.Round(predictionTicks), 1, 5));
        held = new HeldStructureStyle(heldShowPredictedPath, heldPredictedSeconds, heldPathWidth, heldPathOutline, heldSeconds,
            inPhysicsHud);
        var velocity = new VelocityReticleStyle(reticleColor, reticleWidth, reticleOutline, reticleSize, reticleDistance, showReticle,
            heldWidth, heldOutline, heldSize, heldDistance, heldShowReticle);
        return new HudInstrumentSettings(values, inputs, speedTape, climbRate, xzLocation, heading, flightPath, held, velocity,
            altitude, horizon, elevation, pitchLadder, bankAngle);
    }

    private static Vector3 ReadPlacement(MelonPreferences_Category category, HudInstrumentDefinition definition,
        Vector3? legacyMainOffset)
    {
        var marker = definition == HudInstrumentCatalog.Speed && legacyMainOffset.HasValue
            ? category.Entry("UsesDefaultHudOrigin", false, "Speed position converted to the default HUD origin.", is_hidden: true)
            : null;
        // On the first load only, distinguish missing entries from a deliberately saved zero.
        bool firstLoad = marker is { Value: false };
        float initial = firstLoad ? float.NaN : 0f;
        var x = category.Entry("OffsetX", initial, "Move right from this instrument's default position, in metres.");
        var y = category.Entry("OffsetY", initial, "Move up from this instrument's default position, in metres.");
        var z = category.Entry("OffsetZ", 0f, "Move farther from the headset, in metres.");
        if (firstLoad)
        {
            var offset = float.IsNaN(x.Value) && float.IsNaN(y.Value) ? Vector3.Zero :
                FighterSpeedTape.ConvertLegacyOffset(x.Value, y.Value, legacyMainOffset!.Value);
            x.DefaultValue = y.DefaultValue = 0f;
            x.Value = x.EditedValue = offset.X;
            y.Value = y.EditedValue = offset.Y;
            z.Value = z.EditedValue = offset.Z;
            marker!.Value = marker.EditedValue = true;
        }
        return new(FiniteOffset(x.Value), FiniteOffset(y.Value), FiniteOffset(z.Value));

        static float FiniteOffset(float value) => float.IsFinite(value) ? value : 0f;
    }
}
