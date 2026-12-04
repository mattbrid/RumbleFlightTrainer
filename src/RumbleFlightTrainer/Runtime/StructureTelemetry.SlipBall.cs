using UnityEngine;
using static RumbleFlightTrainer.FlightContactPatches;
using static RumbleFlightTrainer.FlightRuntime;

namespace RumbleFlightTrainer;

// Slip Ball: how the feet slide over the face of the box structure they stand on, and where the holds pull that structure.
// Sampled in the same contact callback as Iron Boots, but with its own switch and without the Iron Boots gates (map, jump
// tracking and vertical velocity), so it also follows continuous stay contacts while riding.
internal sealed partial class StructureTelemetry
{
    private const double SlipBallDriveSeconds = 0.1;
    private SlipBallTarget? slipBallTarget;
    private readonly SlipBallAccelerationFilter slipBallAccelerations = new();
    // Attitude fallback: this step's summed structure contact impulse on the player, and the structures that carried load.
    private readonly SlipBallSupportNormal slipBallSupport = new();
    private readonly HashSet<StructureKey> slipBallSupportStructures = new();
    private long? slipBallSupportTick;
    private double slipBallSupportTime;
    private System.Numerics.Vector3 slipBallSupportSum;
    private bool slipBallSupportCounted = true;
    private int slipBallSupportStructureCount;

    // Set by the trainer: sum contact impulses for the attitude fallback.
    public bool SlipBallSupportEnabled { get; set; }

    // Set by the trainer from its settings each frame. Off means nothing is sampled.
    public bool SlipBallEnabled { get; set; }

    private sealed record SlipBallTarget(ContactKey Pair, bool FootContact, Transform TrackingOrigin, SlipBallSample Sample,
        double? ContactEndedAt = null);

    private void SampleSlipBall(long tick, double observedAt, ContactObservation contact, Tracked entry,
        Collider? playerCollider, Collider structureCollider)
    {
        if (!SlipBallEnabled)
            return;
        AccumulateSlipBallSupport(tick, observedAt, contact, entry);
        try
        {
            if (!ColliderActive(playerCollider) || structureCollider.TryCast<BoxCollider>() is not { } box)
                return;
            var playerVr = controller.PlayerVR;
            var trackingOrigin = playerVr?.Origin;
            if (playerVr == null || trackingOrigin == null || contact.PlayerHitbox is not ("foot" or "capsule"))
                return;
            var feet = Vector(ToVec3(playerVr.GetFeetPosition()));
            if (IronBootsApproach.FindFootContact(contact, body.worldCenterOfMass.y, feet) is not { } point)
                return;

            // Keep the current contact for this step when it is still live and at least as good (a foot contact beats the capsule).
            bool footContact = contact.PlayerHitbox == "foot";
            if (slipBallTarget is { } current && current.Pair != contact.Pair &&
                current.Sample.IsCurrent(tick, session.Segment, observedAt) && (current.FootContact || !footContact))
                return;

            var rigidbody = entry.Structure.Rigidbody;
            var collider = ReadIronBootsBox(box);
            if (FlightBoxPreview.Build(tick, collider.Shape, collider.Frame) is not { } preview)
                return;
            // Player velocity: the VR rigidbody's linearVelocity, the same body velocity the Iron Boots diagram uses.
            var vrBody = controller.PlayerPhysics?.VRrigidbody;
            var playerVelocity = vrBody == null ? System.Numerics.Vector3.Zero : Vector(ToVec3(vrBody.linearVelocity));
            System.Numerics.Vector3 structureVelocity = default, angularVelocity = default;
            var centerOfMass = preview.Center;
            if (rigidbody != null)
            {
                structureVelocity = Vector(ToVec3(rigidbody.linearVelocity));
                angularVelocity = Vector(ToVec3(rigidbody.angularVelocity));
                centerOfMass = Vector(ToVec3(rigidbody.worldCenterOfMass));
            }
            // Finite differences of these post-solve velocities on consecutive steps of the same structure (see the filter).
            var accelerations = slipBallAccelerations.Observe(tick, entry.Key, Time.fixedDeltaTime, structureVelocity,
                angularVelocity, playerVelocity);
            var sample = new SlipBallSample(tick, session.Segment, observedAt, entry.Key, SlipBallBox.From(preview),
                Vector(point.NormalTowardPlayer), feet, playerVelocity, structureVelocity, angularVelocity, centerOfMass,
                ReadHoldTarget(entry, observedAt), accelerations);
            if (!IsFinite(sample.Feet) || !IsFinite(sample.PlayerVelocity) || !IsFinite(sample.StructureVelocity) ||
                !IsFinite(sample.AngularVelocity) || !IsFinite(sample.CenterOfMass))
                return;
            slipBallTarget = new SlipBallTarget(contact.Pair, footContact, trackingOrigin, sample);
        }
        catch (Exception error)
        {
            ReportFailure("slip_ball_contact", error);
        }
    }

    // Any structure shape counts (ball, rocks, boxes). Only this callback's structure contacts reach here, never the floor or map.
    private void AccumulateSlipBallSupport(long tick, double observedAt, ContactObservation contact, Tracked entry)
    {
        if (!SlipBallSupportEnabled || contact.Phase is not ("enter" or "stay") || contact.PlayerHitbox is not ("foot" or "capsule"))
            return;
        try
        {
            if (slipBallSupportTick != tick)
            {
                FinishSlipBallSupportStep();
                slipBallSupportTick = tick;
                slipBallSupportTime = observedAt;
                slipBallSupportSum = System.Numerics.Vector3.Zero;
                slipBallSupportStructures.Clear();
                slipBallSupportCounted = false;
            }
            // Normal-only impulses toward the player; each pair reports at most once per step.
            if (PlayerImpulse(contact) is { } impulse && impulse.LengthSquared() > 1e-6f)
            {
                slipBallSupportSum += impulse;
                slipBallSupportStructures.Add(entry.Key);
            }
        }
        catch (Exception error)
        {
            ReportFailure("slip_ball_support", error);
        }
    }

    private void FinishSlipBallSupportStep()
    {
        if (slipBallSupportCounted || slipBallSupportTick is null)
            return;
        slipBallSupportCounted = true;
        float step = Time.fixedDeltaTime;
        float minimum = SlipBallSupportNormal.MinimumImpulse(body == null ? 0f : body.mass, step);
        slipBallSupport.Observe(slipBallSupportSum, minimum, slipBallSupportTime, step);
        if (slipBallSupportSum.Length() >= minimum)
            slipBallSupportStructureCount = slipBallSupportStructures.Count;
    }

    // The fallback support normal while it is valid (counted within the hold), with your VR body velocity.
    public SlipBallSupport? ReadSlipBallSupport(double now)
    {
        if (!SlipBallEnabled || !SlipBallSupportEnabled)
            return null;
        try
        {
            if (slipBallSupportTick is { } tick && tick <= session.LastPhysicsTick)
                FinishSlipBallSupportStep();
            if (slipBallSupport.Read(now) is not { } normal)
                return null;
            var vrBody = controller.PlayerPhysics?.VRrigidbody;
            var velocity = vrBody == null ? System.Numerics.Vector3.Zero : Vector(ToVec3(vrBody.linearVelocity));
            return IsFinite(velocity) ? new SlipBallSupport(normal, velocity, slipBallSupportStructureCount) : null;
        }
        catch (Exception error)
        {
            ReportFailure("slip_ball_support_read", error);
            return null;
        }
    }

    // The average target of every hold (one per hand) and flick that stepped on this structure in the last 0.1 s, where
    // ModifierPathModel.Target puts it now. Averaging treats the hands alike; with one hold it is that hold's target.
    private static System.Numerics.Vector3? ReadHoldTarget(Tracked entry, double now)
    {
        var sum = System.Numerics.Vector3.Zero;
        int count = 0;
        foreach (var (drive, _, seconds) in entry.HoldDrives.Values)
            Add(drive, seconds);
        if (entry.FlickDrive is { } flick)
            Add(flick, entry.FlickDriveSeconds);
        return count > 0 ? sum / count : null;

        void Add(ModifierDrive drive, double stepped)
        {
            if (now - stepped is < 0 or > SlipBallDriveSeconds)
                return;
            var target = ModifierPathModel.Target(drive);
            if (IsFinite(target))
            {
                sum += target;
                count++;
            }
        }
    }

    public SlipBallDisplay? ReadSlipBall(Transform? trackingOrigin, double now, double holdSeconds)
    {
        try
        {
            if (!SlipBallEnabled || slipBallTarget is not { } target || trackingOrigin == null ||
                trackingOrigin != target.TrackingOrigin)
                return null;

            bool active = target.Sample.IsRecent(session.Segment, now) && contacts.TryGetValue(target.Pair, out var contact) &&
                contact.Last.Structure == target.Sample.Structure && ColliderActive(contact.PlayerCollider) &&
                ColliderActive(contact.OtherCollider);
            if (active && target.ContactEndedAt.HasValue)
                slipBallTarget = target = target with { ContactEndedAt = null };
            else if (!active && !target.ContactEndedAt.HasValue)
                slipBallTarget = target = target with { ContactEndedAt = now };

            var display = SlipBallDisplay.Read(target.Sample, session.Segment, now, target.ContactEndedAt, holdSeconds);
            if (display is null)
                slipBallTarget = null;
            return display;
        }
        catch (Exception error)
        {
            ReportFailure("slip_ball_read", error);
            return null;
        }
    }
}
