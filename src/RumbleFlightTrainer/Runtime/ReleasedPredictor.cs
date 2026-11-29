using Il2CppRUMBLE.MoveSystem;
using MelonLoader;
using UnityEngine;

namespace RumbleFlightTrainer;

// Predicts a free (released or coasting) structure with the game's own physics engine, in a private scene, and keeps the answer.
//
// The path of a free structure does not change until something hits it, so one run is enough: it is simulated ahead of now once
// and replayed. Each frame the live structure is compared with the cached path; while they agree, the cache is only topped up
// so it always reaches a little further than the longest path the HUD draws (about one physics step per real step, a tenth of a
// millisecond). When the structure strays from the cache (a hit, a push, a re-grab) the run restarts from its live state.
//
// The steps for one frame are limited to a time budget, so the first prediction of a structure appears after a few frames and
// the HUD keeps its own model (PathScene2) until then. Measured against the engine: the private scene matches the engine to
// well under a centimetre for released structures at 0.02 s steps, and costs about 70 us a step.
internal sealed class ReleasedPredictor : IDisposable
{
    public const float Dt = ModifierPathModel.StepSeconds;
    // Restart when the live structure is this far from the cached path, or turned this far from it.
    private const float PositionTolerance = 0.12f;
    private const float RotationToleranceDegrees = 12f;
    private const float BudgetMicros = 900f;
    private const int MaxEntries = 8;
    // The cache runs this much further than the longest request.
    private const float LeadSeconds = 0.3f;
    private const int MaxSteps = 400;

    private readonly MelonLogger.Instance logger;
    private PredictionScene? scene;
    private bool unavailable;
    private readonly Dictionary<int, Entry> entries = new();
    private long frameStart;
    private int frame = -1;

    private sealed class Entry
    {
        public Structure Source = null!;
        public double StartFixed;
        public PredictionState Start;
        public PredictionState Last;
        public Vector3 OriginInBody;
        public readonly List<Vector3> Com = new();
        public readonly List<Quaternion> Rot = new();
        public readonly List<Vector3> Vel = new();
        public int Steps => Com.Count - 1;
        public int LastSeenFrame;
        public double LastRestart;
    }

    public ReleasedPredictor(MelonLogger.Instance logger) => this.logger = logger;

    public static ReleasedPredictor? Active { get; set; }

    public int Restarts { get; private set; }
    public int TrackedCount => entries.Count;

    public void Dispose()
    {
        entries.Clear();
        scene?.Dispose();
        scene = null;
        if (Active == this)
            Active = null;
    }

    // Forget structures that were not asked about for a while, and the pooled or destroyed ones.
    private void Prune()
    {
        if (entries.Count == 0)
            return;
        List<int>? gone = null;
        foreach (var pair in entries)
            if (pair.Value.Source == null || !pair.Value.Source.gameObject.activeInHierarchy || Time.frameCount - pair.Value.LastSeenFrame > 90)
                (gone ??= new List<int>()).Add(pair.Key);
        if (gone != null)
            foreach (var id in gone)
                entries.Remove(id);
    }

    // The sampled path of a free structure, relative to its centre of mass now. `seconds` is how far ahead and `samples` how many
    // evenly spaced points (the first at 0). Returns false until the cache reaches that far, or when the engine path is unavailable.
    public bool TryGetPath(Structure structure, float seconds, int samples, Vector3[] offsets, Quaternion[] rotations)
    {
        if (!Ready(structure, seconds, out var entry, out double elapsed))
            return false;
        var origin = SampleCom(entry, elapsed);
        for (int i = 0; i < samples; i++)
        {
            double time = elapsed + (samples > 1 ? seconds * i / (samples - 1) : 0f);
            offsets[i] = SampleCom(entry, time) - origin;
            rotations[i] = SampleRot(entry, time);
        }
        return true;
    }

    // The cached path itself, for callers that test it against something (the hit warning): the pose and velocity `ahead` seconds
    // from now.
    public bool TryGetPose(Structure structure, float ahead, out Vector3 com, out Quaternion rotation, out Vector3 velocity)
    {
        com = default;
        rotation = Quaternion.identity;
        velocity = default;
        if (!Ready(structure, ahead, out var entry, out double elapsed))
            return false;
        com = SampleCom(entry, elapsed + ahead);
        rotation = SampleRot(entry, elapsed + ahead);
        velocity = SampleVel(entry, elapsed + ahead);
        return true;
    }

    // Poses every `step` seconds from now to `seconds` ahead (inclusive), for testing the path against something.
    public bool TryGetPoses(Structure structure, float seconds, float step, List<(Vector3 Com, Quaternion Rotation, Vector3 Velocity)> poses)
    {
        poses.Clear();
        if (!Ready(structure, seconds, out var entry, out double elapsed))
            return false;
        for (float ahead = 0f; ahead <= seconds + 1e-4f; ahead += step)
            poses.Add((SampleCom(entry, elapsed + ahead), SampleRot(entry, elapsed + ahead), SampleVel(entry, elapsed + ahead)));
        return true;
    }

    private bool Ready(Structure structure, float seconds, out Entry entry, out double elapsed)
    {
        entry = null!;
        elapsed = 0;
        if (unavailable || structure == null)
            return false;
        if (Time.frameCount != frame)
        {
            frame = Time.frameCount;
            frameStart = System.Diagnostics.Stopwatch.GetTimestamp();
            Prune();
        }

        var body = structure.Rigidbody;
        if (body == null || body.isKinematic || structure.PhysicsFrozen || structure.IsInPool)
            return false;
        int id = structure.GetInstanceID();
        double now = Time.fixedTimeAsDouble;
        var live = new PredictionState(body.position, body.rotation, body.worldCenterOfMass, body.linearVelocity, body.angularVelocity);

        if (!entries.TryGetValue(id, out entry!))
        {
            if (entries.Count >= MaxEntries)
                return false;
            entries[id] = entry = new Entry { Source = structure };
            Restart(entry, live, body, now);
        }
        entry.LastSeenFrame = Time.frameCount;

        elapsed = now - entry.StartFixed;
        if (elapsed >= 0 && entry.Steps * Dt >= elapsed)
        {
            // The cache covers the present. It must agree with the live structure.
            var expected = SampleCom(entry, elapsed);
            float angle = Quaternion.Angle(SampleRot(entry, elapsed), live.Rotation);
            if ((expected - live.Com).sqrMagnitude > PositionTolerance * PositionTolerance || angle > RotationToleranceDegrees)
            {
                if (now - entry.LastRestart > 0.1)
                {
                    Restarts++;
                    Restart(entry, live, body, now);
                    elapsed = 0;
                }
            }
        }
        else if (elapsed > entry.Steps * Dt)
        {
            // The cache ran out before it was topped up (the budget was spent on other things).
            Restart(entry, live, body, now);
            elapsed = 0;
        }

        int target = Math.Min(MaxSteps, (int)Math.Ceiling((elapsed + seconds + LeadSeconds) / Dt));
        Advance(entry, target);
        return entry.Steps * Dt >= elapsed + seconds;
    }

    private void Restart(Entry entry, PredictionState live, Rigidbody body, double now)
    {
        entry.StartFixed = now;
        entry.LastRestart = now;
        entry.Start = entry.Last = live;
        entry.OriginInBody = Quaternion.Inverse(live.Rotation) * (live.Position - live.Com);
        entry.Com.Clear();
        entry.Rot.Clear();
        entry.Vel.Clear();
        entry.Com.Add(live.Com);
        entry.Rot.Add(live.Rotation);
        entry.Vel.Add(live.Velocity);
    }

    // Steps the structure's proxy in the private scene until the cache holds `target` steps or the frame's budget is used.
    private void Advance(Entry entry, int target)
    {
        if (entry.Steps >= target)
            return;
        if (Elapsed() > BudgetMicros)
            return;
        try
        {
            if (scene == null)
                scene = new PredictionScene(logger);
            if (!scene.Create())
            {
                unavailable = true;
                return;
            }
            var proxy = scene.ProxyFor(entry.Source);
            if (proxy == null)
            {
                entries.Remove(entry.Source.GetInstanceID());
                return;
            }
            // Clone the map where this structure is going, a few cells per call: along a ballistic guess of its path and under it.
            int budget = 3;
            foreach (float ahead in new[] { 0f, 0.5f, 1f, 2f })
            {
                var point = entry.Last.Com + entry.Last.Velocity * ahead + 0.5f * ahead * ahead * Physics.gravity;
                budget -= scene.EnsureAround(point, budget);
                if (budget > 0 && (ahead == 0f || ahead == 1f) && Physics.Raycast(point, Vector3.down, out var floor, 60f, ~0, QueryTriggerInteraction.Ignore))
                    budget -= scene.EnsureAround(floor.point + Vector3.up * 0.1f, budget);
            }

            proxy.Reset(entry.Last);
            while (entry.Steps < target && Elapsed() <= BudgetMicros)
            {
                scene.Step(Dt);
                var body = proxy.Body;
                var com = body.worldCenterOfMass;
                var rotation = body.rotation;
                entry.Com.Add(com);
                entry.Rot.Add(rotation);
                entry.Vel.Add(body.linearVelocity);
                entry.Last = new PredictionState(com + rotation * entry.OriginInBody, rotation, com, body.linearVelocity,
                    body.angularVelocity);
            }
            proxy.Park();
        }
        catch (Exception error)
        {
            logger.Warning($"Released-structure prediction failed: {error.Message}");
            unavailable = true;
        }
    }

    private double Elapsed() => (System.Diagnostics.Stopwatch.GetTimestamp() - frameStart) * 1e6 / System.Diagnostics.Stopwatch.Frequency;

    private static Vector3 SampleCom(Entry entry, double seconds)
    {
        double f = Math.Clamp(seconds / Dt, 0, entry.Steps);
        int low = (int)f;
        int high = Math.Min(entry.Steps, low + 1);
        return Vector3.Lerp(entry.Com[low], entry.Com[high], (float)(f - low));
    }

    private static Quaternion SampleRot(Entry entry, double seconds)
    {
        double f = Math.Clamp(seconds / Dt, 0, entry.Steps);
        int low = (int)f;
        int high = Math.Min(entry.Steps, low + 1);
        return Quaternion.Slerp(entry.Rot[low], entry.Rot[high], (float)(f - low));
    }

    private static Vector3 SampleVel(Entry entry, double seconds)
    {
        double f = Math.Clamp(seconds / Dt, 0, entry.Steps);
        int low = (int)f;
        int high = Math.Min(entry.Steps, low + 1);
        return Vector3.Lerp(entry.Vel[low], entry.Vel[high], (float)(f - low));
    }
}

// Puts the engine-backed paths of released structures into the HUD scene's outputs.
internal static class ReleasedPaths
{
    private static Vector3[] offsets = new Vector3[FighterFlightPath.PathSamples];
    private static Quaternion[] rotations = new Quaternion[FighterFlightPath.PathSamples];

    // A structure that is not held or flicked follows the cached engine path. The first predicted contact with the player's capsule is
    // reported in ContactSeconds: what happens after that depends on the hit, which the cache does not know.
    public static void Apply(ReleasedPredictor predictor, IReadOnlyList<HudHeldStructure> items, IReadOnlyList<PathStructure2> bodies,
        PathOutputs outputs, float seconds, System.Numerics.Vector3 playerStart)
    {
        int samples = outputs.Player.Length;
        if (offsets.Length < samples)
        {
            offsets = new Vector3[samples];
            rotations = new Quaternion[samples];
        }
        int next = 0;
        foreach (var item in items)
        {
            if (item.Mass <= 0f)
                continue;
            int i = next++;
            if (item.Hold is not null || item.Hold2 is not null || item.Flick is not null || item.Source == null)
                continue;
            if (!predictor.TryGetPath(item.Source, seconds, samples, offsets, rotations))
                continue;

            var start = bodies[i].Center;
            float reach = PathScene.PlayerRadius + ModifierPathModel.ContactExtentScale * item.ContactExtent;
            int end = samples;
            bool outside = false;
            for (int k = 0; k < samples && end == samples; k++)
            {
                float distance = CapsuleDistance(outputs.Player[k] + playerStart, start + new System.Numerics.Vector3(offsets[k].x, offsets[k].y, offsets[k].z));
                if (distance >= reach)
                    outside = true;
                else if (outside)
                    end = k;
            }
            // The contact time goes to the scene, which cuts every path at its first impact.
            if (end < samples)
                outputs.ContactSeconds[i] = seconds * end / Math.Max(1, samples - 1);
            for (int k = 0; k < samples; k++)
            {
                var offset = offsets[k];
                outputs.Structures[i][k] = new System.Numerics.Vector3(offset.x, offset.y, offset.z);
                var turn = rotations[k];
                outputs.Rotations[i][k] = new System.Numerics.Quaternion(turn.x, turn.y, turn.z, turn.w);
            }
        }
    }

    private static float CapsuleDistance(System.Numerics.Vector3 capsuleCenter, System.Numerics.Vector3 point)
    {
        float half = PathScene.PlayerHalfLength;
        float y = Math.Clamp(point.Y - capsuleCenter.Y, -half, half);
        return (point - new System.Numerics.Vector3(capsuleCenter.X, capsuleCenter.Y + y, capsuleCenter.Z)).Length();
    }
}
