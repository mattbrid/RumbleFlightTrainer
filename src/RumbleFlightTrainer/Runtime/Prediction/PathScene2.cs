using System.Numerics;

namespace RumbleFlightTrainer;

// One simulation of the player and every held, flicked or coasting structure, stepping at the game's 0.02 s physics step.
// Structures collide with the floor and with each other in one contact solve per step (ContactSolver), which follows the
// engine's settings in RUMBLE 0.6: PGS with 6 position and 1 velocity iteration, patch friction, bounce threshold 2 m/s,
// sleep threshold 0.005 with the 0.4 s wake counter, maximum depenetration velocity 10 m/s and each body's inertia tensor.
// The floor height comes from a query at each predicted position, so a body that leaves one floor for another follows the
// real surface.
// Player: hands and head follow the player, a grounded player keeps walking at its current velocity, an airborne
// player falls freely until the feet reach the floor, and a structure already touching the capsule carries the player
// until they separate.
// Structure: spring-damper hold and flick forces, a flick torque toward its target rotation, and a hold that
// pushes only horizontally while the structure is attached to or resting on the floor.
internal static class PathScene2
{
    public const float CarriedPlayerMass = 40f;
    public const float PlayerFeetOffset = 0.97f;
    public const float PlayerRadius = 0.225f;
    public const float PlayerHalfLength = 0.8375f;
    // Sliding that is held against the floor (grounded holds) fits a friction far below the material's, so that case scales the
    // combined friction by this factor. Free contacts use the material friction with the engine's patch model, which resists up
    // to twice the Coulomb force: that is why the old single-point solver needed its fitted 2.2 floor friction scale.
    public const float AttachedFrictionScale = 0.15f;
    // A floor contact closer than this marks the body as resting on the floor.
    public const float ContactTolerance = 0.01f;
    // A bounce slower than this just stops the body.
    public const float MinimumBounceSpeed = 0.4f;
    // Floor heights are looked up on a grid this wide.
    public const float FloorCellMeters = 0.1f;
    private const float Separation = 1.15f;
    private const float FloorTolerance = 0.03f;
    // How long the acceleration the model cannot explain at the start (contact forces, the game's integral term, target errors) is assumed to
    // persist, fading exponentially. Zero turns it off.
    internal static float BiasSeconds = 0.9f;
    // The contact carry-over of an exact flick (FlickState.ContactAcceleration) fades over this time instead. Something holding a
    // flicked structure back (another structure, a wall) usually keeps holding it, while the exact drive, wound up by the position
    // integral, keeps pushing: fading the contact faster than the drive let the prediction run through the obstruction.
    internal static float ContactBiasSeconds = 2f;
    // A structure that is held and flicked at once: the hold's force was counted twice, once by the model's hold drive and again
    // inside the flick's measured contact push, so the prediction flew toward the hold target.
    internal static bool HeldFlickExcludesHold = true;
    // Riding: measure head and hand motion relative to the carried structure instead of the player body.
    internal static bool RiderFollowsStructure = true;
    private const float AngularDamping = 0.05f;
    private const float MaxAngularSpeed = 15f;
    // Flick torque, fitted on a 300 kg cube and a 150 kg ball: it scales with mass to the power 1.5.
    private const float TorqueSpring = 1987f;
    private const float TorqueDamper = 311f;
    // Step a flick with the game's own controllers when its state was read (FlickState), instead of the fitted spring and torque:
    // the position integral (plastic deformation), the angular PID with its integral, and a target that follows the hands.
    internal static bool ExactFlickPosition = true;
    internal static bool ExactFlickRotation = true;
    internal static bool FlickTargetFollowsHands = true;
    internal static bool ExactFlickSkipsBias = true;
    // Faster hand-line turns are usually the end of a swing that stops: carried on, they made the predicted rotation worse.
    internal static float FlickLineRateLimit = 2f;
    // A structure that something is turning (an unseen contact, measured as ContactAngularAcceleration above this, rad/s^2) keeps the
    // fitted torque and the carry-over: the exact controller with a contact torque estimate did worse there than in free air.
    internal static float ExactRotationContactLimit = 2f;

    private static bool ExactRotation(PathStructure2 structure) =>
        ExactFlickRotation && structure.Flick is { Controller: { HasAngular: true } state } &&
        (!state.HasContactAcceleration || state.ContactAngularAcceleration.Length() <= ExactRotationContactLimit);

    public static void Simulate(PathPlayer player, ReadOnlySpan<PathStructure2> structures, float? floorY, float seconds,
        Span<Vector3> playerOffsets, Vector3[][] structureOffsets, float?[] contactSeconds, float?[] holdBreakSeconds,
        Quaternion[]? finalRotations = null)
    {
        var outputs = new PathOutputs(structures.Length, Math.Max(2, playerOffsets.Length));
        Run(player, structures, floorY is { } y ? new FlatPathWorld(y) : null, seconds, outputs);
        for (int i = 0; i < playerOffsets.Length; i++)
            playerOffsets[i] = outputs.Player[i];
        for (int s = 0; s < structures.Length; s++)
        {
            for (int i = 0; i < structureOffsets[s].Length; i++)
                structureOffsets[s][i] = outputs.Structures[s][i];
            contactSeconds[s] = outputs.ContactSeconds[s];
            holdBreakSeconds[s] = outputs.HoldBreakSeconds[s];
            if (finalRotations is not null && s < finalRotations.Length)
                finalRotations[s] = outputs.Rotations[s][^1];
        }
    }

    // A body can step up onto ground this much higher than its lowest point. Anything taller is a wall, and the
    // prediction gives up on the body there (a player moving into rising ground is stopped by it in the game).
    public const float StepHeight = 0.35f;
    private const float WallShrink = 0.95f;

    // The buffers a run needs, kept between runs on the thread (a run happens every frame and used to allocate about 93 KiB).
    private sealed class Scratch
    {
        public readonly ContactSolver Solver = new();
        public readonly Manifold Manifold = new();
        public readonly Vector3[] FloorPoints = new Vector3[256];
        public readonly float[] FloorSeparations = new float[256];
        public readonly Vector3[] Candidates = new Vector3[256];
        public readonly Dictionary<(int, int, int), PathFloor?> Cache = new();
        public readonly List<Vector3[]> Positions = new();
        public readonly List<Quaternion[]> Rotations = new();
        public readonly List<PathFlags[]> Flags = new();
        public Vector3[] PlayerPositions = Array.Empty<Vector3>();
        public bool[] PlayerGrounded = Array.Empty<bool>();
    }

    [ThreadStatic] private static Scratch? scratch;

    // The array at `index` of the pool, at least `length` long (a longer one is fine: only the first `length` entries are used).
    private static T[] Rent<T>(List<T[]> pool, int index, int length)
    {
        while (pool.Count <= index)
            pool.Add(Array.Empty<T>());
        if (pool[index].Length < length)
            pool[index] = new T[length];
        return pool[index];
    }

    // `fine`, when given, receives the first fine.Player.Length steps of the same run one sample per step (0.02 s apart), so the hit warning
    // can read its 0.4 s from the long run instead of running the scene a second time.
    public static void Run(PathPlayer player, ReadOnlySpan<PathStructure2> structures, IPathWorld? world,
        float seconds, PathOutputs outputs, float carriedPlayerMass = CarriedPlayerMass, PathOutputs? fine = null)
    {
        var scratch = PathScene2.scratch ??= new Scratch();
        const float dt = ModifierPathModel.StepSeconds;
        int steps = Math.Max(1, (int)MathF.Ceiling(seconds / dt));
        int count = structures.Length;
        var positions = new Vector3[count][];
        var rotationTrack = new Quaternion[count][];
        var flagTrack = new PathFlags[count][];
        var velocities = new Vector3[count];
        var rotations = new Quaternion[count];
        var spins = new Vector3[count];
        var broke = new bool[count];
        var outside = new bool[count];
        var resting = new bool[count];
        var attached = new bool[count];
        var lastFloor = new PathFloor?[count];
        var gravity = new Vector3(0f, -ModifierPathModel.Gravity, 0f);
        var shapes = new ConvexShape?[count];
        if (count > 1)
            for (int i = 0; i < count; i++)
                if (!(structures[i].Sphere && structures[i].Hull is null))
                shapes[i] = structures[i].Hull?.Shape ?? ConvexShape.Box(structures[i].HalfExtents);
        if (scratch.PlayerPositions.Length < steps + 1)
        {
            scratch.PlayerPositions = new Vector3[steps + 1];
            scratch.PlayerGrounded = new bool[steps + 1];
        }
        var playerPositions = scratch.PlayerPositions;
        var playerGroundedTrack = scratch.PlayerGrounded;
        var playerPosition = player.Center;
        var playerVelocity = player.Velocity;
        PathFloor? playerFloor;
        bool grounded = player.Grounded;
        int carried = -1;
        var cache = scratch.Cache;
        cache.Clear();
        float bounceThreshold = world?.BounceThreshold ?? 2f;
        var halted = new bool[count];
        // Each body's lowest point below its centre at its current rotation, computed once per step.
        var lowestNow = new float[count];
        var free = new bool[count];
        bool playerHalted = false;
        bool playerFree = false;
        outputs.PlayerBlockedSeconds = null;

        // The ray starts one step height above the body's lowest point, so ledges and ceilings higher than a step are ignored.
        PathFloor? FloorUnder(Vector3 lowestPoint)
        {
            if (world is null)
                return null;
            var origin = lowestPoint + new Vector3(0f, StepHeight, 0f);
            var key = ((int)MathF.Floor(origin.X / FloorCellMeters), (int)MathF.Floor(origin.Z / FloorCellMeters),
                (int)MathF.Round(origin.Y * 2f));
            if (!cache.TryGetValue(key, out var height))
                cache[key] = height = world.FloorBelow(origin);
            return height;
        }

        PathFloor? FloorOf(PathStructure2 structure, Vector3 center, Quaternion rotation) =>
            FloorUnder(center - new Vector3(0f, LowestOffset(structure, rotation), 0f));

        bool BlockedStructure(PathStructure2 structure, Vector3 center, Quaternion rotation) =>
            world is not null && world.Blocked(center + new Vector3(0f, StepHeight, 0f), rotation,
                structure.HalfExtents * WallShrink, structure.Sphere ? PathShape.Sphere : PathShape.Box);

        bool BlockedPlayer(Vector3 center) =>
            world is not null && world.Blocked(center + new Vector3(0f, StepHeight, 0f), Quaternion.Identity,
                new Vector3(PlayerRadius * WallShrink, PlayerHalfLength * WallShrink, PlayerRadius * WallShrink), PathShape.Capsule);

        for (int i = 0; i < count; i++)
        {
            var structure = structures[i];
            positions[i] = Rent(scratch.Positions, i, steps + 1);
            rotationTrack[i] = Rent(scratch.Rotations, i, steps + 1);
            flagTrack[i] = Rent(scratch.Flags, i, steps + 1);
            positions[i][0] = structure.Center;
            velocities[i] = structure.Velocity;
            rotations[i] = structure.OrientedRotation;
            rotationTrack[i][0] = rotations[i];
            spins[i] = structure.AngularVelocity;
            outputs.ContactSeconds[i] = null;
            outputs.HoldBreakSeconds[i] = null;
            bool driven = structure.Hold is not null || structure.Flick is not null;
            lastFloor[i] = FloorOf(structure, structure.Center, structure.OrientedRotation);
            free[i] = !BlockedStructure(structure, structure.Center, structure.OrientedRotation);
            outputs.BlockedSeconds[i] = null;
            // A grounded structure stays attached to the floor under a hold. A flick can launch it.
            attached[i] = structure.Grounded && structure.Flick is null;
            resting[i] = structure.Grounded;
            outside[i] = !driven || Distance(player.Center, structure.Center) >= Threshold(structure);
            // Carry the player only when the game already reports a capsule contact. Geometry alone is wrong for about one in
            // twenty structures near the player.
            if (driven && structure.InContact && carried < 0)
            {
                carried = i;
                outside[i] = false;
                outputs.ContactSeconds[i] = 0f;
                playerVelocity = velocities[i];
                grounded = false;
            }
            lowestNow[i] = LowestOffset(structure, rotations[i]);
            flagTrack[i][0] = FlagsOf(structure, structure.Center, lowestNow[i], lastFloor[i]?.Height, resting[i] || attached[i],
                player.Center);
        }
        playerPositions[0] = playerPosition;
        playerGroundedTrack[0] = grounded;
        // The head and hand velocities are taken relative to this before the model moves them with the simulated player. A
        // rider moves with the carried structure, and the player body's own velocity differs from it (it lags and slides on top).
        var followVelocity = carried >= 0 && RiderFollowsStructure ? playerVelocity : player.Velocity;
        playerFloor = FloorUnder(player.Center - new Vector3(0f, PlayerFeetOffset, 0f));
        playerFree = !BlockedPlayer(player.Center);
        var walking = new Vector3(player.Velocity.X, 0f, player.Velocity.Z);
        // With no walking input the game's movement PID drives the grounded velocity to zero. Fitted to 19 landings in the recorded traces
        // (speeds 3 to 13 m/s): a critically damped response, w = 9 per second, which cut the speed error from 63 to 9 percent.
        var walkRate = Vector3.Zero;
        bool noInput = !player.HasInput;

        var accelerations = new Vector3[count];
        var angular = new Vector3[count];
        // Flick controller state carried through the run (see FlickControl).
        var flickIntegral = new Vector3[count];
        var flickAngularIntegral = new Vector3[count];
        var flickTarget = new Quaternion[count];
        var flickDirection = new Vector3[count];
        var flickYaw = new float[count];
        for (int i = 0; i < count; i++)
            if (structures[i].Flick is { Controller: { } state } flickDrive)
            {
                flickIntegral[i] = state.Integral;
                flickAngularIntegral[i] = state.AngularIntegral;
                flickTarget[i] = flickDrive.TargetRotation ?? structures[i].OrientedRotation;
                flickYaw[i] = state.Yaw;
                flickDirection[i] = FlickControl.LocalDirection(state.HandLine, state.Yaw);
            }
        var bias = new Vector3[count];
        var biasAngular = new Vector3[count];
        var biasFromContact = new bool[count];
        // The hold acceleration the model applies at the start: a flick's measured contact push includes any hold on the same
        // structure (it is everything the flick's own controller does not explain), so that part is taken out again.
        var holdAtStart = new Vector3[count];
        var angularBiasFromContact = new bool[count];
        var solver = scratch.Solver;
        solver.Reset();
        solver.Resize(count);
        var manifold = scratch.Manifold;
        var floorPoints = scratch.FloorPoints;
        var floorSeparations = scratch.FloorSeparations;
        var candidates = scratch.Candidates;
        var bodyInertia = new Matrix3[count];
        var bodyInverse = new Matrix3[count];
        var sleeping = new bool[count];
        var wake = new float[count];
        var sleepLinear = new Vector3[count];
        var sleepAngular = new Vector3[count];
        var links = new List<(int, int)>();
        var groups = new int[count];
        // Grounded structures: the game holds them with a locked joint once they stop without a hold (see GroundedSlideDeceleration).
        var locked = new bool[count];
        var pinned = new bool[count];
        var groundBrake = new Vector3[count];
        var separatingAxes = new Vector3[count * count];
        var placed = new WorldShape?[count];
        for (int i = 0; i < count; i++)
        {
            bodyInertia[i] = InertiaOf(structures[i]);
            bodyInverse[i] = bodyInertia[i].Inverse();
            wake[i] = WakeReset;
        }
        for (int k = 0; k < steps; k++)
        {
            float time = k * dt;
            var follow = playerPosition - player.Center;
            for (int i = 0; i < count; i++)
            {
                var structure = structures[i];
                var acceleration = gravity;
                bool onFloor = resting[i] || attached[i];
                var holding = Drive(structure.Hold, i, k, time, follow, followVelocity, positions, velocities, broke,
                    outputs.HoldBreakSeconds, onFloor);
                holding += Drive(structure.Hold2, i, k, time, follow, followVelocity, positions, velocities, broke,
                    outputs.HoldBreakSeconds, onFloor);
                acceleration += holding;
                if (k == 0)
                    holdAtStart[i] = holding;
                if (structure.Flick is { Controller: { HasIntegral: true } } && ExactFlickPosition)
                    acceleration += FlickPositionDrive(structure.Flick.Value, i, k, time, follow, followVelocity, positions,
                        velocities, rotations, flickIntegral);
                else
                    acceleration += Drive(structure.Flick, i, k, time, follow, followVelocity, positions, velocities, broke,
                        outputs.HoldBreakSeconds, false);
                if (k > 0 && FlickTargetFollowsHands && structure.Flick is { Controller: { HasHandLine: true } handState })
                {
                    // The hands keep turning at their measured rate, fading as the hand position does.
                    float travel = ModifierPathModel.Travel(time);
                    var rate = handState.HandLineRate;
                    float speed = rate.Length();
                    if (speed > FlickLineRateLimit)
                        rate *= FlickLineRateLimit / speed;
                    var line = FlickControl.Turn(handState.HandLine, rate * travel);
                    float yaw = handState.Yaw + handState.YawRate * travel;
                    var direction = FlickControl.LocalDirection(line, yaw);
                    flickTarget[i] = FlickControl.Advance(flickTarget[i], flickDirection[i], flickYaw[i], direction, yaw);
                    flickDirection[i] = direction;
                    flickYaw[i] = yaw;
                }
                if (attached[i])
                {
                    // A grounded structure stays on the floor: no vertical motion at all.
                    acceleration.Y = 0f;
                    velocities[i].Y = 0f;
                    // Without a hold a grounded structure that still moves (a straight, or the end of a hold) slides on the game's
                    // planar joint and slows at a constant 10 m/s^2, as recorded, then the grounded joint locks every axis
                    // (SetConstraints(63, Locked)) and it does not move.
                    bool held = (structure.Hold is not null || structure.Hold2 is not null) && !broke[i];
                    spins[i] = Vector3.Zero;
                    if (!held && !locked[i])
                    {
                        var sliding = new Vector3(velocities[i].X, 0f, velocities[i].Z);
                        float slide = sliding.Length();
                        if (slide <= GroundedSlideDeceleration * dt)
                            locked[i] = true;
                        else
                            groundBrake[i] = -sliding / slide * GroundedSlideDeceleration;
                    }
                    if (locked[i])
                        velocities[i] = Vector3.Zero;
                }
                if (attached[i])
                {
                    // A structure attached to the floor slides under the hold. Friction comes from the two materials: static
                    // friction holds it when the pull is weak, and dynamic friction slows it once it moves.
                    var material = Scale(PathMaterial.Combine(structure.Material ?? PathMaterial.Fallback,
                        lastFloor[i]?.Material ?? PathMaterial.Fallback), AttachedFrictionScale);
                    var horizontal = new Vector3(velocities[i].X, 0f, velocities[i].Z);
                    var pull = new Vector3(acceleration.X, 0f, acceleration.Z);
                    float speed = horizontal.Length();
                    if (speed < 0.05f && pull.Length() <= material.StaticFriction * ModifierPathModel.Gravity)
                    {
                        acceleration.X = 0f;
                        acceleration.Z = 0f;
                        velocities[i].X = 0f;
                        velocities[i].Z = 0f;
                    }
                    else if (speed > 0.05f)
                        acceleration -= horizontal / speed * material.DynamicFriction * ModifierPathModel.Gravity;
                }
                if (attached[i] && groundBrake[i] != Vector3.Zero)
                {
                    acceleration = groundBrake[i];
                    groundBrake[i] = Vector3.Zero;
                }
                // A structure that carries the player moves them too, so the hold lifts the structure and the player together.
                // The spring and damper (and counter gravity for the structure's own weight) act on the extra mass, and the player's
                // weight pulls the pair down. `acceleration` here is gravity plus the hold, so scale the hold part.
                if (carried == i)
                {
                    var driven = acceleration - gravity;
                    acceleration = gravity + driven * (structure.Mass / (structure.Mass + carriedPlayerMass));
                }
                accelerations[i] = acceleration;
                angular[i] = attached[i] ? Vector3.Zero
                    : ExactRotation(structure) && structure.Inertia > 0f
                        ? FlickAngularDrive(structure, k, rotations[i], spins[i], flickTarget[i], ref flickAngularIntegral[i],
                            bodyInverse[i])
                        : Torque(structure, rotations[i], spins[i], structure.Flick?.Controller is not null ? flickTarget[i] : null);
                if (structure.HasObserved && BiasSeconds > 0f && !attached[i])
                {
                    // The acceleration seen so far that the model's own forces do not account for carries on and fades.
                    if (k == 0)
                    {
                        bias[i] = structure.ObservedAcceleration - accelerations[i];
                        biasAngular[i] = structure.ObservedAngularAcceleration - angular[i];
                        // The game's own controllers explain the drive exactly, and the observed acceleration (averaged over the last
                        // 0.2 s) lags it, so carrying the difference on only adds that lag.
                        if (ExactFlickSkipsBias && structure.Flick is { Controller: { } exact })
                        {
                            if (exact.HasIntegral && ExactFlickPosition)
                            {
                                bias[i] = exact.HasContactAcceleration && HeldFlickExcludesHold
                                    ? exact.ContactAcceleration - holdAtStart[i]
                                    : exact.HasContactAcceleration ? exact.ContactAcceleration : Vector3.Zero;
                                biasFromContact[i] = exact.HasContactAcceleration;
                            }
                            if (ExactRotation(structure))
                            {
                                biasAngular[i] = exact.HasContactAcceleration ? exact.ContactAngularAcceleration : Vector3.Zero;
                                angularBiasFromContact[i] = exact.HasContactAcceleration;
                            }
                        }
                    }
                    float fade = MathF.Exp(-time / BiasSeconds);
                    float contactFade = ContactBiasSeconds > 0f ? MathF.Exp(-time / ContactBiasSeconds) : 0f;
                    accelerations[i] += bias[i] * (biasFromContact[i] ? contactFade : fade);
                    angular[i] += biasAngular[i] * (angularBiasFromContact[i] ? contactFade : fade);
                }
            }

            var playerAcceleration = carried >= 0 ? accelerations[carried] : gravity;
            for (int i = 0; i < count; i++)
                pinned[i] = halted[i] || locked[i];
            solver.Begin();
            for (int i = 0; i < count; i++)
            {
                bool frozen = pinned[i] || sleeping[i];
                if (!frozen)
                {
                    velocities[i] += accelerations[i] * dt;
                    spins[i] = (spins[i] + angular[i] * dt) * (1f - AngularDamping * dt);
                    if (attached[i])
                        velocities[i].Y = 0f;
                }
                solver.Velocity[i] = frozen ? Vector3.Zero : velocities[i];
                solver.Spin[i] = frozen ? Vector3.Zero : spins[i];
                solver.InverseMass[i] = frozen ? 0f : 1f / MathF.Max(structures[i].Mass, 1e-3f);
                solver.InverseInertia[i] = frozen ? Matrix3.Zero : bodyInverse[i].Rotated(rotations[i]);
            }
            // Contacts at the start of the step, floor and structure pairs together in one solve.
            for (int i = 0; i < count; i++)
                if (!halted[i] && !attached[i] && !sleeping[i] && lastFloor[i] is { } floor)
                    FloorPatch(structures[i], i, floor, positions[i][k], rotations[i], lowestNow[i], velocities[i], spins[i], solver,
                        manifold, floorPoints, floorSeparations, candidates, bounceThreshold);
            if (count > 1)
                for (int a = 0; a < count; a++)
                    for (int b = a + 1; b < count; b++)
                    {
                        if ((pinned[a] || sleeping[a]) && (pinned[b] || sleeping[b]))
                            continue;
                        PairPatch(structures[a], structures[b], shapes[a], shapes[b], a, b, positions[a][k], positions[b][k],
                            rotations[a], rotations[b], solver, manifold, bounceThreshold, ref separatingAxes[a * count + b], placed, k);
                    }
            solver.Solve();
            for (int i = 0; i < count; i++)
            {
                if (pinned[i] || sleeping[i])
                    continue;
                velocities[i] = solver.Velocity[i];
                var spin = solver.Spin[i];
                float rate = spin.Length();
                if (rate > MaxAngularSpeed)
                    spin *= MaxAngularSpeed / rate;
                spins[i] = spin;
                if (attached[i])
                    velocities[i].Y = 0f;
            }

            for (int i = 0; i < count; i++)
            {
                bool frozen = pinned[i] || sleeping[i];
                var next = frozen ? positions[i][k] : positions[i][k] + (velocities[i] + solver.PositionVelocity[i]) * dt;
                float lowestBefore = lowestNow[i];
                if (!frozen)
                {
                    rotations[i] = Integrate(rotations[i], spins[i] + solver.PositionSpin[i], dt);
                    lowestNow[i] = LowestOffset(structures[i], rotations[i]);
                }
                if (attached[i])
                    next.Y = positions[i][k].Y;
                if (halted[i])
                {
                    next = positions[i][k];
                    velocities[i] = Vector3.Zero;
                    spins[i] = Vector3.Zero;
                }
                else if (!sleeping[i])
                {
                    // The ray starts above both the previous and the new lowest point. A fast body can end a step well below the
                    // floor it just crossed, and a ray from below the surface finds nothing or a far deeper surface.
                    float previousLowest = positions[i][k].Y - lowestBefore;
                    float nextLowest = next.Y - lowestNow[i];
                    if (FloorUnder(new Vector3(next.X, Math.Max(previousLowest, nextLowest), next.Z)) is { } found)
                        lastFloor[i] = found;
                    // A body that bounces away is airborne again and falls back down.
                    if (!attached[i])
                        resting[i] = solver.TouchesFloor[i] && velocities[i].Y < MinimumBounceSpeed;
                }
                if (!pinned[i] && !sleeping[i] && world is not null)
                {
                    // Give up when the body runs into terrain it cannot step over. A body that starts inside terrain is
                    // left alone until it first finds free space.
                    bool blocked = BlockedStructure(structures[i], next, rotations[i]);
                    if (!blocked)
                        free[i] = true;
                    else if (free[i])
                    {
                        halted[i] = true;
                        outputs.BlockedSeconds[i] = (k + 1) * dt;
                        next = positions[i][k];
                        velocities[i] = Vector3.Zero;
                        spins[i] = Vector3.Zero;
                    }
                }
                positions[i][k + 1] = next;
                rotationTrack[i][k + 1] = halted[i] ? rotationTrack[i][k] : rotations[i];
            }

            // Sleep as the engine does it: a body whose summed velocity over the last frames stays below the sleep threshold runs
            // its wake counter down, and a group of touching bodies sleeps together once every counter in it reaches zero.
            UpdateSleep(structures, k, broke, carried, attached, pinned, sleeping, velocities, spins, wake, sleepLinear, sleepAngular,
                bodyInertia, rotations, solver, links, groups);

            if (carried >= 0)
                playerVelocity = velocities[carried];
            else if (grounded)
            {
                if (noInput)
                {
                    walkRate += (-NoInputRate * NoInputRate * walking - 2f * NoInputRate * walkRate) * dt;
                    walking += walkRate * dt;
                }
                playerVelocity = walking;
            }
            else
                playerVelocity += playerAcceleration * dt;
            var previousPlayer = playerPosition;
            if (playerHalted)
                playerVelocity = Vector3.Zero;
            playerPosition += playerVelocity * dt;
            if (!playerHalted && carried < 0 && world is not null)
            {
                bool blocked = BlockedPlayer(playerPosition);
                if (!blocked)
                    playerFree = true;
                else if (playerFree)
                {
                    // Moving into ground higher than a step: the wall stops the player.
                    playerHalted = true;
                    outputs.PlayerBlockedSeconds = (k + 1) * dt;
                    playerPosition = previousPlayer;
                    playerVelocity = Vector3.Zero;
                    walking = Vector3.Zero;
                }
            }
            // Same rule as for structures: probe from above the higher of the old and new feet height.
            float feetBefore = previousPlayer.Y - PlayerFeetOffset;
            float feetNow = playerPosition.Y - PlayerFeetOffset;
            if (FloorUnder(new Vector3(playerPosition.X, Math.Max(feetBefore, feetNow), playerPosition.Z)) is { } below)
                playerFloor = below;
            if (carried >= 0 && playerFloor is { } rideSurface && feetNow < rideSurface.Height - 0.02f)
            {
                float floorUnderRide = rideSurface.Height;
                // A carried player cannot be dragged through the floor. Standing on it ends the ride.
                playerPosition.Y = floorUnderRide + PlayerFeetOffset;
                playerVelocity = new Vector3(playerVelocity.X, Math.Max(0f, playerVelocity.Y), playerVelocity.Z);
                outside[carried] = true;
                carried = -1;
                grounded = true;
            }
            if (carried < 0 && playerFloor is { } standing)
            {
                float ground = standing.Height;
                float feet = playerPosition.Y - PlayerFeetOffset;
                if (feet <= ground && playerVelocity.Y <= 0f)
                {
                    playerPosition.Y = ground + PlayerFeetOffset;
                    playerVelocity = new Vector3(playerVelocity.X, 0f, playerVelocity.Z);
                    walking = new Vector3(playerVelocity.X, 0f, playerVelocity.Z);
                    // Only a landing restarts the response; standing on the floor keeps it going.
                    if (!grounded)
                        walkRate = Vector3.Zero;
                    grounded = true;
                }
            }
            playerPositions[k + 1] = playerPosition;

            float nextTime = (k + 1) * dt;
            for (int i = 0; i < count; i++)
            {
                if (structures[i].Hold is not null || structures[i].Flick is not null)
                {
                    float distance = Distance(playerPosition, positions[i][k + 1]);
                    float threshold = Threshold(structures[i]);
                    if (carried == i)
                    {
                        if (distance > threshold * Separation)
                        {
                            carried = -1;
                            outside[i] = true;
                            grounded = false;
                        }
                    }
                    else if (distance >= threshold)
                        outside[i] = true;
                    else if (carried < 0 && outside[i])
                    {
                        // A contact that begins during the prediction is reported but does not carry the player.
                        // Carrying on predicted contacts raised the 90th-percentile player error from 0.59 to 0.80 m
                        // (airborne) and from 0.16 to 0.36 m (grounded), because most predicted contacts did not happen.
                        outputs.ContactSeconds[i] ??= nextTime;
                        outside[i] = false;
                    }
                }
                flagTrack[i][k + 1] = FlagsOf(structures[i], positions[i][k + 1], lowestNow[i], lastFloor[i]?.Height,
                    resting[i] || attached[i], playerPosition);
            }
            playerGroundedTrack[k + 1] = grounded;
        }

        int samples = outputs.Player.Length;
        for (int i = 0; i < samples; i++)
        {
            int index = Index(i, samples, seconds, steps);
            outputs.Player[i] = playerPositions[index] - player.Center;
            outputs.PlayerGrounded[i] = playerGroundedTrack[index];
        }
        for (int s = 0; s < count; s++)
            for (int i = 0; i < outputs.Structures[s].Length; i++)
            {
                int index = Index(i, outputs.Structures[s].Length, seconds, steps);
                outputs.Structures[s][i] = positions[s][index] - structures[s].Center;
                outputs.Rotations[s][i] = rotationTrack[s][index];
                outputs.Flags[s][i] = flagTrack[s][index];
            }
        if (fine is not null)
        {
            for (int i = 0; i < fine.Player.Length; i++)
            {
                int index = Math.Min(i, steps);
                fine.Player[i] = playerPositions[index] - player.Center;
                fine.PlayerGrounded[i] = playerGroundedTrack[index];
            }
            for (int s = 0; s < count && s < fine.Structures.Length; s++)
            {
                for (int i = 0; i < fine.Structures[s].Length; i++)
                {
                    int index = Math.Min(i, steps);
                    fine.Structures[s][i] = positions[s][index] - structures[s].Center;
                    fine.Rotations[s][i] = rotationTrack[s][index];
                    fine.Flags[s][i] = flagTrack[s][index];
                }
                fine.ContactSeconds[s] = outputs.ContactSeconds[s];
                fine.HoldBreakSeconds[s] = outputs.HoldBreakSeconds[s];
                fine.BlockedSeconds[s] = outputs.BlockedSeconds[s];
            }
            fine.PlayerBlockedSeconds = outputs.PlayerBlockedSeconds;
        }
    }

    // Contacts are made this far apart (the two bodies' contact offsets, 0.01 m each in RUMBLE), plus the distance the bodies can
    // close in one step.
    public const float ContactDistance = 0.02f;
    // The engine's defaults in RUMBLE: sleep threshold 0.005 (kinetic energy per kilogram) and a 0.4 s wake counter.
    public const float SleepThreshold = 0.005f;
    public const float WakeReset = 0.4f;

    private static void FloorPatch(PathStructure2 structure, int index, PathFloor floor, Vector3 position, Quaternion rotation,
        float lowestOffset, Vector3 velocity, Vector3 spin, ContactSolver solver, Manifold manifold, Vector3[] points,
        float[] separations, Vector3[] candidates, float bounceThreshold)
    {
        const float dt = ModifierPathModel.StepSeconds;
        float margin = ContactDistance + MathF.Max(0f, -velocity.Y) * dt + spin.Length() * RadiusOf(structure) * dt;
        // Most steps are in the air. A cheap height test first avoids rotating every hull point.
        if (position.Y - lowestOffset > floor.Height + margin)
            return;
        int n = 0;
        int found = ContactCandidates(structure, rotation, candidates);
        for (int c = 0; c < found; c++)
        {
            var offset = candidates[c];
            float separation = position.Y + offset.Y - floor.Height;
            if (separation > margin || n == points.Length)
                continue;
            points[n] = position + offset;
            separations[n] = separation;
            n++;
        }
        if (n == 0)
            return;
        manifold.SetReduced(points.AsSpan(0, n), separations.AsSpan(0, n), Vector3.UnitY);
        var material = PathMaterial.Combine(structure.Material ?? PathMaterial.Fallback, floor.Material);
        solver.AddPatch(-1, index, Vector3.Zero, position, rotation, manifold, material, bounceThreshold, dt);
    }

    private static void PairPatch(PathStructure2 sa, PathStructure2 sb, ConvexShape? shapeA, ConvexShape? shapeB, int a, int b,
        Vector3 pa, Vector3 pb, Quaternion qa, Quaternion qb, ContactSolver solver, Manifold manifold, float bounceThreshold,
        ref Vector3 separatingAxis, WorldShape?[] placed, int step)
    {
        const float dt = ModifierPathModel.StepSeconds;
        float ra = RadiusOf(sa), rb = RadiusOf(sb);
        var relative = solver.Velocity[b] - solver.Velocity[a];
        float margin = ContactDistance + (relative.Length() + solver.Spin[a].Length() * ra + solver.Spin[b].Length() * rb) * dt;
        float reach = ra + rb + margin;
        if ((pb - pa).LengthSquared() > reach * reach)
            return;
        WorldShape? wa = null, wb = null;
        if (shapeA is not null && shapeB is not null)
        {
            wa = Place(placed, a, shapeA, pa, qa, step);
            wb = Place(placed, b, shapeB, pb, qb, step);
        }
        if (!PairContact.Test(sa, pa, qa, shapeA, sb, pb, qb, shapeB, margin, manifold, ref separatingAxis, wa, wb))
            return;
        var material = PathMaterial.Combine(sa.Material ?? PathMaterial.Fallback, sb.Material ?? PathMaterial.Fallback);
        solver.AddPatch(a, b, pa, pb, qb, manifold, material, bounceThreshold, dt);
    }

    // A grounded structure without a hold slows at this rate until it stops (recorded after straights on grounded cubes: a
    // constant 10 m/s^2 after a ramp of about 0.2 s, from 8 to 13 m/s down to rest in 0.9 to 1.4 s). Under a hold the planar
    // joint has no detach conditions, so the hold model runs unchanged.
    public const float GroundedSlideDeceleration = 10f;
    // The grounded player's horizontal velocity without walking input: v'' = -w^2 v - 2 w v' (critically damped), w in 1/s.
    private const float NoInputRate = 9f;

    private static WorldShape Place(WorldShape?[] placed, int index, ConvexShape shape, Vector3 centre, Quaternion rotation, int step)
    {
        var world = placed[index] ??= new WorldShape();
        if (world.Step != step)
        {
            world.Set(shape, centre, rotation);
            world.Step = step;
        }
        return world;
    }

    private static float RadiusOf(PathStructure2 structure) =>
        structure.Hull?.Radius ?? (structure.Sphere ? structure.HalfExtents.X : structure.HalfExtents.Length());

    // The body-frame inertia tensor: the shape's solid tensor (box, ball or hull) scaled to the live tensor's size, so its
    // trace matches the three principal moments the game reports.
    internal static Matrix3 InertiaOf(PathStructure2 structure)
    {
        Matrix3 unit;
        if (structure.Hull is { } hull)
            unit = hull.Shape.UnitInertia;
        else if (structure.Sphere)
            unit = Matrix3.Diagonal(new Vector3(0.4f * structure.HalfExtents.X * structure.HalfExtents.X));
        else
        {
            var h = structure.HalfExtents;
            unit = Matrix3.Diagonal(new Vector3(h.Y * h.Y + h.Z * h.Z, h.X * h.X + h.Z * h.Z, h.X * h.X + h.Y * h.Y) / 3f);
        }
        var tensor = unit.Scaled(MathF.Max(structure.Mass, 1e-3f));
        if (structure.Inertia > 0f && tensor.Trace > 1e-9f)
            tensor = tensor.Scaled(3f * structure.Inertia / tensor.Trace);
        return tensor;
    }

    // PhysX's wake counter: it runs down from 0.4 s, and from half way the body's velocities are summed each step. When the
    // energy of the sums (per kilogram, with the threshold scaled by the number of touching bodies) reaches the threshold, the
    // counter restarts between 0.2 and 0.4 s. A group of bodies joined by contacts sleeps when all its counters reach zero.
    private static void UpdateSleep(ReadOnlySpan<PathStructure2> structures, int step, bool[] broke, int carried, bool[] attached,
        bool[] halted, bool[] sleeping, Vector3[] velocities, Vector3[] spins, float[] wake, Vector3[] sleepLinear,
        Vector3[] sleepAngular, Matrix3[] bodyInertia, Quaternion[] rotations, ContactSolver solver, List<(int, int)> links,
        int[] groups)
    {
        const float dt = ModifierPathModel.StepSeconds;
        int count = structures.Length;
        solver.CopyLinks(links);
        for (int i = 0; i < count; i++)
        {
            if (halted[i] || sleeping[i])
                continue;
            var structure = structures[i];
            // A hold, flick or carried player wakes the body every step, as AddForce does.
            if (structure.Hold is not null && !broke[i] || structure.Hold2 is not null && !broke[i] || structure.Flick is not null ||
                carried == i)
            {
                wake[i] = WakeReset;
                sleepLinear[i] = sleepAngular[i] = Vector3.Zero;
                continue;
            }
            if (wake[i] < WakeReset * 0.5f || wake[i] < dt)
            {
                // The engine sums the velocity it moved the body with, which includes the push out of an overlap.
                sleepLinear[i] += velocities[i] + solver.PositionVelocity[i];
                sleepAngular[i] += spins[i] + solver.PositionSpin[i];
                var turned = Vector3.Transform(sleepAngular[i], Quaternion.Conjugate(rotations[i]));
                float energy = 0.5f * (sleepLinear[i].LengthSquared() +
                    Vector3.Dot(turned, bodyInertia[i].Times(turned)) / MathF.Max(structure.Mass, 1e-3f));
                int touching = 0;
                foreach (var (a, b) in links)
                    if (a == i || b == i)
                        touching++;
                float threshold = (1 + touching) * SleepThreshold;
                if (energy >= threshold)
                {
                    float factor = MathF.Min(energy / threshold, 2f);
                    wake[i] = factor * 0.5f * WakeReset + dt * touching;
                    sleepLinear[i] = sleepAngular[i] = Vector3.Zero;
                }
            }
            wake[i] = MathF.Max(wake[i] - dt, 0f);
        }

        // Groups of touching bodies (halted bodies are part of the map).
        for (int i = 0; i < count; i++)
            groups[i] = i;
        int Root(int i)
        {
            while (groups[i] != i)
                i = groups[i] = groups[groups[i]];
            return i;
        }
        foreach (var (a, b) in links)
            if (!halted[a] && !halted[b])
                groups[Root(a)] = Root(b);
        for (int i = 0; i < count; i++)
        {
            if (halted[i])
                continue;
            int root = Root(i);
            bool ready = true;
            for (int j = 0; j < count && ready; j++)
                if (!halted[j] && Root(j) == root && !sleeping[j] && wake[j] > 0f)
                    ready = false;
            if (ready && !sleeping[i])
            {
                sleeping[i] = true;
                velocities[i] = Vector3.Zero;
                spins[i] = Vector3.Zero;
            }
            else if (!ready && sleeping[i])
            {
                // Woken by an awake body it touches. Its counter starts at zero, so it sleeps again with its group.
                sleeping[i] = false;
                wake[i] = 0f;
                sleepLinear[i] = sleepAngular[i] = Vector3.Zero;
            }
        }
    }

    // A friction of 1 or more would topple a sliding cube, which the recordings do not show, so the scaled value is capped.
    public const float MaximumFriction = 0.9f;

    private static PathMaterial Scale(PathMaterial material, float friction) =>
        material with
        {
            DynamicFriction = MathF.Min(material.DynamicFriction * friction, MathF.Max(material.DynamicFriction, MaximumFriction)),
            StaticFriction = MathF.Min(material.StaticFriction * friction, MathF.Max(material.StaticFriction, MaximumFriction))
        };

    // Offsets from the center of mass, in world orientation, of the points that can touch the floor.
    // Written into `into`; returns how many.
    private static int ContactCandidates(PathStructure2 structure, Quaternion rotation, Vector3[] into)
    {
        var turn = Quaternion.Normalize(rotation);
        if (structure.Hull is { } hull)
        {
            var matrix = Matrix4x4.CreateFromQuaternion(turn);
            int n = Math.Min(hull.Points.Length, into.Length);
            for (int i = 0; i < n; i++)
                into[i] = Vector3.Transform(hull.Points[i], matrix);
            return n;
        }
        if (structure.Sphere)
        {
            into[0] = new Vector3(0f, -structure.HalfExtents.X, 0f);
            return 1;
        }
        var half = structure.HalfExtents;
        for (int i = 0; i < 8; i++)
            into[i] = Vector3.Transform(new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y,
                (i & 4) == 0 ? -half.Z : half.Z), turn);
        return 8;
    }

    private static PathFlags FlagsOf(PathStructure2 structure, Vector3 position, float lowestOffset, float? floor, bool rests,
        Vector3 player)
    {
        var flags = PathFlags.None;
        if (rests || floor is { } known && position.Y - lowestOffset <= known + FloorTolerance)
            flags |= PathFlags.OnFloor;
        if (Distance(player, position) < Threshold(structure))
            flags |= PathFlags.TouchingPlayer;
        return flags;
    }

    // The spring and damper acceleration of one modifier, with counter gravity. Hands and head follow the player.
    // A hold on the floor pushes only horizontally and uses the grounded force setting.
    private static Vector3 Drive(ModifierDrive? maybe, int index, int step, float time, Vector3 follow,
        Vector3 playerVelocity, Vector3[][] positions, Vector3[] velocities, bool[] broke, float?[] breaks, bool onFloor)
    {
        if (maybe is not { } drive || drive.Kind == ModifierKind.Hold && broke[index])
            return Vector3.Zero;

        bool hold = drive.Kind == ModifierKind.Hold;
        float scale = hold && onFloor ? drive.GroundScale : drive.ForceScale;
        float spring = ModifierPathModel.SpringPerKg(drive, scale);
        float damping = ModifierPathModel.DampingPerKg(drive, scale);
        var target = ModifierPathModel.Target(drive with
        {
            Head = drive.Head + follow,
            Hand = drive.Hand + follow,
            HeadVelocity = drive.HeadVelocity - playerVelocity,
            HandVelocity = drive.HandVelocity - playerVelocity
        }, time);
        if (ModifierPathModel.BreaksAt(drive, velocities[index].Length(), hold && onFloor) && !broke[index])
        {
            broke[index] = true;
            breaks[index] = time;
        }
        var pull = spring * (target - positions[index][step]) - damping * velocities[index];
        if (hold && onFloor)
            return new Vector3(pull.X, 0f, pull.Z);
        return pull + new Vector3(0f, ModifierPathModel.Gravity, 0f);
    }

    // The game's flick position command (FlickControl.PositionAcceleration) with counter gravity. The integral already holds
    // the current step's error at the start of the run; each later step adds its own error first, as the game does.
    private static Vector3 FlickPositionDrive(ModifierDrive drive, int index, int step, float time, Vector3 follow,
        Vector3 playerVelocity, Vector3[][] positions, Vector3[] velocities, Quaternion[] rotations, Vector3[] integrals)
    {
        const float dt = ModifierPathModel.StepSeconds;
        var state = drive.Controller!.Value;
        var target = ModifierPathModel.Target(drive with
        {
            Head = drive.Head + follow,
            Hand = drive.Hand + follow,
            HeadVelocity = drive.HeadVelocity - playerVelocity,
            HandVelocity = drive.HandVelocity - playerVelocity
        }, time);
        var origin = positions[index][step] + Vector3.Transform(state.OriginOffset, rotations[index]);
        var error = target - origin;
        if (step > 0)
            integrals[index] += error * dt;
        return FlickControl.PositionAcceleration(error, velocities[index], integrals[index], state.Kp, state.Ki, state.Kd,
            1000f * drive.ForceScale, dt) + new Vector3(0f, ModifierPathModel.Gravity, 0f);
    }

    // The game's flick torque (FlickControl.TorqueLocal), turned to world axes and divided by the body's world inertia tensor.
    private static Vector3 FlickAngularDrive(PathStructure2 structure, int step, Quaternion rotation, Vector3 spin, Quaternion target,
        ref Vector3 integral, Matrix3 inverseInertia)
    {
        const float dt = ModifierPathModel.StepSeconds;
        var drive = structure.Flick!.Value;
        var state = drive.Controller!.Value;
        var error = FlickControl.ErrorDegrees(rotation, target);
        if (step > 0)
            integral += error * dt;
        var inverse = Quaternion.Conjugate(Quaternion.Normalize(rotation));
        var spinLocal = Vector3.Transform(spin, inverse);
        var torque = FlickControl.TorqueLocal(error, integral, spinLocal, state.AngularKp, state.AngularKi, state.AngularKd,
            structure.Mass, state.TorqueMultiplier, dt);
        // Body axes: the inverse inertia in body axes acts on the body-frame torque, then the result turns to world axes.
        return Vector3.Transform(inverseInertia.Times(torque), Quaternion.Normalize(rotation));
    }

    // Flick torque toward the target rotation: tau = K err - D omega, scaled with mass to the power 1.5.
    // Hold applies no torque. Without the flick's hand state the target is held at its current value.
    private static Vector3 Torque(PathStructure2 structure, Quaternion rotation, Vector3 spin, Quaternion? moving = null)
    {
        if (structure.Flick is not { TargetRotation: { } read } flick || structure.Inertia <= 0f)
            return Vector3.Zero;
        var target = moving ?? read;
        float mass = MathF.Pow(structure.Mass / 300f, 1.5f);
        var error = RotationVector(Quaternion.Normalize(target) * Quaternion.Conjugate(rotation));
        var torque = mass * flick.ForceScale * (TorqueSpring * error - TorqueDamper * spin);
        return torque / structure.Inertia;
    }

    private static Vector3 RotationVector(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        if (q.W < 0f)
            q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        var axis = new Vector3(q.X, q.Y, q.Z);
        float sine = axis.Length();
        if (sine < 1e-6f)
            return Vector3.Zero;
        return axis / sine * (2f * MathF.Atan2(sine, q.W));
    }

    private static Quaternion Integrate(Quaternion rotation, Vector3 spin, float dt)
    {
        float rate = spin.Length();
        if (rate < 1e-6f)
            return rotation;
        var step = Quaternion.CreateFromAxisAngle(spin / rate, rate * dt);
        return Quaternion.Normalize(step * rotation);
    }

    // Distance from the center to the lowest point: a box's projection onto the up axis or a sphere's radius.
    public static float LowestOffset(PathStructure2 structure, Quaternion rotation)
    {
        var rows = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        if (structure.Hull is { } hull)
        {
            // Only the up component of each rotated point is needed.
            float lowest = 0f;
            var points = hull.Points;
            for (int i = 0; i < points.Length; i++)
            {
                var p = points[i];
                lowest = MathF.Max(lowest, -(rows.M12 * p.X + rows.M22 * p.Y + rows.M32 * p.Z));
            }
            return lowest;
        }
        if (structure.Sphere)
            return structure.HalfExtents.X;
        var half = structure.HalfExtents;
        // Row 2 of the world rotation (the up axis components of each local axis).
        return MathF.Abs(rows.M12) * half.X + MathF.Abs(rows.M22) * half.Y + MathF.Abs(rows.M32) * half.Z;
    }

    private static int Index(int sample, int samples, float seconds, int steps)
    {
        float time = samples > 1 ? seconds * sample / (samples - 1) : 0f;
        return Math.Clamp((int)MathF.Round(time / ModifierPathModel.StepSeconds), 0, steps);
    }

    private static float Threshold(PathStructure2 structure) =>
        new PlayerCapsule(Vector3.Zero).Radius + ModifierPathModel.ContactExtentScale * structure.ContactExtent;

    private static float Distance(Vector3 player, Vector3 structure)
    {
        var capsule = new PlayerCapsule(player);
        float y = Math.Clamp(structure.Y - capsule.Center.Y, -capsule.HalfLength, capsule.HalfLength);
        return (structure - new Vector3(capsule.Center.X, capsule.Center.Y + y, capsule.Center.Z)).Length();
    }

    // Half extents of a box from its bounds at the current rotation: extent_i = sum_j |R_ij| h_j. A cube gives its
    // half edge exactly. Falls back to the smallest extent when the system is ill-conditioned.
    public static Vector3 EstimateHalfExtents(Quaternion rotation, Vector3 extents)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        // R_ij is the world axis i component of local axis j, which is the transposed matrix entry.
        float a11 = MathF.Abs(m.M11), a12 = MathF.Abs(m.M21), a13 = MathF.Abs(m.M31);
        float a21 = MathF.Abs(m.M12), a22 = MathF.Abs(m.M22), a23 = MathF.Abs(m.M32);
        float a31 = MathF.Abs(m.M13), a32 = MathF.Abs(m.M23), a33 = MathF.Abs(m.M33);
        float det = a11 * (a22 * a33 - a23 * a32) - a12 * (a21 * a33 - a23 * a31) + a13 * (a21 * a32 - a22 * a31);
        // The smallest extent is exact for a cube in any orientation, so use it when the system is singular.
        float mean = MathF.Min(extents.X, MathF.Min(extents.Y, extents.Z));
        if (MathF.Abs(det) < 0.05f)
            return new Vector3(mean);
        float x = (extents.X * (a22 * a33 - a23 * a32) - a12 * (extents.Y * a33 - a23 * extents.Z) +
            a13 * (extents.Y * a32 - a22 * extents.Z)) / det;
        float y = (a11 * (extents.Y * a33 - a23 * extents.Z) - extents.X * (a21 * a33 - a23 * a31) +
            a13 * (a21 * extents.Z - extents.Y * a31)) / det;
        float z = (a11 * (a22 * extents.Z - extents.Y * a32) - a12 * (a21 * extents.Z - extents.Y * a31) +
            extents.X * (a21 * a32 - a22 * a31)) / det;
        if (x <= 0.05f || y <= 0.05f || z <= 0.05f)
            return new Vector3(mean);
        return new Vector3(x, y, z);
    }
}
