using MelonLoader;
using System.Reflection;
using System.Text.Json;

namespace RumbleFlightTrainer;

internal static class FlightBakedWireframes
{
    public const int MaxEdges = 96;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly Lazy<Dictionary<string, Wireframe>> Assets = new(Load);

    public static void Preload() => _ = Assets.Value;

    private sealed record Wireframe(int FormatVersion, string GameVersion, string MeshName, string CookingOptions,
        MeshLocalBounds Bounds, Vec3 Scale, MeshEdge[] Edges);

    public static bool HasBakedOutline(string? meshName) => meshName is
        "Ball" or "Structure_Ball" or "Structures_Ball" or
        "SmallRock" or "Strucutre_SmallRock" or "LargeRock" or "Structure_Boulder" or "Structure_Disc";

    // RUMBLE 0.6 names these meshes differently from the 0.5 meshes the outlines were baked from. The geometry is the same (the
    // bounds and cooking options still match), so each name maps to the asset baked under its old name.
    private static string BakedName(string meshName) => meshName switch
    {
        "Structure_Ball" or "Structures_Ball" => "Ball",
        "Strucutre_SmallRock" => "SmallRock",
        "Structure_Boulder" => "LargeRock",
        _ => meshName
    };

    private static readonly HashSet<string> ReportedMismatches = new(StringComparer.Ordinal);

    // The game version is not part of the match: Application.version changed with RUMBLE 0.6 while these
    // meshes may not have. The mesh name, cooking options, local bounds and scale identify the geometry.
    public static MeshEdge[]? Match(ColliderShape shape, string gameVersion, Vec3 scale)
    {
        if (shape is not { Kind: "mesh", Convex: true, MeshName: { } name, MeshBounds: { } bounds })
        {
            return null;
        }
        if (!Assets.Value.TryGetValue(BakedName(name), out var asset))
        {
            return null;
        }
        if (asset.CookingOptions == shape.CookingOptions && Near(asset.Bounds.Center, bounds.Center) &&
            Near(asset.Bounds.Size, bounds.Size) && Near(asset.Scale, scale))
        {
            return asset.Edges;
        }

        if (ReportedMismatches.Add(name))
            MelonLogger.Warning($"Baked wireframe for {name} (game {asset.GameVersion}) does not match game {gameVersion}: " +
                $"cooking {shape.CookingOptions}, bounds center {bounds.Center}, size {bounds.Size}, scale {scale}.");
        return null;
    }

    private static Dictionary<string, Wireframe> Load()
    {
        var assets = new Dictionary<string, Wireframe>(StringComparer.Ordinal);
        var assembly = Assembly.GetExecutingAssembly();
        foreach (string name in new[] { "Ball", "SmallRock", "LargeRock", "Disk" })
        {
            using var stream = assembly.GetManifestResourceStream($"RumbleFlightTrainer.Wireframes.{name}.json");
            if (stream is not null && JsonSerializer.Deserialize<Wireframe>(stream, Json) is
                { FormatVersion: 1, Edges.Length: >= 6 and <= MaxEdges } asset)
                assets.Add(asset.MeshName, asset);
        }
        return assets;
    }

    private static bool Near(Vec3 left, Vec3 right)
    {
        const float tolerance = 0.0001f;
        return MathF.Abs(left.X - right.X) <= tolerance && MathF.Abs(left.Y - right.Y) <= tolerance &&
            MathF.Abs(left.Z - right.Z) <= tolerance;
    }
}
