using HarmonyLib;
using System.Reflection;
using Il2CppRUMBLE.MoveSystem;
using Il2CppRUMBLE.Players;
using Il2CppRUMBLE.Players.Subsystems;
using MelonLoader;
using UnityEngine;
using HoldRoutine = Il2CppRUMBLE.MoveSystem.HoldModifier._Execute_d__18;
using FlickRoutine = Il2CppRUMBLE.MoveSystem.FlickModifier._Execute_d__19;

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

    public FlightGameHooks(MelonLogger.Instance logger, bool hitWarningEnabled)
    {
        this.logger = logger;
        Patch(typeof(Structure), nameof(Structure.OnFetchFromPool), nameof(FetchPostfix), postfix: true);
        Patch(typeof(Structure), nameof(Structure.OnReturnToPool), nameof(ReturnPrefix));
        Patch(typeof(Structure), nameof(Structure.Kill), nameof(KillPrefix));
        Patch(typeof(HoldModifier), nameof(HoldModifier.Execute), nameof(HoldPrefix));
        Patch(typeof(FlickModifier), nameof(FlickModifier.Execute), nameof(FlickPrefix));
        if (hitWarningEnabled)
        {
            Patch(typeof(HoldRoutine), nameof(HoldRoutine.MoveNext), nameof(HoldStepPrefix), after: nameof(ModifierStepPostfix));
            Patch(typeof(FlickRoutine), nameof(FlickRoutine.MoveNext), nameof(FlickStepPrefix), after: nameof(ModifierStepPostfix));
        }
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

    private static void HoldStepPrefix(HoldRoutine __instance, out StructureTelemetry.HudModifierStep? __state)
    {
        __state = null;
        if (Active is not { ObserveHudModifierSteps: true } capture)
            return;
        StructureTelemetry.HudModifierStep? step = null;
        capture.Guard("hud_hold_force_begin", () => step = capture.BeginHudModifierStep(
            __instance.Pointer, "hold", __instance.processor, __instance.config, __instance.__8__1?.structure,
            __instance.__8__1?.rb, () => ReadHoldDrive(__instance)));
        __state = step;
    }

    private static void FlickStepPrefix(FlickRoutine __instance, out StructureTelemetry.HudModifierStep? __state)
    {
        __state = null;
        if (Active is not { ObserveHudModifierSteps: true } capture)
            return;
        StructureTelemetry.HudModifierStep? step = null;
        capture.Guard("hud_flick_force_begin", () => step = capture.BeginHudModifierStep(
            __instance.Pointer, "flick", __instance.processor, __instance.config, __instance.__8__1?.structure,
            __instance.__8__1?.rb, () => ReadFlickDrive(__instance)));
        __state = step;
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

    private static ModifierDrive? ReadHoldDrive(HoldRoutine routine)
    {
        try
        {
            var head = routine._headTransform_5__3;
            var hand = routine._handTransform_5__4;
            if (head == null || hand == null)
                return null;
            float percentage = Convert.ToSingle(routine.__4__this.ForcePercentage, System.Globalization.CultureInfo.InvariantCulture);
            float grounded = Convert.ToSingle(routine.__4__this.GroundedForcePercentage, System.Globalization.CultureInfo.InvariantCulture);
            // The game's own reach values for this mass (set when the hold starts), and its head offset.
            float n = routine.__8__1?.n ?? 0f, n2 = routine.__8__1?.n2 ?? 0f;
            float headOffset = Convert.ToSingle(routine.__4__this.headOffset, System.Globalization.CultureInfo.InvariantCulture);
            var (kp, ki, kd) = ReadGains(routine._velocityPIDController_5__2);
            // The hold ends when the structure's speed reaches these (read from the modifier; zero falls back to 8 m/s in the model).
            float breakSpeed = Finite(Convert.ToSingle(routine.__4__this.VelocityTreshold, System.Globalization.CultureInfo.InvariantCulture));
            float groundedBreak = Finite(Convert.ToSingle(routine.__4__this.GroundedVelocityTreshold, System.Globalization.CultureInfo.InvariantCulture));
            if (!breakSpeedsLogged)
            {
                breakSpeedsLogged = true;
                MelonLogger.Msg($"Hold break speeds read from the game: {breakSpeed:0.##} m/s free, {groundedBreak:0.##} m/s grounded.");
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

    private static ModifierDrive? ReadFlickDrive(FlickRoutine routine)
    {
        try
        {
            var display = routine.__8__1;
            var head = routine._head_5__2;
            if (display?.rightHand == null || display.leftHand == null || head == null)
                return null;
            float scalar = Convert.ToSingle(routine.__4__this.holdForceScalar, System.Globalization.CultureInfo.InvariantCulture);
            var middle = (display.rightHand.position + display.leftHand.position) * 0.5f;
            var target = routine._targetFlickRotation_5__6;
            float n = display.n, n2 = display.n2;
            float headOffset = Convert.ToSingle(routine.__4__this.headOffset, System.Globalization.CultureInfo.InvariantCulture);
            var (kp, ki, kd) = ReadGains(routine._velocityPIDController_5__3);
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

    private static void ModifierStepPostfix(bool __result, StructureTelemetry.HudModifierStep? __state)
    {
        if (__state is { } step && ReferenceEquals(Active, step.Owner))
            step.Owner.Guard("hud_modifier_force_end", () => step.Owner.EndHudModifierStep(step, __result));
    }
}
