using System.Numerics;

namespace RumbleFlightTrainer;

// Convex hull points for the structures whose meshes have a baked outline (ball, disc, rocks): the unique end points of the
// outline edges, in the body frame. Structures of one kind share one hull (and its facet search, a one-off cost of tens of
// milliseconds that runs on a background thread, because only a scene with two or more structures needs the facets).
internal static class StructureHulls
{
    private static readonly Dictionary<(string, int, int, int), PathHull> Cache = new();

    // `points` are the outline's end points relative to the center of mass, in the body frame. `meshName` and `scale` identify the
    // shape, so every structure of one kind finds the same hull.
    public static PathHull? Get(string meshName, Vector3 scale, IEnumerable<Vector3> points)
    {
        var key = (meshName, (int)MathF.Round(scale.X * 1000f), (int)MathF.Round(scale.Y * 1000f), (int)MathF.Round(scale.Z * 1000f));
        if (Cache.TryGetValue(key, out var cached))
            return cached;
        var seen = new HashSet<(int, int, int)>();
        var unique = new List<Vector3>();
        foreach (var v in points)
            if (seen.Add(((int)MathF.Round(v.X * 5000f), (int)MathF.Round(v.Y * 5000f), (int)MathF.Round(v.Z * 5000f))))
                unique.Add(v);
        if (unique.Count < 4)
            return null;
        var hull = new PathHull(unique.ToArray());
        Cache[key] = hull;
        Task.Run(() =>
        {
            try
            {
                _ = hull.Shape;
            }
            catch
            {
                // The scene builds the shape itself when it needs it.
            }
        });
        return hull;
    }
}
