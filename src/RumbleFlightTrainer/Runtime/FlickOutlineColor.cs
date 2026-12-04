namespace RumbleFlightTrainer;

// Outline color for a Flick target axis: the inverse of its structure's physics HUD color (1 - r, 1 - g, 1 - b), so it stands out
// against the stroke for every palette color. A color near mid grey inverts to nearly itself, so when the inverse's luminance differs
// from the color's by less than MinLuminanceDifference, the outline is black (for a light color) or white (for a dark one) instead.
internal static class FlickOutlineColor
{
    public const float MinLuminanceDifference = 0.25f;

    // Rec. 709 luma of the gamma-encoded components, enough to compare brightness.
    public static float Luminance(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;

    public static (float R, float G, float B) For(float r, float g, float b)
    {
        float inverseR = 1f - r, inverseG = 1f - g, inverseB = 1f - b;
        float color = Luminance(r, g, b);
        if (MathF.Abs(Luminance(inverseR, inverseG, inverseB) - color) >= MinLuminanceDifference)
            return (inverseR, inverseG, inverseB);
        return color > 0.5f ? (0f, 0f, 0f) : (1f, 1f, 1f);
    }

    public static bool UsesGuard(float r, float g, float b) =>
        MathF.Abs(Luminance(1f - r, 1f - g, 1f - b) - Luminance(r, g, b)) < MinLuminanceDifference;
}
