using HarmonyLib;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppRUMBLE.MoveSystem;
using Il2CppRUMBLE.Players;
using Il2CppRUMBLE.Players.Subsystems;
using MelonLoader;
using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed class FlightGameHooks : IDisposable
{
    private readonly HarmonyLib.Harmony harmony = new("GloriousCandle119.RumbleFlightRuntime");
    private readonly MelonLogger.Instance logger;
    private readonly List<MethodBase> methods = new();
    private static StructureTelemetry? Active => FlightRuntime.ActiveTelemetry;
    // Whether the collision callbacks the break timeline relies on could be hooked.
    public bool StructureCollisionProbeInstalled { get; private set; }
    public bool EnvironmentCollisionProbeInstalled { get; private set; }

    private static FlightGameHooks? shared;

    // Patching game methods takes a quarter of a second, so the hooks are installed once, while the game loads, and stay
    // installed. Every hook reads the active runtime and does nothing without one, and the modifier step hooks also check
    // whether that runtime wants modifier steps or the Flick Display, so starting or stopping the HUD patches nothing.
    public static FlightGameHooks Install(MelonLogger.Instance logger) =>
        shared ??= new FlightGameHooks(logger, observeModifiers: true, flickDisplay: true);

    private enum HookState { Ok, Degraded, Failed }
    private sealed record HookStatus(string Name, string Feature, HookState State, string? Detail);
    private readonly List<HookStatus> status = new();
    private TimeSpan lookupTime;

    // What each hook feeds, for the startup compatibility summary.
    private static readonly Dictionary<string, string> Features = new()
    {
        [nameof(FetchPostfix)] = "structure tracking",
        [nameof(ReturnPrefix)] = "structure tracking",
        [nameof(KillPrefix)] = "structure tracking",
        [nameof(HoldPrefix)] = "hold and flick tracking",
        [nameof(FlickPrefix)] = "hold and flick tracking",
        [nameof(HoldStepPrefix)] = "hold force prediction",
        [nameof(FlickStepPrefix)] = "Flick Display and flick force prediction",
        [nameof(PlayerHitPrefix)] = "player hit scoring",
        [nameof(PlayerHitScorePostfix)] = "player hit scoring",
        [nameof(RegisterCombatEventPrefix)] = "player hit scoring",
        [nameof(HitHealthPrefix)] = "health changes from hits",
        [nameof(BelowHealthPrefix)] = "health changes from hits from beneath",
        [nameof(JumpHealthPrefix)] = "health changes from jumps on structures",
        [nameof(RemoteJumpHealthPrefix)] = "health changes from remote jumps on structures",
        [nameof(StructureCollisionPrefix)] = "structure collisions in the break timeline",
        [nameof(EnvironmentEnterPrefix)] = "environment collisions in the break timeline",
        [nameof(EnvironmentStayPrefix)] = "environment collisions in the break timeline",
    };

    private void Record(string hook, string name, HookState state, string? detail) =>
        status.Add(new HookStatus(name, Features.TryGetValue(hook, out var feature) ? feature : hook, state, detail));

    private FlightGameHooks(MelonLogger.Instance logger, bool observeModifiers, bool flickDisplay)
    {
        this.logger = logger;
        var started = System.Diagnostics.Stopwatch.StartNew();
        InstallHooks(observeModifiers, flickDisplay);
        LogSummary(started.Elapsed);
    }

    private void InstallHooks(bool observeModifiers, bool flickDisplay)
    {
        Patch(typeof(Structure), nameof(Structure.OnFetchFromPool), nameof(FetchPostfix), postfix: true);
        Patch(typeof(Structure), nameof(Structure.OnReturnToPool), nameof(ReturnPrefix));
        Patch(typeof(Structure), nameof(Structure.Kill), nameof(KillPrefix));
        Patch(typeof(HoldModifier), nameof(HoldModifier.Execute), nameof(HoldPrefix));
        Patch(typeof(FlickModifier), nameof(FlickModifier.Execute), nameof(FlickPrefix));
        holdRoutine = observeModifiers ? PatchModifier(typeof(HoldModifier), nameof(HoldStepPrefix), nameof(ModifierStepPostfix)) : null;
        flickRoutine = observeModifiers || flickDisplay
            ? PatchModifier(typeof(FlickModifier), nameof(FlickStepPrefix), nameof(FlickStepPostfix)) : null;
        Patch(typeof(CombatManager), nameof(CombatManager.RegisterPlayerHitEvent), nameof(PlayerHitPrefix),
            finalizer: nameof(PlayerHitFinalizer));
        Patch(typeof(CombatManager), nameof(CombatManager.GetPjotrVelocityFactor), nameof(PlayerHitScorePostfix), postfix: true);
        Patch(typeof(CombatManager), nameof(CombatManager.RegisterCombatEvent), nameof(RegisterCombatEventPrefix));
        // The routines are found by the name the game compiled them with, because RUMBLE updates renumber the closure
        // classes and binding generators rename the routines. The older lookup, by the event the closure holds and the
        // routine's position in it, is the fallback and a cross-check.
        static bool HasGuardStone(Type closure) => closure.GetProperty("activeGuardStone") is not null;
        hitRoutine = PatchRoutine("ProcessPlayerHitEvent", "MasterClient", "playerHitEvent", HasGuardStone,
            "__ProcessPlayerHitEvent_g__MasterClient_0_d", 1, 3, nameof(HitHealthPrefix));
        belowRoutine = PatchRoutine("ProcessPlayerHitFromBeneathEvent", "MasterClient", "playerHitEvent", closure => !HasGuardStone(closure),
            "__ProcessPlayerHitFromBeneathEvent_g__MasterClient_0_d", 0, 2, nameof(BelowHealthPrefix));
        jumpRoutine = PatchRoutine("ProcessJumpOnStructureEvent", "MasterClient", "jumpOnStructureEvent", _ => true,
            "__ProcessJumpOnStructureEvent_g__MasterClient_0_d", 0, 2, nameof(JumpHealthPrefix));
        remoteJumpRoutine = PatchRoutine("ProcessJumpOnStructureEvent", "RemoteClient", "jumpOnStructureEvent", _ => true,
            "__ProcessJumpOnStructureEvent_g__RemoteClient_1_d", 1, 2, nameof(RemoteJumpHealthPrefix));
        StructureCollisionProbeInstalled = Patch(typeof(CombatManager), nameof(CombatManager.RegisterStructureCollisionEvent),
            nameof(StructureCollisionPrefix), parameterTypes: new[] { typeof(Structure), typeof(Structure), typeof(Collision) });
        bool environmentEnter = Patch(typeof(Structure), nameof(Structure.OnCollisionEnter), nameof(EnvironmentEnterPrefix),
            finalizer: nameof(EnvironmentCollisionFinalizer));
        bool environmentStay = Patch(typeof(Structure), nameof(Structure.OnCollisionStay), nameof(EnvironmentStayPrefix),
            finalizer: nameof(EnvironmentCollisionFinalizer));
        EnvironmentCollisionProbeInstalled = environmentEnter && environmentStay;
    }

    public void Dispose()
    {
        foreach (var method in methods)
        {
            try
            {
                harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id);
            }
            catch (Exception error)
            {
                logger.Warning($"Could not remove flight hook {method.Name}: {error.Message}");
            }
        }
    }

    // Looked up by name at run time because the generated type names differ between binding generators.
    private static CombatRoutine? hitRoutine, belowRoutine, jumpRoutine, remoteJumpRoutine;
    private static ModifierRoutineBindings? holdRoutine, flickRoutine;

    private ModifierRoutineBindings? PatchModifier(Type type, string prefix, string postfix)
    {
        string name = $"{type.Name} coroutine";
        var bindings = ModifierRoutineBindings.Find(type, out string description);
        if (bindings is null)
        {
            logger.Warning($"Flight hook for {type.Name} skipped: {description}");
            Record(prefix, name, HookState.Failed, description);
            return null;
        }
        // Missing optional fields only turn off the readings that need them, so the hook still goes in.
        string? missing = bindings.Missing.Count > 0 ? $"missing {string.Join(", ", bindings.Missing)}" : null;
        if (missing is not null)
            logger.Warning($"Flight hook for {type.Name}: {missing}; readings that need them are off.");
        return Patch(bindings.Type, "MoveNext", prefix, after: postfix, label: name, degraded: missing) ? bindings : null;
    }

    private CombatRoutine? PatchRoutine(string method, string localFunction, string eventProperty, Func<Type, bool> closureShape,
        string originalName, int generatedIndex, int generatedCount, string hook)
    {
        string name = $"{method}.{localFunction}";
        var started = System.Diagnostics.Stopwatch.StartNew();
        var byName = CombatRoutine.FindByOriginalName(method, localFunction, eventProperty, out string nameDescription);
        var byPosition = CombatRoutine.FindByEvent(eventProperty, closureShape, originalName, generatedIndex, generatedCount,
            out string positionDescription);
        lookupTime += started.Elapsed;

        CombatRoutine? routine;
        string description;
        string? degraded = null;
        if (byName is not null)
        {
            routine = byName;
            description = nameDescription;
            // The two lookups only disagree when the game reshuffled the routines, which is what the name lookup is for.
            if (byPosition is not null && byPosition.Type != byName.Type)
                logger.Msg($"Flight hook for {name}: the position lookup would have picked {byPosition.Type.DeclaringType?.Name}." +
                    $"{byPosition.Type.Name}; using the name match.");
        }
        else if (byPosition is not null)
        {
            routine = byPosition;
            description = positionDescription;
            degraded = $"found by position only ({nameDescription})";
            logger.Warning($"Flight hook for {name}: {degraded}.");
        }
        else
        {
            logger.Warning($"Flight hook for {name} skipped: {nameDescription}; {positionDescription}");
            Record(hook, name, HookState.Failed, $"{nameDescription}; {positionDescription}");
            return null;
        }

        if (!Patch(routine.Type, "MoveNext", hook, finalizer: nameof(CombatHealthFinalizer), label: name, degraded: degraded))
            return null;
        logger.Msg($"Flight hook for {name} uses {description}.");
        return routine;
    }

    private bool Patch(Type gameType, string methodName, string hook, bool postfix = false, Type[]? parameterTypes = null,
        string? finalizer = null, string? after = null, string? label = null, string? degraded = null)
    {
        string name = label ?? $"{gameType.Name}.{methodName}";
        try
        {
            var method = AccessTools.DeclaredMethod(gameType, methodName, parameterTypes)
                ?? throw new MissingMethodException(gameType.FullName, methodName);
            if (methods.Contains(method))
                return true;
            var patch = new HarmonyMethod(typeof(FlightGameHooks), hook);
            if (postfix)
                harmony.Patch(method, postfix: patch);
            else
                harmony.Patch(method, prefix: patch, postfix: after is null ? null : new HarmonyMethod(typeof(FlightGameHooks), after),
                    finalizer: finalizer is null ? null : new HarmonyMethod(typeof(FlightGameHooks), finalizer));
            methods.Add(method);
            Record(hook, name, degraded is null ? HookState.Ok : HookState.Degraded, degraded);
            return true;
        }
        catch (Exception error)
        {
            logger.Warning($"Flight hook {name} failed: {error.Message}");
            Record(hook, name, HookState.Failed, error.Message);
            return false;
        }
    }

    /// <summary>
    /// One summary of which hooks went in, so a game update's damage shows up in a single log line instead of scattered
    /// warnings. Each problem line names what it affects.
    /// </summary>
    private void LogSummary(TimeSpan elapsed)
    {
        string game;
        try
        {
            game = Application.version;
        }
        catch
        {
            game = "unknown";
        }
        int ok = status.Count(s => s.State == HookState.Ok);
        int degraded = status.Count(s => s.State == HookState.Degraded);
        int failed = status.Count(s => s.State == HookState.Failed);
        string line = $"Flight Trainer compatibility (game {game}): {ok} of {status.Count} hooks OK, {degraded} degraded, " +
            $"{failed} failed. Hook install took {elapsed.TotalMilliseconds:0} ms, routine lookup {lookupTime.TotalMilliseconds:0.00} ms.";
        if (degraded == 0 && failed == 0)
        {
            logger.Msg(line);
            return;
        }
        logger.Warning(line);
        foreach (var entry in status.Where(s => s.State != HookState.Ok))
            logger.Warning($"  {(entry.State == HookState.Failed ? "Off" : "Degraded")}: {entry.Feature} ({entry.Name}: {entry.Detail})");
    }

    private sealed record EnvironmentFrame(StructureTelemetry Owner, StructureTelemetry.EnvironmentCollision? Previous);
    private sealed record HealthFrame(StructureTelemetry Owner, StructureTelemetry.CombatHealthSample Sample);

    private static void PlayerHitPrefix(Structure __0, Player __1, out StructureTelemetry.PlayerHitRegistration? __state)
    {
        StructureTelemetry.PlayerHitRegistration? registration = null;
        if (Active is { } capture)
            capture.Guard("player_hit_registration", () => registration = capture.BeginPlayerHitRegistration(__0, __1));
        __state = registration;
    }

    private static Exception? PlayerHitFinalizer(Exception? __exception, StructureTelemetry.PlayerHitRegistration? __state)
    {
        if (__state is { } registration)
            registration.Owner.EndPlayerHitRegistration(registration);
        return __exception;
    }

    private static void PlayerHitScorePostfix(CombatManager __instance, Vector3 __0, int __1, Vector3 __2, int __3, float __result)
    {
        if (__1 == 0 && Active is { PlayerHitRegistrationActive: true } capture)
            capture.Guard("player_hit_score", () => capture.ReadPlayerHitScore(__instance, __0, __2, __3, __result));
    }

    private static void RegisterCombatEventPrefix(ICombatEvent __0)
    {
        if (Active is { PlayerHitRegistrationActive: true } capture)
            capture.Guard("player_hit_event_score", () => capture.MatchPlayerHitScore(__0));
    }

    private static void HitHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => hitRoutine?.ReadEvent(__instance)?.TryCast<PlayerHitEvent>() is { } hit
            ? capture.BeginCombatHealth(hit.Player, hit.StructureSnapshot, "player_hit", hit.Timestamp) : null);

    // The beneath routine's closure names its field playerHitEvent; accept either event class it may hold.
    private static void BelowHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => belowRoutine?.ReadEvent(__instance) switch
        {
            { } value when value.TryCast<PlayerHitFromBeneathEvent>() is { } beneath =>
                capture.BeginCombatHealth(beneath.Player, beneath.StructureSnapshot, "player_hit_from_beneath", beneath.Timestamp),
            { } value when value.TryCast<PlayerHitEvent>() is { } hit =>
                capture.BeginCombatHealth(hit.Player, hit.StructureSnapshot, "player_hit_from_beneath", hit.Timestamp),
            _ => null,
        });

    private static void JumpHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => jumpRoutine?.ReadEvent(__instance)?.TryCast<JumpOnStructureEvent>() is { } jump
            ? capture.BeginCombatHealth(jump.Player, jump.StructureSnapshot, "jump_on_structure", jump.Timestamp) : null);

    private static void RemoteJumpHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => remoteJumpRoutine?.ReadEvent(__instance)?.TryCast<JumpOnStructureEvent>() is { } jump
            ? capture.BeginCombatHealth(jump.Player, jump.StructureSnapshot, "jump_on_structure", jump.Timestamp) : null);

    private static HealthFrame? BeginCombatHealth(Func<StructureTelemetry, StructureTelemetry.CombatHealthSample?> read)
    {
        if (Active is not { } capture)
            return null;
        StructureTelemetry.CombatHealthSample? sample = null;
        capture.Guard("combat_health_before", () => sample = read(capture));
        return sample is null ? null : new HealthFrame(capture, sample);
    }

    private static Exception? CombatHealthFinalizer(Exception? __exception, HealthFrame? __state)
    {
        if (__state is { } frame && ReferenceEquals(Active, frame.Owner))
            frame.Owner.Guard("combat_health_after", () => frame.Owner.EndCombatHealth(frame.Sample, __exception is null));
        return __exception;
    }

    private static void EnvironmentEnterPrefix(Structure __instance, Collision __0, out EnvironmentFrame? __state) =>
        BeginEnvironmentCollision(__instance, __0, "enter", out __state);

    private static void EnvironmentStayPrefix(Structure __instance, Collision __0, out EnvironmentFrame? __state) =>
        BeginEnvironmentCollision(__instance, __0, "stay", out __state);

    private static void BeginEnvironmentCollision(Structure structure, Collision collision, string phase, out EnvironmentFrame? state)
    {
        state = null;
        if (Active is not { } capture)
            return;

        state = new EnvironmentFrame(capture, capture.ActiveEnvironmentCollision);
        capture.ActiveEnvironmentCollision = null;
        capture.Guard("structure_environment_collision", () => capture.BeginEnvironmentCollision(structure, collision, phase));
        capture.Guard("structure_side_player_contact", () => capture.CaptureStructureSidePlayerContact(structure, collision, phase));
    }

    private static Exception? EnvironmentCollisionFinalizer(Exception? __exception, EnvironmentFrame? __state)
    {
        if (__state is { } frame)
            frame.Owner.ActiveEnvironmentCollision = frame.Previous;
        return __exception;
    }

    private static void StructureCollisionPrefix(Structure __0, Structure __1, Collision __2)
    {
        if (Active is { } capture)
            capture.Guard("structure_collision_probe", () => capture.OnStructureCollision(__0, __1, __2));
    }

    private static void FetchPostfix(Structure __instance)
    {
        if (Active is { } capture)
            capture.Guard("pool_fetch", () => capture.OnFetch(__instance));
    }

    private static void ReturnPrefix(Structure __instance)
    {
        if (Active is { } capture)
            capture.Guard("pool_return", () => capture.OnReturn(__instance));
    }

    private static void KillPrefix(Structure __instance)
    {
        if (Active is { } capture)
            capture.Guard("structure_kill", () => capture.OnKill(__instance));
    }

    private static void HoldPrefix(IProcessor __0, StackConfiguration __1)
    {
        if (Active is { } capture)
            capture.Guard("hold_execute", () => capture.OnModifier(__0, __1));
    }

    private static void FlickPrefix(IProcessor __0, StackConfiguration __1)
    {
        if (Active is { } capture)
            capture.Guard("flick_execute", () => capture.OnModifier(__0, __1));
    }

    private static void HoldStepPrefix(Il2CppObjectBase __instance, out StructureTelemetry.HudModifierStep? __state) =>
        __state = BeginModifierStep(__instance, holdRoutine, "hold", ReadHoldDrive);

    private static void FlickStepPrefix(Il2CppObjectBase __instance,
        out (StructureTelemetry.HudModifierStep? Modifier, bool StartsCast) __state)
    {
        bool startsCast = false;
        if (Active is { } capture && (capture.ObserveFlickDisplay || capture.ObserveHudModifierSteps) && flickRoutine is { } bindings)
            capture.Guard("flick_display_begin", () => startsCast = capture.IsFlickCastStart(__instance, bindings));
        __state = (BeginModifierStep(__instance, flickRoutine, "flick", ReadFlickDrive), startsCast);
    }

    private static StructureTelemetry.HudModifierStep? BeginModifierStep(Il2CppObjectBase instance,
        ModifierRoutineBindings? bindings, string kind, Func<object, ModifierRoutineBindings, object?, ModifierDrive?> readDrive)
    {
        if (Active is not { ObserveHudModifierSteps: true } capture || bindings is null)
            return null;
        StructureTelemetry.HudModifierStep? step = null;
        capture.Guard("hud_" + kind + "_force_begin", () =>
        {
            var closure = bindings.Display(instance);
            step = capture.BeginHudModifierStep(instance.Pointer, kind, bindings.Processor(instance),
                bindings.Configuration(instance), bindings.Structure(closure), bindings.Body(closure),
                () => readDrive(instance, bindings, closure));
        });
        return step;
    }

    // The head and hand positions the fitted path model needs. A failed read just means no force prediction.
    // A reach value of zero means "not read", so only positive values count. The head offset is negative (the game's is -0.15 m).
    private static float Finite(float value) => float.IsFinite(value) && value > 0f ? value : 0f;
    private static float FiniteOffset(float value) => float.IsFinite(value) ? value : 0f;

    // The velocity PID's gains (the x of each vector). A failed read is just zeros, which selects the fitted constants.
    private static (float Kp, float Ki, float Kd) ReadGains(Il2CppRUMBLE.Utilities.PIDControllerVelocity? controller)
    {
        try
        {
            return controller == null ? default : (controller.proportionalGain.x, controller.integralGain.x, controller.derivativeGain.x);
        }
        catch
        {
            return default;
        }
    }

    private static bool breakSpeedsLogged;
    private static readonly HashSet<string> Warned = new();

    // A failed read of the drive means no force prediction for that structure. Say so once.
    private static void WarnOnce(string kind, Exception error)
    {
        if (Warned.Add(kind))
            MelonLogger.Warning($"Could not read the game's {kind} drive, so the prediction skips it: {error.Message}");
    }

    private static ModifierDrive? ReadHoldDrive(object routine, ModifierRoutineBindings bindings, object? closure)
    {
        try
        {
            var head = bindings.Head(routine);
            var hand = bindings.Hand(routine);
            if (head == null || hand == null)
                return null;
            var modifier = bindings.Modifier<HoldModifier>(routine);
            float percentage = Convert.ToSingle(modifier.ForcePercentage, System.Globalization.CultureInfo.InvariantCulture);
            float grounded = Convert.ToSingle(modifier.GroundedForcePercentage, System.Globalization.CultureInfo.InvariantCulture);
            // The game's own reach values for this mass (set when the hold starts), and its head offset.
            float n = bindings.Reach(closure), n2 = bindings.ReachOffset(closure);
            float headOffset = Convert.ToSingle(modifier.headOffset, System.Globalization.CultureInfo.InvariantCulture);
            var (kp, ki, kd) = ReadGains(bindings.VelocityPid(routine));
            // The hold ends when the structure's speed reaches these (read from the modifier; zero falls back to 8 m/s in the model).
            float breakSpeed = Finite(Convert.ToSingle(modifier.VelocityTreshold, System.Globalization.CultureInfo.InvariantCulture));
            float groundedBreak = Finite(Convert.ToSingle(modifier.GroundedVelocityTreshold, System.Globalization.CultureInfo.InvariantCulture));
            if (!breakSpeedsLogged)
            {
                breakSpeedsLogged = true;
                TrainerLog.Info($"Hold break speeds read from the game: {breakSpeed:0.##} m/s free, {groundedBreak:0.##} m/s grounded.");
            }
            return new ModifierDrive(ModifierKind.Hold, ToNumerics(head.position), ToNumerics(hand.position),
                percentage / 2500f, GroundScale: grounded / 2500f, Reach: Finite(n), ReachOffset: Finite(n2),
                HeadOffset: FiniteOffset(headOffset), Kp: kp, Ki: ki, Kd: kd, BreakSpeed: breakSpeed, GroundedBreakSpeed: groundedBreak);
        }
        catch (Exception error)
        {
            WarnOnce("hold", error);
            return null;
        }
    }

    private static ModifierDrive? ReadFlickDrive(object routine, ModifierRoutineBindings bindings, object? closure)
    {
        try
        {
            var left = bindings.LeftHand(closure);
            var right = bindings.RightHand(closure);
            var head = bindings.Head(routine);
            if (left == null || right == null || head == null)
                return null;
            var modifier = bindings.Modifier<FlickModifier>(routine);
            float scalar = Convert.ToSingle(modifier.holdForceScalar, System.Globalization.CultureInfo.InvariantCulture);
            var middle = (right.position + left.position) * 0.5f;
            var target = bindings.Target(routine);
            float n = bindings.Reach(closure), n2 = bindings.ReachOffset(closure);
            float headOffset = Convert.ToSingle(modifier.headOffset, System.Globalization.CultureInfo.InvariantCulture);
            var (kp, ki, kd) = ReadGains(bindings.VelocityPid(routine));
            return new ModifierDrive(ModifierKind.Flick, ToNumerics(head.position), ToNumerics(middle), scalar / 1000f,
                TargetRotation: new System.Numerics.Quaternion(target.x, target.y, target.z, target.w),
                Reach: Finite(n), ReachOffset: Finite(n2), HeadOffset: FiniteOffset(headOffset), Kp: kp, Ki: ki, Kd: kd);
        }
        catch (Exception error)
        {
            WarnOnce("flick", error);
            return null;
        }
    }

    private static System.Numerics.Vector3 ToNumerics(UnityEngine.Vector3 value) => new(value.x, value.y, value.z);

    private static void FlickStepPostfix(Il2CppObjectBase __instance, bool __result,
        (StructureTelemetry.HudModifierStep? Modifier, bool StartsCast) __state)
    {
        ModifierStepPostfix(__result, __state.Modifier);
        if (Active is { ObserveHudModifierSteps: true } observer && flickRoutine is { } flick)
            observer.Guard("flick_controller", () => observer.ObserveFlickController(__instance, flick, __result, __state.StartsCast));
        if (Active is { ObserveFlickDisplay: true } capture && flickRoutine is { } bindings)
            capture.Guard("flick_display", () => capture.ObserveFlickStep(__instance, bindings, __result, __state.StartsCast));
    }

    private static void ModifierStepPostfix(bool __result, StructureTelemetry.HudModifierStep? __state)
    {
        if (__state is { } step && ReferenceEquals(Active, step.Owner))
            step.Owner.Guard("hud_modifier_force_end", () => step.Owner.EndHudModifierStep(step, __result));
    }
}
