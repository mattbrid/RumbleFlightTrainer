using System.Numerics;

namespace RumbleFlightTrainer;

// The attitude fallback's input: the smoothed effective support normal (the direction of the summed structure contact impulses on
// the player), your velocity, and how many structures carried load on the last counted step.
internal readonly record struct SlipBallSupport(Vector3 Normal, Vector3 PlayerVelocity, int Structures);

// Effective support normal from contact impulses, for structures without a box face (ball, rocks) and for contact with several
// structures at once. The recorded contact impulses are normal impulses only, so their sum points along the impulse-weighted
// average of the contact normals: the direction the structures hold you up from. Each physics step's sum counts when it reaches
// the minimum impulse; the normal is smoothed with an exponential average (SmoothSeconds) and held through gaps for HoldSeconds,
// because contact impulses flicker between steps.
internal sealed class SlipBallSupportNormal
{
    public const float SmoothSeconds = 0.1f;
    public const double HoldSeconds = 0.25;
    // The minimum is this fraction of your weight over one step (m g dt). Standing on a cube top in the 0.5.1.8 recordings put
    // about 31.7 N s per step through the capsule (median of 1,952 stays), so 10% is about 3.2 N s there.
    public const float MinimumWeightFraction = 0.1f;

    private Vector3? smoothed;
    private double lastCounted;

    public static float MinimumImpulse(float mass, float stepSeconds) =>
        float.IsFinite(mass) && mass > 0f && float.IsFinite(stepSeconds) && stepSeconds > 0f
            ? MinimumWeightFraction * mass * 9.81f * stepSeconds : 3.2f;

    // One physics step: the summed impulse on the player from structure contacts.
    public void Observe(Vector3 impulseSum, float minimumImpulse, double time, float stepSeconds)
    {
        float length = impulseSum.Length();
        if (!float.IsFinite(length) || length < minimumImpulse || length <= 0f)
            return;
        var normal = impulseSum / length;
        if (smoothed is { } previous && time - lastCounted <= HoldSeconds && stepSeconds > 0f)
        {
            float k = stepSeconds / (SmoothSeconds + stepSeconds);
            var blended = Vector3.Lerp(previous, normal, k);
            smoothed = blended.LengthSquared() > 1e-8f ? Vector3.Normalize(blended) : normal;
        }
        else
            smoothed = normal;
        lastCounted = time;
    }

    public Vector3? Read(double now) =>
        smoothed is { } normal && now - lastCounted is >= 0 and <= HoldSeconds ? normal : null;

    public void Reset() => smoothed = null;
}
