using System.Reflection;
using MelonLoader;
using RumbleFlightTrainer;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using GameSceneManager = Il2CppRUMBLE.Managers.SceneManager;
using static RumbleFlightTrainer.FlightRuntime;

[assembly: MelonInfo(typeof(TrainerMod), "RumbleFlightTrainer", TrainerMod.Version, "GloriousCandle119")]
[assembly: MelonGame("Buckethead Entertainment", "RUMBLE")]

namespace RumbleFlightTrainer;

public sealed class TrainerMod : MelonMod
{
    internal const string Version = "1.4.1";
    private const double StartupDelaySeconds = 3;
    // After an error the HUD rebuilds itself instead of turning off, unless errors keep coming: this many within the window
    // below turns it off as before (F8 turns it back on).
    private const int ErrorRecoveryLimit = 3;
    private const double ErrorRecoveryWindowSeconds = 60;
    private readonly Queue<double> recentErrors = new();
    private double nextMaterialCheck;

    private TrainerPreferences preferences = null!;
    private Action? unsubscribeMenu;
    private bool hudRequested;
    private bool flickDisplayEnabled;
    private bool showCombinedImpulse;
    private bool showPerStructureImpulse;
    private bool perStructureImpulseAtContact;
    private bool showStructureVelocity;
    private bool showPlayerVelocity;
    private readonly List<HudHeldStructure> heldStructures = new();
    private bool showNormalSpeed;
    private bool showHitWarning;
    private bool physicsHudEnabled = true;
    private bool ironBootsHudEnabled = true;
    private bool slipBallHudEnabled = true;
    private float slipBallLastContactHoldSeconds;
    private System.Numerics.Vector3 slipBallHudOffset;
    private HudPanelStyle slipBallStyle;
    private SlipBallOptions slipBallOptions = new();
    private float hitWarningPullForce;
    private bool showNormalSpeedOnBreak;
    private bool showVelocityOnBreak;
    private float contactHoldSeconds;
    private float ironBootsLastContactHoldSeconds;
    private float ironBootsVerticalVelocityThreshold;
    private System.Numerics.Vector3 hudOffset;
    private System.Numerics.Vector3 ironBootsHudOffset;
    private HudInstrumentSettings instrumentSettings = null!;
    private HudPanelStyle physicsStyle;
    private HudPanelStyle ironBootsStyle;
    private FlickDisplayStyle flickDisplayStyle;
    private HudPaletteSettings paletteSettings = null!;
    private HudPaletteColors paletteColors = null!;
    private Scene? activeMap;
    private double? mapReadySince;
    private (int Controller, int Body, int Origin, int Headset) readyTarget;
    private FlightRuntime? runtime;
    private FlightHudState? state;
    private FlightHudView? view;

    public override void OnInitializeMelon()
    {
        preferences = new TrainerPreferences();
        TrainerLog.Init(LoggerInstance);
        TrainerLog.Debug = preferences.General.Entry("DebugLogging", false,
            "Print informational messages to the console. Warnings and errors always print.", is_hidden: true).Value;
        hudRequested = preferences.General.Entry("HudEnabledOnStartup", true,
            description: "Enable the flight HUD in Gym and Park on startup. F8 toggles it for the current session.").Value;
        paletteSettings = new HudPaletteSettings(preferences.General, LoggerInstance);
        ReadSettings(initializing: true);
        preferences.FinishLoading(LoggerInstance);
    }

    public override void OnLateInitializeMelon()
    {
        unsubscribeMenu = TrainerSettingsMenu.Register(this, preferences.MenuCategories(), ApplySavedSettings);
        try
        {
            // While the game is still loading, so starting the HUD in the Gym or Park later does not stall a frame.
            FlightRuntime.Prepare(LoggerInstance);
        }
        catch (Exception error)
        {
            LoggerInstance.Warning($"Could not prepare the flight HUD ahead of time, it will prepare on first start: {error.Message}");
        }
        MelonCoroutines.Start(CompileAhead());
    }

    // The first HUD frames otherwise spend about 100 ms compiling the drawing and telemetry code on first use. This
    // compiles the mod's methods while the game loads, a few milliseconds per frame. Compiling runs no mod code.
    private static System.Collections.IEnumerator CompileAhead()
    {
        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.Public | BindingFlags.NonPublic;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var type in typeof(TrainerMod).Assembly.GetTypes())
        {
            if (type.ContainsGenericParameters)
                continue;
            foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
            {
                if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() is null)
                    continue;
                // Preparing a method another mod has patched would compile the original over the detour.
                if (HarmonyLib.Harmony.GetPatchInfo(method) is not null)
                    continue;
                try
                {
                    System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle);
                }
                catch
                {
                    // A method that cannot be compiled ahead of time is compiled on first use as before.
                }
                if (watch.ElapsedMilliseconds >= 4)
                {
                    yield return null;
                    watch.Restart();
                }
            }
        }
    }

    // Held structures are tracked for the held reticles and paths, and for the projections of structures.
    private bool ShowHeldStructures => instrumentSettings.Held.ShowPredictedPath || instrumentSettings.Velocity.HeldShowReticle ||
        instrumentSettings.FlightPath.ShowProjections;

    // The physics HUD shows every held or flicked structure wherever it is, so it tracks them too.
    private bool TrackHeldStructures => ShowHeldStructures || physicsHudEnabled;

    // Hold and flick step hooks serve the hit warning, every held-structure feature and the optional Slip Ball hold target.
    private bool NeedsModifierSteps => showHitWarning || TrackHeldStructures || slipBallHudEnabled && slipBallOptions.ShowHoldTarget;

    private bool PitchBankEnabled => instrumentSettings.Get(HudInstrumentCatalog.PitchLadder).Enabled ||
        instrumentSettings.Get(HudInstrumentCatalog.BankAngle).Enabled;

    private HudInstrumentInputs RequiredInputs =>
        instrumentSettings.RequiredInputs | (showPlayerVelocity ? HudInstrumentInputs.PlayerMotion : HudInstrumentInputs.None);

    private void ApplySavedSettings()
    {
        var previousHooks = (NeedsModifierSteps, ironBootsVerticalVelocityThreshold, flickDisplayEnabled);
        ReadSettings();
        if (previousHooks != (NeedsModifierSteps, ironBootsVerticalVelocityThreshold, flickDisplayEnabled))
        {
            Stop("telemetry_settings_changed");
            return;
        }

        state?.ApplySettings(contactHoldSeconds, RequiredInputs);
        view?.Dispose();
        view = null;
    }

    private void ReadSettings(bool initializing = false)
    {
        flickDisplayEnabled = preferences.ReadFlickDisplayEnabled().Value;
        flickDisplayStyle = FlickDisplayStyle.Read(preferences.FlickDisplay, LoggerInstance);
        var physicsHud = preferences.PhysicsHud;
        var ironBootsHud = preferences.IronBootsHud;
        physicsHudEnabled = physicsHud.Entry("PhysicsHudEnabled", true,
            "Show the physics HUD: contact geometry, arrows, hit warnings and the status text. False hides all of it.").Value;
        ironBootsHudEnabled = ironBootsHud.Entry("IronBootsHudEnabled", true,
            "Show the Iron Boots diagram. False hides it.").Value;
        showCombinedImpulse = physicsHud.Entry("HudShowCombinedImpulse", true,
            "Show the combined impulse arrow in the player color. False hides it; the individual impulse arrows have their own switch.").Value;
        showPerStructureImpulse = preferences.HudEntry(physicsHud, "HudShowPerStructureImpulse", false,
            description: "Show airborne gravity and the strongest individual contact impulse arrows.", oldIdentifier: "HudShowImpulse").Value;
        perStructureImpulseAtContact = preferences.HudEntry(physicsHud, "HudPerStructureImpulseAtContact", false,
            description: "Start individual impulse arrows at their contact points. False starts them at the HUD origin.").Value;
        // With the physics HUD off, the features that only it draws are off too, so nothing is computed for them.
        showStructureVelocity = physicsHudEnabled && preferences.HudEntry(physicsHud, "HudShowStructureVelocity", false,
            description: "Show relative velocity arrows for nearby structures.").Value;
        showPlayerVelocity = physicsHudEnabled && preferences.HudEntry(physicsHud, "HudShowPlayerVelocity", false,
            description: "Show an arrow for your own world velocity on the player collider.").Value;
        showNormalSpeed = physicsHudEnabled && preferences.HudEntry(physicsHud, "HudShowNormalSpeed", true,
            description: "Draw live normal-speed arrows toward the player when closing and away when separating. Before contact, estimate speed from the gap.").Value;
        showHitWarning = physicsHudEnabled && preferences.HudEntry(physicsHud, "HudShowHitWarning", true,
            description: "Enable collision prediction and the palette-colored outline warning. False disables both.").Value;
        float pull = preferences.HudEntry(physicsHud, "HudHitWarningPullForce", FlightHitWarningSweep.DefaultPullForce,
            description: "Sideways force toward the player for moving structures in the prediction, in newtons. Zero disables the extra bend.").Value;
        hitWarningPullForce = float.IsFinite(pull) ? MathF.Max(0f, pull) : FlightHitWarningSweep.DefaultPullForce;
        showNormalSpeedOnBreak = preferences.HudEntry(physicsHud, "HudShowNormalSpeedOnBreak", false,
            description: "Draw an arrow along the contact normal on retained breaks. The sign of normal speed sets its direction.").Value;
        showVelocityOnBreak = preferences.HudEntry(physicsHud, "HudShowVelocityOnBreak", true,
            description: "Show the frozen relative velocity arrow on retained breaks.").Value;
        contactHoldSeconds = preferences.HudEntry(physicsHud, "HudContactHoldSeconds", FlightHudState.DefaultContactHoldSeconds,
            description: "Seconds to hold lost contacts and break reports. Zero hides retained contacts.").Value;
        float ironBootsHold = preferences.HudEntry(ironBootsHud, "IronBootsLastContactHoldSeconds", IronBootsDisplay.DefaultLastContactHoldSeconds,
            description: "Seconds to show the Iron Boots diagram after contact ends. Zero hides the retained diagram.").Value;
        ironBootsLastContactHoldSeconds = float.IsFinite(ironBootsHold) && ironBootsHold >= 0f
            ? ironBootsHold : IronBootsDisplay.DefaultLastContactHoldSeconds;
        float threshold = preferences.HudEntry(ironBootsHud, "IronBootsVerticalVelocityThreshold",
            IronBootsContactGate.DefaultVerticalVelocityThreshold,
            description: "Show Iron Boots feedback during foot contact while the VR body's vertical velocity in m/s is below this value. Negative means downward.").Value;
        ironBootsVerticalVelocityThreshold = float.IsFinite(threshold) ? threshold : IronBootsContactGate.DefaultVerticalVelocityThreshold;
        // Saved offsets are relative to each panel's base placement and default to zero. The bases are the placement the author
        // settled on in playtesting (2026-11-29). Builds before that saved offsets from the bare HUD origin; the first load of this
        // build rebases them once, keeping a custom placement where it was and moving untouched defaults to the new base.
        var rebased = preferences.General.Entry("HudOffsetsRebased", false,
            "Physics and Iron Boots offsets are relative to their base placement.", is_hidden: true);
        bool rebase = !rebased.Value;
        hudOffset = HudPanelPlacement.PhysicsBase +
            ReadOffsets(physicsHud, "HudOffset", "Physics HUD", HudPanelPlacement.PhysicsBase, HudPanelPlacement.OldPhysicsDefault);
        bool legacyIronBootsPanelOrigin = !preferences.HudTabsMigrated.Value &&
            !preferences.General.Entry("IronBootsHudOffsetsUseMainOrigin", false,
                description: "Interpret legacy Iron Boots offsets from the shared HUD origin.", is_hidden: true).Value;
        ironBootsHudOffset = HudPanelPlacement.IronBootsBase +
            ReadOffsets(ironBootsHud, "IronBootsHudOffset", "Iron Boots HUD", HudPanelPlacement.IronBootsBase,
                HudPanelPlacement.OldIronBootsDefault,
                legacyPanelOrigin: legacyIronBootsPanelOrigin ? HudPanelPlacement.OldIronBootsDefault : null);
        rebased.Value = rebased.EditedValue = true;
        physicsStyle = HudPanelStyle.Read(physicsHud, LoggerInstance, HudPanelKind.Physics);
        ironBootsStyle = HudPanelStyle.Read(ironBootsHud, LoggerInstance, HudPanelKind.IronBoots);
        ReadSlipBallSettings();
        paletteColors = paletteSettings.Read();
        instrumentSettings = HudInstrumentSettings.Read(preferences, LoggerInstance, initializing ? hudOffset : null);
        var migrated = preferences.HudTabsMigrated;
        migrated.Value = migrated.EditedValue = true;

        // Reads one panel's three offsets relative to `panelBase`. On the rebasing load, entries are created at the old default
        // (where a fresh install would have started) and then rebased with the saved values.
        System.Numerics.Vector3 ReadOffsets(MelonPreferences_Category category, string prefix, string panel,
            System.Numerics.Vector3 panelBase, System.Numerics.Vector3 oldDefault,
            System.Numerics.Vector3? legacyPanelOrigin = null)
        {
            var initial = rebase ? oldDefault : System.Numerics.Vector3.Zero;
            var x = OffsetEntry(category, prefix + "X", $"Move the {panel} right by this many metres. Use a negative value to move left.",
                initial.X, legacyPanelOrigin?.X);
            var y = OffsetEntry(category, prefix + "Y", $"Move the {panel} up by this many metres. Use a negative value to move down.",
                initial.Y, legacyPanelOrigin?.Y);
            var z = OffsetEntry(category, prefix + "Z", $"Move the {panel} farther away by this many metres. Use a negative value to move closer.",
                initial.Z, legacyPanelOrigin?.Z);
            if (rebase)
            {
                var saved = new System.Numerics.Vector3(Finite(x.Value, oldDefault.X), Finite(y.Value, oldDefault.Y),
                    Finite(z.Value, oldDefault.Z));
                var relative = HudPanelPlacement.Rebase(saved, oldDefault, panelBase);
                Set(x, relative.X);
                Set(y, relative.Y);
                Set(z, relative.Z);
            }
            x.DefaultValue = y.DefaultValue = z.DefaultValue = 0f;
            return new(Finite(x.Value, 0f), Finite(y.Value, 0f), Finite(z.Value, 0f));

            static void Set(MelonPreferences_Entry<float> entry, float value) => entry.Value = entry.EditedValue = value;
        }

        // Legacy offsets were measured from the old panel origin; the migration adds that origin.
        MelonPreferences_Entry<float> OffsetEntry(MelonPreferences_Category category, string key, string description,
            float defaultValue, float? legacyPanelOrigin) =>
            preferences.HudEntry(category, key, defaultValue, description,
                legacyFormat: legacyPanelOrigin is { } origin ? (0f, value => value + origin) : null);

        static float Finite(float value, float fallback) => float.IsFinite(value) ? value : fallback;
    }

    private static readonly HudFloatSetting SlipBallHold = new(SlipBallDisplay.DefaultLastContactHoldSeconds, 0f, 5f);
    private static readonly HudFloatSetting SlipBallFullScale = new(SlipBallMath.DefaultFullScaleMps, 0.2f, 5f);
    private static readonly HudFloatSetting SlipBallTrendSeconds = new(SlipBallMath.DefaultTrendArrowSeconds, 0f, 1f);

    // The Slip Ball tab. A new panel, so its offsets start at zero from HudPanelPlacement.SlipBallBase with nothing to rebase.
    private void ReadSlipBallSettings()
    {
        var category = preferences.SlipBallHud;
        slipBallHudEnabled = category.Entry("SlipBallHudEnabled", true,
            "Show the Slip Ball panel: how your feet slide over the box face you stand on, with the sideways and overrun slip balls. False hides it.").Value;
        slipBallHudOffset = HudPanelPlacement.SlipBallBase + new System.Numerics.Vector3(
            category.ReadOffset("SlipBallHudOffsetX", 0f, "Move the Slip Ball panel right by this many metres. Use a negative value to move left."),
            category.ReadOffset("SlipBallHudOffsetY", 0f, "Move the Slip Ball panel up by this many metres. Use a negative value to move down."),
            category.ReadOffset("SlipBallHudOffsetZ", 0f, "Move the Slip Ball panel farther away by this many metres. Use a negative value to move closer."));
        slipBallStyle = HudPanelStyle.Read(category, LoggerInstance, HudPanelKind.SlipBall);
        slipBallLastContactHoldSeconds = category.ReadSlider("SlipBallLastContactHoldSeconds", SlipBallHold, 1,
            "Seconds to keep the Slip Ball panel after contact ends. Zero hides it as soon as contact ends.", LoggerInstance);
        bool sideways = category.Entry("SlipBallShowSidewaysBall", true,
            "Show the sideways slip ball under the face: how fast you slide across your travel over the face.").Value;
        bool overrun = category.Entry("SlipBallShowOverrunBall", true,
            "Show the overrun slip ball beside the face: how fast you slide along your travel over the face. Up is forward.").Value;
        float fullScale = category.ReadSlider("SlipBallFullScaleMps", SlipBallFullScale, 1,
            "Slip speed in m/s that puts a slip ball at the end of its tube.", LoggerInstance);
        float trendSeconds = category.ReadSlider("SlipBallTrendArrowSeconds", SlipBallTrendSeconds, 2,
            "Trend arrow on each ball: it points where the ball will be after this many seconds at the current relative acceleration. Zero hides it.",
            LoggerInstance);
        bool holdTarget = category.Entry("SlipBallShowHoldTarget", false,
            "Show a dim outline of the face where your hold pulls the structure (the earlier display, kept for comparison).").Value;
        var orientationMenu = TrainerSettingsMenu.CreateDropdown(new[] { ("Travel", "Travel"), ("View", "View") }, LoggerInstance);
        var orientationEntry = category.GetEntry<string>("SlipBallFaceOrientation") ?? category.CreateEntry("SlipBallFaceOrientation",
            nameof(SlipBallFaceOrientation.Travel), display_name: "Face Orientation",
            description: "Travel turns the face diagram so your direction of travel is up; View turns it with your head. The slip balls stay along and across your travel either way.",
            validator: orientationMenu?.Validator);
        var orientation = Enum.TryParse<SlipBallFaceOrientation>(orientationEntry.Value, true, out var parsed)
            ? parsed : SlipBallFaceOrientation.Travel;
        slipBallOptions = new SlipBallOptions(holdTarget, sideways, overrun, fullScale, trendSeconds, orientation);
    }

    public override void OnUpdate() => paletteSettings.RefreshPlayerChoices();

    public override void OnApplicationQuit() => Stop("application_quit");

    public override void OnDeinitializeMelon()
    {
        unsubscribeMenu?.Invoke();
        unsubscribeMenu = null;
        Stop("trainer_unloaded");
    }

    public override void OnFixedUpdate()
    {
        if (runtime is null)
            return;

        try
        {
            if (UpdateActiveMap() is not null)
                runtime?.FixedUpdate();
        }
        catch (Exception error)
        {
            DisableAfterError(error);
        }
    }

    public override void OnLateUpdate()
    {
        try
        {
            if (UpdateActiveMap() is not { } map)
                return;

            if (Keyboard.current?.f8Key.wasPressedThisFrame == true)
            {
                hudRequested = !hudRequested;
                if (!hudRequested)
                {
                    Stop("operator_stopped");
                    return;
                }
            }

            if (!hudRequested)
                return;
            if (runtime is null)
            {
                // The HUD starts over three frames: the runtime, then the view, then the first drawing.
                if (StartupDelayElapsed(map))
                    TryEnable(map);
                return;
            }

            if (runtime is not { } active || !active.BeginFrame() || state is not { } hud)
                return;

            if (view is null)
            {
                view = new FlightHudView(showCombinedImpulse, showPerStructureImpulse, perStructureImpulseAtContact, showStructureVelocity,
                    showNormalSpeed, showVelocityOnBreak, showNormalSpeedOnBreak, showPlayerVelocity, instrumentSettings, physicsHudEnabled, physicsStyle, ironBootsStyle,
                    flickDisplayStyle, paletteColors, slipBallStyle, slipBallOptions);
                return;
            }

            // Once a second, check that nothing destroyed the HUD's materials; if it did, build a new view next frame.
            double realNow = Time.realtimeSinceStartupAsDouble;
            if (realNow >= nextMaterialCheck)
            {
                nextMaterialCheck = realNow + 1;
                if (view.MaterialsLost())
                {
                    LoggerInstance.Warning("Flight HUD materials were unloaded by the game or another mod. Rebuilding the HUD.");
                    ReleaseView();
                    return;
                }
            }

            var telemetry = active.Telemetry;
            // Only the physics HUD shows nearby structures: their outlines, velocity and normal-speed arrows and hit warnings.
            var nearby = telemetry?.ReadNearbyHudStructures(showStructureVelocity, showNormalSpeed,
                showHitWarning, hitWarningPullForce, TrackHeldStructures,
                TrackHeldStructures ? instrumentSettings.Held.HoldSeconds : -1, collect: physicsHudEnabled);
            double now = active.Observations.ElapsedSeconds;
            var frame = hud.Read(now, nearby?.Geometry);
            var vr = active.Controller.PlayerVR;
            Transform? headset = active.Origin == null || vr == null ? null : vr.Headset?.Transform;
            if (RequiredInputs != HudInstrumentInputs.None &&
                hud.ObserveInstrumentHeadset(headset == null ? null : headset.GetInstanceID()) && frame.Motion.HasValue)
                frame = frame with { Motion = null };
            if (headset == null)
            {
                telemetry?.ResetFlickDisplay();
                view?.Hide();
                return;
            }

            bool needsPlayerReference = physicsHudEnabled || frame.Structures.Length > 0 ||
                frame.Breaks.Any(broken => broken.PlayerContact?.Placement is not null) ||
                (showPerStructureImpulse && frame.GravityImpulseWorld != System.Numerics.Vector3.Zero);
            var playerReference = needsPlayerReference ? telemetry?.ReadHudPlayerReference() : null;
            var ironBoots = ironBootsHudEnabled ? telemetry?.ReadIronBoots(active.Origin, now, ironBootsLastContactHoldSeconds) : null;
            if (telemetry is not null)
            {
                // The pitch ladder and bank scale read the same face samples, plus the contact-impulse fallback.
                telemetry.SlipBallEnabled = slipBallHudEnabled || PitchBankEnabled;
                telemetry.SlipBallSupportEnabled = PitchBankEnabled;
            }
            var faceSample = slipBallHudEnabled || PitchBankEnabled
                ? telemetry?.ReadSlipBall(active.Origin, now, slipBallLastContactHoldSeconds) : null;
            var slipBall = slipBallHudEnabled ? faceSample : null;
            var slipSupport = PitchBankEnabled ? telemetry?.ReadSlipBallSupport(now) : null;
            Vector3? playerCenter = telemetry?.ReadPlayerCenter();
            IPathWorld? pathWorld = null;
            bool predicting = instrumentSettings.FlightPath.ShowPredictedPath ||
                ShowHeldStructures || instrumentSettings.FlightPath.ShowProjections || showHitWarning;
            if (predicting)
                pathWorld = telemetry?.PathWorld;
            var flickDisplays = telemetry?.ReadFlickDisplays();
            if (ShowHeldStructures || showHitWarning)
                telemetry?.ReadHeldStructures(instrumentSettings.Held.HoldSeconds, heldStructures);
            else
                heldStructures.Clear();
            Action<IReadOnlyList<HudHeldStructure>, PathOutputs, float>? predictedHits = showHitWarning && telemetry is not null ? telemetry.TestPredictedHits : null;
            Func<HudHeldStructure, PathOutputs, int, float, float?>? impactFinder = telemetry is not null ? telemetry.FindPredictedImpact : null;
            view.Draw(headset, frame, playerReference, hudOffset, ironBootsHudOffset, ironBoots, nearby?.Velocities,
                nearby?.HitWarnings, heldStructures, playerCenter, telemetry?.ReadPlayerMotion(), pathWorld,
                predictedHits, impactFinder, ReadElevations(telemetry, frame.Motion, now), slipBallHudOffset, slipBall, flickDisplays,
                slipSupport, PitchBankEnabled ? faceSample : null);
            view.DrawFlickDisplay(headset, flickDisplays, playerCenter);
        }
        catch (Exception error)
        {
            DisableAfterError(error);
        }
    }

    // Heights for the elevation markers, or null when they are off. You come from the same body sample as the other instruments.
    private ElevationHeights? ReadElevations(StructureTelemetry? telemetry, HudMotionSample? motion, double now)
    {
        var style = instrumentSettings.Elevation;
        if (!style.Show)
            return null;
        var position = motion?.BodyWorldPose.Position;
        Vector3? body = position is { } p ? new Vector3(p.X, p.Y, p.Z) : null;
        var (ground, lower, upper) = telemetry?.ReadElevations(now, body, style.ShowGround, bounds: true) ?? default;
        return new ElevationHeights(position?.Y, ground, lower, upper);
    }

    private Scene? UpdateActiveMap()
    {
        var manager = GameSceneManager.instance;
        bool loading = manager != null && manager.IsLoadingScene;
        Scene scene = SceneManager.GetActiveScene();
        bool playable = !loading && scene.IsValid() && scene.isLoaded && IsTrainerMap(scene.name);
        if (activeMap is { } previous && (!playable || previous != scene))
        {
            activeMap = null;
            mapReadySince = null;
            Stop(loading ? "map_loading" : "active_map_changed");
        }

        if (!playable)
            return null;

        if (activeMap is null)
        {
            activeMap = scene;
            TrainerLog.Info($"Flight trainer entered {scene.name}. F8 toggles the HUD.");
        }
        return scene;
    }

    private bool StartupDelayElapsed(Scene map)
    {
        if (ReadReadyTarget() is not { } target)
        {
            mapReadySince = null;
            return false;
        }

        double now = Time.realtimeSinceStartupAsDouble;
        if (mapReadySince is null || readyTarget != target)
        {
            mapReadySince = now;
            readyTarget = target;
            TrainerLog.Info($"{map.name} player and headset transform ready. Flight HUD starts in {StartupDelaySeconds:0} seconds.");
        }
        return now - mapReadySince.Value >= StartupDelaySeconds;
    }

    private static (int Controller, int Body, int Origin, int Headset)? ReadReadyTarget()
    {
        var controller = FindLocalController();
        var body = controller?.PlayerPhysics?.PhysicsRigidbody;
        if (controller == null || controller.PlayerMovement == null || body == null)
            return null;

        var vr = controller.PlayerVR;
        var origin = vr == null ? null : vr.Origin;
        var headset = vr == null ? null : vr.Headset?.Transform;
        return origin == null || headset == null ? null
            : (controller.GetInstanceID(), body.GetInstanceID(), origin.GetInstanceID(), headset.GetInstanceID());
    }

    private void TryEnable(Scene map)
    {
        var active = TryOpenTrainer(map, LoggerInstance, ironBootsVerticalVelocityThreshold, NeedsModifierSteps, flickDisplayEnabled);
        if (active is null)
            return;

        runtime = active;
        var hud = new FlightHudState(active.PhysicsBodyInstanceId, contactHoldSeconds, RequiredInputs);
        state = hud;
        active.AttachTrainer(hud.Observe, HandleRuntimeStop);
        TrainerLog.Info($"Flight HUD enabled in {map.name}.");
    }

    private void HandleRuntimeStop(string reason)
    {
        mapReadySince = null;
        if (reason is "fixed_capture_error" or "observation_error")
            hudRequested = false;
        Stop(reason);
    }

    // An error rebuilds the HUD (runtime and view) on the next frame. Only repeated errors turn it off.
    private void DisableAfterError(Exception error)
    {
        double now = Time.realtimeSinceStartupAsDouble;
        while (recentErrors.Count > 0 && now - recentErrors.Peek() > ErrorRecoveryWindowSeconds)
            recentErrors.Dequeue();
        recentErrors.Enqueue(now);
        if (recentErrors.Count >= ErrorRecoveryLimit)
        {
            recentErrors.Clear();
            hudRequested = false;
            LoggerInstance.Warning($"Flight HUD disabled after {ErrorRecoveryLimit} errors in {ErrorRecoveryWindowSeconds:0} s. " +
                $"F8 turns it back on. Last error: {error}");
            Stop("trainer_update_error");
            return;
        }
        LoggerInstance.Warning($"Flight HUD error, restarting the HUD: {error}");
        Stop("trainer_update_error_restarting");
    }

    private void ReleaseView()
    {
        var enabledView = view;
        view = null;
        try
        {
            enabledView?.Dispose();
        }
        catch (Exception error)
        {
            LoggerInstance.Warning($"Could not release flight HUD: {error.Message}");
        }
    }

    private void Stop(string reason)
    {
        var active = runtime;
        var enabledView = view;
        runtime = null;
        state = null;
        view = null;
        active?.DetachTrainer();
        try
        {
            enabledView?.Dispose();
        }
        catch (Exception error)
        {
            LoggerInstance.Warning($"Could not release flight HUD: {error.Message}");
        }
        if (active is not null)
            TrainerLog.Info($"Flight HUD stopped ({reason}).");
    }
}
