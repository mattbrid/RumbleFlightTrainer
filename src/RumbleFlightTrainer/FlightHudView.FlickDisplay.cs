using Il2CppTMPro;
using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView
{
    private FlickDisplayView? flickDisplay;

    private sealed record FlickAxisView(HudLine Axis, HudLine? Tick);
    private sealed record FlickStructureView(GameObject Root, Transform BodyCenter, Transform Goal, Transform EffectiveGoal,
        HudLine PositionConnector, FlickAxisView Target, FlickAxisView Body);

    private sealed class FlickDisplayView
    {
        public FlickDisplayView(GameObject root, Transform goal, HudLine handSegment, FlickAxisView hand,
            Transform readoutRoot, TextMeshPro cycle, TextMeshPro axisDrift, TextMeshPro plasticShift)
        {
            Root = root;
            Goal = goal;
            HandSegment = handSegment;
            Hand = hand;
            ReadoutRoot = readoutRoot;
            Cycle = cycle;
            AxisDrift = axisDrift;
            PlasticShift = plasticShift;
        }

        public GameObject Root { get; }
        public Transform Goal { get; }
        public HudLine HandSegment { get; }
        public FlickAxisView Hand { get; }
        public Transform ReadoutRoot { get; }
        public TextMeshPro Cycle { get; }
        public TextMeshPro AxisDrift { get; }
        public TextMeshPro PlasticShift { get; }
        public List<FlickStructureView> Structures { get; } = new();
    }

    public void DrawFlickDisplay(Transform headset, IReadOnlyList<FlickDisplayFrame>? frames, Vector3? playerCenter)
    {
        bool showReference = flickDisplayStyle.ShowHandReferenceAxis;
        bool showTargets = flickDisplayStyle.ShowControllerTargetAxes;
        bool showBodies = flickDisplayStyle.ShowStructureOrientationAxes;
        bool showConnectors = flickDisplayStyle.ShowTargetConnectors;
        bool showReadout = flickDisplayStyle.ShowHudReadout;
        if (frames is not { Count: > 0 })
        {
            if (flickDisplay is { } stale)
            {
                stale.Root.SetActive(false);
                stale.ReadoutRoot.gameObject.SetActive(false);
            }
            return;
        }

        var display = flickDisplay ??= CreateFlickDisplay();
        bool drawGeometry = showReference || showTargets || showBodies || showConnectors;
        display.Root.SetActive(drawGeometry);
        display.ReadoutRoot.gameObject.SetActive(showReadout);

        FlickDisplayFrame latest = frames[^1];
        if (showReadout)
            DrawFlickReadout(display, latest, StructureMaterial(latest.Structure));

        if (!drawGeometry)
            return;

        const float positionScale = 1f;
        display.Goal.SetPositionAndRotation(FlickDisplayPosition(latest.PositionTarget, playerCenter), Quaternion.identity);
        display.Goal.gameObject.SetActive(showReference);
        display.HandSegment.Material = hitbox;
        display.HandSegment.SetPosition(0, FlickDisplayPosition(latest.Left, playerCenter));
        display.HandSegment.SetPosition(1, FlickDisplayPosition(latest.Right, playerCenter));
        display.HandSegment.Enabled = showReference;
        display.Hand.Axis.Material = hitbox;
        SetAxis(display.Hand, latest.Hand, 0.49f, positionScale);

        while (display.Structures.Count < frames.Count)
            display.Structures.Add(CreateStructureView(display.Root.transform, display.Structures.Count));

        for (int i = 0; i < frames.Count; i++)
        {
            FlickDisplayFrame sample = frames[i];
            var structureColor = StructureMaterial(sample.Structure);
            var dimStructureColor = DimStructureMaterial(sample.Structure);
            DrawStructure(display.Structures[i], sample, structureColor, dimStructureColor, positionScale,
                playerCenter, showTargets, showBodies, showConnectors);
        }
        for (int i = frames.Count; i < display.Structures.Count; i++)
            display.Structures[i].Root.SetActive(false);

    }

    private FlickDisplayView CreateFlickDisplay()
    {
        var owner = Child(root.transform, "Flick display");
        var goal = Child(owner.transform, "Shared geometric goal").transform;
        var scale = FlickDisplayStrokeScale;
        var hand = Axis(goal, "Shared errorless hand axis", 0.0045f * scale);
        var readoutRoot = Child(instrumentAnchor, "Latest Flick readout").transform;
        readoutRoot.localPosition = new Vector3(0f, -0.25f, -0.004f);
        float font = Mathf.Clamp(physicsStyle.TextFontSize * 0.7f, 4f, 8f);
        TextMeshPro cycle = ReadoutColumn("Cycle", -0.205f, font);
        TextMeshPro axisDrift = ReadoutColumn("Axis drift", 0f, font);
        TextMeshPro plasticShift = ReadoutColumn("Plastic shift", 0.205f, font);
        return new FlickDisplayView(owner, goal,
            Stroke(Child(owner.transform, "Left to right hand segment").transform, "Hand segment", hitbox, 0.005f * scale,
                Vector3.zero, Vector3.zero), hand, readoutRoot, cycle, axisDrift, plasticShift);

        FlickAxisView Axis(Transform origin, string name, float width)
        {
            var axis = Child(origin, name).transform;
            return new FlickAxisView(Stroke(axis, "Axis", hitbox, width, Vector3.zero, Vector3.zero), null);
        }

        HudLine Stroke(Transform parent, string name, Material material, float width, params Vector3[] points) =>
            Line(parent, name, material, width * flickDisplayStyle.LineWidthScale, FlickDisplayOutline,
                DrawOrder.InstrumentLines, points);

        TextMeshPro ReadoutColumn(string name, float x, float fontSize)
        {
            var label = CreateHudLabel(readoutRoot, name, new Vector2(8.5f, 6.5f), TextAlignmentOptions.Center,
                fontSize, physicsStyle.TextOutlineWidth, fontSize);
            label.enableWordWrapping = false;
            label.transform.localPosition = new Vector3(x, 0f, 0f);
            return label;
        }
    }

    private FlickStructureView CreateStructureView(Transform parent, int slot)
    {
        var owner = Child(parent, $"Flick structure {slot + 1}");
        var center = Child(owner.transform, "Structure center of mass").transform;
        var goal = Child(owner.transform, "Structure geometric goal").transform;
        var effectiveGoal = Child(owner.transform, "Structure controller equilibrium").transform;
        float scale = FlickDisplayStrokeScale;
        var positionConnector = Stroke(goal, "Positional target connector", hitbox, 0.003f * scale,
            Vector3.zero, Vector3.zero);
        var target = Axis(effectiveGoal, "Structure controller target axis", 0.007f * scale);
        // The target axis and its roll tick get an outline in the inverse of the structure's color (set per frame in DrawStructure);
        // the body axis keeps the black one.
        var body = Axis(center, "Structure body axis", 0.006f * scale);
        return new FlickStructureView(owner, center, goal, effectiveGoal, positionConnector, target, body);

        FlickAxisView Axis(Transform origin, string name, float width)
        {
            var axis = Child(origin, name).transform;
            return new FlickAxisView(Stroke(axis, "Axis", hitbox, width, Vector3.zero, Vector3.zero),
                Stroke(axis, "Structure roll tick", hitbox, width, Vector3.zero, Vector3.zero));
        }

        HudLine Stroke(Transform strokeParent, string name, Material material, float width, params Vector3[] points) =>
            Line(strokeParent, name, material, width * flickDisplayStyle.LineWidthScale, FlickDisplayOutline,
                DrawOrder.InstrumentLines, points);
    }

    private void DrawStructure(FlickStructureView view, FlickDisplayFrame sample, Material structureColor,
        Material dimStructureColor, float positionScale, Vector3? playerCenter,
        bool showTarget, bool showBody, bool showConnectors)
    {
        view.Root.SetActive(true);
        view.BodyCenter.SetPositionAndRotation(FlickDisplayPosition(sample.Center, playerCenter), Quaternion.identity);
        view.Goal.SetPositionAndRotation(FlickDisplayPosition(sample.PositionTarget, playerCenter), Quaternion.identity);
        Vector3 actualPositionTarget = sample.HasEffectivePosition ? sample.EffectivePositionTarget : sample.PositionTarget;
        view.EffectiveGoal.SetPositionAndRotation(FlickDisplayPosition(actualPositionTarget, playerCenter), Quaternion.identity);

        view.PositionConnector.Material = dimStructureColor;
        view.PositionConnector.SetPosition(0, Vector3.zero);
        view.PositionConnector.SetPosition(1, view.Goal.InverseTransformPoint(FlickDisplayPosition(actualPositionTarget, playerCenter)));
        view.PositionConnector.Enabled = showConnectors && sample.HasEffectivePosition && sample.PositionShift.sqrMagnitude > 1e-6f;

        view.Target.Axis.Material = structureColor;
        view.Target.Tick!.Material = structureColor;
        var outline = FlickTargetOutline(structureColor);
        float outlineWidth = flickDisplayStyle.TargetOutlineThicknessMeters;
        view.Target.Axis.SetOutline(outline, outlineWidth);
        view.Target.Tick!.SetOutline(outline, outlineWidth);
        view.Body.Axis.Material = structureColor;
        view.Body.Tick!.Material = structureColor;
        SetAxis(view.Target, sample.Target, 0.41f, positionScale);
        SetAxis(view.Body, sample.Body, 0.33f, positionScale);
        view.Target.Axis.Enabled = showTarget;
        view.Target.Tick!.Enabled = showTarget;
        view.Body.Axis.Enabled = showBody;
        view.Body.Tick!.Enabled = showBody;

    }

    // The Flick geometry is drawn at its world positions.
    private static Vector3 FlickDisplayPosition(Vector3 world, Vector3? playerCenter) => world;

    private void DrawFlickReadout(FlickDisplayView view, FlickDisplayFrame sample, Material structureColor)
    {
        var color = Color.Lerp(Color.white, structureColor.color, 0.4f);
        view.Cycle.color = view.AxisDrift.color = view.PlasticShift.color = color;

        string cycle = sample.Cycle is { } twist
            ? $"CYCLE (deg)\n{Mathf.RoundToInt(Mathf.Repeat(twist, 360f)) % 360:000}"
            : "CYCLE (deg)\n---";
        SetText(view.Cycle, cycle);

        Vector3 drift = sample.AxisDriftDegrees;
        string driftText = FormattableString.Invariant(
            $"AXIS DRIFT (deg)\nX {drift.x:+0.0;-0.0;0.0}\nY {drift.y:+0.0;-0.0;0.0}\nZ {drift.z:+0.0;-0.0;0.0}");
        SetText(view.AxisDrift, driftText);

        string shiftText = sample.HasEffectivePosition
            ? FormattableString.Invariant(
                $"PLASTIC SHIFT (m)\nX {sample.PositionShift.x:+0.000;-0.000;0.000}\nY {sample.PositionShift.y:+0.000;-0.000;0.000}\nZ {sample.PositionShift.z:+0.000;-0.000;0.000}")
            : "PLASTIC SHIFT (m)\nX --\nY --\nZ --";
        SetText(view.PlasticShift, shiftText);
    }

    private static void SetText(TextMeshPro label, string text)
    {
        if (label.text != text)
            label.text = text;
    }

    private float FlickDisplayStrokeScale => 1f;
    private float FlickDisplayOutline => flickDisplayStyle.LineOutlineThicknessMeters * FlickDisplayStrokeScale;

    private const float RollTickLength = 0.27f;
    private readonly Dictionary<Material, Material> flickTargetOutlines = new();

    // One outline material per structure color: its inverse, pushed to black or white when the two are too close in brightness.
    private Material FlickTargetOutline(Material structureColor)
    {
        if (flickTargetOutlines.TryGetValue(structureColor, out var cached))
            return cached;
        var color = structureColor.color;
        var (r, g, b) = FlickOutlineColor.For(color.r, color.g, color.b);
        return flickTargetOutlines[structureColor] = ColorMaterial(hitbox.shader, new Color(r, g, b));
    }

    private static void SetAxis(FlickAxisView view, FlickAxis axis, float length, float scale)
    {
        Vector3 positive = axis.Direction * (length * scale);
        view.Axis.SetPosition(0, -positive);
        view.Axis.SetPosition(1, positive);
        if (view.Tick is not { } tick)
            return;
        tick.SetPosition(0, positive);
        // Roll tick length: 0.27 m at scale 1 (originally 0.09, doubled then raised to three times on 2026-12-03 to make it easier to see).
        tick.SetPosition(1, positive + axis.Tick * (RollTickLength * scale));
    }
}
