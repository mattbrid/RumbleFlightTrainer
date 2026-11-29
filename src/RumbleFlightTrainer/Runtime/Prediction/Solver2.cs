using System.Numerics;

namespace RumbleFlightTrainer;

// One step's contacts against the floor and between structures, solved together the way the engine's PGS solver does it
// (RUMBLE 0.6: 6 position and 1 velocity iteration, patch friction, no improved patch friction, bounce threshold 2 m/s).
// - Every contact of every patch is a row of one sequential-impulse loop, so a lower body's floor contacts carry the weight of
//   whatever rests on it, and its friction limit grows with that weight.
// - Bodies closer than the contact distance already have contacts (speculative): the solver lets them close the gap in this
//   step and no further, so a falling body stops on the surface instead of sinking in and being pushed back out.
// - Overlap is removed by a separate position-only velocity (split impulse) at 80% per step, capped at the maximum
//   depenetration velocity, so pushing bodies apart adds no energy.
// - Friction follows the engine's patch model: each patch has up to two anchors, each with two tangent rows, and each row is
//   limited by the friction coefficient times the patch's whole normal impulse. With two anchors the patch can resist up to
//   twice the Coulomb force, which is what the engine does unless improved patch friction is on (it is off in RUMBLE).
internal sealed class ContactSolver
{
    public const int Iterations = 7;
    public const int PositionIterations = 6;
    private const float Baumgarte = 0.8f;
    private const float Slop = 0.002f;
    public const float MaxDepenetrationVelocity = 10f;

    private struct Row
    {
        public int A, B, Patch;
        public Vector3 Ra, Rb, Direction;
        // The angular parts: r x d for each body, and the inverse inertia times it (what one unit of impulse does to the spin).
        public Vector3 JacobianA, JacobianB, TurnA, TurnB;
        public float InverseMassA, InverseMassB;
        public float Mass, Target, PositionTarget, Impulse, PositionImpulse;
        // The contact point in body b's frame, to carry the impulse over to the next step.
        public Vector3 Local;
    }

    private struct Patch
    {
        public int NormalFirst, NormalCount, FrictionFirst, FrictionCount;
        public float StaticFriction, DynamicFriction;
        public bool Broken;
        public long Key;
    }

    // Last step's impulses per patch, matched to this step's points by position in body b's frame (warm starting).
    private sealed class Remembered
    {
        public int Normals, Anchors;
        public readonly Vector3[] NormalPoints = new Vector3[Manifold.MaxPoints];
        public readonly float[] NormalImpulses = new float[Manifold.MaxPoints];
        public readonly Vector3[] AnchorPoints = new Vector3[2];
        public readonly Vector3[] AnchorImpulses = new Vector3[2];
    }

    private readonly Dictionary<long, Remembered> previous = new();
    private readonly Stack<Remembered> spare = new();
    private const float MatchDistanceSquared = 0.02f * 0.02f;

    private Row[] normals = new Row[64];
    private Row[] frictions = new Row[64];
    private Patch[] patches = new Patch[16];
    private int normalCount, frictionCount, patchCount;

    // Body state for the solve. A body with zero inverse mass is static (sleeping or halted).
    public Vector3[] Velocity = Array.Empty<Vector3>();
    public Vector3[] Spin = Array.Empty<Vector3>();
    public Vector3[] PositionVelocity = Array.Empty<Vector3>();
    public Vector3[] PositionSpin = Array.Empty<Vector3>();
    public float[] InverseMass = Array.Empty<float>();
    public Matrix3[] InverseInertia = Array.Empty<Matrix3>();
    // Bodies that touch the floor (or another body) this step, with the largest normal impulse seen.
    public bool[] TouchesFloor = Array.Empty<bool>();

    // Forgets the warm-start memory of an earlier run, so one solver can serve many runs without allocating again.
    public void Reset()
    {
        foreach (var entry in previous.Values)
            spare.Push(entry);
        previous.Clear();
        normalCount = frictionCount = patchCount = 0;
    }

    public void Resize(int bodies)
    {
        if (Velocity.Length == bodies)
            return;
        Velocity = new Vector3[bodies];
        Spin = new Vector3[bodies];
        PositionVelocity = new Vector3[bodies];
        PositionSpin = new Vector3[bodies];
        InverseMass = new float[bodies];
        InverseInertia = new Matrix3[bodies];
        TouchesFloor = new bool[bodies];
    }

    public void Begin()
    {
        normalCount = frictionCount = patchCount = 0;
        Array.Clear(PositionVelocity);
        Array.Clear(PositionSpin);
        Array.Clear(TouchesFloor);
    }

    public int PatchCount => patchCount;

    // b is the body the normal points to; a = -1 is the floor (static).
    public void AddPatch(int a, int b, Vector3 centreA, Vector3 centreB, Quaternion rotationB, Manifold manifold,
        PathMaterial material, float bounceThreshold, float dt)
    {
        if (manifold.Count == 0)
            return;
        var n = manifold.Normal;
        if (patchCount == patches.Length)
            Array.Resize(ref patches, patchCount * 2);
        var patch = new Patch
        {
            NormalFirst = normalCount,
            NormalCount = manifold.Count,
            FrictionFirst = frictionCount,
            StaticFriction = material.StaticFriction,
            DynamicFriction = material.DynamicFriction,
            Key = (long)(a + 1) << 32 | (uint)b
        };
        previous.TryGetValue(patch.Key, out var remembered);
        var toLocal = Quaternion.Conjugate(rotationB);

        float approach = 0f;
        for (int c = 0; c < manifold.Count; c++)
        {
            var point = manifold.Points[c];
            float speed = -Vector3.Dot(RelativeVelocity(a, b, point - centreA, point - centreB), n);
            approach = MathF.Max(approach, speed);
        }
        // The engine bounces only when the approach is faster than the bounce threshold.
        float restitution = approach > bounceThreshold ? material.Bounciness : 0f;

        for (int c = 0; c < manifold.Count; c++)
        {
            var point = manifold.Points[c];
            float separation = manifold.Separations[c];
            var row = MakeRow(a, b, point - centreA, point - centreB, n, patchCount);
            float closing = -Vector3.Dot(RelativeVelocity(a, b, row.Ra, row.Rb), n);
            // A gap may close during this step and no more. A touching contact stops the approach, or bounces it.
            row.Target = separation > 0f ? -separation / dt : 0f;
            if (restitution > 0f && separation <= Slop && closing > bounceThreshold)
                row.Target = MathF.Max(row.Target, restitution * closing);
            row.PositionTarget = separation < -Slop ? MathF.Min(Baumgarte * (-separation - Slop) / dt, MaxDepenetrationVelocity) : 0f;
            row.Local = Vector3.Transform(point - centreB, toLocal);
            if (remembered is not null && separation < ContactSolverWarmGap)
                for (int m = 0; m < remembered.Normals; m++)
                    if ((remembered.NormalPoints[m] - row.Local).LengthSquared() < MatchDistanceSquared)
                    {
                        row.Impulse = remembered.NormalImpulses[m];
                        break;
                    }
            if (normalCount == normals.Length)
                Array.Resize(ref normals, normalCount * 2);
            normals[normalCount++] = row;
            if (a < 0 && separation <= PathScene2.ContactTolerance)
                TouchesFloor[b] = true;
        }

        // Friction anchors: the deepest point and the point farthest from it (the manifold keeps them first and second).
        int anchors = manifold.Count >= 2 && (manifold.Points[1] - manifold.Points[0]).LengthSquared() > 1e-4f ? 2 : 1;
        var centre = Vector3.Zero;
        for (int c = 0; c < manifold.Count; c++)
            centre += manifold.Points[c];
        centre /= manifold.Count;
        var sliding = RelativeVelocity(a, b, centre - centreA, centre - centreB);
        sliding -= n * Vector3.Dot(sliding, n);
        var t1 = sliding.LengthSquared() > 1e-6f ? Vector3.Normalize(sliding) : Vector3.Normalize(ConvexShape.Perpendicular(n));
        var t2 = Vector3.Cross(n, t1);
        for (int k = 0; k < anchors; k++)
        {
            var point = manifold.Points[k];
            if (frictionCount + 2 > frictions.Length)
                Array.Resize(ref frictions, frictions.Length * 2);
            var first = MakeRow(a, b, point - centreA, point - centreB, t1, patchCount);
            var second = MakeRow(a, b, point - centreA, point - centreB, t2, patchCount);
            first.Local = second.Local = Vector3.Transform(point - centreB, toLocal);
            if (remembered is not null)
                for (int m = 0; m < remembered.Anchors; m++)
                    if ((remembered.AnchorPoints[m] - first.Local).LengthSquared() < MatchDistanceSquared)
                    {
                        first.Impulse = Vector3.Dot(remembered.AnchorImpulses[m], t1);
                        second.Impulse = Vector3.Dot(remembered.AnchorImpulses[m], t2);
                        break;
                    }
            frictions[frictionCount++] = first;
            frictions[frictionCount++] = second;
        }
        patch.FrictionCount = frictionCount - patch.FrictionFirst;
        patches[patchCount++] = patch;
    }

    private Row MakeRow(int a, int b, Vector3 ra, Vector3 rb, Vector3 direction, int patch)
    {
        var row = new Row { A = a, B = b, Ra = ra, Rb = rb, Direction = direction, Patch = patch };
        row.InverseMassB = InverseMass[b];
        row.JacobianB = Vector3.Cross(rb, direction);
        row.TurnB = InverseInertia[b].Times(row.JacobianB);
        float k = row.InverseMassB + Vector3.Dot(row.JacobianB, row.TurnB);
        if (a >= 0)
        {
            row.InverseMassA = InverseMass[a];
            row.JacobianA = Vector3.Cross(ra, direction);
            row.TurnA = InverseInertia[a].Times(row.JacobianA);
            k += row.InverseMassA + Vector3.Dot(row.JacobianA, row.TurnA);
        }
        row.Mass = k > 1e-9f ? 1f / k : 0f;
        return row;
    }

    // Relative speed along the row's direction (b against a).
    private float Speed(in Row row)
    {
        float speed = Vector3.Dot(row.Direction, Velocity[row.B]) + Vector3.Dot(row.JacobianB, Spin[row.B]);
        if (row.A >= 0)
            speed -= Vector3.Dot(row.Direction, Velocity[row.A]) + Vector3.Dot(row.JacobianA, Spin[row.A]);
        return speed;
    }

    private float PositionSpeed(in Row row)
    {
        float speed = Vector3.Dot(row.Direction, PositionVelocity[row.B]) + Vector3.Dot(row.JacobianB, PositionSpin[row.B]);
        if (row.A >= 0)
            speed -= Vector3.Dot(row.Direction, PositionVelocity[row.A]) + Vector3.Dot(row.JacobianA, PositionSpin[row.A]);
        return speed;
    }

    private Vector3 RelativeVelocity(int a, int b, Vector3 ra, Vector3 rb)
    {
        var v = Velocity[b] + Vector3.Cross(Spin[b], rb);
        if (a >= 0)
            v -= Velocity[a] + Vector3.Cross(Spin[a], ra);
        return v;
    }

    private void Apply(in Row row, float impulse)
    {
        Velocity[row.B] += row.Direction * (impulse * row.InverseMassB);
        Spin[row.B] += row.TurnB * impulse;
        if (row.A >= 0)
        {
            Velocity[row.A] -= row.Direction * (impulse * row.InverseMassA);
            Spin[row.A] -= row.TurnA * impulse;
        }
    }

    private void ApplyPosition(in Row row, float impulse)
    {
        PositionVelocity[row.B] += row.Direction * (impulse * row.InverseMassB);
        PositionSpin[row.B] += row.TurnB * impulse;
        if (row.A >= 0)
        {
            PositionVelocity[row.A] -= row.Direction * (impulse * row.InverseMassA);
            PositionSpin[row.A] -= row.TurnA * impulse;
        }
    }

    // Contacts closer than this start from last step's impulse.
    private const float ContactSolverWarmGap = 0.005f;

    public void Solve()
    {
        for (int r = 0; r < normalCount; r++)
            if (normals[r].Impulse != 0f)
                Apply(normals[r], normals[r].Impulse);
        for (int r = 0; r < frictionCount; r++)
            if (frictions[r].Impulse != 0f)
                Apply(frictions[r], frictions[r].Impulse);
        for (int iteration = 0; iteration < Iterations; iteration++)
        {
            bool position = iteration < PositionIterations;
            for (int p = 0; p < patchCount; p++)
            {
                ref var patch = ref patches[p];
                float total = 0f;
                for (int r = patch.NormalFirst; r < patch.NormalFirst + patch.NormalCount; r++)
                {
                    ref var row = ref normals[r];
                    if (row.Mass <= 0f)
                        continue;
                    float speed = Speed(row);
                    float impulse = row.Mass * (row.Target - speed);
                    float accumulated = MathF.Max(0f, row.Impulse + impulse);
                    impulse = accumulated - row.Impulse;
                    row.Impulse = accumulated;
                    if (impulse != 0f)
                        Apply(row, impulse);
                    total += accumulated;

                    if (position && row.PositionTarget > 0f)
                    {
                        float push = PositionSpeed(row);
                        float correction = row.Mass * (row.PositionTarget - push);
                        float sum = MathF.Max(0f, row.PositionImpulse + correction);
                        correction = sum - row.PositionImpulse;
                        row.PositionImpulse = sum;
                        if (correction != 0f)
                            ApplyPosition(row, correction);
                    }
                }

                // Each friction row may take up to mu times the patch's whole normal impulse. Once a row needs more than the
                // static limit the patch slides, and the dynamic coefficient applies for the rest of the step.
                for (int r = patch.FrictionFirst; r < patch.FrictionFirst + patch.FrictionCount; r++)
                {
                    ref var row = ref frictions[r];
                    if (row.Mass <= 0f)
                        continue;
                    float limit = (patch.Broken ? patch.DynamicFriction : patch.StaticFriction) * total;
                    float speed = Speed(row);
                    float accumulated = row.Impulse - row.Mass * speed;
                    if (MathF.Abs(accumulated) > limit)
                    {
                        if (!patch.Broken)
                        {
                            patch.Broken = true;
                            limit = patch.DynamicFriction * total;
                        }
                        accumulated = Math.Clamp(accumulated, -limit, limit);
                    }
                    float impulse = accumulated - row.Impulse;
                    row.Impulse = accumulated;
                    if (impulse != 0f)
                        Apply(row, impulse);
                }
            }
        }
        Remember();
    }

    // Keeps this step's impulses for the next step's patches.
    private void Remember()
    {
        foreach (var entry in previous.Values)
            spare.Push(entry);
        previous.Clear();
        for (int p = 0; p < patchCount; p++)
        {
            ref var patch = ref patches[p];
            var entry = spare.Count > 0 ? spare.Pop() : new Remembered();
            entry.Normals = patch.NormalCount;
            for (int i = 0; i < patch.NormalCount; i++)
            {
                entry.NormalPoints[i] = normals[patch.NormalFirst + i].Local;
                entry.NormalImpulses[i] = normals[patch.NormalFirst + i].Impulse;
            }
            entry.Anchors = patch.FrictionCount / 2;
            for (int i = 0; i < entry.Anchors; i++)
            {
                var first = frictions[patch.FrictionFirst + 2 * i];
                var second = frictions[patch.FrictionFirst + 2 * i + 1];
                entry.AnchorPoints[i] = first.Local;
                entry.AnchorImpulses[i] = first.Direction * first.Impulse + second.Direction * second.Impulse;
            }
            previous[patch.Key] = entry;
        }
    }

    // The bodies each structure patch connects, for the sleep groups. Floor patches connect nothing.
    public void CopyLinks(List<(int, int)> into)
    {
        into.Clear();
        for (int p = 0; p < patchCount; p++)
        {
            var row = normals[patches[p].NormalFirst];
            if (row.A >= 0)
                into.Add((row.A, row.B));
        }
    }
}
