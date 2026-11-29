using System.Numerics;

namespace RumbleFlightTrainer;

// A convex hull as body-frame points (relative to the centre of mass) and the radius of the sphere around them.
// The full point set drives floor contacts. A reduced set with its facets drives collisions with other structures and the
// shape of the inertia tensor.
internal sealed class PathHull
{
    private ConvexShape? shape;

    public PathHull(Vector3[] points)
    {
        Points = points;
        float radius = 0f;
        foreach (var point in points)
            radius = MathF.Max(radius, point.Length());
        Radius = radius;
    }

    public Vector3[] Points { get; }
    public float Radius { get; }
    public ConvexShape Shape => shape ??= ConvexShape.FromHull(this);
}

// PathStructure with an optional real hull. When Hull is set it replaces the box or sphere for floor contacts.
// ObservedAcceleration and ObservedAngularAcceleration (when HasObserved) are how the structure's velocity and spin have been changing
// over the last moments. The run keeps the part of that change the model's own forces at the start do not explain, fading it out.
internal readonly record struct PathStructure2(Vector3 Center, Vector3 Velocity, float Mass, float ContactExtent,
    ModifierDrive? Hold, ModifierDrive? Flick, Quaternion Rotation = default, Vector3 AngularVelocity = default,
    float Inertia = 1f, bool Sphere = false, Vector3 HalfExtents = default, bool Grounded = false, bool InContact = false,
    PathMaterial? Material = null, PathHull? Hull = null, ModifierDrive? Hold2 = null,
    Vector3 ObservedAcceleration = default, Vector3 ObservedAngularAcceleration = default, bool HasObserved = false)
{
    public Quaternion OrientedRotation => Rotation == default ? Quaternion.Identity : Rotation;
}

// A 3x3 symmetric matrix (an inertia tensor in some frame).
internal readonly record struct Matrix3(float XX, float XY, float XZ, float YY, float YZ, float ZZ)
{
    public static readonly Matrix3 Zero = new(0f, 0f, 0f, 0f, 0f, 0f);

    public static Matrix3 Diagonal(Vector3 d) => new(d.X, 0f, 0f, d.Y, 0f, d.Z);

    public Vector3 Times(Vector3 v) => new(XX * v.X + XY * v.Y + XZ * v.Z, XY * v.X + YY * v.Y + YZ * v.Z, XZ * v.X + YZ * v.Y + ZZ * v.Z);

    public float Trace => XX + YY + ZZ;

    public Matrix3 Scaled(float s) => new(XX * s, XY * s, XZ * s, YY * s, YZ * s, ZZ * s);

    public static Matrix3 operator +(Matrix3 a, Matrix3 b) =>
        new(a.XX + b.XX, a.XY + b.XY, a.XZ + b.XZ, a.YY + b.YY, a.YZ + b.YZ, a.ZZ + b.ZZ);

    public static Matrix3 Outer(Vector3 v) => new(v.X * v.X, v.X * v.Y, v.X * v.Z, v.Y * v.Y, v.Y * v.Z, v.Z * v.Z);

    public Matrix3 Inverse()
    {
        float c00 = YY * ZZ - YZ * YZ, c01 = XZ * YZ - XY * ZZ, c02 = XY * YZ - XZ * YY;
        float det = XX * c00 + XY * c01 + XZ * c02;
        if (MathF.Abs(det) < 1e-12f)
            return Zero;
        float inv = 1f / det;
        return new Matrix3(c00 * inv, c01 * inv, c02 * inv, (XX * ZZ - XZ * XZ) * inv, (XY * XZ - XX * YZ) * inv,
            (XX * YY - XY * XY) * inv);
    }

    // R M R^T for a rotation R (body to world).
    public Matrix3 Rotated(Quaternion rotation)
    {
        var m = Matrix4x4.CreateFromQuaternion(rotation);
        // Columns of R are the world images of the body axes. System.Numerics stores them as rows.
        var cx = new Vector3(m.M11, m.M12, m.M13);
        var cy = new Vector3(m.M21, m.M22, m.M23);
        var cz = new Vector3(m.M31, m.M32, m.M33);
        // Row r of R M R^T is R M (R^T e_r), and R^T e_r = (c_x[r], c_y[r], c_z[r]).
        var r0 = Back(Times(new Vector3(cx.X, cy.X, cz.X)), cx, cy, cz);
        var r1 = Back(Times(new Vector3(cx.Y, cy.Y, cz.Y)), cx, cy, cz);
        var r2 = Back(Times(new Vector3(cx.Z, cy.Z, cz.Z)), cx, cy, cz);
        return new Matrix3(r0.X, r0.Y, r0.Z, r1.Y, r1.Z, r2.Z);
    }

    // A body-frame vector mapped back to world: sum_j v_j c_j.
    private static Vector3 Back(Vector3 v, Vector3 cx, Vector3 cy, Vector3 cz) => v.X * cx + v.Y * cy + v.Z * cz;
}

// A convex body for structure-versus-structure collisions: its vertices, the unit normals of its facets, and each facet's
// vertex loop (body frame).
internal sealed class ConvexShape
{
    private const int MaxVertices = 32;

    public Vector3[] Vertices = Array.Empty<Vector3>();
    public Vector3[] FaceNormals = Array.Empty<Vector3>();
    // Distance from the centre to each facet plane along its normal.
    public float[] FaceOffsets = Array.Empty<float>();
    // The vertex indices of each facet in order around it. A facet with fewer than three vertices has an empty loop.
    public int[][] Faces = Array.Empty<int[]>();
    // The three local axes of a box, used for edge-versus-edge axes. Null for a general hull.
    public Vector3[]? BoxAxes;
    public float Radius;
    // Inertia tensor per kilogram about the centre of mass, in the body frame, from the solid shape.
    public Matrix3 UnitInertia;

    public static ConvexShape Box(Vector3 half)
    {
        var vertices = new Vector3[8];
        for (int i = 0; i < 8; i++)
            vertices[i] = new Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y, (i & 4) == 0 ? -half.Z : half.Z);
        float x2 = half.X * half.X, y2 = half.Y * half.Y, z2 = half.Z * half.Z;
        return new ConvexShape
        {
            Vertices = vertices,
            FaceNormals = new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ },
            FaceOffsets = new[] { half.X, half.X, half.Y, half.Y, half.Z, half.Z },
            Faces = new[]
            {
                new[] { 1, 3, 7, 5 }, new[] { 0, 4, 6, 2 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 5, 4 }, new[] { 4, 5, 7, 6 },
                new[] { 0, 1, 3, 2 }
            },
            BoxAxes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ },
            Radius = half.Length(),
            UnitInertia = Matrix3.Diagonal(new Vector3(y2 + z2, x2 + z2, x2 + y2) / 3f)
        };
    }

    public static ConvexShape FromHull(PathHull hull)
    {
        var points = Reduce(hull.Points, MaxVertices);
        var normals = Facets(points);
        var offsets = normals.Select(n => points.Max(p => Vector3.Dot(n, p))).ToArray();
        var shape = new ConvexShape { Vertices = points, FaceNormals = normals, FaceOffsets = offsets, Radius = hull.Radius };
        shape.Faces = Loops(points, normals, offsets, hull.Radius);
        shape.UnitInertia = SolidInertia(shape);
        return shape;
    }

    // Whether a world point lies inside the shape (or within `tolerance` of it) placed at centre/rotation.
    public bool Inside(Vector3 point, Vector3 centre, Quaternion rotation, float tolerance)
    {
        var local = Vector3.Transform(point - centre, Quaternion.Conjugate(rotation));
        for (int i = 0; i < FaceNormals.Length; i++)
            if (Vector3.Dot(FaceNormals[i], local) > FaceOffsets[i] + tolerance)
                return false;
        return true;
    }

    // Farthest-point sampling keeps the silhouette of the hull with fewer points.
    private static Vector3[] Reduce(Vector3[] points, int limit)
    {
        if (points.Length <= limit)
            return points;
        var chosen = new List<Vector3>(limit);
        var centre = Vector3.Zero;
        foreach (var point in points)
            centre += point;
        centre /= points.Length;
        var first = points[0];
        foreach (var point in points)
            if ((point - centre).LengthSquared() > (first - centre).LengthSquared())
                first = point;
        chosen.Add(first);
        var nearest = points.Select(p => (p - first).LengthSquared()).ToArray();
        while (chosen.Count < limit)
        {
            int best = 0;
            for (int i = 1; i < points.Length; i++)
                if (nearest[i] > nearest[best])
                    best = i;
            chosen.Add(points[best]);
            for (int i = 0; i < points.Length; i++)
                nearest[i] = MathF.Min(nearest[i], (points[i] - points[best]).LengthSquared());
        }
        return chosen.ToArray();
    }

    // Every plane through three points that has all the points on one side is a facet of the hull. A few dozen points make
    // this cheap, and it is done once per structure type.
    private static Vector3[] Facets(Vector3[] points)
    {
        const float eps = 1e-4f;
        var normals = new List<Vector3>();
        for (int i = 0; i < points.Length; i++)
            for (int j = i + 1; j < points.Length; j++)
                for (int k = j + 1; k < points.Length; k++)
                {
                    var n = Vector3.Cross(points[j] - points[i], points[k] - points[i]);
                    float length = n.Length();
                    if (length < 1e-6f)
                        continue;
                    n /= length;
                    float d = Vector3.Dot(n, points[i]);
                    bool above = false, below = false;
                    for (int m = 0; m < points.Length && !(above && below); m++)
                    {
                        float s = Vector3.Dot(n, points[m]) - d;
                        if (s > eps) above = true;
                        else if (s < -eps) below = true;
                    }
                    if (above && below)
                        continue;
                    if (above)
                        n = -n;
                    bool known = false;
                    foreach (var other in normals)
                        if (Vector3.Dot(other, n) > 0.995f)
                        {
                            known = true;
                            break;
                        }
                    if (!known)
                        normals.Add(n);
                }
        return normals.ToArray();
    }

    // The vertices on each facet plane, sorted by angle around the facet's centre.
    private static int[][] Loops(Vector3[] points, Vector3[] normals, float[] offsets, float radius)
    {
        float tolerance = MathF.Max(1e-3f, 0.01f * radius);
        var loops = new int[normals.Length][];
        for (int f = 0; f < normals.Length; f++)
        {
            var n = normals[f];
            var members = new List<int>();
            for (int i = 0; i < points.Length; i++)
                if (Vector3.Dot(n, points[i]) >= offsets[f] - tolerance)
                    members.Add(i);
            if (members.Count < 3)
            {
                loops[f] = Array.Empty<int>();
                continue;
            }
            var centre = Vector3.Zero;
            foreach (int i in members)
                centre += points[i];
            centre /= members.Count;
            var u = Vector3.Normalize(Perpendicular(n));
            var v = Vector3.Cross(n, u);
            loops[f] = members.OrderBy(i => MathF.Atan2(Vector3.Dot(points[i] - centre, v), Vector3.Dot(points[i] - centre, u))).ToArray();
        }
        return loops;
    }

    public static Vector3 Perpendicular(Vector3 n) =>
        MathF.Abs(n.X) < 0.57f ? Vector3.Cross(n, Vector3.UnitX) : Vector3.Cross(n, Vector3.UnitY);

    // Uniform-density solid inertia about the body origin (the centre of mass), per kilogram, from the facet loops.
    private static Matrix3 SolidInertia(ConvexShape shape)
    {
        float volume = 0f;
        var covariance = Matrix3.Zero;
        for (int f = 0; f < shape.Faces.Length; f++)
        {
            var loop = shape.Faces[f];
            if (loop.Length < 3)
                continue;
            var centre = Vector3.Zero;
            foreach (int i in loop)
                centre += shape.Vertices[i];
            centre /= loop.Length;
            for (int j = 0; j < loop.Length; j++)
            {
                var a = centre;
                var b = shape.Vertices[loop[j]];
                var c = shape.Vertices[loop[(j + 1) % loop.Length]];
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), shape.FaceNormals[f]) < 0f)
                    (b, c) = (c, b);
                float det = Vector3.Dot(a, Vector3.Cross(b, c));
                volume += det / 6f;
                covariance += (Matrix3.Outer(a) + Matrix3.Outer(b) + Matrix3.Outer(c) + Matrix3.Outer(a + b + c)).Scaled(det / 120f);
            }
        }
        if (volume <= 1e-9f)
        {
            float r2 = shape.Radius * shape.Radius * 0.4f;
            return Matrix3.Diagonal(new Vector3(r2));
        }
        float trace = covariance.Trace;
        var inertia = new Matrix3(trace - covariance.XX, -covariance.XY, -covariance.XZ, trace - covariance.YY, -covariance.YZ,
            trace - covariance.ZZ);
        return inertia.Scaled(1f / volume);
    }
}

// A convex shape placed in the world for one step: vertices, facet normals and facet plane distances.
internal sealed class WorldShape
{
    public Vector3[] Vertices = Array.Empty<Vector3>();
    public Vector3[] Normals = Array.Empty<Vector3>();
    public float[] Planes = Array.Empty<float>();
    public int Step = -1;

    public void Set(ConvexShape shape, Vector3 centre, Quaternion rotation)
    {
        if (Vertices.Length != shape.Vertices.Length)
            Vertices = new Vector3[shape.Vertices.Length];
        if (Normals.Length != shape.FaceNormals.Length)
        {
            Normals = new Vector3[shape.FaceNormals.Length];
            Planes = new float[shape.FaceNormals.Length];
        }
        var m = Matrix4x4.CreateFromQuaternion(rotation);
        for (int i = 0; i < Vertices.Length; i++)
            Vertices[i] = centre + Vector3.Transform(shape.Vertices[i], m);
        for (int f = 0; f < Normals.Length; f++)
        {
            Normals[f] = Vector3.TransformNormal(shape.FaceNormals[f], m);
            Planes[f] = Vector3.Dot(Normals[f], centre) + shape.FaceOffsets[f];
        }
    }
}

// A contact patch between two bodies: up to four points, each with its separation (negative when they overlap).
internal sealed class Manifold
{
    public const int MaxPoints = 4;
    public Vector3 Normal;
    public int Count;
    public readonly Vector3[] Points = new Vector3[MaxPoints];
    public readonly float[] Separations = new float[MaxPoints];

    public void Clear() => Count = 0;

    // Keeps the deepest point, the point farthest from it, and the two that span the largest area with them, as the engine
    // reduces a contact patch. The deepest point comes first and the farthest second.
    public void SetReduced(ReadOnlySpan<Vector3> points, ReadOnlySpan<float> separations, Vector3 normal)
    {
        Normal = normal;
        int n = points.Length;
        if (n <= MaxPoints)
        {
            int deepest = 0;
            for (int i = 1; i < n; i++)
                if (separations[i] < separations[deepest])
                    deepest = i;
            Count = 0;
            Add(points[deepest], separations[deepest]);
            int far = -1;
            float farDistance = -1f;
            for (int i = 0; i < n; i++)
                if (i != deepest && (points[i] - points[deepest]).LengthSquared() > farDistance)
                {
                    far = i;
                    farDistance = (points[i] - points[deepest]).LengthSquared();
                }
            if (far >= 0)
                Add(points[far], separations[far]);
            for (int i = 0; i < n; i++)
                if (i != deepest && i != far)
                    Add(points[i], separations[i]);
            return;
        }
        int a = 0;
        for (int i = 1; i < n; i++)
            if (separations[i] < separations[a])
                a = i;
        int b = a;
        float best = -1f;
        for (int i = 0; i < n; i++)
        {
            float d = (points[i] - points[a]).LengthSquared();
            if (d > best)
            {
                best = d;
                b = i;
            }
        }
        int c = a;
        best = -1f;
        float side = 0f;
        for (int i = 0; i < n; i++)
        {
            float area = Vector3.Dot(Vector3.Cross(points[b] - points[a], points[i] - points[a]), normal);
            if (MathF.Abs(area) > best)
            {
                best = MathF.Abs(area);
                c = i;
                side = area;
            }
        }
        int d4 = -1;
        best = 1e-8f;
        for (int i = 0; i < n; i++)
        {
            if (i == a || i == b || i == c)
                continue;
            // The point farthest outside the triangle, on the far side of the line from a to b, or beyond another edge.
            float area = -MathF.Sign(side) * Vector3.Dot(Vector3.Cross(points[b] - points[a], points[i] - points[a]), normal);
            float bc = MathF.Sign(side) * -Vector3.Dot(Vector3.Cross(points[c] - points[b], points[i] - points[b]), normal);
            float ca = MathF.Sign(side) * -Vector3.Dot(Vector3.Cross(points[a] - points[c], points[i] - points[c]), normal);
            float outside = MathF.Max(area, MathF.Max(bc, ca));
            if (outside > best)
            {
                best = outside;
                d4 = i;
            }
        }
        Count = 0;
        Add(points[a], separations[a]);
        if (b != a)
            Add(points[b], separations[b]);
        if (c != a && c != b)
            Add(points[c], separations[c]);
        if (d4 >= 0)
            Add(points[d4], separations[d4]);
    }

    public void Add(Vector3 point, float separation)
    {
        if (Count >= MaxPoints)
            return;
        Points[Count] = point;
        Separations[Count] = separation;
        Count++;
    }
}

// Collision between two predicted structures: a separating-axis test on facet normals (and edge axes for two boxes), then a
// contact patch from clipping the other body's most opposed facet against the reference facet, the way the engine builds a
// patch for two flat faces. Bodies closer than `margin` already get contacts, which lets the solver stop them as they meet.
internal static class PairContact
{
    // Edge axes win only when clearly better separated, which keeps stacked faces from flickering to an edge contact.
    private const float EdgeBias = 0.005f;
    private const float FaceBias = 0.001f;

    [ThreadStatic] private static Vector3[]? clipIn, clipOut, candidates;
    [ThreadStatic] private static WorldShape? scratchA, scratchB;
    [ThreadStatic] private static float[]? separationsBuffer;

    // Normal points from a to b.
    // `axis` carries a separating axis from one step to the next: most pairs that are close but not touching are rejected by it
    // without the full test. It is cleared when the bodies touch.
    // worldA and worldB are the two shapes already placed for this step (each body is placed once per step, not once per pair).
    public static bool Test(PathStructure2 a, Vector3 ca, Quaternion qa, ConvexShape? shapeA,
        PathStructure2 b, Vector3 cb, Quaternion qb, ConvexShape? shapeB, float margin, Manifold result, ref Vector3 axis,
        WorldShape? worldA = null, WorldShape? worldB = null)
    {
        result.Clear();
        bool sa = a.Sphere && a.Hull is null, sb = b.Sphere && b.Hull is null;
        if (sa && sb)
            return SphereSphere(ca, a.HalfExtents.X, cb, b.HalfExtents.X, margin, result);
        if (sa)
            return SphereBox(ca, a.HalfExtents.X, cb, qb, b.HalfExtents, flip: false, margin, result);
        if (sb)
            return SphereBox(cb, b.HalfExtents.X, ca, qa, a.HalfExtents, flip: true, margin, result);
        if (worldA is null)
            (worldA = scratchA ??= new WorldShape()).Set(shapeA!, ca, qa);
        if (worldB is null)
            (worldB = scratchB ??= new WorldShape()).Set(shapeB!, cb, qb);
        return Convex(ca, qa, shapeA!, cb, qb, shapeB!, margin, result, ref axis, worldA, worldB);
    }

    private static Vector3[] Buffer(ref Vector3[]? buffer, int size)
    {
        if (buffer is null || buffer.Length < size)
            buffer = new Vector3[Math.Max(size, 64)];
        return buffer;
    }

    private static bool Convex(Vector3 ca, Quaternion qa, ConvexShape a, Vector3 cb, Quaternion qb, ConvexShape b, float margin,
        Manifold result, ref Vector3 cached, WorldShape wa, WorldShape wb)
    {
        var va = wa.Vertices;
        var vb = wb.Vertices;
        int na = a.Vertices.Length, nb = b.Vertices.Length;
        if (cached != Vector3.Zero && Gap(cached, va, na, vb, nb) > margin)
            return false;
        cached = Vector3.Zero;

        // Face axes of a: separation of b's lowest vertex above a's face plane.
        float bestA = float.MinValue;
        int faceA = -1;
        for (int f = 0; f < a.FaceNormals.Length; f++)
        {
            var n = wa.Normals[f];
            float plane = wa.Planes[f];
            // Once a vertex is deeper than the best facet so far, this facet cannot be the best: stop early.
            float low = float.MaxValue, stop = bestA + plane;
            for (int i = 0; i < nb && low >= stop; i++)
                low = MathF.Min(low, Vector3.Dot(n, vb[i]));
            float separation = low - plane;
            if (separation > margin)
            {
                cached = n;
                return false;
            }
            if (separation > bestA)
            {
                bestA = separation;
                faceA = f;
            }
        }
        float bestB = float.MinValue;
        int faceB = -1;
        for (int f = 0; f < b.FaceNormals.Length; f++)
        {
            var n = wb.Normals[f];
            float plane = wb.Planes[f];
            // A facet of b only matters if it beats a's best facet by the reference bias, so stop at that depth too.
            float low = float.MaxValue, stop = MathF.Max(bestB, bestA - 2f * FaceBias) + plane;
            for (int i = 0; i < na && low >= stop; i++)
                low = MathF.Min(low, Vector3.Dot(n, va[i]));
            float separation = low - plane;
            if (separation > margin)
            {
                cached = -n;
                return false;
            }
            if (separation > bestB)
            {
                bestB = separation;
                faceB = f;
            }
        }
        float bestEdge = float.MinValue;
        var edgeAxis = Vector3.UnitY;
        if (a.BoxAxes is { } boxA && b.BoxAxes is { } boxB)
        {
            var toB = cb - ca;
            foreach (var la in boxA)
                foreach (var lb in boxB)
                {
                    var axis = Vector3.Cross(Vector3.Transform(la, qa), Vector3.Transform(lb, qb));
                    float length = axis.Length();
                    if (length < 1e-3f)
                        continue;
                    axis /= length;
                    if (Vector3.Dot(axis, toB) < 0f)
                        axis = -axis;
                    float maxA = float.MinValue, minB = float.MaxValue;
                    for (int i = 0; i < na; i++)
                        maxA = MathF.Max(maxA, Vector3.Dot(axis, va[i]));
                    for (int i = 0; i < nb; i++)
                        minB = MathF.Min(minB, Vector3.Dot(axis, vb[i]));
                    float separation = minB - maxA;
                    if (separation > margin)
                    {
                        cached = axis;
                        return false;
                    }
                    if (separation > bestEdge)
                    {
                        bestEdge = separation;
                        edgeAxis = axis;
                    }
                }
        }

        float bestFace = MathF.Max(bestA, bestB);
        if (bestEdge > bestFace + EdgeBias)
        {
            // Edge against edge: one point between the two most advanced vertices.
            Vector3 deepA = va[0], deepB = vb[0];
            for (int i = 1; i < na; i++)
                if (Vector3.Dot(edgeAxis, va[i]) > Vector3.Dot(edgeAxis, deepA))
                    deepA = va[i];
            for (int i = 1; i < nb; i++)
                if (Vector3.Dot(edgeAxis, vb[i]) < Vector3.Dot(edgeAxis, deepB))
                    deepB = vb[i];
            result.Normal = edgeAxis;
            result.Add(0.5f * (deepA + deepB), bestEdge);
            return true;
        }

        // A face of a is the reference unless b's best face is clearly better separated.
        bool referenceIsA = bestA >= bestB - FaceBias || faceB < 0 || b.Faces[faceB].Length < 3;
        if (referenceIsA && (faceA < 0 || a.Faces[faceA].Length < 3))
            referenceIsA = false;
        if (!referenceIsA && (faceB < 0 || b.Faces[faceB].Length < 3))
            return Fallback(va, na, vb, nb, a, ca, qa, faceA, bestA, result);

        var refShape = referenceIsA ? a : b;
        var incShape = referenceIsA ? b : a;
        var refRot = referenceIsA ? qa : qb;
        var incRot = referenceIsA ? qb : qa;
        var refCentre = referenceIsA ? ca : cb;
        var refWorld = referenceIsA ? va : vb;
        var incWorld = referenceIsA ? vb : va;
        int refFace = referenceIsA ? faceA : faceB;
        var refNormal = (referenceIsA ? wa : wb).Normals[refFace];
        float refPlane = (referenceIsA ? wa : wb).Planes[refFace];
        var incNormals = (referenceIsA ? wb : wa).Normals;

        // The incident facet: the one of the other body most opposed to the reference normal.
        int incFace = -1;
        float most = float.MaxValue;
        for (int f = 0; f < incShape.FaceNormals.Length; f++)
        {
            if (incShape.Faces[f].Length < 3)
                continue;
            float d = Vector3.Dot(incNormals[f], refNormal);
            if (d < most)
            {
                most = d;
                incFace = f;
            }
        }
        var normal = referenceIsA ? refNormal : -refNormal;
        if (incFace < 0)
            return Fallback(va, na, vb, nb, a, ca, qa, faceA, bestA, result);

        var loop = incShape.Faces[incFace];
        var input = Buffer(ref clipIn, 64);
        var output = Buffer(ref clipOut, 64);
        int count = 0;
        foreach (int i in loop)
            input[count++] = incWorld[i];
        var refLoop = refShape.Faces[refFace];
        var refCentroid = Vector3.Zero;
        foreach (int i in refLoop)
            refCentroid += refWorld[i];
        refCentroid /= refLoop.Length;
        for (int e = 0; e < refLoop.Length && count > 0; e++)
        {
            var p0 = refWorld[refLoop[e]];
            var p1 = refWorld[refLoop[(e + 1) % refLoop.Length]];
            var side = Vector3.Cross(p1 - p0, refNormal);
            float sideLength = side.Length();
            if (sideLength < 1e-6f)
                continue;
            side /= sideLength;
            if (Vector3.Dot(side, refCentroid - p0) > 0f)
                side = -side;
            int written = 0;
            for (int i = 0; i < count; i++)
            {
                var s = input[i];
                var t = input[(i + 1) % count];
                float ds = Vector3.Dot(side, s - p0), dt = Vector3.Dot(side, t - p0);
                if (ds <= 0f && written < 63)
                    output[written++] = s;
                if ((ds < 0f) != (dt < 0f) && written < 63)
                    output[written++] = s + (t - s) * (ds / (ds - dt));
            }
            (input, output) = (output, input);
            count = written;
        }
        clipIn = input;
        clipOut = output;

        var points = Buffer(ref candidates, 64);
        separationsBuffer ??= new float[64];
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            float separation = Vector3.Dot(refNormal, input[i]) - refPlane;
            if (separation > margin)
                continue;
            points[kept] = input[i] - refNormal * (0.5f * separation);
            separationsBuffer[kept] = separation;
            kept++;
        }
        if (kept == 0)
            return Fallback(va, na, vb, nb, a, ca, qa, faceA, bestA, result);
        result.SetReduced(points.AsSpan(0, kept), separationsBuffer.AsSpan(0, kept), normal);
        return true;
    }

    // How far b lies beyond a along an axis pointing from a to b.
    private static float Gap(Vector3 axis, Vector3[] va, int na, Vector3[] vb, int nb)
    {
        float maxA = float.MinValue, minB = float.MaxValue;
        for (int i = 0; i < na; i++)
            maxA = MathF.Max(maxA, Vector3.Dot(axis, va[i]));
        for (int i = 0; i < nb; i++)
            minB = MathF.Min(minB, Vector3.Dot(axis, vb[i]));
        return minB - maxA;
    }

    // No usable facet loop: one point between the deepest vertices along a's best face normal.
    private static bool Fallback(Vector3[] va, int na, Vector3[] vb, int nb, ConvexShape a, Vector3 ca, Quaternion qa, int faceA,
        float separation, Manifold result)
    {
        var n = faceA >= 0 ? Vector3.Transform(a.FaceNormals[faceA], qa) : Vector3.UnitY;
        Vector3 deepA = va[0], deepB = vb[0];
        for (int i = 1; i < na; i++)
            if (Vector3.Dot(n, va[i]) > Vector3.Dot(n, deepA))
                deepA = va[i];
        for (int i = 1; i < nb; i++)
            if (Vector3.Dot(n, vb[i]) < Vector3.Dot(n, deepB))
                deepB = vb[i];
        result.Normal = n;
        result.Add(0.5f * (deepA + deepB), separation);
        return true;
    }

    private static bool SphereSphere(Vector3 ca, float ra, Vector3 cb, float rb, float margin, Manifold result)
    {
        var d = cb - ca;
        float distance = d.Length();
        float separation = distance - ra - rb;
        if (separation > margin)
            return false;
        var n = distance < 1e-6f ? Vector3.UnitY : d / distance;
        result.Normal = n;
        result.Add(ca + n * (ra + 0.5f * separation), separation);
        return true;
    }

    // flip: the sphere is the second body, so the normal returned runs from the box to the sphere.
    private static bool SphereBox(Vector3 sphere, float radius, Vector3 box, Quaternion q, Vector3 half, bool flip, float margin,
        Manifold result)
    {
        var inverse = Quaternion.Conjugate(q);
        var local = Vector3.Transform(sphere - box, inverse);
        var clamped = Vector3.Clamp(local, -half, half);
        var delta = local - clamped;
        float distance = delta.Length();
        Vector3 normalLocal;
        float separation;
        Vector3 pointLocal;
        if (distance > 1e-6f)
        {
            separation = distance - radius;
            if (separation > margin)
                return false;
            normalLocal = delta / distance;
            pointLocal = clamped;
        }
        else
        {
            var gap = half - Vector3.Abs(local);
            int axis = gap.X <= gap.Y && gap.X <= gap.Z ? 0 : gap.Y <= gap.Z ? 1 : 2;
            normalLocal = Vector3.Zero;
            float sign = (axis == 0 ? local.X : axis == 1 ? local.Y : local.Z) >= 0f ? 1f : -1f;
            if (axis == 0) normalLocal.X = sign; else if (axis == 1) normalLocal.Y = sign; else normalLocal.Z = sign;
            separation = -((axis == 0 ? gap.X : axis == 1 ? gap.Y : gap.Z) + radius);
            pointLocal = local;
        }
        var worldNormal = Vector3.Transform(normalLocal, q);
        var point = box + Vector3.Transform(pointLocal, q);
        result.Normal = flip ? worldNormal : -worldNormal;
        result.Add(point, separation);
        return true;
    }
}
