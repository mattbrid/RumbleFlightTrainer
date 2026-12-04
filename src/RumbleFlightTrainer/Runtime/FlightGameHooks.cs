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
    public bool StructureCollisionProbeInstalled { get; }
    public bool EnvironmentCollisionProbeInstalled { get; }

    private static FlightGameHooks? shared;

    // Patching game methods takes a quarter of a second, so the hooks are installed once, while the game loads, and stay
    // installed. Every hook reads the active runtime and does nothing without one, and the modifier step hooks also check
    // whether that runtime wants modifier steps or the Flick Display, so starting or stopping the HUD patches nothing.
    public static FlightGameHooks Install(MelonLogger.Instance logger) =>
        shared ??= new FlightGameHooks(logger, observeModifiers: true, flickDisplay: true);

    private FlightGameHooks(MelonLogger.Instance logger, bool observeModifiers, bool flickDisplay)
    {
        this.logger = logger;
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
        hitRoutine = PatchRoutine("__c__DisplayClass91_0", "__ProcessPlayerHitEvent_g__MasterClient_0_d", 1, 3, nameof(HitHealthPrefix));
        belowRoutine = PatchRoutine("__c__DisplayClass93_0", "__ProcessPlayerHitFromBeneathEvent_g__MasterClient_0_d", 0, 2,
            nameof(BelowHealthPrefix));
        jumpRoutine = PatchRoutine("__c__DisplayClass96_0", "__ProcessJumpOnStructureEvent_g__MasterClient_0_d", 0, 2,
            nameof(JumpHealthPrefix));
        remoteJumpRoutine = PatchRoutine("__c__DisplayClass96_0", "__ProcessJumpOnStructureEvent_g__RemoteClient_1_d", 1, 2,
            nameof(RemoteJumpHealthPrefix));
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
        var bindings = ModifierRoutineBindings.Find(type, out string description);
        if (bindings is null)
        {
            logger.Warning($"Flight hook for {type.Name} skipped: {description}");
            return null;
        }
        return Patch(bindings.Type, "MoveNext", prefix, after: postfix) ? bindings : null;
    }

    private CombatRoutine? PatchRoutine(string closureClass, string originalName, int generatedIndex, int generatedCount, string hook)
    {
        var routine = CombatRoutine.Find(closureClass, originalName, generatedIndex, generatedCount, out string description);
        if (routine is null)
        {
            logger.Warning($"Flight hook for {originalName} skipped: {description}");
            return null;
        }
        return Patch(routine.Type, "MoveNext", hook, finalizer: nameof(CombatHealthFinalizer)) ? routine : null;
    }

    private bool Patch(Type gameType, string methodName, string hook, bool postfix = false, Type[]? parameterTypes = null,
        string? finalizer = null, string? after = null)
    {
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
            return true;
        }
        catch (Exception error)
        {
            logger.Warning($"Flight hook {gameType.Name}.{methodName} failed: {error.Message}");
            return false;
        }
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
        __state = BeginCombatHealth(capture => hitRoutine?.Owner(__instance) is CombatManager.__c__DisplayClass91_0 { playerHitEvent: { } hit }
            ? capture.BeginCombatHealth(hit.Player, hit.StructureSnapshot, "player_hit", hit.Timestamp) : null);

    private static void BelowHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => belowRoutine?.Owner(__instance) is CombatManager.__c__DisplayClass93_0 { playerHitEvent: { } hit }
            ? capture.BeginCombatHealth(hit.Player, hit.StructureSnapshot, "player_hit_from_beneath", hit.Timestamp) : null);

    private static void JumpHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => jumpRoutine?.Owner(__instance) is CombatManager.__c__DisplayClass96_0 { jumpOnStructureEvent: { } jump }
            ? capture.BeginCombatHealth(jump.Player, jump.StructureSnapshot, "jump_on_structure", jump.Timestamp) : null);

    private static void RemoteJumpHealthPrefix(object __instance, out HealthFrame? __state) =>
        __state = BeginCombatHealth(capture => remoteJumpRoutine?.Owner(__instance) is CombatManager.__c__DisplayClass96_0 { jumpOnStructureEvent: { } jump }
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
        if (Active is { ObserveFlickDisplay: true } capture && flickRoutine is { } bindings)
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
        if (Active is { ObserveFlickDisplay: true } capture && flickRoutine is { } bindings)
            capture.Guard("flick_display", () => capture.ObserveFlickStep(__instance, bindings, __result, __state.StartsCast));
    }

    private static void ModifierStepPostfix(bool __result, StructureTelemetry.HudModifierStep? __state)
    {
        if (__state is { } step && ReferenceEquals(Active, step.Owner))
            step.Owner.Guard("hud_modifier_force_end", () => step.Owner.EndHudModifierStep(step, __result));
    }
}
