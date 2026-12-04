using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private HudLine Line(Transform parent, string name, Material material, float width, DrawOrder order,
        params Vector3[] points) => Line(parent, name, material, width * physicsStyle.LineWidthScale,
            physicsStyle.LineOutlineThicknessMeters, order, points);

    private HudLine Line(Transform parent, string name, Material material, float width, float outlineThickness,
        DrawOrder order, params Vector3[] points)
    {
        // Draw the black backing before the colored strokes at each existing HUD layer.
        int sortingOrder = (int)order * 2;
        var stroke = CreateLineRenderer(Child(parent, name), material, width, sortingOrder + 1);
        var outline = CreateLineRenderer(Child(stroke.transform, "Black outline"), lineOutline,
            width + 2 * outlineThickness, sortingOrder);
        var line = new HudLine(stroke, outline, width, outlineThickness) { PositionCount = points.Length };
        for (int i = 0; i < points.Length; i++)
            line.SetPosition(i, points[i]);
        return line;
    }

    private static LineRenderer CreateLineRenderer(GameObject owner, Material material, float width, int sortingOrder)
    {
        var line = owner.AddComponent<LineRenderer>();
        line.useWorldSpace = false;
        line.sharedMaterial = material;
        line.sortingOrder = sortingOrder;
        line.shadowCastingMode = ShadowCastingMode.Off;
        line.receiveShadows = false;
        // HUD lines ignore depth, so a map's baked occlusion culling must not hide a far one (the horizon, a reticle) behind walls.
        line.allowOcclusionWhenDynamic = false;
        line.startWidth = width;
        line.endWidth = width;
        line.numCapVertices = 5;
        return line;
    }

    private sealed class HudLine
    {
        private readonly LineRenderer stroke;
        private readonly LineRenderer outline;
        private readonly float width;
        private float outlineThickness;

        public HudLine(LineRenderer stroke, LineRenderer outline, float width, float outlineThickness)
        {
            this.stroke = stroke;
            this.outline = outline;
            this.width = width;
            this.outlineThickness = outlineThickness;
            enabled = stroke.enabled;
            outline.enabled = enabled && outlineThickness > 0;
        }

        // Positions written in one call per renderer, and the material set only when it changes: each call into the game's
        // native code costs far more than the managed work, and projections rewrite many lines every frame.
        private Il2CppStructArray<Vector3>? buffer;
        private Material? material;

        public Transform Transform => stroke.transform;
        public Material Material
        {
            set
            {
                if (ReferenceEquals(material, value))
                    return;
                material = value;
                stroke.sharedMaterial = value;
            }
        }

        public void SetPositions(Vector3[] points, int count)
        {
            if (buffer is null || buffer.Length != count)
            {
                buffer = new Il2CppStructArray<Vector3>(count);
                PositionCount = count;
            }
            for (int i = 0; i < count; i++)
                buffer[i] = points[i];
            stroke.SetPositions(buffer);
            outline.SetPositions(buffer);
        }

        // Kept here so setting the same state again does not call into the game. Only this class enables the renderers.
        private bool enabled;

        public bool Enabled
        {
            get => enabled;
            set
            {
                if (enabled == value)
                    return;
                enabled = value;
                stroke.enabled = value;
                outline.enabled = value && outlineThickness > 0;
            }
        }

        public int PositionCount
        {
            get => stroke.positionCount;
            set => stroke.positionCount = outline.positionCount = value;
        }

        public int CapVertices { set => stroke.numCapVertices = outline.numCapVertices = value; }
        public bool Loop { set => stroke.loop = outline.loop = value; }

        public void SetPosition(int index, Vector3 position)
        {
            stroke.SetPosition(index, position);
            outline.SetPosition(index, position);
        }

        public void SetOutline(Material material, float thickness)
        {
            outline.sharedMaterial = material;
            outlineThickness = thickness;
            outline.enabled = enabled && thickness > 0;
            // The solid line's width curve already contains its absolute width.
            outline.startWidth = outline.endWidth = width + 2 * thickness;
        }

        public void SetWidthCurve(AnimationCurve curve)
        {
            // A shared curve brings both widths to zero at the dash gaps.
            stroke.widthCurve = curve;
            outline.widthCurve = curve;
            stroke.widthMultiplier = width;
            outline.widthMultiplier = width + 2 * outlineThickness;
        }
    }
}
