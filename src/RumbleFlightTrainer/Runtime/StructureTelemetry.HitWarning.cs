using Il2CppRUMBLE.MoveSystem;
using Il2CppRUMBLE.Players;
using Il2CppRUMBLE.Players.Subsystems.Hitboxes;
using UnityEngine;
using static RumbleFlightTrainer.FlightRuntime;

namespace RumbleFlightTrainer;

internal sealed partial class StructureTelemetry
{
    private readonly List<HudPlayerHitbox> hudHitboxes = new();
    private readonly HashSet<StructureKey> hudHitWarnings = new();
    private readonly HashSet<StructureKey> hudTouchingKeys = new();
    private HudHitWarningContext? hudWarningContext;
    private bool hudWarningContextRead;
    private bool hudWarningEnabled;
    private Vector3 hudWarningPlayerCenter;
    private float hudWarningPull;

    private enum HudHitApproach { Miss, GentleSupport, Hit }

    // Below these a structure counts as at rest for the short prediction model (m/s and rad/s), once it has stayed below them for
    // RestSeconds (or is asleep). A single slow frame, such as the top of a throw, does not count.
    private const float RestSpeed = 0.15f;
    private const float RestSpin = 0.3f;
    private const double RestSeconds = 0.1;
    private readonly Dictionary<StructureKey, (double Since, double Seen)> restStates = new();

    private bool IsSettled(StructureKey key, Rigidbody body, Vector3 velocity, Vector3 angularVelocity)
    {
        double now = session.ElapsedSeconds;
        bool slow = velocity.sqrMagnitude < RestSpeed * RestSpeed && angularVelocity.sqrMagnitude < RestSpin * RestSpin;
        if (!slow)
        {
            restStates.Remove(key);
            return false;
        }
        // A structure not looked at for a moment may have moved in between, so its timer starts again.
        if (!restStates.TryGetValue(key, out var state) || now - state.Seen > 0.25)
            state = (now, now);
        restStates[key] = (state.Since, now);
        return body.IsSleeping() || now - state.Since >= RestSeconds;
    }

    private readonly record struct HudPlayerHitbox(Collider Collider, Bounds Bounds, Vector3 Position, Quaternion Rotation);
    private readonly record struct HudHitWarningContext(CombatManager Manager, Player Player, int CollisionMask,
        Vector3 VrVelocity, Vector3 BodyVelocity, Vector3 BodyAcceleration, float MinimumSpeed, float ScoreThreshold,
        Vector3 PlayerCenter, float PullForce);

    private void ResetHudHitWarnings(bool enabled, bool observeModifiers)
    {
        hudHitWarnings.Clear();
        hudTouchingKeys.Clear();
        hudHitboxes.Clear();
        hudWarningContext = null;
        hudWarningContextRead = false;
        hudWarningEnabled = enabled;
        if (ObserveHudModifierSteps && !observeModifiers)
            foreach (var entry in tracked.Values)
            {
                entry.ModifierForce = null;
                entry.HeldObservedSeconds = null;
            }
        ObserveHudModifierSteps = observeModifiers;
        if (!enabled)
            return;

        foreach (var contact in contacts.Values)
            if (contact.Last.Structure is { } key)
                hudTouchingKeys.Add(key);
    }

    private HudHitWarningContext? EnsureHudWarningContext()
    {
        if (!hudWarningContextRead)
        {
            hudWarningContextRead = true;
            hudWarningContext = ReadHudHitWarningContext(hudWarningPlayerCenter, hudWarningPull);
        }
        return hudWarningContext;
    }

    private HudHitWarningContext? ReadHudHitWarningContext(Vector3 playerCenter, float pullForce)
    {
        try
        {
            var manager = CombatManager.instance;
            var player = controller.AssignedPlayer;
            var system = controller.PlayerHitboxSystem;
            var vrBody = controller.PlayerPhysics?.VRrigidbody;
            if (manager == null || player == null || system == null || !system.isActiveAndEnabled ||
                vrBody == null || system.Hitboxes is not { } hitboxes)
                return null;

            for (int i = 0, count = hitboxes.Count; i < count; i++)
            {
                var hitbox = hitboxes[i];
                if (hitbox == null || hitbox.TryCast<PlayerVCMuteHitbox>() is not null)
                    continue;
                var collider = hitbox.AttachedCollider;
                if (!ColliderActive(collider))
                    continue;
                var transform = collider!.transform;
                hudHitboxes.Add(new HudPlayerHitbox(collider, collider.bounds, transform.position, transform.rotation));
            }

            return hudHitboxes.Count == 0 ? null : new HudHitWarningContext(manager, player, system.CollisionMask.value,
                vrBody.linearVelocity, body.linearVelocity, ReadHudGravity(body, controller.PlayerMovement.IsGrounded()),
                manager.MinStructureSpeedForImpact,
                manager.playerStructureVelocityFactorTreshold, playerCenter, pullForce);
        }
        catch (Exception error)
        {
            ReportFailure("hud_hit_warning_setup", error);
            return null;
        }
    }

    private void AddHudHitWarning(StructureKey key, Structure structure, Collider collider, HudHitWarningContext context)
    {
        if (hudHitWarnings.Contains(key))
            return;

        try
        {
            var structureBody = collider.attachedRigidbody ?? structure.Rigidbody;
            if (destroyedHudKeys.Contains(key) || (context.CollisionMask & (1 << collider.gameObject.layer)) == 0 ||
                structureBody == null || structure.PhysicsFrozen || structure.Indistructable || structure.IsInPool)
            {
                return;
            }

            bool grounded = structure.IsGrounded;
            var velocity = structureBody.linearVelocity;
            var acceleration = ReadHudGravity(structureBody, grounded);
            var angularVelocity = structureBody.angularVelocity;
            // A structure at rest on the ground is not falling. The short model below has no floor, so it would drop a resting boulder onto
            // the player's legs and score the fall as a hit. A structure that is not moving gets no gravity in that model.
            bool atRest = IsSettled(key, structureBody, velocity, angularVelocity);
            if (atRest)
                acceleration = Vector3.zero;
            var bounds = collider.bounds;
            var centerOfMass = structureBody.worldCenterOfMass;
            var transform = collider.transform;
            var position = transform.position;
            var rotation = transform.rotation;
            var drive = ReadHudModifierDrive(key, structureBody, grounded);
            // Structures being held or flicked (and just released) are tested from the HUD scene prediction in TestPredictedHits,
            // along the same path the HUD draws for them, so the ballistic model below is no longer used for them.
            if (!IsFreeStructure(key))
                return;
            // A structure nobody is holding or flicking follows the engine-backed prediction, which knows about bounces, spin and the
            // floor. Held structures and structures whose prediction is not ready yet keep the short ballistic model below.
            if (ReleasedPredictor.Active is { } predictor && drive.Duration == 0f && IsFreeStructure(key) &&
                velocity.sqrMagnitude >= 0.25f)
            {
                var predicted = ProjectPredictedHit(predictor, structure, structureBody, collider, bounds, collider.transform.position,
                    collider.transform.rotation, structureBody.worldCenterOfMass, context, out var impactVelocity);
                if (predicted is { } predictedApproach)
                {
                    bool warned = predictedApproach == HudHitApproach.Hit && PassesHitScore(impactVelocity);
                    if (warned)
                        hudHitWarnings.Add(key);
                    return;
                }
            }
            var motion = new HitWarningMotion(Numerics(velocity), Numerics(acceleration),
                grounded ? System.Numerics.Vector3.Zero : Numerics(angularVelocity),
                bounds.extents.magnitude + (bounds.center - centerOfMass).magnitude, drive);
            if (TryWarn(motion, out var approach) ||
                approach == HudHitApproach.GentleSupport || context.PullForce <= 0f)
                return;

            var turn = HitWarningTurn.TowardPlayer(motion.Velocity, Numerics(context.PlayerCenter - centerOfMass),
                context.PullForce, structureBody.mass, grounded);
            if (turn.IsActive)
                TryWarn(motion with { Turn = turn }, out _);

            bool TryWarn(HitWarningMotion candidate, out HudHitApproach projected)
            {
                var relativeMotion = candidate.RelativeTo(Numerics(context.BodyVelocity), Numerics(context.BodyAcceleration));
                projected = ProjectHudHitApproach(collider, bounds, position, rotation, centerOfMass, angularVelocity,
                    relativeMotion, FlightHitWarningSweep.LookAheadSeconds, out float impactTime);
                var atImpact = UnityVector(candidate.VelocityAt(impactTime));
                if (projected != HudHitApproach.Hit || !PassesHitScore(atImpact))
                    return false;

                hudHitWarnings.Add(key);
                return true;
            }
        }
        catch (Exception error)
        {
            ReportFailure("hud_hit_warning", error);
        }

        bool PassesHitScore(Vector3 impactVelocity) => PassesHudHitScore(structure, context, impactVelocity);
    }

    // The player's VR velocity at `time` in the scene's own predicted player path. The VR body differs from the physics body by its own
    // motion, so that difference is kept. Both scene predictors (the warning and the path impact) use this, so they score a hit with
    // the same player velocity. The free-structure predictors have no player path and keep using today's velocity.
    private static Vector3 PredictedVrVelocity(HudHitWarningContext context, System.Numerics.Vector3[] player, float seconds, float time)
    {
        if (player.Length < 2 || seconds <= 0f)
            return context.VrVelocity;
        float step = seconds / (player.Length - 1);
        int low = Math.Clamp((int)(time / step), 0, player.Length - 2);
        var bodyVelocity = UnityVector((player[low + 1] - player[low]) / step);
        var predicted = context.VrVelocity + (bodyVelocity - context.BodyVelocity);
        return float.IsFinite(predicted.sqrMagnitude) ? predicted : context.VrVelocity;
    }

    private static bool PassesHudHitScore(Structure structure, HudHitWarningContext context, Vector3 impactVelocity,
        Vector3? playerVelocity = null)
    {
        {
            float impactSpeed = impactVelocity.magnitude;
            if (!float.IsFinite(impactSpeed) || !float.IsFinite(context.MinimumSpeed) ||
                impactSpeed < context.MinimumSpeed || context.Manager.HasEventRegistered(structure, context.Player))
                return false;
            if (structure.BaseStructureTier <= 0)
                return true;

            int tier = ReadHudImpactTier(structure, impactSpeed);
            var player = playerVelocity ?? context.VrVelocity;
            if (tier <= 0 || !float.IsFinite(player.sqrMagnitude))
                return false;
            var score = context.Manager.GetPjotrVelocityFactor(player, 0, impactVelocity, tier);
            return float.IsFinite(score) && score > context.ScoreThreshold;
        }
    }

    // Nobody has held or flicked it for a moment.
    private bool IsFreeStructure(StructureKey key) =>
        !tracked.TryGetValue(key, out var entry) || entry.HeldObservedSeconds is not { } last || session.ElapsedSeconds - last > 0.25;

    private readonly List<(Vector3 Com, Quaternion Rotation, Vector3 Velocity)> hudPoses = new();

    // Walks the predicted poses of the next LookAheadSeconds and tests the structure's collider against the player's hitboxes, which
    // move with the player. Returns null when the prediction is not ready.
    private HudHitApproach? ProjectPredictedHit(ReleasedPredictor predictor, Structure structure, Rigidbody structureBody, Collider collider,
        Bounds bounds, Vector3 position, Quaternion rotation, Vector3 centerOfMass, HudHitWarningContext context, out Vector3 impactVelocity)
    {
        impactVelocity = default;
        if (!predictor.TryGetPoses(structure, FlightHitWarningSweep.LookAheadSeconds, 0.02f, hudPoses))
            return null;
        return TestPoses(structureBody, collider, bounds, position, rotation, centerOfMass, context, out impactVelocity);
    }

    // Walks hudPoses (one every 0.02 s from now) and tests the collider against the player's hitboxes, which move with the player.
    // When TestPoses returns Hit, how far along the poses the hit is.
    private float lastHitSeconds;

    private HudHitApproach TestPoses(Rigidbody structureBody, Collider collider, Bounds bounds, Vector3 position, Quaternion rotation,
        Vector3 centerOfMass, HudHitWarningContext context, out Vector3 impactVelocity)
    {
        impactVelocity = default;
        const float step = 0.02f;
        float radius = bounds.extents.magnitude + (bounds.center - centerOfMass).magnitude;
        var inverse = Quaternion.Inverse(structureBody.rotation);
        bool gentleSupport = false;
        for (int i = 0; i < hudPoses.Count; i++)
        {
            float time = i * step;
            var displacement = context.BodyVelocity * time + 0.5f * context.BodyAcceleration * time * time;
            var (com, pose, velocity) = hudPoses[i];
            var turn = pose * inverse;
            var movedPosition = com + turn * (position - centerOfMass);
            var movedRotation = turn * rotation;
            var relativeVelocity = velocity - (context.BodyVelocity + context.BodyAcceleration * time);
            foreach (var hitbox in hudHitboxes)
            {
                var box = new Bounds(hitbox.Bounds.center + displacement, hitbox.Bounds.size);
                if (box.SqrDistance(com) > radius * radius)
                    continue;
                if (!Physics.ComputePenetration(hitbox.Collider, hitbox.Position + displacement, hitbox.Rotation, collider,
                        movedPosition, movedRotation, out var normal, out _))
                    continue;

                // Already touching and not driving into it: a contact the game handles, not a new hit.
                if (i == 0 && Vector3.Dot(relativeVelocity, normal) <= 0f)
                    continue;
                if (FlightHitWarningSweep.IsGentleSupport(Numerics(normal), Numerics(relativeVelocity)))
                {
                    gentleSupport = true;
                    continue;
                }
                impactVelocity = velocity;
                lastHitSeconds = time;
                return HudHitApproach.Hit;
            }
        }
        return gentleSupport ? HudHitApproach.GentleSupport : HudHitApproach.Miss;
    }

    // The structures the HUD tracks (held, flicked, just released): every one is tested along its own predicted path over the next
    // LookAheadSeconds. `outputs` is a short scene run (one sample every 0.02 s) made with the same model as the HUD paths.
    public void TestPredictedHits(IReadOnlyList<HudHeldStructure> held, PathOutputs outputs, float seconds)
    {
        if (!hudWarningEnabled || EnsureHudWarningContext() is not { } context)
            return;
        int next = 0;
        foreach (var item in held)
        {
            if (item.Mass <= 0f)
                continue;
            int i = next++;
            var structure = item.Source;
            var key = item.Key;
            if (structure == null || hudHitWarnings.Contains(key) || hudTouchingKeys.Contains(key) || destroyedHudKeys.Contains(key))
                continue;
            var body = structure.Rigidbody;
            var collider = structure.Collider;
            if (body == null || collider == null || !ColliderActive(collider) || (context.CollisionMask & (1 << collider.gameObject.layer)) == 0 ||
                structure.PhysicsFrozen || structure.Indistructable || structure.IsInPool)
                continue;
            var offsets = outputs.Structures[i];
            var rotations = outputs.Rotations[i];
            float step = seconds / Math.Max(1, offsets.Length - 1);
            int count = Math.Min(offsets.Length, (int)(FlightHitWarningSweep.LookAheadSeconds / step + 1e-4f) + 1);
            var centerOfMass = body.worldCenterOfMass;
            hudPoses.Clear();
            for (int k = 0; k < count; k++)
            {
                var velocity = k == 0 ? item.VelocityWorld : UnityVector((offsets[k] - offsets[k - 1]) / step);
                var turn = rotations[k];
                hudPoses.Add((centerOfMass + UnityVector(offsets[k]), new Quaternion(turn.X, turn.Y, turn.Z, turn.W), velocity));
            }
            var bounds = collider.bounds;
            var transform = collider.transform;
            var approach = TestPoses(body, collider, bounds, transform.position, transform.rotation, centerOfMass, context,
                out var impactVelocity);
            // The score uses the player's predicted velocity at the hit, the same input the path impact uses.
            Vector3? playerVelocity = approach == HudHitApproach.Hit
                ? PredictedVrVelocity(context, outputs.Player, seconds, lastHitSeconds) : null;
            bool warned = approach == HudHitApproach.Hit && PassesHudHitScore(structure, context, impactVelocity, playerVelocity);
            if (warned)
                hudHitWarnings.Add(key);
        }
    }

    // The first moment along a structure's whole predicted path (the HUD scene, `seconds` long) at which it hits the player in a way the
    // game counts: it overlaps a hitbox, is not just resting on it, and passes the game's own impact test (minimum speed, speed tier
    // and the velocity factor against the score threshold). That is the hit that breaks the structure. Null when there is none.
    public float? FindPredictedImpact(HudHeldStructure item, PathOutputs outputs, int index, float seconds)
    {
        var structure = item.Source;
        if (structure == null || EnsureHudWarningContext() is not { } context)
            return null;
        var body = structure.Rigidbody;
        var collider = structure.Collider;
        if (body == null || collider == null || !ColliderActive(collider) || (context.CollisionMask & (1 << collider.gameObject.layer)) == 0 ||
            structure.PhysicsFrozen || structure.Indistructable || structure.IsInPool || destroyedHudKeys.Contains(item.Key))
            return null;

        var offsets = outputs.Structures[index];
        var rotations = outputs.Rotations[index];
        var player = outputs.Player;
        int count = offsets.Length;
        float sample = seconds / Math.Max(1, count - 1);
        if (count < 2 || sample <= 0f)
            return null;

        var bounds = collider.bounds;
        var transform = collider.transform;
        var position = transform.position;
        var rotation = transform.rotation;
        var centerOfMass = body.worldCenterOfMass;
        var inverse = Quaternion.Inverse(body.rotation);
        float radius = bounds.extents.magnitude + (bounds.center - centerOfMass).magnitude;
        const float step = 0.05f;
        for (float time = 0f; time <= seconds + 1e-4f; time += step)
        {
            float f = time / sample;
            int low = Math.Min(count - 2, (int)f);
            float blend = Math.Min(1f, f - low);
            var offset = UnityVector(System.Numerics.Vector3.Lerp(offsets[low], offsets[low + 1], blend));
            var turn = rotations[low];
            var next = rotations[low + 1];
            var pose = System.Numerics.Quaternion.Slerp(turn, next, blend);
            var poseRotation = new Quaternion(pose.X, pose.Y, pose.Z, pose.W);
            var velocity = UnityVector((offsets[low + 1] - offsets[low]) / sample);
            var playerDisplacement = UnityVector(System.Numerics.Vector3.Lerp(player[low], player[low + 1], blend));
            var playerVelocity = UnityVector((player[low + 1] - player[low]) / sample);
            var relativeVelocity = velocity - playerVelocity;
            var com = centerOfMass + offset;
            var rotate = poseRotation * inverse;
            var movedPosition = com + rotate * (position - centerOfMass);
            var movedRotation = rotate * rotation;
            foreach (var hitbox in hudHitboxes)
            {
                var box = new Bounds(hitbox.Bounds.center + playerDisplacement, hitbox.Bounds.size);
                if (box.SqrDistance(com) > radius * radius)
                    continue;
                if (!Physics.ComputePenetration(hitbox.Collider, hitbox.Position + playerDisplacement, hitbox.Rotation, collider,
                        movedPosition, movedRotation, out var normal, out _))
                    continue;
                if (time == 0f && Vector3.Dot(relativeVelocity, normal) <= 0f)
                    continue;
                if (FlightHitWarningSweep.IsGentleSupport(Numerics(normal), Numerics(relativeVelocity)))
                    continue;
                if (PassesHudHitScore(structure, context, velocity, PredictedVrVelocity(context, player, seconds, time)))
                    return time;
            }
        }
        return null;
    }

    private static int ReadHudImpactTier(Structure structure, float speed)
    {
        var tiers = structure.speedTiers;
        if (tiers is null || tiers.Length == 0)
            return structure.GetTotalTier();

        int baseAndStateTier = structure.BaseStructureTier + structure.GetStateTier();
        if (speed <= 0f)
            return baseAndStateTier;
        for (int i = 0; i < tiers.Length; i++)
        {
            var tier = tiers[i];
            var range = tier.VelocityRange;
            if (speed >= range.x && speed <= range.y || i == tiers.Length - 1)
                return baseAndStateTier + tier.Tier;
        }
        return structure.GetTotalTier();
    }

    private static Vector3 ReadHudGravity(Rigidbody rigidbody, bool grounded) =>
        !grounded && rigidbody.useGravity && !rigidbody.isKinematic ? Physics.gravity : Vector3.zero;

    private static System.Numerics.Vector3 Numerics(Vector3 value) => new(value.x, value.y, value.z);
    private static Vector3 UnityVector(System.Numerics.Vector3 value) => new(value.X, value.Y, value.Z);

    private HudHitApproach ProjectHudHitApproach(Collider collider, Bounds bounds, Vector3 position, Quaternion rotation,
        Vector3 centerOfMass, Vector3 angularVelocity, HitWarningMotion motion, float horizon, out float impactTime)
    {
        bool gentleSupport = false;
        float? earliestHit = null;

        foreach (var hitbox in hudHitboxes)
        {
            var offset = Numerics(bounds.center - hitbox.Bounds.center);
            var extents = Numerics(bounds.extents + hitbox.Bounds.extents);
            if (!motion.TryOverlapWindow(offset, extents, horizon, out float enter, out float exit) ||
                earliestHit is { } first && enter >= first)
                continue;

            // These combat volumes may report as ignored by Unity. Test their geometry directly.
            // Include the beginning of a narrow overlap window, then sample as the shapes move through it.
            int count = motion.SampleCount(enter, exit);
            bool overlappingAtStart = false;
            for (int sample = 0; sample <= count; sample++)
            {
                float seconds = Mathf.Lerp(enter, exit, (float)sample / count);
                if (earliestHit is { } previous && seconds >= previous)
                    break;
                var displacement = UnityVector(motion.Displacement(seconds));
                var spin = motion.RotationAt(seconds);
                var turn = new Quaternion(spin.X, spin.Y, spin.Z, spin.W);
                var center = centerOfMass + displacement;
                var movedPosition = center + turn * (position - centerOfMass);
                if (!Physics.ComputePenetration(hitbox.Collider, hitbox.Position, hitbox.Rotation,
                        collider, movedPosition, turn * rotation, out var normal, out _))
                {
                    overlappingAtStart = false;
                    continue;
                }

                overlappingAtStart |= seconds == 0f;
                var relativePointVelocity = UnityVector(motion.VelocityAt(seconds));
                if ((overlappingAtStart || normal.y >= FlightHitWarningSweep.SupportNormalY) &&
                    angularVelocity.sqrMagnitude > 0f)
                {
                    var centerAtCurrentPose = centerOfMass + Quaternion.Inverse(turn) * (hitbox.Bounds.center - center);
                    var lever = turn * (collider.ClosestPoint(centerAtCurrentPose) - centerOfMass);
                    relativePointVelocity += Vector3.Cross(angularVelocity, lever);
                }
                // A gameplay trigger can already overlap before an ordinary hit is registered.
                if (overlappingAtStart && Vector3.Dot(relativePointVelocity, normal) <= 0f)
                {
                    if (!motion.Turn.IsActive && motion.Drive.Duration == 0f &&
                        Vector3.Dot(UnityVector(motion.Acceleration), normal) <= 0f)
                        break;
                    continue;
                }
                if (!FlightHitWarningSweep.IsGentleSupport(Numerics(normal), Numerics(relativePointVelocity)))
                {
                    earliestHit = seconds;
                    if (seconds == 0f)
                    {
                        impactTime = 0f;
                        return HudHitApproach.Hit;
                    }
                    break;
                }

                gentleSupport = true;
                break;
            }
        }
        impactTime = earliestHit ?? 0f;
        return earliestHit.HasValue ? HudHitApproach.Hit : gentleSupport ? HudHitApproach.GentleSupport : HudHitApproach.Miss;
    }
}
