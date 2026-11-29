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
            outline.enabled = outlineThickness > 0;
        }

        public Transform Transform => stroke.transform;
        public Material Material { set => stroke.sharedMaterial = value; }

        public bool Enabled
        {
            get => stroke.enabled;
            set
            {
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
            outline.enabled = stroke.enabled && thickness > 0;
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
