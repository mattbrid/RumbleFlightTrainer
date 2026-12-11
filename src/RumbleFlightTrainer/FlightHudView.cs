using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace RumbleFlightTrainer;

internal sealed partial class FlightHudView : IDisposable
{
    private const float FullArrowImpulse = 40f;
    private const float MinimumArrowImpulse = 0.4f;
    private const float MinimumArrowSpeed = 0.1f;
    private const float VelocityArrowSeconds = 0.15f;
    private const int LiveBranchLimit = 2;
    private const int LossDashes = 6;
    private const float InactiveWireframeBrightness = 0.9f;

    private static readonly Color StatusTextColor = Color.white;
    private static readonly Color OutcomeTextColor = new(1f, 0.84f, 0.62f);

    private readonly GameObject root = new("Flight Trainer HUD");
    private readonly List<Material> materials = new();
    private readonly Transform anchor;
    private readonly Transform physicsRoot;
    private readonly bool showPhysicsHud;
    private readonly Transform instrumentAnchor;
    private readonly Material lineOutline;
    private readonly Material hitWarningOutline;
    private readonly Material hitbox;
    private readonly Material[] structureMaterials;
    private readonly Material[] dimStructureMaterials;
    private readonly Dictionary<StructureKey, int> structureColors = new();
    private readonly HashSet<StructureKey> displayedStructures = new();
    private readonly Arrow? totalArrow;
    private readonly Arrow? gravityArrow;
    private readonly Arrow[] branches = Array.Empty<Arrow>();
    private readonly List<Arrow> velocityArrows = new();
    private readonly List<Arrow> breakVelocityArrows = new();
    private readonly bool perStructureImpulseAtContact;
    private readonly bool showStructureVelocity;
    private readonly Arrow? playerVelocityArrow;
    private readonly bool showNormalSpeed;
    private readonly bool showVelocityOnBreak;
    private readonly bool showNormalSpeedOnBreak;
    private readonly List<Marker> liveMarkers = new();
    private readonly List<Marker> lossMarkers = new();
    private readonly TextMeshPro status;
    private readonly HudPanelStyle physicsStyle;
    private readonly HudPanelStyle ironBootsStyle;
    private readonly FlickDisplayStyle flickDisplayStyle;
    private readonly HudPanelStyle slipBallStyle;
    private readonly SlipBallOptions slipBallOptions;
    // Placement scale for physics HUD features drawn in world space around the anchor, outside physicsRoot.
    private float PhysicsPlacementScale => HudContactPlacement.Scale * physicsStyle.Scale;
    private Quaternion viewYaw = Quaternion.identity;
    private bool hasViewYaw;

    private enum DrawOrder { Wireframe, StructureVelocity, StructureNormalSpeed, NetPush, StructurePush, LossFace, LossRim, LiveFace, LiveRim, InstrumentLines, Text }

    private sealed record Arrow(Transform Root, HudLine Shaft, HudLine Head, HudLine? Badge);

    private sealed record Marker(
        GameObject Root, HudLine Rim, HudLine Dot,
        HudLine Face, HudLine Span);

    public FlightHudView(bool showCombinedImpulse, bool showPerStructureImpulse, bool perStructureImpulseAtContact, bool showStructureVelocity,
        bool showNormalSpeed, bool showVelocityOnBreak, bool showNormalSpeedOnBreak, bool showPlayerVelocity,
        HudInstrumentSettings instruments, bool showPhysicsHud,
        HudPanelStyle physicsStyle, HudPanelStyle ironBootsStyle, FlickDisplayStyle flickDisplayStyle,
        HudPaletteColors palette, HudPanelStyle slipBallStyle,
        SlipBallOptions slipBallOptions)
    {
        this.perStructureImpulseAtContact = perStructureImpulseAtContact;
        this.showStructureVelocity = showStructureVelocity;
        this.showNormalSpeed = showNormalSpeed;
        this.showVelocityOnBreak = showVelocityOnBreak;
        this.showNormalSpeedOnBreak = showNormalSpeedOnBreak;
        this.physicsStyle = physicsStyle;
        this.ironBootsStyle = ironBootsStyle;
        this.flickDisplayStyle = flickDisplayStyle;
        this.slipBallStyle = slipBallStyle;
        this.slipBallOptions = slipBallOptions;
        speedTapeStyle = instruments.SpeedTape;
        speedTapeOffset = HudInstrumentCatalog.Speed.PanelPosition(instruments.Get(HudInstrumentCatalog.Speed));
        climbRateStyle = instruments.ClimbRate;
        climbRateOffset = HudInstrumentCatalog.ClimbRate.PanelPosition(instruments.Get(HudInstrumentCatalog.ClimbRate));
        altitudeStyle = instruments.Altitude;
        altitudeOffset = HudInstrumentCatalog.Altitude.PanelPosition(instruments.Get(HudInstrumentCatalog.Altitude));
        xzLocationStyle = instruments.XzLocation;
        xzLocationOffset = HudInstrumentCatalog.XzLocation.PanelPosition(instruments.Get(HudInstrumentCatalog.XzLocation));
        showHeadingTape = instruments.Get(HudInstrumentCatalog.Heading).Enabled;
        headingStyle = instruments.Heading;
        showHorizon = instruments.Get(HudInstrumentCatalog.Horizon).Enabled;
        horizonStyle = instruments.Horizon;
        pitchLadderStyle = instruments.PitchLadder;
        bankAngleStyle = instruments.BankAngle;
        showPitchLadder = instruments.Get(HudInstrumentCatalog.PitchLadder).Enabled;
        showBankAngle = instruments.Get(HudInstrumentCatalog.BankAngle).Enabled;
        elevationStyle = instruments.Elevation;
        this.showPhysicsHud = showPhysicsHud;
        flightPathStyle = instruments.FlightPath;
        // Paths and projections draw inside the physics HUD only while it is on, whatever InPhysicsHud says.
        heldStyle = instruments.Held with { InPhysicsHud = instruments.Held.InPhysicsHud && showPhysicsHud };
        // The velocity reticles are separate from the path features and always draw in the world.
        velocityStyle = instruments.Velocity;
        showFlightPath = flightPathStyle.ShowPredictedPath || flightPathStyle.ShowProjections;
        showHeld = heldStyle.ShowPredictedPath || velocityStyle.HeldShowReticle;
        try
        {
            anchor = Child(root.transform, "Physics HUD").transform;
            // Everything of the physics HUD hangs under this transform, so the HUD turns off as one. The Iron Boots diagram stays on the anchor.
            physicsRoot = Child(anchor, "Physics HUD contents").transform;
            physicsRoot.localScale = Vector3.one * physicsStyle.Scale;
            instrumentAnchor = Child(root.transform, "Instruments").transform;
            root.SetActive(false);
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
                throw new InvalidOperationException("The HUD line overlay shader was not available.");

            lineOutline = ColorMaterial(shader, Color.black);
            hitWarningOutline = ColorMaterial(shader, ToColor(palette.Warning));
            hitbox = ColorMaterial(shader, ToColor(palette.Player));
            structureMaterials = palette.Structures.Select(color => ColorMaterial(shader, ToColor(color))).ToArray();
            dimStructureMaterials = palette.Structures.Select(color =>
                ColorMaterial(shader, Color.Lerp(Color.black, ToColor(color), InactiveWireframeBrightness))).ToArray();

            if (showCombinedImpulse)
                totalArrow = CreateArrow(physicsRoot, "Net impulse", hitbox, 0.0045f, DrawOrder.NetPush);
            if (showPlayerVelocity)
                playerVelocityArrow = CreateArrow(physicsRoot, "Player velocity", hitbox, 0.002f, DrawOrder.StructureVelocity);
            if (showPerStructureImpulse)
            {
                var gravity = ColorMaterial(shader, new Color(0.82f, 0.84f, 0.95f));
                gravityArrow = CreateArrow(physicsRoot, "Gravity impulse", gravity, 0.002f, DrawOrder.StructurePush);
                var branchRoot = Child(physicsRoot, "Structure pushes").transform;
                branches = new Arrow[LiveBranchLimit];
                for (int i = 0; i < branches.Length; i++)
                    branches[i] = CreateArrow(branchRoot, $"Branch {i + 1}", structureMaterials[0], 0.002f,
                        DrawOrder.StructurePush, badge: true);
            }

            root.SetActive(true);
            status = CreateHudLabel(physicsRoot, "Contact status", new Vector2(32f, 8f), TextAlignmentOptions.Top,
                physicsStyle.TextFontSize, physicsStyle.TextOutlineWidth);
            status.transform.localPosition = new Vector3(0, -0.195f, -0.003f);
            physicsRoot.gameObject.SetActive(showPhysicsHud);
            root.SetActive(false);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Hide() => root.SetActive(false);

    public void Draw(Transform headset, FlightHudFrame frame, HudNearbyCollider? playerReference,
        System.Numerics.Vector3 offset, System.Numerics.Vector3 ironBootsOffset, IronBootsDisplay? ironBoots,
        IReadOnlyDictionary<StructureKey, HudStructureVelocity>? velocities, IReadOnlySet<StructureKey>? hitWarnings,
        IReadOnlyList<HudHeldStructure>? held = null, Vector3? playerCenter = null,
        HitWarningMotion? playerPath = null, IPathWorld? pathWorld = null,
        Action<IReadOnlyList<HudHeldStructure>, PathOutputs, float>? predictedHits = null,
        Func<HudHeldStructure, PathOutputs, int, float, float?>? impactFinder = null, ElevationHeights? elevation = null,
        System.Numerics.Vector3 slipBallOffset = default, SlipBallDisplay? slipBall = null,
        IReadOnlyList<FlickDisplayFrame>? flickDisplays = null, SlipBallSupport? slipSupport = null, SlipBallDisplay? attitudeFace = null)
    {
        Vector3 forward = headset.forward;
        var horizontal = new Vector3(forward.x, 0, forward.z);
        if (horizontal.sqrMagnitude > 0.0025f || !hasViewYaw)
        {
            if (horizontal.sqrMagnitude <= 0.0025f)
            {
                var right = headset.right;
                horizontal = Vector3.Cross(new Vector3(right.x, 0, right.z), Vector3.up);
            }
            if (horizontal.sqrMagnitude > 0.0025f)
                viewYaw = Quaternion.LookRotation(horizontal, Vector3.up);
            hasViewYaw = true;
        }

        Vector3 defaultHudPosition = headset.position + forward * 0.84f - headset.up * 0.23f;
        Vector3 position = defaultHudPosition + headset.right * offset.X + headset.up * offset.Y + forward * offset.Z;
        anchor.SetPositionAndRotation(position, viewYaw);
        instrumentAnchor.SetPositionAndRotation(defaultHudPosition, headset.rotation);
        Quaternion worldToView = Quaternion.Inverse(viewYaw);
        Quaternion bodyToView = worldToView * ToUnity(frame.BodyYaw);
        AssignStructureColors(frame.Structures, frame.Breaks, showHeld || showFlightPath && flightPathStyle.ShowProjections ? held : null,
            flickDisplays);
        if (showPhysicsHud)
        {
            DrawStructureVelocities(frame, velocities, worldToView, bodyToView);
            DrawNormalSpeedArrows(frame, velocities, worldToView, bodyToView);
        }

        // The scene and the hit warning that reads it come first: the contact geometry below colours structures by the warning set.
        ComputeScene(held, playerCenter, playerPath, pathWorld, impactFinder);
        TestPredictedHits(held, playerCenter, playerPath, pathWorld, predictedHits);
        if (showPhysicsHud)
        {
            var (missingLocation, capsuleCenter) = DrawContactGeometry(frame, worldToView, bodyToView, playerReference, hitWarnings);
            DrawImpulses(frame, worldToView, capsuleCenter);
            DrawPlayerVelocity(frame.Motion, worldToView, capsuleCenter);
            DrawBreakOutlines(frame.Breaks, bodyToView);
            var outcome = frame.Outcome;

            var message = Status(frame, outcome, missingLocation);
            if (status.text != message)
                status.text = message;
            status.color = outcome is not null ? OutcomeTextColor : StatusTextColor;
        }
        if (!root.activeSelf)
            root.SetActive(true);
        if (speedTapeOffset is { } speedOffset)
            DrawSpeedTape(speedOffset, frame.Motion?.SpeedMetersPerSecond);
        if (altitudeOffset is { } altitudePosition)
            DrawAltitudeTape(altitudePosition, AltitudeOf(frame.Motion));
        if (climbRateOffset is { } climbOffset)
            DrawClimbRate(climbOffset, frame.Motion?.ClimbMetersPerSecond);
        if (xzLocationOffset is { } locationOffset)
            DrawXzLocation(locationOffset, frame.Motion?.WorldLocationMeters ?? default);
        if (showHeadingTape || headingStyle.ShowCompassLabels)
            DrawHeading(headset, forward);
        if (showHorizon)
            DrawHorizon(headset);
        if (elevationStyle.Show && elevation is { } heights)
            DrawElevationMarkers(heights);
        if (showFlightPath || showHeld || sceneImpacts.Count > 0)
            DrawProjections(playerCenter, showFlightPath && flightPathStyle.ShowProjections);
        if (showFlightPath || velocityStyle.ShowReticle)
            DrawFlightPath(headset, frame.Motion, playerCenter, playerPath);
        if (showHeld)
            DrawHeldStructures(headset, held, playerCenter);
        DrawIronBoots(headset, defaultHudPosition, ironBootsOffset, ironBoots);
        DrawSlipBall(headset, defaultHudPosition, slipBallOffset, slipBall);
        DrawPitchAndBank(headset, attitudeFace, slipSupport);
    }

    private void DrawPlayerVelocity(HudMotionSample? motion, Quaternion worldToView, Vector3? capsuleCenter)
    {
        if (playerVelocityArrow is not { } arrow)
            return;

        // Same length scale as the structure velocity arrows. It starts at the capsule, or the HUD origin without one.
        var (x, y, z) = motion?.LinearVelocityWorld ?? default;
        Vector3 velocity = worldToView * new Vector3(x, y, z);
        float speed = velocity.magnitude;
        bool visible = motion is not null && float.IsFinite(speed) && speed >= MinimumArrowSpeed;
        arrow.Shaft.Enabled = visible;
        arrow.Head.Enabled = visible;
        if (!visible)
            return;

        float length = Mathf.Clamp(speed * VelocityArrowSeconds * HudContactPlacement.Scale, 0.008f, 0.14f);
        float headLength = Mathf.Min(length * 0.45f, 0.014f);
        arrow.Root.localPosition = capsuleCenter.GetValueOrDefault();
        SetArrowDirection(arrow, velocity / speed, length, headLength, headLength * 0.55f);
    }

    private void DrawImpulses(FlightHudFrame frame, Quaternion worldToView, Vector3? capsuleCenter)
    {
        if (totalArrow is { } total)
            DrawPush(total, worldToView * ToUnity(frame.CombinedImpulseWorld));
        if (gravityArrow is { } gravity)
        {
            gravity.Root.localPosition = capsuleCenter.GetValueOrDefault();
            DrawPush(gravity, capsuleCenter.HasValue ? worldToView * ToUnity(frame.GravityImpulseWorld) : Vector3.zero,
                narrowHead: true);
        }
        if (branches.Length == 0)
            return;
        var live = frame.Structures.Where(item => item.Touching)
            .OrderByDescending(item => item.HasImpulse)
            .ThenByDescending(item => item.PushWorld.LengthSquared())
            .ThenBy(item => item.Key.PoolGeneration).ThenBy(item => item.Key.InstanceId)
            .Take(LiveBranchLimit).ToArray();
        for (int i = 0; i < branches.Length; i++)
        {
            if (i >= live.Length)
            {
                DrawPush(branches[i], Vector3.zero);
                continue;
            }

            var structure = live[i];
            var contactOffset = perStructureImpulseAtContact ? structure.ImpulseContactOffset(frame.GeometryTick) : null;
            var arrow = branches[i];
            arrow.Root.localPosition = worldToView * ToUnity(contactOffset.GetValueOrDefault());
            DrawPush(arrow, worldToView * ToUnity(structure.PushWorld), StructureMaterial(structure.Key), narrowHead: true);
        }
    }

    private void AssignStructureColors(HudStructureFrame[] structures, HudBreak[] breaks,
        IReadOnlyList<HudHeldStructure>? held, IReadOnlyList<FlickDisplayFrame>? flickDisplays)
    {
        displayedStructures.Clear();
        if (held is not null)
            foreach (var item in held)
                displayedStructures.Add(item.Key);
        if (flickDisplays is not null)
            foreach (var item in flickDisplays)
                displayedStructures.Add(item.Structure);
        foreach (var structure in structures)
            displayedStructures.Add(structure.Key);
        foreach (var broken in breaks)
            if (broken.PlayerContact?.Placement is not null)
                displayedStructures.Add(broken.Key);

        Span<int> usage = stackalloc int[structureMaterials.Length];
        usage.Clear();
        foreach (var (key, color) in structureColors)
        {
            // Retained outlines share the same reservation as the live marker for that lifetime.
            if (displayedStructures.Contains(key))
                usage[color]++;
            else
                structureColors.Remove(key);
        }

        foreach (var key in displayedStructures)
        {
            if (structureColors.ContainsKey(key))
                continue;

            uint generation = unchecked((uint)key.PoolGeneration);
            int color = (int)(generation % usage.Length);
            for (int i = 0; i < usage.Length && usage[color] != 0; i++)
                if (usage[i] < usage[color])
                    color = i;
            structureColors.Add(key, color);
            usage[color]++;
        }
    }

    private Material StructureMaterial(StructureKey key) => structureMaterials[structureColors[key]];

    private Material DimStructureMaterial(StructureKey key) => dimStructureMaterials[structureColors[key]];

    private Arrow CreateArrow(Transform parent, string name, Material material, float width, DrawOrder order,
        bool badge = false)
    {
        var arrow = Child(parent, name).transform;
        return new Arrow(arrow,
            Line(arrow, "Shaft", material, width, order, Vector3.zero, Vector3.up),
            Line(arrow, "Head", material, width, order, Vector3.left, Vector3.up, Vector3.right),
            badge ? Line(arrow, "Structure circle", material, width, order, Arc(0.007f, 24)) : null);
    }

    private void DrawStructureVelocities(FlightHudFrame frame,
        IReadOnlyDictionary<StructureKey, HudStructureVelocity>? velocities, Quaternion worldToView, Quaternion bodyToView)
    {
        int used = 0;
        if (showStructureVelocity && velocities is not null)
        {
            foreach (var structure in frame.Structures)
            {
                if (velocities.TryGetValue(structure.Key, out var sample))
                    DrawVelocityArrow(structure.Key, sample.CenterOffset, sample.RelativeVelocity, worldToView, ref used);
            }
        }
        // A retained break shows the two velocities the game's hit score used, as dashed arrows: the structure's from the structure in its
        // own color and yours from the player's collider in the player color. A break without a score (not a player hit) shows the relative velocity instead.
        int usedBreak = 0;
        if (showVelocityOnBreak)
            foreach (var broken in frame.Breaks)
            {
                if (broken.PlayerContact is not { Placement: { } placement, RelativeVelocityWorld: { } relative } impact)
                    continue;
                var rotation = LossRotation(placement, bodyToView);
                var origin = rotation * ToUnity(placement.Offset(impact.CenterWorld));
                if (broken.HitScore is { PlayerVelocity: { } player, StructureVelocity: { } structure })
                {
                    DrawBreakVelocity(StructureMaterial(broken.Key), origin, rotation * ToUnity(structure), ref usedBreak);
                    // Yours starts on the player's collider (its center), not on the structure.
                    var playerOrigin = placement.Player is { } capsule ? rotation * ToUnity(placement.Offset(capsule.Center)) : origin;
                    DrawBreakVelocity(hitbox, playerOrigin, rotation * ToUnity(player), ref usedBreak);
                }
                else
                    DrawBreakVelocity(StructureMaterial(broken.Key), origin, rotation * ToUnity(relative), ref usedBreak);
            }

        HideUnused(velocityArrows, used);
        HideUnused(breakVelocityArrows, usedBreak);
    }

    private void DrawBreakVelocity(Material color, Vector3 position, Vector3 velocity, ref int used)
    {
        float speed = velocity.magnitude;
        if (!float.IsFinite(speed) || speed < MinimumArrowSpeed)
            return;

        if (used == breakVelocityArrows.Count)
        {
            var created = CreateArrow(physicsRoot, "Break velocity", color, 0.002f, DrawOrder.StructureVelocity);
            created.Shaft.CapVertices = 0;
            breakVelocityArrows.Add(created);
        }
        var arrow = breakVelocityArrows[used++];
        arrow.Root.localPosition = position;
        arrow.Shaft.Material = color;
        arrow.Head.Material = color;
        float length = Mathf.Clamp(speed * VelocityArrowSeconds * HudContactPlacement.Scale, 0.008f, 0.14f);
        var direction = velocity / speed;
        float headLength = Mathf.Min(length * 0.45f, 0.014f);
        SetArrowDirection(arrow, direction, length, headLength, headLength * 0.55f);

        // The shaft is cut into dashes the way the broken structure's outline is: a vertex at every dash and gap boundary.
        int intervals = 4 * Mathf.Clamp(Mathf.CeilToInt(length / 0.012f), 1, 12);
        arrow.Shaft.PositionCount = intervals + 1;
        for (int i = 0; i <= intervals; i++)
            arrow.Shaft.SetPosition(i, direction * (length * i / intervals));
        if (!breakDashCurves.TryGetValue(intervals, out var curve))
        {
            var keys = new Keyframe[intervals + 1];
            for (int i = 0; i <= intervals; i++)
                keys[i] = new Keyframe((float)i / intervals, i % 4 is 1 or 2 ? 1f : 0f);
            breakDashCurves[intervals] = curve = new AnimationCurve(keys);
        }
        arrow.Shaft.SetWidthCurve(curve);
        arrow.Root.gameObject.SetActive(true);
    }

    private void DrawVelocityArrow(StructureKey key, Vector3 offset, Vector3 velocity, Quaternion rotation, ref int used)
    {
        float speed = velocity.magnitude;
        if (!float.IsFinite(speed) || speed < MinimumArrowSpeed)
            return;

        float length = Mathf.Clamp(speed * VelocityArrowSeconds * HudContactPlacement.Scale, 0.008f, 0.14f);
        DrawMotionArrow(velocityArrows, ref used, StructureMaterial(key), rotation * offset, rotation * (velocity / speed),
            length, DrawOrder.StructureVelocity);
    }

    private void DrawMotionArrow(List<Arrow> pool, ref int used, Material color, Vector3 position,
        Vector3 direction, float length, DrawOrder order)
    {
        if (used == pool.Count)
        {
            bool normalSpeed = order == DrawOrder.StructureNormalSpeed;
            pool.Add(CreateArrow(physicsRoot, normalSpeed ? "Normal speed" : "Relative velocity", color,
                normalSpeed ? 0.0025f : 0.002f, order));
        }
        var arrow = pool[used++];
        arrow.Root.localPosition = position;
        arrow.Shaft.Material = color;
        arrow.Head.Material = color;
        float headLength = Mathf.Min(length * 0.45f, 0.014f);
        SetArrowDirection(arrow, direction, length, headLength, headLength * 0.55f);
        arrow.Root.gameObject.SetActive(true);
    }

    private static void HideUnused(List<Arrow> arrows, int used)
    {
        for (int i = used; i < arrows.Count; i++)
            arrows[i].Root.gameObject.SetActive(false);
    }

    private static void DrawPush(Arrow arrow, Vector3 impulse, Material? color = null, bool narrowHead = false)
    {
        float magnitude = impulse.magnitude;
        bool visible = float.IsFinite(magnitude) && magnitude >= MinimumArrowImpulse;
        arrow.Shaft.Enabled = visible;
        arrow.Head.Enabled = visible;
        if (arrow.Badge is { } badge)
            badge.Enabled = visible;
        if (!visible)
            return;

        Vector3 direction = impulse / magnitude;
        float length = 0.019f + 0.077f * Mathf.Clamp01(magnitude / FullArrowImpulse);
        SetArrowDirection(arrow, direction, length, narrowHead ? 0.012f : 0.016f, narrowHead ? 0.006f : 0.0095f);

        if (color is not null && arrow.Badge is { } marker)
        {
            arrow.Shaft.Material = color;
            arrow.Head.Material = color;
            marker.Transform.localPosition = direction * length + Vector3.back * 0.003f;
        }
    }

    private static void SetArrowDirection(Arrow arrow, Vector3 direction, float length, float headLength, float headWidth)
    {
        Vector3 tip = direction * length;
        Vector3 wing = Vector3.Cross(direction, Vector3.forward);
        if (wing.sqrMagnitude < 0.03f)
            wing = Vector3.Cross(direction, Vector3.up);
        wing = wing.normalized * headWidth;
        Vector3 fork = tip - direction * headLength;
        arrow.Shaft.SetPosition(1, tip);
        arrow.Head.SetPosition(0, fork + wing);
        arrow.Head.SetPosition(1, tip);
        arrow.Head.SetPosition(2, fork - wing);
    }

    private Marker GetMarker(List<Marker> pool, int index, bool lost)
    {
        if (index < pool.Count)
            return pool[index];

        var marker = Child(physicsRoot, lost ? "Lost contact" : "Live contact");
        float radius = lost ? 0.017f : 0.010f;
        int segments = lost ? 72 : 24;
        var circle = Arc(radius, segments);
        var faceOrder = lost ? DrawOrder.LossFace : DrawOrder.LiveFace;
        var rimOrder = lost ? DrawOrder.LossRim : DrawOrder.LiveRim;
        var material = structureMaterials[0];
        var rim = Line(marker.transform, "Outline", material, 0.0024f, rimOrder, circle);
        var face = Line(marker.transform, "Contact face", material, 0.0018f, faceOrder, Arc(radius + 0.006f, segments));
        var span = Line(marker.transform, "Contact span", material, 0.0022f, faceOrder, Vector3.zero, Vector3.one);
        var dot = Line(marker.transform, "Contact point", material, lost ? 0.005f : 0.009f, rimOrder,
            Vector3.left * 0.001f, Vector3.right * 0.001f);
        if (lost)
        {
            var dashes = DashWidth();
            rim.SetWidthCurve(dashes);
            face.SetWidthCurve(dashes);
        }
        pool.Add(new Marker(marker, rim, dot, face, span));
        return pool[index];
    }

    private static void DrawMarker(Marker marker, HudContactPatch patch, Vector3 position, Quaternion directionToHud, Material color,
        bool measured)
    {
        marker.Root.transform.localPosition = position;
        marker.Rim.Material = color;
        marker.Face.Material = color;
        marker.Dot.Material = color;
        marker.Dot.Enabled = measured;
        marker.Face.Enabled = patch.BodyNormal.HasValue;
        if (patch.BodyNormal is { } normal)
            marker.Face.Transform.localRotation = Quaternion.FromToRotation(Vector3.forward, directionToHud * ToUnity(normal));
        marker.Root.SetActive(true);
    }

    private static void HideUnused(List<Marker> pool, int used)
    {
        for (int i = used; i < pool.Count; i++)
            pool[i].Root.SetActive(false);
    }

    private string Status(FlightHudFrame frame, string? outcome, bool missingLocation)
    {
        var lines = new List<string>();
        if (!frame.ObserverAvailable)
            lines.Add("Contact data unavailable");
        if (frame.TouchingCount > 1)
        {
            string counts = $"{frame.TouchingCount} touching, {frame.MeasuredCount} measured";
            if (branches.Length > 0 && frame.TouchingCount > LiveBranchLimit)
                counts += $", +{frame.TouchingCount - LiveBranchLimit} more";
            lines.Add(counts);
        }

        if (frame.PartialImpulse)
            lines.Add(frame.MeasuredCount == 0 ? "Impulse unavailable" : "Partial impulse");
        if (missingLocation)
            lines.Add("Contact location unavailable");

        if (outcome is not null)
            lines.Add(outcome);
        return string.Join("\n", lines);
    }

    // Every material the HUD makes is kept here, and marked so that an asset unload (Resources.UnloadUnusedAssets, which the
    // game and other mods can call at any time) leaves it alone. The managed reference does not count as a use under IL2CPP,
    // so a material that no renderer happened to use at that moment, such as a structure color whose projection copy had not
    // been made yet, was destroyed, and the next copy of it threw ArgumentNullException ("source").
    private void Keep(Material material)
    {
        material.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        materials.Add(material);
    }

    // True when one of the HUD's materials was destroyed by something outside the HUD. The view cannot draw reliably then, so
    // the trainer builds a fresh one.
    public bool MaterialsLost()
    {
        foreach (var material in materials)
            if (material == null)
                return true;
        return false;
    }

    private Material ColorMaterial(Shader shader, Color color)
    {
        var material = new Material(shader);
        Keep(material);
        material.SetColor("_Color", color);
        material.SetInt("_Cull", (int)CullMode.Off);
        material.SetInt("_ZTest", (int)CompareFunction.Always);
        material.SetInt("_ZWrite", 0);
        material.renderQueue = (int)RenderQueue.Overlay;
        return material;
    }

    private static GameObject Child(Transform parent, string name)
    {
        var child = new GameObject(name);
        child.transform.SetParent(parent, false);
        return child;
    }

    private static Vector3[] Arc(float radius, int segments)
    {
        var points = new Vector3[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            float angle = i * (2 * Mathf.PI / segments);
            points[i] = new Vector3(radius * Mathf.Cos(angle), radius * Mathf.Sin(angle), 0);
        }
        return points;
    }

    private static AnimationCurve DashWidth(int dashCount = LossDashes)
    {
        // Width goes to zero between dashes so an outline can use a single renderer.
        var keys = new Keyframe[dashCount * 4 + 1];
        for (int i = 0; i <= dashCount; i++)
        {
            keys[i * 4] = new Keyframe((float)i / dashCount, 1f);
            if (i == dashCount)
                continue;
            keys[i * 4 + 1] = new Keyframe((i + 0.55f) / dashCount, 1f);
            keys[i * 4 + 2] = new Keyframe((i + 0.59f) / dashCount, 0f);
            keys[i * 4 + 3] = new Keyframe((i + 0.96f) / dashCount, 0f);
        }
        return new AnimationCurve(keys);
    }

    private static Vector3 ToUnity(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    private static Quaternion ToUnity(System.Numerics.Quaternion q) => new(q.X, q.Y, q.Z, q.W);

    public void Dispose()
    {
        if (root != null)
        {
            root.SetActive(false);
            UnityEngine.Object.Destroy(root);
        }
        foreach (var material in materials)
            if (material != null)
                UnityEngine.Object.Destroy(material);
        materials.Clear();
    }
}
