using System.Numerics;

namespace RumbleFlightTrainer;

// A box collider in world space: its center and the three half-extent vectors (axis direction times half the size).
internal readonly record struct SlipBallBox(Vector3 Center, Vector3 HalfX, Vector3 HalfY, Vector3 HalfZ)
{
    public static SlipBallBox From(HudBoxPreview box) =>
        new(box.Center, box.Frame.X * box.HalfSize.X, box.Frame.Y * box.HalfSize.Y, box.Frame.Z * box.HalfSize.Z);
}

// One face of a box: outward unit normal, face center and the two in-plane half-extent vectors.
internal readonly record struct SlipBallFace(Vector3 Normal, Vector3 Center, Vector3 HalfU, Vector3 HalfV)
{
    // Corners in loop order.
    public Vector3[] Corners() => new[]
    {
        Center - HalfU - HalfV, Center + HalfU - HalfV, Center + HalfU + HalfV, Center - HalfU + HalfV,
    };
}

// Smoothed measured accelerations, world space: the structure's center of mass (m/s²) and angular acceleration (rad/s²), and
// the player's VR body (m/s²). Gravity is not removed from either.
internal readonly record struct SlipBallAccelerations(Vector3 Structure, Vector3 Angular, Vector3 Player);

// What the player's feet do on the structure face at one physics step. Velocities are world space, in m/s.
// PlayerVelocity is the VR rigidbody's linearVelocity (the same body velocity the Iron Boots diagram uses).
// StructureVelocity, AngularVelocity (rad/s) and CenterOfMass come from the structure's Rigidbody.
// HoldTarget is the average target point of the holds and flick acting on that structure (null when none is active).
// Accelerations are null until two consecutive physics steps on the same structure have been seen.
internal sealed record SlipBallSample(long Tick, int Segment, double SampleSeconds, StructureKey Structure,
    SlipBallBox Box, Vector3 ContactNormal, Vector3 Feet, Vector3 PlayerVelocity, Vector3 StructureVelocity,
    Vector3 AngularVelocity, Vector3 CenterOfMass, Vector3? HoldTarget, SlipBallAccelerations? Accelerations = null)
{
    private const double MaxSampleAgeSeconds = 0.15;

    public bool IsCurrent(long? tick, int segment, double now) =>
        Tick == tick && Segment == segment && now - SampleSeconds is >= 0 and <= MaxSampleAgeSeconds;

    // Fresh enough to count as continuing contact (stay contacts refresh it every physics step).
    public bool IsRecent(int segment, double now) =>
        Segment == segment && now - SampleSeconds is >= 0 and <= MaxSampleAgeSeconds;
}

internal readonly record struct SlipBallDisplay(SlipBallSample Sample, bool Retained)
{
    public const float DefaultLastContactHoldSeconds = 1f;

    public static SlipBallDisplay? Read(SlipBallSample sample, int segment, double now, double? contactEndedAt,
        double holdSeconds = DefaultLastContactHoldSeconds) =>
        sample.Segment != segment || contactEndedAt is { } ended && now >= ended + holdSeconds
            ? null : new SlipBallDisplay(sample, contactEndedAt.HasValue);
}

// Finite-difference accelerations from the velocities of consecutive physics steps, smoothed by an exponential moving average
// with a 0.08 s time constant (about four 0.02 s steps): short enough to follow a hold's pull, long enough to calm the
// step-to-step contact noise. A skipped step or a different structure restarts it, so the first step has no reading.
internal sealed class SlipBallAccelerationFilter
{
    public const float TimeConstantSeconds = 0.08f;

    private long? lastTick;
    private StructureKey lastStructure;
    private Vector3 lastVelocity, lastAngular, lastPlayer;
    private SlipBallAccelerations? smoothed;

    public SlipBallAccelerations? Observe(long tick, StructureKey structure, float stepSeconds, Vector3 velocity,
        Vector3 angularVelocity, Vector3 playerVelocity)
    {
        if (lastTick == tick && lastStructure == structure)
            return smoothed;
        bool consecutive = lastTick == tick - 1 && lastStructure == structure && float.IsFinite(stepSeconds) && stepSeconds > 0f;
        if (consecutive)
        {
            var raw = new SlipBallAccelerations((velocity - lastVelocity) / stepSeconds,
                (angularVelocity - lastAngular) / stepSeconds, (playerVelocity - lastPlayer) / stepSeconds);
            if (smoothed is not { } previous)
                smoothed = raw;
            else
            {
                float k = stepSeconds / (TimeConstantSeconds + stepSeconds);
                smoothed = new SlipBallAccelerations(previous.Structure + (raw.Structure - previous.Structure) * k,
                    previous.Angular + (raw.Angular - previous.Angular) * k, previous.Player + (raw.Player - previous.Player) * k);
            }
        }
        else
            smoothed = null;
        lastTick = tick;
        lastStructure = structure;
        lastVelocity = velocity;
        lastAngular = angularVelocity;
        lastPlayer = playerVelocity;
        return smoothed;
    }

    public void Reset()
    {
        lastTick = null;
        smoothed = null;
    }
}

// Display switches. FullScaleMps is the slip speed that puts a slip ball at the end of its tube. TrendArrowSeconds sets the trend
// arrow: its tip is where the ball would be after that long at the current relative acceleration (0 hides the arrows).
internal sealed record SlipBallOptions(bool ShowHoldTarget = false, bool ShowSidewaysBall = true, bool ShowOverrunBall = true,
    float FullScaleMps = SlipBallMath.DefaultFullScaleMps, float TrendArrowSeconds = SlipBallMath.DefaultTrendArrowSeconds,
    SlipBallFaceOrientation FaceOrientation = SlipBallFaceOrientation.Travel);

// How the 2D face diagram (outline, feet, drift arrow, ghost) is turned: Travel puts your direction of travel up, View puts your head
// forward up. The slip balls (and the pitch and bank instruments) always use the travel frame, since their axes are along and across travel.
internal enum SlipBallFaceOrientation { Travel, View }

// The panel's up direction in the face plane: your direction of travel (the VR body's velocity projected onto the face) above
// TravelAboveSpeed, your head forward projected onto the face below FallbackBelowSpeed, with hysteresis between them. The up turns
// toward its target with an exponential ease (EaseSeconds) so it does not spin at low speed, and keeps its last value when both
// targets degenerate. Both slip balls are resolved in this same frame.
internal sealed class SlipBallTravelFrame
{
    public const float FallbackBelowSpeed = 0.5f;
    public const float TravelAboveSpeed = 0.7f;
    public const float EaseSeconds = 0.15f;
    private const float MinLengthSquared = 0.01f;

    private Vector3? up;

    public bool UsingTravel { get; private set; }
    public Vector3? Up => up;

    public Vector3? Update(Vector3 unitNormal, Vector3 playerVelocity, Vector3 viewForward, float deltaSeconds)
    {
        var travel = SlipBallMath.ProjectOntoPlane(playerVelocity, unitNormal);
        float speed = travel.Length();
        if (!float.IsFinite(speed))
            speed = 0f;
        if (UsingTravel ? speed < FallbackBelowSpeed : speed > TravelAboveSpeed)
            UsingTravel = !UsingTravel;

        Vector3? target = UsingTravel ? travel / speed : Unit(SlipBallMath.ProjectOntoPlane(viewForward, unitNormal));
        Vector3? current = up is { } last ? Unit(SlipBallMath.ProjectOntoPlane(last, unitNormal)) : null;
        if (target is not { } aim)
            return up = current ?? up;
        if (current is not { } from)
            return up = aim;
        if (!(deltaSeconds > 0f))
            return up = from;

        // Turn about the face normal by a fraction of the signed angle to the target.
        float angle = MathF.Atan2(Vector3.Dot(unitNormal, Vector3.Cross(from, aim)), Vector3.Dot(from, aim));
        float turn = angle * (1f - MathF.Exp(-deltaSeconds / EaseSeconds));
        var (sin, cos) = MathF.SinCos(turn);
        return up = Vector3.Normalize(from * cos + Vector3.Cross(unitNormal, from) * sin);
    }

    public void Reset()
    {
        up = null;
        UsingTravel = false;
    }

    private static Vector3? Unit(Vector3 value) =>
        value.LengthSquared() >= MinLengthSquared && float.IsFinite(value.LengthSquared()) ? Vector3.Normalize(value) : null;
}

// The panel drawing, in panel metres (x right, y up). Face and Ghost are corner loops.
// Sideways and Overrun are the slip balls: your velocity relative to the face point under your feet (the drift), in m/s, along
// panel right and panel up (the travel frame). Positive Overrun means you slide forward over the face; negative means the face
// moves ahead under you. SidewaysAcceleration and OverrunAcceleration are the trend arrows: the smoothed relative acceleration
// (you minus the face point) on the same axes, in m/s², null on the first step after landing or without a valid reading.
// Attitude is the face's pitch and bank against world vertical in the same travel frame (see SlipBallAttitude).
// With a separate diagram up (View orientation), the face, feet, drift arrow and ghost are drawn in that frame instead, and
// TravelMarker is the unit direction of travel in the diagram (null when the diagram uses the travel frame).
internal sealed record SlipBallDiagram(Vector3 PlaneUp, Vector2[] Face, Vector2 Feet, Vector2 DriftTip, Vector2[] Arrowhead,
    Vector2[]? Ghost, float DriftSpeed, bool ShowDrift, float Sideways = 0f, float Overrun = 0f,
    float? SidewaysAcceleration = null, float? OverrunAcceleration = null, SlipBallAttitude? Attitude = null,
    Vector2? TravelMarker = null);

internal static class SlipBallMath
{
    // The face's longer side is drawn this long in panel metres, like the Iron Boots diagram's size.
    public const float PanelSize = 0.10f;
    // Drift arrow: panel metres per m/s, clamped, and hidden below this speed.
    public const float ArrowMetersPerSpeed = 0.03f;
    public const float MaxArrowLength = 0.06f;
    public const float MinDriftSpeed = 0.05f;
    // The ghost face moves at most this many face lengths from the face, so a distant target stays near the panel.
    public const float MaxGhostShiftFaces = 1f;
    // Slip speed (m/s) that puts a slip ball against the end of its tube.
    public const float DefaultFullScaleMps = 1f;
    // Trend arrow: look-ahead time, and the relative acceleration below which the arrow is hidden.
    public const float DefaultTrendArrowSeconds = 0.25f;
    public const float MinTrendAcceleration = 0.2f;
    private const float Epsilon = 1e-5f;
    private const float MinUpLengthSquared = 0.01f;

    // The face whose outward normal best matches the contact normal pointing toward the player.
    public static SlipBallFace? SelectFace(SlipBallBox box, Vector3 normalTowardPlayer)
    {
        float length = normalTowardPlayer.Length();
        if (!float.IsFinite(length) || length <= Epsilon)
            return null;
        var normal = normalTowardPlayer / length;
        Span<Vector3> axes = stackalloc Vector3[] { box.HalfX, box.HalfY, box.HalfZ };
        int best = -1;
        float bestSign = 1f, bestDot = float.NegativeInfinity;
        for (int i = 0; i < 3; i++)
        {
            float axisLength = axes[i].Length();
            if (!float.IsFinite(axisLength) || axisLength <= Epsilon)
                return null;
            float dot = Vector3.Dot(axes[i] / axisLength, normal);
            if (MathF.Abs(dot) > bestDot)
            {
                bestDot = MathF.Abs(dot);
                best = i;
                bestSign = dot >= 0 ? 1f : -1f;
            }
        }
        var half = axes[best] * bestSign;
        return new SlipBallFace(Vector3.Normalize(half), box.Center + half, axes[(best + 1) % 3], axes[(best + 2) % 3]);
    }

    public static Vector3 ProjectOntoPlane(Vector3 value, Vector3 unitNormal) =>
        value - unitNormal * Vector3.Dot(value, unitNormal);

    // Velocity of the structure's material point under the feet: v + ω × (p − com).
    public static Vector3 PointVelocity(Vector3 velocity, Vector3 angularVelocity, Vector3 centerOfMass, Vector3 point) =>
        velocity + Vector3.Cross(angularVelocity, point - centerOfMass);

    // The feet's velocity relative to the face under them, in the face plane.
    public static Vector3 Drift(SlipBallSample sample, Vector3 unitNormal) => ProjectOntoPlane(
        sample.PlayerVelocity - PointVelocity(sample.StructureVelocity, sample.AngularVelocity, sample.CenterOfMass, sample.Feet),
        unitNormal);

    // Acceleration of the structure's material point at `point`: a + alpha x r + omega x (omega x r), r = point - com.
    public static Vector3 PointAcceleration(Vector3 acceleration, Vector3 angularAcceleration, Vector3 angularVelocity,
        Vector3 centerOfMass, Vector3 point)
    {
        var r = point - centerOfMass;
        return acceleration + Vector3.Cross(angularAcceleration, r) + Vector3.Cross(angularVelocity, Vector3.Cross(angularVelocity, r));
    }

    // In-plane accelerations of the face point under the feet and of the player, or null without a reading.
    public static (Vector3 Structure, Vector3 Player)? PlaneAccelerations(SlipBallSample sample, Vector3 unitNormal) =>
        sample.Accelerations is { } a ? (ProjectOntoPlane(PointAcceleration(a.Structure, a.Angular, sample.AngularVelocity,
            sample.CenterOfMass, sample.Feet), unitNormal), ProjectOntoPlane(a.Player, unitNormal)) : null;

    // Where the holds pull the structure center, relative to it, in the face plane. Zero without a hold.
    public static Vector3? GhostOffset(SlipBallSample sample, Vector3 unitNormal) =>
        sample.HoldTarget is { } target ? ProjectOntoPlane(target - sample.CenterOfMass, unitNormal) : null;

    // Panel axes in the face plane: up is `preferredUp` (the travel frame, or the view forward) projected onto the face, or the
    // previous up when that degenerates, then world up and world forward projected. Right = normal × up, so looking at the face from outside, right is on the right.
    public static (Vector3 Right, Vector3 Up)? ViewAxes(Vector3 unitNormal, Vector3 viewForward, Vector3? previousUp)
    {
        var up = ProjectOntoPlane(viewForward, unitNormal);
        if (!(up.LengthSquared() >= MinUpLengthSquared) && previousUp is { } previous)
            up = ProjectOntoPlane(previous, unitNormal);
        if (!(up.LengthSquared() >= MinUpLengthSquared))
            up = ProjectOntoPlane(Vector3.UnitY, unitNormal);
        if (!(up.LengthSquared() >= MinUpLengthSquared))
            up = ProjectOntoPlane(Vector3.UnitZ, unitNormal);
        if (!(up.LengthSquared() >= MinUpLengthSquared))
            return null;
        up = Vector3.Normalize(up);
        return (Vector3.Cross(unitNormal, up), up);
    }

    // Ball position along its tube, -1 to 1, clamped at the stops.
    public static float BallDeflection(float slipMps, float fullScaleMps) =>
        float.IsFinite(slipMps) && fullScaleMps > 0f ? Math.Clamp(slipMps / fullScaleMps, -1f, 1f) : 0f;

    // Where the trend arrow ends, as a deflection: the ball's slip plus the relative acceleration over `seconds`, clamped at the
    // stops. Null (no arrow) without an acceleration reading, below MinTrendAcceleration, or with `seconds` zero.
    public static float? TrendDeflection(float slipMps, float? accelerationMps2, float fullScaleMps, float seconds) =>
        accelerationMps2 is { } a && float.IsFinite(a) && MathF.Abs(a) >= MinTrendAcceleration && seconds > 0f
            ? BallDeflection(slipMps + a * seconds, fullScaleMps) : null;

    public static Vector3? FaceNormal(SlipBallSample sample) => SelectFace(sample.Box, sample.ContactNormal)?.Normal;

    public static SlipBallDiagram? Build(SlipBallSample sample, Vector3 preferredUp, Vector3? previousUp) =>
        Build(sample, preferredUp, previousUp, new SlipBallOptions(ShowHoldTarget: true));

    // `preferredUp` is the travel frame's up (balls, attitude). `diagramUp`, when given, turns the 2D face diagram instead.
    public static SlipBallDiagram? Build(SlipBallSample sample, Vector3 preferredUp, Vector3? previousUp, SlipBallOptions options,
        Vector3? diagramUp = null)
    {
        if (SelectFace(sample.Box, sample.ContactNormal) is not { } face)
            return null;
        var normal = face.Normal;
        if (ViewAxes(normal, preferredUp, previousUp) is not { } axes)
            return null;
        var (right, up) = axes;
        var (diagramRight, diagramUpAxis) = diagramUp is { } turned && ViewAxes(normal, turned, up) is { } view ? view : axes;
        bool separate = diagramUp is not null;
        // Diagram coordinates (face, feet, drift arrow, ghost) and travel coordinates (balls, trend arrows).
        Vector2 Plane(Vector3 delta) => new(Vector3.Dot(delta, diagramRight), Vector3.Dot(delta, diagramUpAxis));
        Vector2 Travel(Vector3 delta) => new(Vector3.Dot(delta, right), Vector3.Dot(delta, up));

        var corners = face.Corners();
        var face2 = new Vector2[4];
        float longest = 0f;
        for (int i = 0; i < 4; i++)
            face2[i] = Plane(corners[i] - face.Center);
        for (int i = 0; i < 4; i++)
            longest = MathF.Max(longest, Vector2.Distance(face2[i], face2[(i + 1) % 4]));
        if (!float.IsFinite(longest) || longest <= Epsilon)
            return null;
        float scale = PanelSize / longest;

        var feet = Plane(sample.Feet - face.Center);
        var drift = Plane(Drift(sample, normal));
        float speed = drift.Length();
        bool showDrift = float.IsFinite(speed) && speed >= MinDriftSpeed;
        var direction = showDrift ? drift / speed : Vector2.Zero;

        Vector2[]? ghost = null;
        if (options.ShowHoldTarget && GhostOffset(sample, normal) is { } offset3)
        {
            var offset = Plane(offset3);
            float shift = offset.Length();
            float limit = MaxGhostShiftFaces * longest;
            if (shift > limit && float.IsFinite(shift))
                offset *= limit / shift;
            if (float.IsFinite(offset.X) && float.IsFinite(offset.Y))
                ghost = Array.ConvertAll(face2, corner => (corner + offset) * scale);
        }

        var feetPanel = feet * scale;
        float arrow = MathF.Min(speed * ArrowMetersPerSpeed, MaxArrowLength);
        var tip = feetPanel + direction * arrow;
        var wing = new Vector2(-direction.Y, direction.X);
        float head = MathF.Min(0.008f, arrow * 0.5f);
        var fork = tip - direction * head;
        var arrowhead = showDrift ? new[] { fork + wing * head * 0.6f, tip, fork - wing * head * 0.6f } : Array.Empty<Vector2>();

        float? sidewaysAcceleration = null, overrunAcceleration = null;
        if (PlaneAccelerations(sample, normal) is { } accelerations)
        {
            var relative = Travel(accelerations.Player - accelerations.Structure);
            if (float.IsFinite(relative.X) && float.IsFinite(relative.Y))
                (sidewaysAcceleration, overrunAcceleration) = (relative.X, relative.Y);
        }
        // The balls use the unsmoothed drift of this physics step, along and across travel.
        var travelDrift = Travel(Drift(sample, normal));
        float sideways = float.IsFinite(travelDrift.X) ? travelDrift.X : 0f;
        float overrun = float.IsFinite(travelDrift.Y) ? travelDrift.Y : 0f;
        Vector2? marker = null;
        if (separate && Plane(up) is var travelInDiagram && travelInDiagram.LengthSquared() > 1e-6f)
            marker = Vector2.Normalize(travelInDiagram);

        for (int i = 0; i < 4; i++)
            face2[i] *= scale;
        return new SlipBallDiagram(up, face2, feetPanel, tip, arrowhead, ghost, float.IsFinite(speed) ? speed : 0f, showDrift,
            sideways, overrun, sidewaysAcceleration, overrunAcceleration, SlipBallAttitude.From(normal, up), marker);
    }
}
