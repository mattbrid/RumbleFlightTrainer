using UnityEngine;
using NVector3 = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;

namespace RumbleFlightTrainer;

// Smooth drawing of the predicted scene between runs.
//
// A run starts from the physics step it was made on, so its paths are a timeline from that step's time. Drawing samples that
// timeline at the render time, so the paths start where you and the structures are now and slide along smoothly between ticks
// instead of stepping at the physics rate. A new run would still change the shape at once, from small changes in the velocities
// it starts from, so for one run interval after it the drawing blends from the previous run to the new one.
internal sealed partial class FlightHudView
{
    private sealed class SceneRun
    {
        public float Time;
        public float Seconds;
        public NVector3 Center;
        public NVector3[] Player = Array.Empty<NVector3>();
        public readonly Dictionary<StructureKey, RunStructure> Structures = new();
    }

    private sealed class RunStructure
    {
        public NVector3 Center;
        public NVector3[] Positions = Array.Empty<NVector3>();
        public NQuaternion[] Rotations = Array.Empty<NQuaternion>();
        // Seconds from the run's start where the drawn path stops: the scene length, a released structure's window or its impact.
        public float End;
    }

    private SceneRun? currentRun;
    private SceneRun? previousRun;
    private SceneRun? spareRun;

    private void ClearRuns()
    {
        spareRun ??= previousRun ?? currentRun;
        currentRun = null;
        previousRun = null;
    }

    // Keeps this run's raw timelines (before paths are cut and resampled for drawing). The oldest run's arrays are reused.
    private SceneRun RecordRun(PathOutputs outputs, NVector3 center, float seconds)
    {
        var run = spareRun ?? new SceneRun();
        spareRun = previousRun;
        previousRun = currentRun;
        currentRun = run;
        run.Time = UnityEngine.Time.fixedTime;
        run.Seconds = seconds;
        run.Center = center;
        Copy(outputs.Player, ref run.Player);
        var stale = run.Structures.Keys.ToList();
        for (int i = 0; i < sceneBodies.Count && i < outputs.Structures.Length; i++)
        {
            var key = sceneBodies[i].Key;
            stale.Remove(key);
            if (!run.Structures.TryGetValue(key, out var structure))
                run.Structures[key] = structure = new RunStructure();
            structure.Center = sceneBodies[i].Center;
            structure.End = seconds;
            Copy(outputs.Structures[i], ref structure.Positions);
            Copy(outputs.Rotations[i], ref structure.Rotations);
        }
        foreach (var key in stale)
            run.Structures.Remove(key);
        return run;

        static void Copy<T>(T[] source, ref T[] target)
        {
            if (target.Length != source.Length)
                target = new T[source.Length];
            Array.Copy(source, target, source.Length);
        }
    }

    // How far the drawing has moved from the previous run to the current one: 0 at the new run, 1 one run interval later.
    private float RunBlend()
    {
        if (currentRun is not { } current || previousRun is not { } previous)
            return 1f;
        float gap = Mathf.Max(UnityEngine.Time.fixedDeltaTime, current.Time - previous.Time);
        return Mathf.Clamp01((UnityEngine.Time.time - current.Time) / gap);
    }

    // Where the run puts you `ahead` seconds after now.
    private static NVector3 RunPlayer(SceneRun run, float ahead) =>
        run.Center + Sample(run.Player, run.Seconds, UnityEngine.Time.time - run.Time + ahead);

    private NVector3 SmoothPlayer(float ahead)
    {
        var current = RunPlayer(currentRun!, ahead);
        float blend = RunBlend();
        return blend >= 1f || previousRun is null ? current : NVector3.Lerp(RunPlayer(previousRun, ahead), current, blend);
    }

    // A structure's pose `ahead` seconds after now, and how many seconds of its drawn path are left from now.
    private bool SmoothStructure(StructureKey key, float ahead, out NVector3 position, out NQuaternion rotation, out float remaining)
    {
        position = default;
        rotation = NQuaternion.Identity;
        remaining = 0f;
        if (currentRun is not { } current || !current.Structures.TryGetValue(key, out var structure))
            return false;
        float now = UnityEngine.Time.time - current.Time;
        remaining = structure.End - now;
        position = structure.Center + Sample(structure.Positions, current.Seconds, now + ahead);
        rotation = SampleRotation(structure.Rotations, current.Seconds, now + ahead);
        float blend = RunBlend();
        if (blend < 1f && previousRun is { } previous && previous.Structures.TryGetValue(key, out var before))
        {
            float then = UnityEngine.Time.time - previous.Time + ahead;
            position = NVector3.Lerp(before.Center + Sample(before.Positions, previous.Seconds, then), position, blend);
            rotation = NQuaternion.Slerp(SampleRotation(before.Rotations, previous.Seconds, then), rotation, blend);
        }
        return true;
    }

    // Linear in time along the samples, which cover `seconds`. Before the start it continues the first segment; past the end it holds.
    private static NVector3 Sample(NVector3[] samples, float seconds, float time)
    {
        int count = samples.Length;
        if (count == 0)
            return NVector3.Zero;
        if (count == 1 || seconds <= 0f)
            return samples[0];
        float f = Mathf.Min(time / seconds * (count - 1), count - 1);
        int low = Mathf.Clamp(Mathf.FloorToInt(f), 0, count - 2);
        return NVector3.Lerp(samples[low], samples[low + 1], f - low);
    }

    private static NQuaternion SampleRotation(NQuaternion[] samples, float seconds, float time)
    {
        int count = samples.Length;
        if (count == 0)
            return NQuaternion.Identity;
        if (count == 1 || seconds <= 0f)
            return samples[0];
        float f = Mathf.Clamp(time / seconds * (count - 1), 0f, count - 1);
        int low = Mathf.Min(Mathf.FloorToInt(f), count - 2);
        return NQuaternion.Slerp(samples[low], samples[low + 1], f - low);
    }

    // Fills `offsets` with a path from now over `length` seconds, relative to its first point, which is returned.
    private NVector3 SmoothPlayerPath(float length, NVector3[] offsets)
    {
        var start = SmoothPlayer(0f);
        for (int i = 0; i < offsets.Length; i++)
            offsets[i] = SmoothPlayer(length * i / Math.Max(1, offsets.Length - 1)) - start;
        return start;
    }

    // Positions only, with the run lookups done once: this runs for every drawn structure path every frame.
    private bool SmoothStructurePath(StructureKey key, float length, NVector3[] offsets, out NVector3 start)
    {
        start = default;
        if (currentRun is not { } current || !current.Structures.TryGetValue(key, out var structure))
            return false;
        float now = UnityEngine.Time.time - current.Time;
        length = Mathf.Min(length, structure.End - now);
        if (length < 0.04f)
            return false;
        float blend = RunBlend();
        RunStructure? before = null;
        float then = 0f;
        if (blend < 1f && previousRun is { } previous && previous.Structures.TryGetValue(key, out before))
            then = UnityEngine.Time.time - previous.Time;
        for (int i = 0; i < offsets.Length; i++)
        {
            float ahead = length * i / Math.Max(1, offsets.Length - 1);
            var point = structure.Center + Sample(structure.Positions, current.Seconds, now + ahead);
            if (before is not null)
                point = NVector3.Lerp(before.Center + Sample(before.Positions, previousRun!.Seconds, then + ahead), point, blend);
            if (i == 0)
                start = point;
            offsets[i] = point - start;
        }
        return true;
    }
}
