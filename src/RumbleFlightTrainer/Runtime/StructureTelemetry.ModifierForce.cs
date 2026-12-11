using System.Text.Json;
using Il2CppRUMBLE.MoveSystem;
using UnityEngine;

namespace RumbleFlightTrainer;

internal readonly record struct HudHeldStructure(StructureKey Key, Vector3 CenterWorld, Vector3 VelocityWorld, HitWarningMotion Motion,
    ModifierDrive? Hold = null, ModifierDrive? Flick = null, float Mass = 0f, float ContactExtent = 0f,
    System.Numerics.Quaternion Rotation = default, Vector3 AngularVelocity = default, float Inertia = 1f, bool Sphere = false,
    Vector3 HalfExtents = default, bool Grounded = false, bool InContact = false, System.Numerics.Vector3[][]? Wire = null,
    PathMaterial? Material = null, ModifierDrive? Hold2 = null, Structure? Source = null, float Age = 0f, float Retain = 0f,
    PathHull? Hull = null, Vector3 Acceleration = default, Vector3 AngularAcceleration = default, bool HasAcceleration = false);

internal sealed partial class StructureTelemetry
{
    public bool ObserveHudModifierSteps { get; private set; }

    internal readonly record struct HudModifierStep(StructureTelemetry Owner, StructureKey Key, Rigidbody Body,
        IntPtr Routine, string Modifier, double FixedTime, float StepSeconds, Vector3 ForceBefore,
        Vector3 TorqueBefore = default, ModifierDrive? Drive = null);

    private readonly record struct HudModifierForce(IntPtr Routine, string Modifier, int BodyId, double FixedTime,
        double ObservedSeconds, float StepSeconds, Vector3 VelocityChange, bool Repeated, bool Continues);

    public HudModifierStep? BeginHudModifierStep(IntPtr routine, string modifier, IProcessor? processor,
        StackConfiguration? configuration, Structure? structure, Rigidbody? target,
        Func<ModifierDrive?>? readDrive = null)
    {
        if (Physics.simulationMode != SimulationMode.FixedUpdate ||
            !IsLocalProcessor(processor) && !IsLocalProcessor(configuration?.Processor))
            return null;

        if (structure == null)
            structure = ModifierStructure(configuration);
        if (structure == null || Promote(structure) is not { Destroyed: false } entry)
            return null;
        if (target == null)
            target = structure.Rigidbody;
        float step = Time.fixedDeltaTime;
        if (target == null || target.isKinematic || !float.IsFinite(step) || step <= 0f)
            return null;

        return new HudModifierStep(this, entry.Key, target, routine, modifier, Time.fixedTimeAsDouble,
            step, target.GetAccumulatedForce(step), target.GetAccumulatedTorque(step),
            readDrive?.Invoke());
    }

    public void EndHudModifierStep(HudModifierStep step, bool continues)
    {
        if (!tracked.TryGetValue(step.Key, out var entry) || entry.Destroyed || step.Body == null)
            return;

        entry.HeldObservedSeconds = session.ElapsedSeconds;
        if (step.Drive is { } drive)
            StoreDrive(entry, drive, step.FixedTime, step.Routine);

        float mass = step.Body.mass;
        if (!float.IsFinite(mass) || mass <= 0f)
            return;
        int bodyId = step.Body.GetInstanceID();
        var delta = (step.Body.GetAccumulatedForce(step.StepSeconds) - step.ForceBefore) * (step.StepSeconds / mass);
        HudModifierForce? prior = entry.ModifierForce is { } previous &&
            previous.Routine == step.Routine && previous.BodyId == bodyId ? previous : null;
        if (!float.IsFinite(delta.sqrMagnitude) || delta.sqrMagnitude <= 1e-8f)
        {
            if (prior is { } lastCommand && (!continues || step.FixedTime > lastCommand.FixedTime))
                entry.ModifierForce = lastCommand with { Continues = false };
            return;
        }

        bool repeated = false;
        if (prior is { } last)
        {
            double interval = step.FixedTime - last.FixedTime;
            if (interval == 0d)
                delta += last.VelocityChange;
            repeated = interval == 0d ? last.Repeated :
                interval >= step.StepSeconds * 0.5 && interval <= step.StepSeconds * 1.5 && last.Continues;
        }
        entry.ModifierForce = new HudModifierForce(step.Routine, step.Modifier, bodyId, step.FixedTime,
            session.ElapsedSeconds, step.StepSeconds, delta, repeated, continues);
    }

    // The transform includes interpolation, so the reticle origin follows what is drawn rather than the last physics step.
    private static Vector3 RenderedCenterOfMass(Rigidbody rigidbody) =>
        rigidbody.worldCenterOfMass + (rigidbody.transform.position - rigidbody.position);

    public Vector3? ReadPlayerCenter()
    {
        if (body == null)
            return null;
        return RenderedCenterOfMass(body);
    }

    // Keep the latest inputs of each modifier with smoothed hand and head velocities from consecutive steps. A hold is kept per
    // routine, because holding with both hands runs two routines in the same step and mixing them corrupts the hand velocities.
    private static void StoreDrive(Tracked entry, ModifierDrive drive, double fixedTime, IntPtr routine)
    {
        bool hold = drive.Kind == ModifierKind.Hold;
        ModifierDrive? previous;
        double previousTime;
        if (hold)
        {
            bool known = entry.HoldDrives.TryGetValue(routine, out var prior);
            previous = known ? prior.Drive : null;
            previousTime = known ? prior.FixedTime : 0d;
        }
        else
        {
            previous = entry.FlickDrive;
            previousTime = entry.FlickDriveFixedTime;
        }
        double elapsed = fixedTime - previousTime;
        if (previous is { } before && elapsed > 1e-4 && elapsed <= 0.1)
        {
            float inverse = (float)(1.0 / elapsed);
            drive = drive with
            {
                HandVelocity = 0.5f * before.HandVelocity + 0.5f * (drive.Hand - before.Hand) * inverse,
                HeadVelocity = 0.5f * before.HeadVelocity + 0.5f * (drive.Head - before.Head) * inverse
            };
        }
        if (hold)
        {
            entry.HoldDrive = drive;
            entry.HoldDriveFixedTime = fixedTime;
            entry.HoldDriveSeconds = entry.HeldObservedSeconds ?? 0d;
            entry.HoldDrives[routine] = (drive, fixedTime, entry.HeldObservedSeconds ?? 0d);
            foreach (var stale in entry.HoldDrives.Where(pair => fixedTime - pair.Value.FixedTime > 0.25).Select(pair => pair.Key).ToList())
                entry.HoldDrives.Remove(stale);
        }
        else
        {
            entry.FlickDrive = drive;
            entry.FlickDriveFixedTime = fixedTime;
            entry.FlickDriveSeconds = entry.HeldObservedSeconds ?? 0d;
        }
    }

    // The nearest static surface below `origin`, from a ray over every layer. The map's floors are not all on the
    // environment layer: a ray restricted to it passed straight through the open practice area and hit a surface 40 m
    // below. Structures and the player's dynamic bodies are skipped, so a surface counts when it is static or kinematic.
    public PathFloor? ReadFloorAt(Vector3 origin)
    {
        var found = ReadFloorHit(origin)?.Floor;
        // Log only when the answer changes, and only the first few times, so a missing floor shows up without flooding the log.
        if (floorAvailable != found.HasValue && floorLogs < 12)
        {
            floorAvailable = found.HasValue;
            floorLogs++;
            TrainerLog.Info(found is { } floor
                ? $"Predicted-path floor query found the floor at y {floor.Height:0.00}."
                : "Predicted-path floor query found no floor.");
        }
        return found;
    }

    public (PathFloor Floor, string Name, int Layer)? ReadFloorHit(Vector3 origin)
    {
        try
        {
            var hits = Physics.RaycastAll(origin, Vector3.down, 80f, ~0, QueryTriggerInteraction.Ignore);
            Collider? best = null;
            float bestDistance = float.PositiveInfinity;
            float bestHeight = 0f;
            foreach (var candidate in hits)
            {
                var collider = candidate.collider;
                if (collider == null || candidate.distance >= bestDistance)
                    continue;
                var body = collider.attachedRigidbody;
                // The player's combat hitboxes (HitboxSpine, HitboxLowerArm_R and so on) are not floors. A structure above you
                // would otherwise land on your body.
                if (body != null && !body.isKinematic || FindStructure(collider) != null || collider.name.StartsWith("Hitbox", StringComparison.Ordinal))
                    continue;
                best = collider;
                bestDistance = candidate.distance;
                bestHeight = candidate.point.y;
            }
            if (best == null)
                return null;
            var material = ReadMaterial(best);
            return (new PathFloor(bestHeight, material), best.name, best.gameObject.layer);
        }
        catch
        {
            return null;
        }
    }

    // The collider's physics material. A collider without one uses the engine default.
    public static PathMaterial ReadMaterial(Collider collider)
    {
        try
        {
            var material = collider.sharedMaterial;
            if (material == null)
                return new PathMaterial(0f, 0.6f, 0.6f, PathCombine.Average, PathCombine.Average);
            return new PathMaterial(material.bounciness, material.dynamicFriction, material.staticFriction,
                ToCombine(material.frictionCombine.ToString()), ToCombine(material.bounceCombine.ToString()));
        }
        catch
        {
            return PathMaterial.Fallback;
        }
    }

    private static PathCombine ToCombine(string name) => name switch
    {
        "Minimum" => PathCombine.Minimum,
        "Multiply" => PathCombine.Multiply,
        "Maximum" => PathCombine.Maximum,
        _ => PathCombine.Average
    };

    private readonly Dictionary<StructureKey, PathMaterial> structureMaterials = new();

    private PathMaterial ReadStructureMaterial(StructureKey key, Collider collider)
    {
        if (!structureMaterials.TryGetValue(key, out var material))
        {
            structureMaterials[key] = material = ReadMaterial(collider);
            TrainerLog.Info($"Structure material for {collider.name}: bounce {material.Bounciness:0.00}, friction {material.DynamicFriction:0.00} " +
                $"dynamic and {material.StaticFriction:0.00} static ({material.FrictionCombine} friction, {material.BounceCombine} bounce).");
        }
        return material;
    }

    private bool? floorAvailable;
    private int floorLogs;
    private readonly Dictionary<StructureKey, System.Numerics.Vector3[][]?> heldWires = new();
    // Set by ReadWire for structures with a baked outline.
    private readonly Dictionary<StructureKey, PathHull?> heldHulls = new();
    private MapPathWorld? pathWorld;

    // The map as the prediction sees it: floor rays and overlap tests against the environment layer only.
    public IPathWorld PathWorld => pathWorld ??= new MapPathWorld(this);

    private sealed class MapPathWorld : IPathWorld
    {
        private readonly StructureTelemetry owner;

        public MapPathWorld(StructureTelemetry owner) => this.owner = owner;

        public float BounceThreshold => Physics.bounceThreshold;

        public PathFloor? FloorBelow(System.Numerics.Vector3 origin) =>
            owner.ReadFloorAt(new Vector3(origin.X, origin.Y, origin.Z));

        public bool Blocked(System.Numerics.Vector3 center, System.Numerics.Quaternion rotation,
            System.Numerics.Vector3 halfExtents, PathShape shape)
        {
            if (owner.terrainLayer is not { } layer)
                return false;
            try
            {
                int mask = 1 << layer;
                var position = new Vector3(center.X, center.Y, center.Z);
                switch (shape)
                {
                    case PathShape.Sphere:
                        return Physics.CheckSphere(position, halfExtents.X, mask, QueryTriggerInteraction.Ignore);
                    case PathShape.Capsule:
                    {
                        float spread = Mathf.Max(0f, halfExtents.Y - halfExtents.X);
                        return Physics.CheckCapsule(position + Vector3.up * spread, position - Vector3.up * spread,
                            halfExtents.X, mask, QueryTriggerInteraction.Ignore);
                    }
                    default:
                        return Physics.CheckBox(position, new Vector3(halfExtents.X, halfExtents.Y, halfExtents.Z),
                            new Quaternion(rotation.X, rotation.Y, rotation.Z, rotation.W), mask, QueryTriggerInteraction.Ignore);
                }
            }
            catch
            {
                return false;
            }
        }
    }

    // The structure's collider outline in its body frame (relative to the center of mass), as line strips.
    // It is the same outline the physics HUD draws, read once per structure.
    private System.Numerics.Vector3[][]? ReadWire(Tracked entry, Rigidbody rigidbody)
    {
        if (heldWires.TryGetValue(entry.Key, out var cached))
            return cached;

        System.Numerics.Vector3[][]? strips = null;
        try
        {
            var collider = entry.Structure.Collider;
            if (collider != null)
            {
                var rotation = rigidbody.rotation;
                var inverse = new System.Numerics.Quaternion(-rotation.x, -rotation.y, -rotation.z, rotation.w);
                var center = Numerics(rigidbody.worldCenterOfMass);
                var placement = ReadHudOutlinePlacement(entry.Key, collider, new HudBodyFrame(center, System.Numerics.Quaternion.Identity));
                System.Numerics.Vector3 Local(System.Numerics.Vector3 world) => System.Numerics.Vector3.Transform(world - center, inverse);
                var list = new List<System.Numerics.Vector3[]>();
                if (placement.Mesh is { } mesh)
                {
                    System.Numerics.Vector3 World(Vec3 local) => mesh.Center + mesh.Offsets.Point(FlightContactPatches.Vector(local));
                    if (mesh.Edges is { } edges)
                    {
                        // A baked outline is the collider's convex hull: its edge end points are the hull points the contact model uses.
                        var hullPoints = new List<System.Numerics.Vector3>(edges.Length * 2);
                        foreach (var edge in edges)
                        {
                            var start = Local(World(edge.Start));
                            var end = Local(World(edge.End));
                            list.Add(new[] { start, end });
                            hullPoints.Add(start);
                            hullPoints.Add(end);
                        }
                        var meshName = collider.TryCast<MeshCollider>()?.sharedMesh?.name ?? entry.Name;
                        heldHulls[entry.Key] = StructureHulls.Get(meshName, Numerics(collider.transform.lossyScale), hullPoints);
                    }
                    else if (mesh.Sections is { } sections)
                        foreach (var section in sections)
                            list.Add(section.Select(point => Local(World(point))).ToArray());
                }
                else if (placement.Box is { } box)
                {
                    foreach (var (from, to) in FlightBoxPreview.Edges)
                        list.Add(new[] { Local(box.Corners[from]), Local(box.Corners[to]) });
                }
                if (list.Count > 0)
                    strips = list.ToArray();
            }
        }
        catch (Exception error)
        {
            ReportFailure("held_wireframe", error);
        }
        heldWires[entry.Key] = strips;
        return strips;
    }

    public HitWarningMotion? ReadPlayerMotion()
    {
        if (body == null)
            return null;
        // No walking input: the game's movement PID then pulls the grounded player's velocity to zero (see PathScene2.Run).
        bool noInput = false;
        try
        {
            var input = controller.PlayerMovement.CurrentRawWalkInput;
            noInput = input.x * input.x + input.y * input.y < 0.01f;
        }
        catch
        {
            // Without the input, the player is assumed to keep walking.
        }
        return new HitWarningMotion(Numerics(body.linearVelocity),
            Numerics(ReadHudGravity(body, controller.PlayerMovement.IsGrounded())), System.Numerics.Vector3.Zero, 0f,
            NoMovementInput: noInput);
    }

    private static Vector3 Abs(Vector3 value) => new(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

    // How each held structure's velocity and spin have been changing over the last 0.15 to 0.3 s, from the samples of recent frames. The
    // prediction carries on the part of that acceleration its own forces cannot explain (contact forces, the game's integral term).
    private readonly Dictionary<StructureKey, List<(double T, Vector3 V, Vector3 W)>> motionHistory = new();

    private bool ReadAcceleration(StructureKey key, double now, Vector3 velocity, Vector3 spin, out Vector3 acceleration, out Vector3 angular)
    {
        if (!motionHistory.TryGetValue(key, out var samples))
            motionHistory[key] = samples = new();
        if (samples.Count == 0 || now - samples[^1].T > 0.005)
            samples.Add((now, velocity, spin));
        samples.RemoveAll(sample => now - sample.T > 0.5);
        acceleration = angular = default;
        (double T, Vector3 V, Vector3 W)? best = null;
        foreach (var sample in samples)
        {
            double age = now - sample.T;
            if (age >= 0.15 && age <= 0.3 && (best is null || Math.Abs(age - 0.2) < Math.Abs(now - best.Value.T - 0.2)))
                best = sample;
        }
        if (best is not { } from)
            return false;
        float dt = (float)(now - from.T);
        acceleration = (velocity - from.V) / dt;
        angular = (spin - from.W) / dt;
        return float.IsFinite(acceleration.sqrMagnitude) && float.IsFinite(angular.sqrMagnitude);
    }

    public void ReadHeldStructures(double retainSeconds, List<HudHeldStructure> held)
    {
        held.Clear();
        if (releasedPredictor == null)
        {
            releasedPredictor = new ReleasedPredictor(logger);
            ReleasedPredictor.Active = releasedPredictor;
        }
        double now = session.ElapsedSeconds;
        ModifierDrive? Recent(ModifierDrive? drive, double stepped) => now - stepped <= 0.1 ? drive : null;
        foreach (var entry in tracked.Values)
        {
            if (!FighterFlightPath.HeldRecently(now, entry.HeldObservedSeconds, retainSeconds))
                continue;
            if (!IsActive(entry) || returned.Contains(entry.Structure.GetInstanceID()))
                continue;
            var rigidbody = entry.Structure.Rigidbody;
            if (rigidbody == null)
                continue;
            var velocity = rigidbody.linearVelocity;
            bool grounded = entry.Structure.IsGrounded;
            var motion = new HitWarningMotion(Numerics(velocity), Numerics(ReadHudGravity(rigidbody, grounded)),
                System.Numerics.Vector3.Zero, 0f, ReadHudModifierDrive(entry.Key, rigidbody, grounded));
            // A hold or flick that stepped recently still has its hand and head inputs. After that, fall back to coasting.
            // Up to two holds, one per hand, each stepped within the last 0.1 s.
            var recentHolds = entry.HoldDrives.OrderBy(pair => pair.Key.ToInt64()).Select(pair => pair.Value)
                .Where(drive => now - drive.Seconds <= 0.1).Select(drive => drive.Drive).ToList();
            ModifierDrive? hold = recentHolds.Count > 0 ? recentHolds[0] : Recent(entry.HoldDrive, entry.HoldDriveSeconds);
            ModifierDrive? hold2 = recentHolds.Count > 1 ? recentHolds[1] : null;
            ModifierDrive? flick = Recent(entry.FlickDrive, entry.FlickDriveSeconds);
            // The controller state from the same step lets the prediction step the game's own flick controllers.
            if (flick is { } read && entry.FlickController is { } controller &&
                Math.Abs(controller.FixedTime - entry.FlickDriveFixedTime) < Time.fixedDeltaTime * 0.5)
                flick = read with { Controller = controller.State, TargetRotation = controller.Target };
            float extent = 0f;
            var half = System.Numerics.Vector3.Zero;
            var rotation = rigidbody.rotation;
            var turn = new System.Numerics.Quaternion(rotation.x, rotation.y, rotation.z, rotation.w);
            bool sphere = entry.Name.Contains("Ball", StringComparison.OrdinalIgnoreCase);
            var collider = entry.Structure.Collider;
            if (collider != null)
            {
                var bounds = collider.bounds.extents;
                extent = (bounds.x + bounds.y + bounds.z) / 3f;
                // A box collider's own size is exact. Estimating it from the world bounds is wrong in 5 to 8 percent of the frames (it turns a
                // tilted pillar or wall into a cube), so that is only the fallback for the other shapes.
                half = sphere ? new System.Numerics.Vector3(extent)
                    : collider.TryCast<BoxCollider>() is { } box
                        ? Numerics(Vector3.Scale(box.size, Abs(collider.transform.lossyScale)) * 0.5f)
                        : PathScene.EstimateHalfExtents(turn, Numerics(bounds));
            }
            var tensor = rigidbody.inertiaTensor;
            bool hasAcceleration = ReadAcceleration(entry.Key, now, velocity, rigidbody.angularVelocity, out var acceleration,
                out var angularAcceleration);
            held.Add(new HudHeldStructure(entry.Key, RenderedCenterOfMass(rigidbody), velocity, motion, hold, flick,
                rigidbody.mass, extent, turn, rigidbody.angularVelocity, (tensor.x + tensor.y + tensor.z) / 3f, sphere,
                UnityVector(half), entry.Structure.IsGrounded, contacts.Values.Any(contact => contact.Last.Structure == entry.Key),
                ReadWire(entry, rigidbody), collider == null ? null : ReadStructureMaterial(entry.Key, collider), hold2, entry.Structure,
                (float)Math.Max(0d, now - (entry.HeldObservedSeconds ?? now)), (float)retainSeconds,
                heldHulls.TryGetValue(entry.Key, out var hull) ? hull : null,
                acceleration, angularAcceleration, hasAcceleration));
        }
    }

    private HitWarningDrive ReadHudModifierDrive(StructureKey key, Rigidbody target, bool grounded)
    {
        if (!tracked.TryGetValue(key, out var entry) || entry.ModifierForce is not { } force ||
            force.BodyId != target.GetInstanceID() || session.ElapsedSeconds - force.ObservedSeconds > 0.10)
            return default;

        // The command may already be reflected in linearVelocity. Check the upcoming step before
        // predicting a one-off command, and use consecutive commands to forecast an ongoing push.
        double fixedAge = Time.fixedTimeAsDouble - force.FixedTime;
        if (fixedAge < 0d || fixedAge > force.StepSeconds * 1.5)
            return default;
        bool queued = fixedAge == 0d &&
            Vector3.Dot(target.GetAccumulatedForce(force.StepSeconds), force.VelocityChange) > 0f;
        var change = Numerics(force.VelocityChange);
        if (grounded)
            change.Y = 0f;
        return HitWarningDrive.Forecast(change, force.StepSeconds, queued, force.Repeated && force.Continues);
    }
}
