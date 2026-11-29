namespace RumbleFlightTrainer;

internal static class HudTextOutline
{
    public const float ReferenceFontSize = 6.8f;
    public const float MaximumRequestedWidth = 2f;
    // The earlier 0.32 cap still showed shading in headset tests. Leave more atlas padding for the SDF ramp.
    public const float MaxShaderWidth = 0.24f;

    public static float BackingRadiusMeters(float requestedWidth, float smallestFontSize) =>
        MathF.Max(0f, requestedWidth - MaxShaderWidth * smallestFontSize / ReferenceFontSize) * 0.0008f;

    public static float ShaderWidth(float referenceWidth, float fontSize, float weight, float smallestFontSize)
    {
        // Cap the whole group at the smallest label's budget so large and small labels keep the same world width.
        float requested = EffectiveExtent(referenceWidth, weight) * ReferenceFontSize;
        float permitted = EffectiveExtent(MaxShaderWidth, weight) * MathF.Min(smallestFontSize, fontSize);
        float extent = MathF.Min(requested, permitted) / fontSize;
        if (weight + 2f * extent <= 1f)
            return extent;

        // TMP reduces ScaleRatioA when weight, face dilation and outline take up the atlas padding.
        return MathF.Min(MaxShaderWidth, extent * weight / (1f - 2f * extent));
    }

    private static float EffectiveExtent(float width, float weight) => width / MathF.Max(1f, weight + 2f * width);
}
