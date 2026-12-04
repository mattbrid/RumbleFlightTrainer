using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private const int CapsuleWireSteps = 10;
    private const float ContactCrossMeters = 0.07f;
    private readonly List<WireGhost> ghosts = new();
    private readonly Dictionary<Material, Material> projectionMaterials = new();
    private Material? projectionOutline;
    private static readonly System.Numerics.Vector3[][] CapsuleWire = BuildCapsuleWire();
    private static readonly System.Numerics.Vector3[][] ContactCross =
    {
        new[] { new System.Numerics.Vector3(-ContactCrossMeters, 0f, 0f), new System.Numerics.Vector3(ContactCrossMeters, 0f, 0f) },
        new[] { new System.Numerics.Vector3(0f, -ContactCrossMeters, 0f), new System.Numerics.Vector3(0f, ContactCrossMeters, 0f) },
        new[] { new System.Numerics.Vector3(0f, 0f, -ContactCrossMeters), new System.Numerics.Vector3(0f, 0f, ContactCrossMeters) }
    };

    private sealed class WireGhost
    {
        public readonly List<HudLine> Lines = new();
        // Drawn with the red hit-warning outline: the structure is predicted to hit hard enough to break.
        public bool Warning;
    }

    private Material? projectionWarningOutline;
    private Transform? projectionRoot;
    private int projectionTick = int.MinValue;
    private bool projectionStale = true;
    private System.Numerics.Vector3 projectionReference;

    private Transform ProjectionRoot => projectionRoot ??= Child(root.transform, "Projections").transform;
    private Vector3[] placeScratch = new Vector3[64];

    // Wireframe copies of each structure (and of the player capsule in the physics HUD) along the predicted paths, using the
    // same collider outlines the physics HUD draws. The nearest copy sits a fraction of the interval ahead and moves one tick
    // closer every tick, then jumps back out to a full interval when the player catches it, so the copies appear to flow past
    // the player. Every later copy is one interval beyond the one before. A small cross, in the structure's color, marks the
    // point where a structure touches the player capsule. In the world the player copy is left out because it blocks the
    // view. In the physics HUD the copies are scaled down around the capsule.
    private void DrawProjections(Vector3? playerCenter, bool periodic)
    {
        // The copies come from the scene timeline (see FlightHudView.SceneBlend.cs). The lines are rewritten once per physics tick:
        // in the world they stay put between ticks, and in the physics HUD their parent follows the HUD and your smoothed position
        // every frame, so they move with you without rewriting every line.
        var parent = ProjectionRoot;
        bool hud = heldStyle.InPhysicsHud;
        bool timeline = sceneOutputs is not null && currentRun is not null && sceneSeconds > 0f;
        if (hud)
            parent.position = anchor.position +
                (timeline ? ToUnity((projectionReference - SmoothPlayer(0f)) * PhysicsPlacementScale) : Vector3.zero);
        int tick = PhysicsTick();
        if (tick == projectionTick && !projectionStale)
            return;
        projectionTick = tick;
        projectionStale = false;

        int used = 0;
        if (timeline && sceneOutputs is { } outputs && currentRun is { } run)
        {
            // The simulation always covers you and every structure (impacts need all of it); what is drawn follows the projection
            // switches: ShowPlayerProjections for your capsule copy, ShowStructureProjections for the structure copies and their crosses.
            bool showPlayerCopy = flightPathStyle.ShowPlayerProjections;
            bool showStructureCopies = flightPathStyle.ShowStructureProjections;
            int samples = outputs.Player.Length;
            var origin = SmoothPlayer(0f);
            projectionReference = origin;
            if (periodic)
            {
                float interval = Mathf.Max(0.05f, flightPathStyle.ProjectionIntervalSeconds);
                // How far ahead the nearest copy is: interval, then one tick less each tick, down to a tick before it wraps.
                float elapsed = Time.realtimeSinceStartup % interval;
                float first = Mathf.Max(ModifierPathModel.StepSeconds, interval - Mathf.Floor(elapsed / ModifierPathModel.StepSeconds) * ModifierPathModel.StepSeconds);
                for (float time = first; time <= sceneSeconds + 1e-4f; time += interval)
                {
                    var capsuleCenter = SmoothPlayer(time);
                    if (hud && showPlayerCopy)
                        Place(CapsuleWire, capsuleCenter, System.Numerics.Quaternion.Identity, hitbox, ref used, origin);

                    for (int i = 0; i < sceneBodies.Count && showStructureCopies; i++)
                    {
                        var body = sceneBodies[i];
                        // Each path has its own length (a released structure's window, or its impact), so copies stop where it stops.
                        if (!SmoothStructure(body.Key, time, out var position, out var rotation, out float remaining) ||
                            time > remaining + 1e-4f || remaining < 0.04f)
                            continue;
                        float end = i < sceneHorizons.Count ? sceneHorizons[i] : sceneSeconds;
                        float own = Mathf.Clamp((time + Time.time - run.Time) / Mathf.Max(end, 1e-3f) * (samples - 1), 0f, samples - 1);
                        int nearest = Mathf.Min(Mathf.RoundToInt(own), samples - 1);
                        var wire = body.Wire ?? FallbackWire(body);
                        var material = structureColors.ContainsKey(body.Key) ? StructureMaterial(body.Key) : hitbox;
                        bool warning = i < sceneImpacts.Count && sceneImpacts[i] is not null;
                        Place(wire, position, rotation, material, ref used, hud ? origin : null, warning);
                        if ((outputs.Flags[i][nearest] & PathFlags.TouchingPlayer) != 0)
                            Place(ContactCross, ContactPoint(capsuleCenter, position), System.Numerics.Quaternion.Identity, material,
                                ref used, hud ? origin : null, warning);
                    }
                }
            }

            // A predicted impact is always shown: the structure where it will hit, and a cross where it meets the player. Both are
            // fixed points in the world from the run that found them.
            for (int i = 0; i < sceneBodies.Count && i < sceneImpacts.Count; i++)
            {
                if (sceneImpacts[i] is not { } impact)
                    continue;
                var body = sceneBodies[i];
                var position = body.Center + impact.StructureOffset;
                var wire = body.Wire ?? FallbackWire(body);
                var material = structureColors.ContainsKey(body.Key) ? StructureMaterial(body.Key) : hitbox;
                Place(wire, position, impact.StructureRotation, material, ref used, hud ? origin : null, warning: true);
                if (impact.Player)
                {
                    var capsuleCenter = run.Center + impact.PlayerOffset;
                    Place(ContactCross, ContactPoint(capsuleCenter, position), System.Numerics.Quaternion.Identity, material,
                        ref used, hud ? origin : null, warning: true);
                }
            }
        }

        for (int i = used; i < ghosts.Count; i++)
            foreach (var line in ghosts[i].Lines)
                line.Enabled = false;
    }

    // Where the structure meets the capsule: the capsule surface toward the structure's center, found from the nearest
    // point on the capsule's axis.
    private static System.Numerics.Vector3 ContactPoint(System.Numerics.Vector3 capsuleCenter, System.Numerics.Vector3 structure)
    {
        float y = Mathf.Clamp(structure.Y - capsuleCenter.Y, -(PathScene.PlayerHalfLength - PathScene.PlayerRadius),
            PathScene.PlayerHalfLength - PathScene.PlayerRadius);
        var axis = new System.Numerics.Vector3(capsuleCenter.X, capsuleCenter.Y + y, capsuleCenter.Z);
        var toward = structure - axis;
        float length = toward.Length();
        return length < 1e-4f ? axis : axis + toward / length * PathScene.PlayerRadius;
    }

    // Draws one wire at a pose. With a physics HUD origin, positions scale down around the capsule and copies beyond the
    // HUD's edge are skipped.
    private void Place(System.Numerics.Vector3[][] wire, System.Numerics.Vector3 position, System.Numerics.Quaternion rotation,
        Material material, ref int used, System.Numerics.Vector3? hudOrigin, bool warning = false)
    {
        if (used == ghosts.Count)
            ghosts.Add(new WireGhost());
        var ghost = ghosts[used++];
        for (int s = 0; s < wire.Length; s++)
        {
            if (s == ghost.Lines.Count)
            {
                var created = CreateProjectionLine(material);
                if (ghost.Warning)
                    ApplyProjectionOutline(created, true);
                ghost.Lines.Add(created);
            }
            var line = ghost.Lines[s];
            line.Material = ProjectionMaterial(material);
            var strip = wire[s];
            if (placeScratch.Length < strip.Length)
                placeScratch = new Vector3[strip.Length];
            for (int i = 0; i < strip.Length; i++)
                placeScratch[i] = ProjectionPoint(position + System.Numerics.Vector3.Transform(strip[i], rotation), hudOrigin);
            line.SetPositions(placeScratch, strip.Length);
            line.Enabled = true;
        }
        for (int s = wire.Length; s < ghost.Lines.Count; s++)
            ghost.Lines[s].Enabled = false;
        if (ghost.Warning != warning)
        {
            ghost.Warning = warning;
            foreach (var line in ghost.Lines)
                ApplyProjectionOutline(line, warning);
        }
    }

    // The ordinary dark projection border, or the red hit-warning border the structure itself gets, at the projection's opacity.
    private void ApplyProjectionOutline(HudLine line, bool warning)
    {
        float normal = heldStyle.InPhysicsHud
            ? physicsStyle.LineOutlineThicknessMeters
            : flightPathStyle.PathOutlineWidth * flightPathStyle.ProjectionOutlineScale;
        if (!warning)
        {
            line.SetOutline(ProjectionOutline(), normal);
            return;
        }
        if (projectionWarningOutline is null)
        {
            projectionWarningOutline = new Material(hitWarningOutline);
            materials.Add(projectionWarningOutline);
            var color = hitWarningOutline.GetColor("_Color");
            projectionWarningOutline.SetColor("_Color", new Color(color.r, color.g, color.b, flightPathStyle.ProjectionOpacity));
        }
        float ratio = Mathf.Max(1f, physicsStyle.HitWarningOutlineThicknessMeters / Mathf.Max(1e-6f, physicsStyle.LineOutlineThicknessMeters));
        line.SetOutline(projectionWarningOutline, Mathf.Max(normal * ratio, physicsStyle.HitWarningOutlineThicknessMeters));
    }

    private Vector3 ProjectionPoint(System.Numerics.Vector3 world, System.Numerics.Vector3? hudOrigin)
    {
        if (hudOrigin is { } reference)
            return ToUnity((world - reference) * PhysicsPlacementScale);
        return ToUnity(world);
    }

    private HudLine CreateProjectionLine(Material material)
    {
        var points = new[] { Vector3.zero, Vector3.up };
        HudLine line;
        float outline;
        if (heldStyle.InPhysicsHud)
        {
            line = Line(ProjectionRoot, "Projection", ProjectionMaterial(material), 0.0016f, DrawOrder.Wireframe, points);
            outline = physicsStyle.LineOutlineThicknessMeters;
        }
        else
        {
            // In the world the HUD's stroke is too thin to see, so the path width is scaled up. The outline scales separately.
            outline = flightPathStyle.PathOutlineWidth * flightPathStyle.ProjectionOutlineScale;
            line = Line(ProjectionRoot, "Projection", ProjectionMaterial(material),
                flightPathStyle.PathWidth * flightPathStyle.ProjectionLineScale, outline, DrawOrder.Wireframe, points);
        }
        // The black border fades with the stroke.
        line.SetOutline(ProjectionOutline(), outline);
        return line;
    }

    // A copy of a line material with the projection opacity in its alpha.
    private Material ProjectionMaterial(Material source)
    {
        if (!projectionMaterials.TryGetValue(source, out var material))
        {
            material = new Material(source);
            materials.Add(material);
            var color = source.GetColor("_Color");
            material.SetColor("_Color", new Color(color.r, color.g, color.b, flightPathStyle.ProjectionOpacity));
            projectionMaterials[source] = material;
        }
        return material;
    }

    private Material ProjectionOutline()
    {
        if (projectionOutline is null)
        {
            projectionOutline = new Material(lineOutline);
            materials.Add(projectionOutline);
            var color = lineOutline.GetColor("_Color");
            projectionOutline.SetColor("_Color", new Color(color.r, color.g, color.b, flightPathStyle.ProjectionOpacity));
        }
        return projectionOutline;
    }

    // Used when a structure's collider outline could not be read: a box, or three circles for a ball.
    private static System.Numerics.Vector3[][] FallbackWire(ProjectionBody body)
    {
        var half = body.HalfExtents;
        if (body.Sphere)
        {
            var strips = new System.Numerics.Vector3[3][];
            for (int axis = 0; axis < 3; axis++)
            {
                strips[axis] = new System.Numerics.Vector3[17];
                for (int i = 0; i <= 16; i++)
                {
                    float angle = i * (2f * Mathf.PI / 16f);
                    float a = Mathf.Cos(angle) * half.X;
                    float b = Mathf.Sin(angle) * half.X;
                    strips[axis][i] = axis switch
                    {
                        0 => new System.Numerics.Vector3(0f, a, b),
                        1 => new System.Numerics.Vector3(a, 0f, b),
                        _ => new System.Numerics.Vector3(a, b, 0f)
                    };
                }
            }
            return strips;
        }

        var corners = new System.Numerics.Vector3[8];
        for (int i = 0; i < 8; i++)
            corners[i] = new System.Numerics.Vector3((i & 1) == 0 ? -half.X : half.X, (i & 2) == 0 ? -half.Y : half.Y,
                (i & 4) == 0 ? -half.Z : half.Z);
        var edges = new List<System.Numerics.Vector3[]>();
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((i & bit) == 0)
                    edges.Add(new[] { corners[i], corners[i | bit] });
        return edges.ToArray();
    }

    // The same two-profile outline the physics HUD draws for the player capsule, at world size.
    private static System.Numerics.Vector3[][] BuildCapsuleWire()
    {
        float span = PathScene.PlayerHalfLength - PathScene.PlayerRadius;
        float radius = PathScene.PlayerRadius;
        var front = new System.Numerics.Vector3[2 * (CapsuleWireSteps + 1) + 1];
        var side = new System.Numerics.Vector3[front.Length];
        for (int i = 0; i <= CapsuleWireSteps; i++)
        {
            float angle = i * (Mathf.PI / CapsuleWireSteps);
            float across = radius * Mathf.Cos(angle);
            float height = span + radius * Mathf.Sin(angle);
            int opposite = i + CapsuleWireSteps + 1;
            front[i] = new System.Numerics.Vector3(across, height, 0f);
            front[opposite] = new System.Numerics.Vector3(-across, -height, 0f);
            side[i] = new System.Numerics.Vector3(0f, height, across);
            side[opposite] = new System.Numerics.Vector3(0f, -height, -across);
        }
        front[^1] = new System.Numerics.Vector3(radius, span, 0f);
        side[^1] = new System.Numerics.Vector3(0f, span, radius);
        return new[] { front, side };
    }
}
