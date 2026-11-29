using System.Numerics;

namespace RumbleFlightTrainer;

internal enum HudLossKind { Separated, SeparatedIntact, Broken, SignalLost }
internal sealed record HudLossMark(HudPairGeometry[] Contacts, HudLossKind Kind, double TimeSeconds, HudBreak? Break = null);
internal sealed record HudBreak(StructureKey Key, string? Name, BreakAnalysis? Analysis, double TimeSeconds)
{
    public HudPlayerBreakContact? PlayerContact => Analysis?.PlayerContact;
    // The two velocities the game's hit score used, when this break was a player hit.
    public PlayerHitScore? HitScore => Analysis?.Match?.HitScore;
}
internal sealed record HudPlayerBreakContact(HudContactPlacement? Placement, HudContactPatch? Patch, Vector3 CenterWorld,
    Vector3? RelativeVelocityWorld, float? NormalMetersPerSecond, bool LinearEstimate, bool EstimatedContact = false,
    int? PlayerColliderId = null, Vector3? NormalTowardPlayerWorld = null);

internal sealed record HudPairGeometry(
    ContactKey Pair, long? Tick, HudContactPatch[] Patches, HudContactPlacement? Placement);

internal sealed record HudNearbyCollider(int ColliderId, HudContactPlacement Placement);

internal readonly record struct HudPairFrame(
    HudPairGeometry Geometry, Vector3 PushWorld, bool HasImpulse)
{
    public HudContactPatch[] Patches => Geometry.Patches;
}

internal sealed record HudStructureFrame(
    StructureKey Key, HudPairFrame[] ActivePairs, Vector3 PushWorld,
    bool HasImpulse, bool PartialImpulse, HudLossMark[] Losses, IReadOnlyList<HudNearbyCollider>? NearbyGeometry = null)
{
    public bool Touching => ActivePairs.Length != 0;

    public Vector3? ImpulseContactOffset(long? geometryTick)
    {
        Vector3? offset = null;
        float strongest = -1;
        foreach (var pair in ActivePairs)
        {
            if (!pair.HasImpulse || pair.Geometry.Tick != geometryTick || pair.Geometry.Placement is not { } placement)
                continue;
            float strength = pair.PushWorld.LengthSquared();
            if (strength <= strongest)
                continue;

            foreach (var patch in pair.Patches)
            {
                if (placement.MarkerPoint(patch) is not { } point)
                    continue;
                offset = placement.Offset(point);
                strongest = strength;
                break;
            }
        }
        return offset;
    }
}

internal sealed record FlightHudFrame(
    Quaternion BodyYaw, Vector3 ContactImpulseWorld, HudStructureFrame[] Structures,
    int TouchingCount, int MeasuredCount, bool PartialImpulse, bool ObserverAvailable, long? GeometryTick,
    HudBreak[] Breaks, Vector3 CombinedImpulseWorld, Vector3 GravityImpulseWorld)
{
    public HudMotionSample? Motion { get; init; }

    public HudBreak? RecentBreak => Breaks.LastOrDefault(broken => broken.PlayerContact is not null) ?? Breaks.LastOrDefault();

    public string? Outcome
    {
        get
        {
            var last = Structures.SelectMany(structure => structure.Losses)
                .MaxBy(loss => loss.Break?.TimeSeconds ?? loss.TimeSeconds);
            if (RecentBreak is { } recent && (recent.PlayerContact?.Placement is not null ||
                last is null || recent.TimeSeconds >= (last.Break?.TimeSeconds ?? last.TimeSeconds)))
                return FormatBreak(recent);
            if (last is null)
                return null;
            if (last.Break is { } broken)
                return FormatBreak(broken);
            return last.Kind == HudLossKind.SignalLost ? "Lost Contact, signal interrupted" : "Lost Contact";
        }
    }

    private static string FormatBreak(HudBreak item)
    {
        var match = item.Analysis?.Match;
        var description = DescribeBreak(match);
        if (match is not { Event: "player_hit", HitScore: { } hit })
            return description;

        string angle = hit.AngleDegrees is { } degrees ? FormattableString.Invariant($"{degrees:F0} deg") : "Angle n/a";
        string multiplier = hit.Multiplier is { } factor ? FormattableString.Invariant($"x{factor:F2}") : "Multiplier n/a";
        string threshold = hit.Threshold is { } gate ? FormattableString.Invariant($" (>{gate:G})") : string.Empty;
        string score = hit.Threshold is { } limit && hit.Score != limit && MathF.Round(hit.Score, 2) == limit
            ? FormattableString.Invariant($"{hit.Score:G9}")
            : FormattableString.Invariant($"{hit.Score:F2}");
        return description +
            FormattableString.Invariant($"\nTier {hit.StructureTier}x {hit.StructureSpeed:F1} m/s + you {hit.PlayerSpeed:F1} m/s") +
            $"\n{angle}, {multiplier}, Score {score}{threshold}";
    }

    private static string DescribeBreak(BreakCandidate? match)
    {
        if (match?.IronBoots is { } boots)
            return boots.IsLowRelativeSpeed || match.PlayerDamage == 0
                ? FormattableString.Invariant($"Structure Broke, Iron Boots ({boots.Alignment.AngleDegrees:F0} deg)")
                : FormattableString.Invariant($"Structure Broke, Iron Boots? ({boots.Alignment.AngleDegrees:F0} deg)");

        string cause = match?.Event switch
        {
            "player_hit" or "player_hit_from_beneath" when match.DelayedPlayerHit => "after hitting you",
            "player_hit" or "player_hit_from_beneath" => "hit you",
            "jump_on_structure" when match.PlayerDamage is > 0 => "hit you",
            "jump_on_structure" => "jump contact",
            "structure_collision" => $"hit {match.CounterpartName ?? "another structure"}",
            "environment_collision" => $"hit {match.Environment}",
            _ => "cause unknown"
        };
        return $"Structure Broke, {cause}";
    }
}

internal sealed class FlightHudState
{
    private const int ImpulseWindowTicks = 4;
    private const float CapsuleSupportFraction = 0.25f;
    internal const float DefaultContactHoldSeconds = 5f;

    private readonly int physicsBodyId;
    private double contactHoldSeconds;
    private HudInstrumentInputs instrumentInputs;
    private readonly Dictionary<StructureKey, Structure> structures = new();
    private readonly Dictionary<ContactKey, StructureKey> activePairs = new();
    private readonly Dictionary<int, int> endedGenerations = new();
    private readonly HashSet<(ContactKey Pair, StructureKey Structure, long Tick)> measuredTicks = new();
    private readonly List<HudBreak> breaks = new();
    private readonly Queue<(long Tick, Vector3 World)> gravityImpulses = new(ImpulseWindowTicks);
    private PhysicsSample? step;
    private int? instrumentHeadsetId;
    private HudMotionSample? instrumentMotion;
    private Quaternion bodyYaw = Quaternion.Identity;
    private int? segment;
    private int touchingCount;
    private bool observerAvailable = true;

    public FlightHudState(int physicsBodyId, double contactHoldSeconds = DefaultContactHoldSeconds,
        HudInstrumentInputs instrumentInputs = HudInstrumentInputs.None)
    {
        this.physicsBodyId = physicsBodyId;
        ApplySettings(contactHoldSeconds, instrumentInputs);
    }

    public void ApplySettings(double contactHoldSeconds, HudInstrumentInputs instrumentInputs)
    {
        this.contactHoldSeconds = double.IsFinite(contactHoldSeconds) && contactHoldSeconds >= 0
            ? contactHoldSeconds : DefaultContactHoldSeconds;
        if (this.instrumentInputs != instrumentInputs)
        {
            instrumentMotion = null;
            instrumentHeadsetId = null;
        }
        this.instrumentInputs = instrumentInputs;
    }

    public bool ObserveInstrumentHeadset(int? instanceId)
    {
        if (instrumentHeadsetId == instanceId)
            return false;
        instrumentHeadsetId = instanceId;
        instrumentMotion = null;
        return true;
    }

    private sealed class Structure
    {
        public Dictionary<ContactKey, Pair> Pairs { get; } = new();
        public HudLossMark? Loss { get; set; }
        public List<HudPairGeometry> EndingContacts { get; } = new();
        public long? EndTick { get; set; }
    }

    private sealed class Pair
    {
        public Pair(ContactKey contact) =>
            Geometry = new HudPairGeometry(contact, null, Array.Empty<HudContactPatch>(), null);

        public HudPairGeometry Geometry { get; set; }
        public Queue<(long Tick, Vector3 World, float SupportCorrection)> Impulses { get; } = new(ImpulseWindowTicks);
    }

    public void Observe(TraceRecord observation)
    {
        if (segment != observation.Stamp.Segment)
            Reset(observation.Stamp.Segment);

        switch (observation)
        {
            case PhysicsSample sample:
                ObserveGravity(sample);
                step = sample;
                if ((instrumentInputs & HudInstrumentInputs.PlayerMotion) != 0 && instrumentHeadsetId.HasValue)
                    instrumentMotion = new HudMotionSample(sample.Tick, sample.Stamp, sample.Physics.BodyWorldPose,
                        sample.Physics.LinearVelocityWorld);
                bodyYaw = FlightContactPatches.Yaw(sample.Physics.BodyWorldPose.Rotation) ?? Quaternion.Identity;
                observerAvailable = sample.StructureTelemetry?.ContactObserverAvailable == true;
                measuredTicks.RemoveWhere(impulse => impulse.Tick <= sample.Tick - ImpulseWindowTicks);
                ConfirmContinuingLife(sample);
                break;
            case ContactObservation { Structure: { } structure, StructureSideProbe: false } contact:
                ObserveContact(contact, structure);
                break;
            case GameplayObservation { Event: "structure_destroyed" or "structure_pool_return", Structure: { } key } end:
                EndStructure(key, end);
                break;
        }
    }

    public FlightHudFrame Read(double now, IReadOnlyDictionary<StructureKey, List<HudNearbyCollider>>? nearby = null)
    {
        var result = new List<HudStructureFrame>(structures.Count);
        Vector3 rawContact = Vector3.Zero;
        Vector3 adjustedContact = Vector3.Zero;
        int measuredCount = 0;
        bool partial = false;
        long? geometryTick = null;

        foreach (var (key, structure) in structures)
        {
            var nearbyGeometry = nearby is not null && !HasEnded(key) ? nearby.GetValueOrDefault(key) : null;
            if (structure.Loss is { } loss && now >= loss.TimeSeconds + contactHoldSeconds)
                structure.Loss = null;
            if (structure.Pairs.Count == 0 && structure.Loss is null)
            {
                // Dictionary removal during enumeration is supported on .NET 6.
                structures.Remove(key);
                continue;
            }

            var pairs = new HudPairFrame[structure.Pairs.Count];
            int index = 0;
            Vector3 push = Vector3.Zero;
            bool measured = false;
            bool missing = false;
            foreach (var pair in structure.Pairs.Values)
            {
                ExpireImpulses(pair, step?.Tick);
                Vector3 pairSum = Vector3.Zero;
                float supportCorrection = 0;
                foreach (var impulse in pair.Impulses)
                {
                    pairSum += impulse.World;
                    supportCorrection += impulse.SupportCorrection;
                }

                rawContact += pairSum;
                pairSum.Y -= supportCorrection;
                bool hasImpulse = pair.Impulses.Count > 0;
                pairs[index++] = new HudPairFrame(pair.Geometry, pairSum / ImpulseWindowTicks, hasImpulse);
                push += pairSum;
                measured |= hasImpulse;
                missing |= !hasImpulse;
                if (pair.Geometry.Tick is { } tick && (geometryTick is null || tick > geometryTick))
                    geometryTick = tick;
            }

            adjustedContact += push;
            if (measured)
                measuredCount++;
            partial |= missing;
            result.Add(new HudStructureFrame(key, pairs, push / ImpulseWindowTicks, measured, missing,
                structure.Loss is { } retained ? new[] { retained } : Array.Empty<HudLossMark>(), nearbyGeometry));
        }

        if (nearby is not null)
            foreach (var (key, colliders) in nearby)
                if (!structures.ContainsKey(key) && !HasEnded(key))
                    result.Add(new HudStructureFrame(key, Array.Empty<HudPairFrame>(), Vector3.Zero,
                        false, false, Array.Empty<HudLossMark>(), colliders));

        breaks.RemoveAll(broken => now >= broken.TimeSeconds + contactHoldSeconds);

        Vector3 airborneGravity = Vector3.Zero;
        // Terrain support balances gravity while standing. Terrain is outside the structure sum.
        if (step?.Physics.Grounded == false)
        {
            foreach (var impulse in gravityImpulses)
                airborneGravity += impulse.World;
        }

        return new FlightHudFrame(bodyYaw, rawContact / ImpulseWindowTicks, result.ToArray(),
            touchingCount, measuredCount, partial, observerAvailable, geometryTick, breaks.ToArray(),
            (adjustedContact + airborneGravity) / ImpulseWindowTicks, airborneGravity / ImpulseWindowTicks)
        {
            Motion = instrumentMotion is { } motion && motion.IsFresh(now) ? motion : null
        };
    }

    private void ObserveGravity(PhysicsSample sample)
    {
        while (gravityImpulses.TryPeek(out var impulse) && impulse.Tick <= sample.Tick - ImpulseWindowTicks)
            gravityImpulses.Dequeue();

        if (sample.Physics is { Grounded: false, GravityImpulseWorld: { } value })
        {
            var world = new Vector3(value.X, value.Y, value.Z);
            if (float.IsFinite(world.LengthSquared()))
                gravityImpulses.Enqueue((sample.Tick, world));
        }
    }

    private void Reset(int newSegment)
    {
        structures.Clear();
        activePairs.Clear();
        measuredTicks.Clear();
        gravityImpulses.Clear();
        step = null;
        instrumentMotion = null;
        bodyYaw = Quaternion.Identity;
        touchingCount = 0;
        breaks.Clear();
        segment = newSegment;
        observerAvailable = true;
    }

    private void ObserveContact(ContactObservation contact, StructureKey key)
    {
        long endTick = contact.PhysicsTick ?? step?.Tick ?? 0;
        bool active = activePairs.TryGetValue(contact.Pair, out var priorKey);
        if (contact.Phase is "exit" or "interrupted")
        {
            if (active && priorKey == key)
            {
                HudLossKind kind = contact.Phase == "exit" ? HudLossKind.Separated : HudLossKind.SignalLost;
                EndPair(key, contact.Pair, endTick, contact.Stamp.TimeSeconds, kind);
            }
            return;
        }

        if (contact.Phase is not ("enter" or "stay"))
            return;
        if (HasEnded(key))
            return;

        if (active && priorKey != key)
            EndPair(priorKey, contact.Pair, endTick, contact.Stamp.TimeSeconds, HudLossKind.SignalLost);

        var pair = BeginContact(key, contact.Pair);
        if (contact.Points.Length > 0)
            pair.Geometry = BuildGeometry(key, contact.Pair, contact.Stamp.Segment, contact.GeometryTick, contact.PlayerBodyId,
                contact.Points, contact.Frames, SameStep(contact.Impact?.First), SameStep(contact.Impact?.Second), step);

        if (contact.PhysicsTick is { } impulseTick && FlightContactPatches.PlayerImpulse(contact) is { } world &&
            measuredTicks.Add((contact.Pair, key, impulseTick)))
        {
            ExpireImpulses(pair, impulseTick);
            bool applySupportCorrection = world.Y > 0 && contact.PlayerBodyId == physicsBodyId &&
                contact.PlayerHitbox == "capsule" && step?.Tick == impulseTick && step.Physics.UseCapsuleSupportCorrection;
            float correction = applySupportCorrection ? world.Y * (1 - CapsuleSupportFraction) : 0;
            pair.Impulses.Enqueue((impulseTick, world, correction));
        }
    }

    private Pair BeginContact(StructureKey key, ContactKey contact)
    {
        if (!structures.TryGetValue(key, out var structure))
            structures[key] = structure = new Structure();
        if (structure.Pairs.TryGetValue(contact, out var pair))
            return pair;

        if (structure.Pairs.Count == 0)
        {
            touchingCount++;
            structure.EndTick = null;
            structure.EndingContacts.Clear();
        }
        activePairs[contact] = key;
        return structure.Pairs[contact] = new Pair(contact);
    }

    private void EndPair(StructureKey key, ContactKey contact, long endTick, double now, HudLossKind kind)
    {
        var structure = structures[key];
        var pair = structure.Pairs[contact];
        if (structure.EndTick != endTick)
        {
            structure.EndTick = endTick;
            structure.EndingContacts.Clear();
        }
        structure.EndingContacts.Add(pair.Geometry);
        structure.Pairs.Remove(contact);
        activePairs.Remove(contact);
        if (structure.Pairs.Count != 0)
            return;

        touchingCount--;
        structure.Loss = new HudLossMark(structure.EndingContacts.ToArray(), kind, now);
        structure.EndingContacts.Clear();
    }

    private void EndStructure(StructureKey key, GameplayObservation end)
    {
        endedGenerations[key.InstanceId] = Math.Max(key.PoolGeneration, endedGenerations.GetValueOrDefault(key.InstanceId));
        bool broken = end.Event == "structure_destroyed";
        var explanation = broken ? new HudBreak(key, end.StructureName, end.Break, end.Stamp.TimeSeconds) : null;
        if (explanation is not null)
            breaks.Add(explanation);
        if (!structures.TryGetValue(key, out var structure))
            return;

        foreach (var contact in structure.Pairs.Keys.ToArray())
            EndPair(key, contact, end.LastPhysicsTick ?? step?.Tick ?? 0, end.Stamp.TimeSeconds,
                broken ? HudLossKind.Broken : HudLossKind.SignalLost);

        if (explanation is not null && structure.Loss is { } loss && end.Stamp.TimeSeconds - loss.TimeSeconds < contactHoldSeconds)
            structure.Loss = loss with { Kind = HudLossKind.Broken, Break = explanation, TimeSeconds = end.Stamp.TimeSeconds };
    }

    private bool HasEnded(StructureKey key) =>
        endedGenerations.TryGetValue(key.InstanceId, out int endedGeneration) && key.PoolGeneration <= endedGeneration;

    private void ConfirmContinuingLife(PhysicsSample sample)
    {
        if (sample.StructureTelemetry is not { } telemetry)
            return;

        foreach (var motion in telemetry.Structures)
        {
            if (!structures.TryGetValue(motion.Key, out var structure))
                continue;
            if (structure.Loss is { Kind: HudLossKind.Separated } loss && sample.Tick > structure.EndTick)
                structure.Loss = loss with { Kind = HudLossKind.SeparatedIntact };
        }
    }

    private HudPairGeometry BuildGeometry(StructureKey key, ContactKey pair, int targetSegment, long? tick,
        int? receiverId, ContactGeometry[] points, ContactFrames? frames,
        FixedMotionSample? receiverMotion, FixedMotionSample? structureMotion, PhysicsSample? sample)
    {
        var body = receiverId == physicsBodyId || frames is not null ? MainBodyAt(targetSegment, tick, sample) : null;
        var patches = FlightContactPatches.Build(points, body);
        HudContactPlacement? placement = null;
        if (body is { } origin && tick is not null && points.Length > 0)
        {
            Pose? receiverPose = receiverId == physicsBodyId ? sample!.Physics.BodyWorldPose : null;
            if (receiverPose is null && receiverMotion is { } motion &&
                motion.Tick == tick && motion.Segment == targetSegment && motion.Body.BodyId == receiverId)
                receiverPose = motion.Body.WorldPose;
            if (receiverPose is null && frames?.PlayerBody is { } callback && callback.BodyId == receiverId)
                receiverPose = callback.WorldPose;

            var player = HudPlayerCollider.Build(pair, targetSegment, receiverId, frames, receiverPose);
            var collider = frames is not null ?
                HudStructureCollider.Resolve(key, pair, targetSegment, tick, frames, structureMotion, sample) : null;
            placement = collider is { } observed
                ? observed.Place(origin, player, tick)
                : new HudContactPlacement(origin, player, null);
        }
        return new HudPairGeometry(pair, tick, patches, placement);
    }

    private static FixedMotionSample? SameStep(AgedMotionSample? motion) =>
        motion is { SameFixedStep: true } ? motion.Sample : null;

    private static HudBodyFrame? MainBodyAt(int targetSegment, long? geometryTick, PhysicsSample? sample)
    {
        if (sample is null || sample.Tick != geometryTick || sample.Stamp.Segment != targetSegment)
            return null;

        return HudBodyFrame.From(sample.Physics);
    }

    private static void ExpireImpulses(Pair pair, long? now)
    {
        if (now is { } tick)
            while (pair.Impulses.TryPeek(out var impulse) && impulse.Tick <= tick - ImpulseWindowTicks)
                pair.Impulses.Dequeue();
    }

}
