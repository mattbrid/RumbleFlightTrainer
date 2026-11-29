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
    internal const string Version = "1.3.0";
    private const double StartupDelaySeconds = 3;

    private TrainerPreferences preferences = null!;
    private Action? unsubscribeMenu;
    private bool hudRequested;
    private bool showPerStructureImpulse;
    private bool perStructureImpulseAtContact;
    private bool showStructureVelocity;
    private bool showPlayerVelocity;
    private readonly List<HudHeldStructure> heldStructures = new();
    private bool showNormalSpeed;
    private bool showHitWarning;
    private bool physicsHudEnabled = true;
    private bool ironBootsHudEnabled = true;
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
        hudRequested = preferences.General.Entry("HudEnabledOnStartup", true,
            description: "Enable the flight HUD in Gym and Park on startup. F8 toggles it for the current session.").Value;
        paletteSettings = new HudPaletteSettings(preferences.General, LoggerInstance);
        ReadSettings(initializing: true);
    }

    public override void OnLateInitializeMelon() =>
        unsubscribeMenu = TrainerSettingsMenu.Register(this, preferences.MenuCategories(), ApplySavedSettings);

    // Held structures are tracked for the held reticles and paths, and for the projections of structures.
    private bool ShowHeldStructures => instrumentSettings.Held.Show || instrumentSettings.FlightPath.ShowProjections;

    // Hold and flick step hooks serve both the hit warning and the held-structure circles.
    private bool NeedsModifierSteps => showHitWarning || ShowHeldStructures;

    private HudInstrumentInputs RequiredInputs =>
        instrumentSettings.RequiredInputs | (showPlayerVelocity ? HudInstrumentInputs.PlayerMotion : HudInstrumentInputs.None);

    private void ApplySavedSettings()
    {
        var previousHooks = (NeedsModifierSteps, ironBootsVerticalVelocityThreshold);
        ReadSettings();
        if (previousHooks != (NeedsModifierSteps, ironBootsVerticalVelocityThreshold))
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
        var physicsHud = preferences.PhysicsHud;
        var ironBootsHud = preferences.IronBootsHud;
        physicsHudEnabled = physicsHud.Entry("PhysicsHudEnabled", true,
            "Show the physics HUD: contact geometry, arrows, hit warnings and the status text. False hides all of it.").Value;
        ironBootsHudEnabled = ironBootsHud.Entry("IronBootsHudEnabled", true,
            "Show the Iron Boots diagram. False hides it.").Value;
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
        hudOffset = ReadOffsets(physicsHud, "HudOffset", "Physics HUD", System.Numerics.Vector3.Zero);
        bool legacyIronBootsPanelOrigin = !preferences.HudTabsMigrated.Value &&
            !preferences.General.Entry("IronBootsHudOffsetsUseMainOrigin", false,
                description: "Interpret legacy Iron Boots offsets from the shared HUD origin.", is_hidden: true).Value;
        ironBootsHudOffset = ReadOffsets(ironBootsHud, "IronBootsHudOffset", "Iron Boots HUD", new(0.31f, 0.035f, 0f),
            migrateFromPanelOrigin: legacyIronBootsPanelOrigin);
        physicsStyle = HudPanelStyle.Read(physicsHud, LoggerInstance, ironBoots: false);
        ironBootsStyle = HudPanelStyle.Read(ironBootsHud, LoggerInstance, ironBoots: true);
        paletteColors = paletteSettings.Read();
        instrumentSettings = HudInstrumentSettings.Read(preferences, LoggerInstance, initializing ? hudOffset : null);
        var migrated = preferences.HudTabsMigrated;
        migrated.Value = migrated.EditedValue = true;

        System.Numerics.Vector3 ReadOffsets(MelonPreferences_Category category, string prefix, string panel,
            System.Numerics.Vector3 defaults,
            bool migrateFromPanelOrigin = false) => new(
            ReadOffset(category, prefix + "X", $"Move the {panel} right by this many metres. Use a negative value to move left.",
                defaults.X, migrateFromPanelOrigin),
            ReadOffset(category, prefix + "Y", $"Move the {panel} up by this many metres. Use a negative value to move down.",
                defaults.Y, migrateFromPanelOrigin),
            ReadOffset(category, prefix + "Z", $"Move the {panel} farther away by this many metres. Use a negative value to move closer.",
                defaults.Z, migrateFromPanelOrigin));

        float ReadOffset(MelonPreferences_Category category, string key, string description, float defaultValue,
            bool migrateFromPanelOrigin)
        {
            var entry = preferences.HudEntry(category, key, defaultValue, description,
                legacyFormat: migrateFromPanelOrigin ? (0f, value => value + defaultValue) : null);
            return float.IsFinite(entry.Value) ? entry.Value : defaultValue;
        }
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
            if (runtime is null && StartupDelayElapsed(map))
                TryEnable(map);

            if (runtime is not { } active || !active.BeginFrame() || state is not { } hud)
                return;

            var telemetry = active.Telemetry;
            var nearby = telemetry?.ReadNearbyHudStructures(showStructureVelocity, showNormalSpeed,
                showHitWarning, hitWarningPullForce, ShowHeldStructures,
                ShowHeldStructures ? instrumentSettings.Held.HoldSeconds : -1);
            double now = active.Observations.ElapsedSeconds;
            var frame = hud.Read(now, nearby?.Geometry);
            var vr = active.Controller.PlayerVR;
            Transform? headset = active.Origin == null || vr == null ? null : vr.Headset?.Transform;
            if (RequiredInputs != HudInstrumentInputs.None &&
                hud.ObserveInstrumentHeadset(headset == null ? null : headset.GetInstanceID()) && frame.Motion.HasValue)
                frame = frame with { Motion = null };
            if (headset == null)
            {
                view?.Hide();
                return;
            }

            view ??= new FlightHudView(showPerStructureImpulse, perStructureImpulseAtContact, showStructureVelocity,
                showNormalSpeed, showVelocityOnBreak, showNormalSpeedOnBreak, showPlayerVelocity, instrumentSettings, physicsHudEnabled, physicsStyle, ironBootsStyle,
                paletteColors);
            bool needsPlayerReference = physicsHudEnabled || frame.Structures.Length > 0 ||
                frame.Breaks.Any(broken => broken.PlayerContact?.Placement is not null) ||
                (showPerStructureImpulse && frame.GravityImpulseWorld != System.Numerics.Vector3.Zero);
            var playerReference = needsPlayerReference ? telemetry?.ReadHudPlayerReference() : null;
            var ironBoots = map.name == Gym && ironBootsHudEnabled ? telemetry?.ReadIronBoots(active.Origin, now, ironBootsLastContactHoldSeconds) : null;
            Vector3? playerCenter = telemetry?.ReadPlayerCenter();
            IPathWorld? pathWorld = null;
            bool predicting = instrumentSettings.FlightPath.ShowPredictedPath ||
                ShowHeldStructures || instrumentSettings.FlightPath.ShowProjections || showHitWarning;
            if (predicting)
                pathWorld = telemetry?.PathWorld;
            if (ShowHeldStructures || showHitWarning)
                telemetry?.ReadHeldStructures(instrumentSettings.Held.HoldSeconds, heldStructures);
            else
                heldStructures.Clear();
            Action<IReadOnlyList<HudHeldStructure>, PathOutputs, float>? predictedHits = showHitWarning && telemetry is not null ? telemetry.TestPredictedHits : null;
            Func<HudHeldStructure, PathOutputs, int, float, float?>? impactFinder = telemetry is not null ? telemetry.FindPredictedImpact : null;
            view.Draw(headset, frame, playerReference, hudOffset, ironBootsHudOffset, ironBoots, nearby?.Velocities,
                nearby?.HitWarnings, heldStructures, playerCenter, telemetry?.ReadPlayerMotion(), pathWorld,
                predictedHits, impactFinder);
        }
        catch (Exception error)
        {
            DisableAfterError(error);
        }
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
            LoggerInstance.Msg($"Flight trainer entered {scene.name}. F8 toggles the HUD.");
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
            LoggerInstance.Msg($"{map.name} player and headset transform ready. Flight HUD starts in {StartupDelaySeconds:0} seconds.");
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
        var active = TryOpenTrainer(map, LoggerInstance, ironBootsVerticalVelocityThreshold, NeedsModifierSteps);
        if (active is null)
            return;

        runtime = active;
        var hud = new FlightHudState(active.PhysicsBodyInstanceId, contactHoldSeconds, RequiredInputs);
        state = hud;
        active.AttachTrainer(hud.Observe, HandleRuntimeStop);
        LoggerInstance.Msg($"Flight HUD enabled in {map.name}.");
    }

    private void HandleRuntimeStop(string reason)
    {
        mapReadySince = null;
        if (reason is "fixed_capture_error" or "observation_error")
            hudRequested = false;
        Stop(reason);
    }

    private void DisableAfterError(Exception error)
    {
        hudRequested = false;
        LoggerInstance.Warning($"Flight HUD disabled: {error}");
        Stop("trainer_update_error");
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
            LoggerInstance.Msg($"Flight HUD stopped ({reason}).");
    }
}
