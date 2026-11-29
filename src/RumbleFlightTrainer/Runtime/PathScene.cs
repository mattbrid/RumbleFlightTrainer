using System.Numerics;

namespace RumbleFlightTrainer;

// The player. Center is the rigidbody's center of mass. The floor is PlayerFeetOffset (0.97 m, measured while standing on two floors) below it.
// HasInput is false while the player is on the ground with no walking input: the game's movement controller then drives the horizontal
// velocity to zero (a velocity PID), so a grounded player stops in about half a second instead of sliding on.
internal readonly record struct PathPlayer(Vector3 Center, Vector3 Velocity, bool Grounded, bool HasInput = true);

[Flags]
internal enum PathFlags : byte { None = 0, OnFloor = 1, TouchingPlayer = 2 }

internal enum PathShape { Box, Sphere, Capsule }

// How the physics engine combines two materials. Higher priority wins when the two disagree.
internal enum PathCombine { Average = 0, Minimum = 1, Multiply = 2, Maximum = 3 }

// A collider's physics material, as the game reports it.
internal readonly record struct PathMaterial(float Bounciness, float DynamicFriction, float StaticFriction,
    PathCombine FrictionCombine, PathCombine BounceCombine)
{
    // Used when a material cannot be read. The friction is Unity's default, and the bounce is the cube's measured value.
    public static readonly PathMaterial Fallback = new(0.1f, 0.6f, 0.6f, PathCombine.Average, PathCombine.Average);

    // What the engine uses for two colliders touching: the higher-priority combine mode of the pair.
    public static PathMaterial Combine(PathMaterial a, PathMaterial b)
    {
        var friction = a.FrictionCombine >= b.FrictionCombine ? a.FrictionCombine : b.FrictionCombine;
        var bounce = a.BounceCombine >= b.BounceCombine ? a.BounceCombine : b.BounceCombine;
        return new PathMaterial(Mix(bounce, a.Bounciness, b.Bounciness), Mix(friction, a.DynamicFriction, b.DynamicFriction),
            Mix(friction, a.StaticFriction, b.StaticFriction), friction, bounce);
    }

    private static float Mix(PathCombine mode, float a, float b) => mode switch
    {
        PathCombine.Minimum => MathF.Min(a, b),
        PathCombine.Multiply => a * b,
        PathCombine.Maximum => MathF.Max(a, b),
        _ => 0.5f * (a + b)
    };
}

// The nearest surface below a point.
internal readonly record struct PathFloor(float Height, PathMaterial Material);

// What the prediction needs from the map. FloorBelow returns the nearest surface below a point, or null.
// Blocked reports whether a shape (a capsule uses X as its radius and Y as its half height) overlaps the map.
// BounceThreshold is the approach speed below which the engine applies no bounce.
internal interface IPathWorld
{
    float BounceThreshold { get; }
    PathFloor? FloorBelow(Vector3 origin);
    bool Blocked(Vector3 center, Quaternion rotation, Vector3 halfExtents, PathShape shape);
}

// A flat floor with no walls.
internal sealed class FlatPathWorld : IPathWorld
{
    private readonly PathFloor floor;

    public FlatPathWorld(float height) : this(height, PathMaterial.Fallback with { Bounciness = 0f })
    {
    }

    public FlatPathWorld(float height, PathMaterial material) => floor = new PathFloor(height, material);

    public float BounceThreshold => 2f;
    public PathFloor? FloorBelow(Vector3 origin) => origin.Y >= floor.Height ? floor : null;
    public bool Blocked(Vector3 center, Quaternion rotation, Vector3 halfExtents, PathShape shape) => false;
}

// Everything one run produces, sampled evenly over the run.
internal sealed class PathOutputs
{
    public PathOutputs(int structures, int samples)
    {
        Player = new Vector3[samples];
        PlayerGrounded = new bool[samples];
        Structures = new Vector3[structures][];
        Rotations = new Quaternion[structures][];
        Flags = new PathFlags[structures][];
        ContactSeconds = new float?[structures];
        HoldBreakSeconds = new float?[structures];
        BlockedSeconds = new float?[structures];
        for (int i = 0; i < structures; i++)
        {
            Structures[i] = new Vector3[samples];
            Rotations[i] = new Quaternion[samples];
            Flags[i] = new PathFlags[samples];
        }
    }

    // Offsets from each body's starting center.
    public Vector3[] Player { get; }
    public bool[] PlayerGrounded { get; }
    public Vector3[][] Structures { get; }
    public Quaternion[][] Rotations { get; }
    public PathFlags[][] Flags { get; }
    public float?[] ContactSeconds { get; }
    public float?[] HoldBreakSeconds { get; }
    // When a body ran into terrain and the prediction gave up on it.
    public float?[] BlockedSeconds { get; }
    public float? PlayerBlockedSeconds { get; set; }
}

// Player capsule dimensions and the box-extent helper still used by the HUD and the released-structure prediction. The simulation itself
// is PathScene2 (the earlier single-body solver that lived here is not used any more).
internal static class PathScene
{
    public const float PlayerRadius = 0.225f;
    public const float PlayerHalfLength = 0.8375f;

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
