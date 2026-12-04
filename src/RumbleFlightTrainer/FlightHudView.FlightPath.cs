using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    // Line widths elsewhere are tuned for the 0.84 m HUD plane.
    private const float HudPlaneMeters = 0.84f;

    private readonly bool showFlightPath;
    private readonly FlightPathStyle flightPathStyle;
    private readonly VelocityReticleStyle velocityStyle;
    private readonly bool showHeld;
    private readonly HeldStructureStyle heldStyle;
    private Transform? flightPathMarker;
    private HudLine? flightPathLine;
    private bool flightPathShown;
    private readonly List<HudLine> heldMarkers = new();
    private readonly List<HudLine?> heldPaths = new();
    private readonly Dictionary<StructureKey, bool> heldShown = new();
    private readonly List<StructureKey> heldStale = new();
    private readonly System.Numerics.Vector3[] pathOffsets = new System.Numerics.Vector3[FighterFlightPath.PathSamples];
    private readonly System.Numerics.Vector3[] scenePlayerOffsets = new System.Numerics.Vector3[FighterFlightPath.PathSamples];
    private readonly Dictionary<StructureKey, System.Numerics.Vector3[]> sceneStructureOffsets = new();
    private bool scenePlayerValid;
    private readonly System.Numerics.Vector3[] smoothOffsets = new System.Numerics.Vector3[FighterFlightPath.PathSamples];
    private Vector3[] pathPoints = new Vector3[FighterFlightPath.PathSamples];

    private void DrawFlightPath(Transform headset, HudMotionSample? motion, Vector3? playerCenter,
        HitWarningMotion? playerPath)
    {
        var direction = motion is { } sample ? FighterFlightPath.Direction(sample.LinearVelocityWorld) : null;
        flightPathShown = direction is not null &&
            FighterFlightPath.IsMoving(motion?.SpeedMetersPerSecond, flightPathShown);
        if (!flightPathShown || direction is not { } travel)
        {
            HideFlightPath();
            return;
        }

        // Project from the middle of the body. Fall back to the headset if the body center is unavailable.
        Vector3 origin = playerCenter ?? headset.position;
        // With the physics HUD option on, your path draws around the capsule there instead of on you.
        Vector3? hudOrigin = null;
        if (heldStyle.InPhysicsHud)
            hudOrigin = origin;
        // From the scene timeline at render time, so the path starts where you are now and moves smoothly between ticks.
        Vector3 pathOrigin = origin;
        bool smooth = scenePlayerValid && currentRun is not null && flightPathStyle.ShowPredictedPath;
        if (smooth)
        {
            pathOrigin = ToUnity(SmoothPlayerPath(flightPathStyle.PredictedPathSeconds, smoothOffsets));
            if (hudOrigin is not null)
                hudOrigin = pathOrigin;
        }
        DrawPredictedPath(ref flightPathLine, flightPathStyle.ShowPredictedPath, playerPath, pathOrigin,
            flightPathStyle.PredictedPathSeconds, hitbox, flightPathStyle.PathWidth, flightPathStyle.PathOutlineWidth,
            hudOrigin, smooth ? smoothOffsets : scenePlayerValid ? scenePlayerOffsets : null);
        var world = new Vector3(travel.X, travel.Y, travel.Z);
        // The reticle always sits in the world, even when the path draws in the physics HUD.
        if (!velocityStyle.ShowReticle ||
            !TryPlaceReticle(headset, origin, world, velocityStyle.DistanceMeters, out var position, out var rotation))
        {
            // Keep the hysteresis state so the marker returns as soon as the gaze reaches it.
            HideReticle();
            return;
        }

        var marker = flightPathMarker ??= CreateFlightPathMarker();
        marker.SetPositionAndRotation(position, rotation);
        if (!marker.gameObject.activeSelf)
            marker.gameObject.SetActive(true);
    }

    // The reticle sits `distance` from `origin` along `travel`. Gaze and facing are judged from the headset.
    private static bool TryPlaceReticle(Transform headset, Vector3 origin, Vector3 travel, float distance,
        out Vector3 position, out Quaternion rotation)
    {
        position = origin + travel * distance;
        rotation = Quaternion.identity;
        Vector3 toReticle = position - headset.position;
        float length = toReticle.magnitude;
        if (!float.IsFinite(length) || length < 0.05f)
            return false;
        Vector3 view = toReticle / length;
        if (!FighterFlightPath.InView(ToNumerics(view), ToNumerics(headset.forward)))
            return false;

        // Face the headset with the wings level. Near vertical sight lines borrow the headset's up instead.
        Vector3 up = Mathf.Abs(view.y) > 0.995f ? headset.up : Vector3.up;
        rotation = Quaternion.LookRotation(view, up);
        return true;
    }

    // One polyline from the center of mass along the predicted motion. Width follows the HUD plane convention.
    private void DrawPredictedPath(ref HudLine? line, bool enabled, HitWarningMotion? motion, Vector3 origin,
        float seconds, Material color, float width, float outline, Vector3? hudOrigin = null,
        System.Numerics.Vector3[]? precomputed = null)
    {
        if (!enabled || motion is not { } predicted)
        {
            if (line is not null)
                line.Enabled = false;
            return;
        }

        if (line is null)
        {
            // The scaled physics HUD already sits on the HUD plane, so its strokes use the configured widths directly. In the world,
            // widths are measured at the default reticle distance, so the Velocity tab's distances do not change path strokes.
            float scale = hudOrigin is null
                ? FighterFlightPath.ApparentScale(FighterFlightPath.DistanceMeters.Default) / HudPlaneMeters : 1f;
            line = Line(root.transform, "Predicted path", color, width * scale, outline * scale, DrawOrder.InstrumentLines,
                new Vector3[FighterFlightPath.PathSamples]);
        }
        if (precomputed is not null)
            precomputed.CopyTo(pathOffsets, 0);
        else
            FighterFlightPath.SamplePath(predicted, seconds, pathOffsets);
        Vector3 start = hudOrigin is { } reference ? (origin - reference) * PhysicsPlacementScale : Vector3.zero;
        for (int i = 0; i < pathOffsets.Length; i++)
        {
            var offset = pathOffsets[i];
            var local = new Vector3(offset.X, offset.Y, offset.Z);
            // Physics HUD offsets scale down around the player. The line is not cut at the HUD's edge, so a long path stays whole.
            // The anchor's yaw cancels the view rotation used for the other contact geometry, so offsets stay world-aligned.
            pathPoints[i] = hudOrigin is null ? origin + local : anchor.position + start + local * PhysicsPlacementScale;
        }
        line.SetPositions(pathPoints, pathOffsets.Length);
        line.Material = color;
        line.Enabled = true;
    }

    private void HideFlightPath()
    {
        HideReticle();
        if (flightPathLine is not null)
            flightPathLine.Enabled = false;
    }

    private void HideReticle()
    {
        if (flightPathMarker != null && flightPathMarker.gameObject.activeSelf)
            flightPathMarker.gameObject.SetActive(false);
    }

    private static System.Numerics.Vector3 ToNumerics(Vector3 value) => new(value.x, value.y, value.z);

    private Transform CreateFlightPathMarker()
    {
        var marker = Child(root.transform, "Flight path marker").transform;
        var color = ColorMaterial(hitbox.shader, ToColor(velocityStyle.LineColor));
        float scale = FighterFlightPath.ApparentScale(velocityStyle.DistanceMeters);
        float radius = velocityStyle.SizeMeters * scale;
        float width = velocityStyle.LineWidth * scale / HudPlaneMeters;
        float outline = velocityStyle.LineOutlineWidth * scale / HudPlaneMeters;
        // A circle with a wing on each side and a fin above, the standard flight-path symbol.
        Stroke("Circle", Arc(radius, 32));
        Stroke("Left wing", new Vector3(-radius, 0f, 0f), new Vector3(-2f * radius, 0f, 0f));
        Stroke("Right wing", new Vector3(radius, 0f, 0f), new Vector3(2f * radius, 0f, 0f));
        Stroke("Fin", new Vector3(0f, radius, 0f), new Vector3(0f, 1.6f * radius, 0f));
        return marker;

        void Stroke(string name, params Vector3[] points) =>
            Line(marker, name, color, width, outline, DrawOrder.InstrumentLines, points);
    }

    private System.Numerics.Vector3 smoothStart;

    private void DrawHeldStructures(Transform headset, IReadOnlyList<HudHeldStructure>? held, Vector3? playerCenter)
    {
        int circles = 0;
        int paths = 0;
        if (held is not null)
        {
            foreach (var item in held)
            {
                var velocity = item.VelocityWorld;
                var direction = FighterFlightPath.Direction(new Vec3(velocity.x, velocity.y, velocity.z));
                heldShown.TryGetValue(item.Key, out bool wasShown);
                bool moving = direction is not null && FighterFlightPath.IsMoving(velocity.magnitude, wasShown);
                heldShown[item.Key] = moving;
                if (!moving || direction is not { } travel)
                    continue;

                // The path projects from the structure itself, or from its place in the physics HUD when that setting is on.
                var color = StructureMaterial(item.Key);
                Vector3? hudOrigin = null;
                if (heldStyle.InPhysicsHud)
                    hudOrigin = currentRun is not null ? ToUnity(SmoothPlayer(0f)) : playerCenter.HasValue ? playerCenter.Value : headset.position;
                bool hasTimeline = currentRun is not null && currentRun.Structures.ContainsKey(item.Key);
                bool smooth = hasTimeline && SmoothStructurePath(item.Key, heldStyle.PredictedPathSeconds, smoothOffsets, out smoothStart);
                if (heldStyle.ShowPredictedPath && (smooth || !hasTimeline &&
                    !(sceneStructureHorizon.TryGetValue(item.Key, out float reach) && reach < 0.04f)))
                {
                    if (paths == heldPaths.Count)
                        heldPaths.Add(null);
                    var path = heldPaths[paths];
                    DrawPredictedPath(ref path, true, item.Motion, smooth ? ToUnity(smoothStart) : item.CenterWorld, heldStyle.PredictedPathSeconds,
                        color, heldStyle.PathWidth, heldStyle.PathOutlineWidth, hudOrigin,
                        smooth ? smoothOffsets : sceneStructureOffsets.GetValueOrDefault(item.Key));
                    heldPaths[paths++] = path;
                }

                // The circle always sits in the world on the structure's velocity, never in the physics HUD.
                var world = new Vector3(travel.X, travel.Y, travel.Z);
                if (!velocityStyle.HeldShowReticle ||
                    !TryPlaceReticle(headset, item.CenterWorld, world, velocityStyle.HeldDistanceMeters, out var position, out var rotation))
                    continue;

                if (circles == heldMarkers.Count)
                    heldMarkers.Add(CreateHeldMarker());
                var circle = heldMarkers[circles++];
                circle.Material = color;
                circle.Transform.SetPositionAndRotation(position, rotation);
                circle.Enabled = true;
            }
        }

        for (int i = circles; i < heldMarkers.Count; i++)
            heldMarkers[i].Enabled = false;
        for (int i = paths; i < heldPaths.Count; i++)
            if (heldPaths[i] is { } unused)
                unused.Enabled = false;

        heldStale.Clear();
        foreach (var key in heldShown.Keys)
            if (held is null || !held.Any(item => item.Key == key))
                heldStale.Add(key);
        foreach (var key in heldStale)
            heldShown.Remove(key);
    }

    private HudLine CreateHeldMarker()
    {
        float scale = FighterFlightPath.ApparentScale(velocityStyle.HeldDistanceMeters);
        float radius = velocityStyle.HeldSizeMeters * scale;
        float width = velocityStyle.HeldLineWidth * scale / HudPlaneMeters;
        float outline = velocityStyle.HeldLineOutlineWidth * scale / HudPlaneMeters;
        return Line(root.transform, "Held structure marker", structureMaterials[0], width, outline,
            DrawOrder.InstrumentLines, Arc(radius, 32));
    }

    private PathOutputs? sceneOutputs;
    // The scene run's first 0.4 s at 0.02 s steps, for the hit warning (see RunScene). Null when the scene did not run this frame.
    private PathOutputs? sceneWarningOutputs;
    private const float WarningSeconds = 0.4f;
    private const int WarningSamples = 21;
    private readonly List<ProjectionBody> sceneBodies = new();
    private float sceneSeconds;
    private System.Numerics.Vector3 sceneCenter;

    private readonly record struct ProjectionBody(StructureKey Key, System.Numerics.Vector3 Center, System.Numerics.Vector3 HalfExtents, bool Sphere,
        System.Numerics.Vector3[][]? Wire, System.Numerics.Quaternion Rotation, float ContactExtent = 0f, bool InContact = false,
        bool Released = false, float Age = 0f, float Retain = 0f);

    // Where a structure's predicted path ends because it hits the player hard enough to break.
    // The structure's and the player's offsets at the impact are kept, because the drawn path may be cut shorter than the impact.
    private readonly record struct SceneImpact(float Seconds, bool Player, System.Numerics.Vector3 StructureOffset,
        System.Numerics.Quaternion StructureRotation, System.Numerics.Vector3 PlayerOffset);

    // The predicted impact looks at least this far ahead, whatever the path settings are.
    private const float ImpactLookAheadSeconds = 0.5f;

    // How far each structure's path reaches (the whole scene, the time left in a released structure's window, or its first impact).
    private readonly List<float> sceneHorizons = new();
    private readonly List<SceneImpact?> sceneImpacts = new();
    private readonly List<HudHeldStructure?> sceneItems = new();
    private readonly Dictionary<StructureKey, float> sceneStructureHorizon = new();


    private readonly List<PathStructure2> sceneRunBodies = new();
    private readonly List<PathStructure2> warningRunBodies = new();

    // One run of the model over the player and the held, flicked and coasting structures (PathScene2: floor and structure contacts,
    // real hulls), then the engine path for released structures and any override from another mod.
    private PathOutputs RunScene(IReadOnlyList<HudHeldStructure>? held, List<PathStructure2> bodies, Vector3 center, HitWarningMotion motion,
        IPathWorld? pathWorld, float seconds, int samples, bool withWarningOutputs = false)
    {
        bodies.Clear();
        if (held is not null)
            foreach (var item in held)
                if (item.Mass > 0f)
                    bodies.Add(new PathStructure2(ToNumerics(item.CenterWorld), ToNumerics(item.VelocityWorld), item.Mass,
                        item.ContactExtent, item.Hold, item.Flick, item.Rotation, ToNumerics(item.AngularVelocity),
                        item.Inertia, item.Sphere && item.Hull is null, ToNumerics(item.HalfExtents), item.Grounded, item.InContact,
                        item.Material, item.Hull, item.Hold2, ToNumerics(item.Acceleration), ToNumerics(item.AngularAcceleration),
                        item.HasAcceleration));
        // A grounded player has no gravity in the motion sample.
        bool grounded = motion.Acceleration.Y > -1f;
        var outputs = new PathOutputs(bodies.Count, samples);
        // The hit warning reads the first 0.4 s of this same run, one sample per step, instead of running the scene again.
        var fine = withWarningOutputs ? new PathOutputs(bodies.Count, WarningSamples) : null;
        PathScene2.Run(new PathPlayer(ToNumerics(center), motion.Velocity, grounded, !motion.NoMovementInput),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bodies), pathWorld, seconds, outputs, fine: fine);
        if (held is not null && ReleasedPredictor.Active is { } released)
        {
            ReleasedPaths.Apply(released, held, bodies, outputs, seconds, ToNumerics(center));
            if (fine is not null)
                ReleasedPaths.Apply(released, held, bodies, fine, WarningSeconds, ToNumerics(center));
        }
        if (withWarningOutputs)
            sceneWarningOutputs = fine;
        return outputs;
    }

    // The hit warning tests every tracked structure along its own predicted path, over 0.4 s with one sample every 0.02 s, made with
    // the same model as the paths the HUD draws.
    private void TestPredictedHits(IReadOnlyList<HudHeldStructure>? held, Vector3? playerCenter, HitWarningMotion? playerPath,
        IPathWorld? pathWorld, Action<IReadOnlyList<HudHeldStructure>, PathOutputs, float>? predictedHits)
    {
        if (predictedHits is null || held is null || held.Count == 0 || playerCenter is not { } center || playerPath is not { } motion)
            return;
        // The scene run of this frame already holds the first 0.4 s. Without it (the scene did not run) the warning runs its own.
        var outputs = sceneWarningOutputs ?? RunScene(held, warningRunBodies, center, motion, pathWorld, WarningSeconds, WarningSamples);
        predictedHits(held, outputs, WarningSeconds);
    }

    // One simulation of the player and every held, flicked or coasting structure, so each path reflects the others.
    private void ComputeScene(IReadOnlyList<HudHeldStructure>? held, Vector3? playerCenter, HitWarningMotion? playerPath,
        IPathWorld? pathWorld, Func<HudHeldStructure, PathOutputs, int, float, float?>? impactFinder)
    {
        bool wantPlayer = showFlightPath && flightPathStyle.ShowPredictedPath;
        bool wantHeld = heldStyle.ShowPredictedPath;
        bool wantProjections = showFlightPath && flightPathStyle.ShowProjections;
        // A predicted impact is always looked for while a structure is held, flicked or just released.
        bool wantImpacts = held is { Count: > 0 };
        bool wanted = (wantPlayer || wantHeld || wantProjections || wantImpacts) && playerCenter.HasValue && playerPath.HasValue;

        // The model's inputs change only on physics ticks, so it runs at most once per tick, or once every few ticks as set.
        // In between, drawing follows the runs' timelines (FlightHudView.SceneBlend.cs). A change in the set of
        // simulated structures runs it again at once, because the hit warning reads the outputs by position in that set.
        int tick = PhysicsTick();
        if (wanted && scenePlayerValid && tick >= sceneTick && tick - sceneTick < flightPathStyle.PredictionIntervalTicks &&
            SameSceneItems(held))
            return;
        sceneTick = tick;
        projectionStale = true;
        sceneHeldKeys.Clear();
        if (held is not null)
            foreach (var item in held)
                sceneHeldKeys.Add((item.Key, item.Mass > 0f));

        scenePlayerValid = false;
        sceneOutputs = null;
        sceneWarningOutputs = null;
        sceneStructureOffsets.Clear();
        sceneStructureHorizon.Clear();
        sceneHorizons.Clear();
        sceneImpacts.Clear();
        sceneBodies.Clear();
        sceneItems.Clear();
        if (!wanted || playerCenter is not { } center || playerPath is not { } motion)
        {
            ClearRuns();
            return;
        }

        // Structures that were just held or flicked keep coasting under the same floor and rotation rules.
        if (held is not null)
            foreach (var item in held)
                if (item.Mass > 0f)
                {
                    sceneItems.Add(item);
                    sceneBodies.Add(new ProjectionBody(item.Key, ToNumerics(item.CenterWorld), ToNumerics(item.HalfExtents), item.Sphere,
                        item.Wire, item.Rotation == default ? System.Numerics.Quaternion.Identity : item.Rotation, item.ContactExtent,
                        item.InContact, item.Hold is null && item.Hold2 is null && item.Flick is null, item.Age, item.Retain));
                }
        // Every path and projection comes from one simulation. It runs as far as the longest drawn path or the impact look-ahead,
        // and each path is then cut to its own setting (the impact keeps its own copy of where it happens).
        float playerShown = wantPlayer || wantProjections ? flightPathStyle.PredictedPathSeconds : 0f;
        float structuresShown = Mathf.Max(wantHeld ? heldStyle.PredictedPathSeconds : 0f,
            wantProjections ? flightPathStyle.PredictedPathSeconds : 0f);
        float seconds = Mathf.Max(Mathf.Max(playerShown, structuresShown), wantImpacts ? ImpactLookAheadSeconds : 0f);
        var outputs = RunScene(held, sceneRunBodies, center, motion, pathWorld, seconds, FighterFlightPath.PathSamples,
            withWarningOutputs: seconds >= WarningSeconds - 1e-3f);
        scenePlayerValid = true;
        sceneOutputs = outputs;
        sceneCenter = ToNumerics(center);
        var run = RecordRun(outputs, sceneCenter, seconds);
        LimitPaths(outputs, seconds, structuresShown, sceneItems, impactFinder);
        for (int i = 0; i < sceneBodies.Count && i < sceneHorizons.Count; i++)
            if (run.Structures.TryGetValue(sceneBodies[i].Key, out var timeline))
                timeline.End = sceneHorizons[i];
        // The drawn scene is as long as its longest path, and the player's samples are spread over that length.
        float drawn = playerShown;
        for (int i = 0; i < sceneHorizons.Count; i++)
            drawn = Mathf.Max(drawn, sceneHorizons[i]);
        sceneSeconds = drawn;
        ResamplePlayer(outputs.Player, scenePlayerOffsets, seconds, playerShown);
        ResamplePlayer(outputs.Player, outputs.Player, seconds, drawn);
        for (int i = 0; i < sceneBodies.Count; i++)
        {
            sceneStructureOffsets[sceneBodies[i].Key] = outputs.Structures[i];
            sceneStructureHorizon[sceneBodies[i].Key] = sceneHorizons[i];
        }
    }

    private int sceneTick = int.MinValue;

    private static int PhysicsTick() => Mathf.RoundToInt(Time.fixedTime / Mathf.Max(1e-4f, Time.fixedDeltaTime));
    private readonly List<(StructureKey Key, bool Simulated)> sceneHeldKeys = new();

    private bool SameSceneItems(IReadOnlyList<HudHeldStructure>? held)
    {
        int count = held?.Count ?? 0;
        if (count != sceneHeldKeys.Count)
            return false;
        for (int i = 0; i < count; i++)
            if (held![i].Key != sceneHeldKeys[i].Key || held[i].Mass > 0f != sceneHeldKeys[i].Simulated)
                return false;
        return true;
    }


    // Spreads the first `length` seconds of `source` (sampled over `seconds`) evenly over `target`.
    private static void ResamplePlayer(System.Numerics.Vector3[] source, System.Numerics.Vector3[] target, float seconds, float length)
    {
        int samples = Math.Min(source.Length, target.Length);
        var copy = (System.Numerics.Vector3[])source.Clone();
        for (int s = 0; s < samples; s++)
        {
            float f = length <= 0f || seconds <= 0f ? 0f : Math.Min(1f, length / seconds) * s;
            int low = Math.Min(samples - 1, (int)f);
            int high = Math.Min(samples - 1, low + 1);
            target[s] = System.Numerics.Vector3.Lerp(copy[low], copy[high], f - low);
        }
    }

    // A released structure shows only the travel inside its window (the time it stays after the hold ends), not a fresh second ahead
    // each frame. A drawn path is cut to `shown` seconds and ends early at a hit that breaks the structure. Each path is resampled
    // over its own length, so it keeps full resolution. The impact is looked for over the whole run (at least the look-ahead), and
    // keeps where it happens even when the drawn path is shorter than that.
    private void LimitPaths(PathOutputs outputs, float seconds, float shown, IReadOnlyList<HudHeldStructure?> heldItems,
        Func<HudHeldStructure, PathOutputs, int, float, float?>? impactFinder)
    {
        for (int i = 0; i < sceneBodies.Count; i++)
        {
            var body = sceneBodies[i];
            float end = Math.Min(shown, seconds);
            float reach = seconds;
            SceneImpact? impact = null;
            if (body.Released)
            {
                float window = Math.Max(0f, body.Retain - body.Age);
                end = Math.Min(end, window);
                reach = Math.Min(reach, window);
            }

            // A hit on the player that the game counts, and so breaks the structure. A collision that does not break it is just flight,
            // and the path goes on. A structure that already carries the player (contact at time zero) has no impact to show.
            if (!body.InContact && impactFinder is not null && heldItems[i] is { } item &&
                impactFinder(item, outputs, i, seconds) is { } hitTime && hitTime > 0.03f && hitTime <= reach + 1e-3f)
            {
                var (offset, rotation) = StructureAt(outputs, i, seconds, hitTime);
                impact = new SceneImpact(hitTime, true, offset, rotation, PlayerAt(outputs, seconds, hitTime));
                end = Math.Min(end, hitTime);
            }
            ResamplePath(outputs, i, seconds, end);
            sceneHorizons.Add(end);
            sceneImpacts.Add(impact);
        }
    }

    private static (System.Numerics.Vector3, System.Numerics.Quaternion) StructureAt(PathOutputs outputs, int index, float seconds, float time)
    {
        var positions = outputs.Structures[index];
        var rotations = outputs.Rotations[index];
        float f = seconds <= 0f ? 0f : Math.Clamp(time / seconds, 0f, 1f) * (positions.Length - 1);
        int low = Math.Min(positions.Length - 1, (int)f);
        int high = Math.Min(positions.Length - 1, low + 1);
        float blend = f - low;
        return (System.Numerics.Vector3.Lerp(positions[low], positions[high], blend),
            System.Numerics.Quaternion.Slerp(rotations[low], rotations[high], blend));
    }

    private static System.Numerics.Vector3 PlayerAt(PathOutputs outputs, float seconds, float time)
    {
        var player = outputs.Player;
        float f = seconds <= 0f ? 0f : Math.Clamp(time / seconds, 0f, 1f) * (player.Length - 1);
        int low = Math.Min(player.Length - 1, (int)f);
        int high = Math.Min(player.Length - 1, low + 1);
        return System.Numerics.Vector3.Lerp(player[low], player[high], f - low);
    }

    private static void ResamplePath(PathOutputs outputs, int index, float seconds, float end)
    {
        if (end >= seconds - 1e-3f)
            return;
        int samples = outputs.Structures[index].Length;
        var positions = (System.Numerics.Vector3[])outputs.Structures[index].Clone();
        var rotations = (System.Numerics.Quaternion[])outputs.Rotations[index].Clone();
        var flags = (PathFlags[])outputs.Flags[index].Clone();
        for (int s = 0; s < samples; s++)
        {
            float f = end <= 0f ? 0f : end * s / Math.Max(1, samples - 1) / seconds * (samples - 1);
            int low = Math.Min(samples - 1, (int)f);
            int high = Math.Min(samples - 1, low + 1);
            float blend = f - low;
            outputs.Structures[index][s] = System.Numerics.Vector3.Lerp(positions[low], positions[high], blend);
            outputs.Rotations[index][s] = System.Numerics.Quaternion.Slerp(rotations[low], rotations[high], blend);
            outputs.Flags[index][s] = blend < 0.5f ? flags[low] : flags[high];
        }
    }
}
