using System.Globalization;
using System.Numerics;

namespace RumbleFlightTrainer;

// The zero that altitude readings are measured from. Until a map's floor landmark has been verified on re-entry, every scene
// uses world Y = 0 and says so on the tape. A verified per-map datum (or a verified lower boundary) would be chosen here, once
// at map entry, and stay fixed while the rider moves. Other altitude displays (the elevation markers) share the same datum.
internal readonly record struct AltitudeDatum(float WorldY, string Label)
{
    public static AltitudeDatum WorldOrigin { get; } = new(0f, "World Y");

    // Height of a world Y in this datum, or null when either value is missing or not finite.
    public float? Height(float? worldY) =>
        worldY is { } y && float.IsFinite(y) && float.IsFinite(WorldY) ? y - WorldY : null;
}

internal readonly record struct AltitudeTapeStyle(float LineThicknessMeters, float LineOutlineThicknessMeters, HudRgb LineColor,
    HudRgb TextColor, float ValueFontSize, float UnitFontSize, float TickFontSize, float TextOutlineWidth,
    bool ShowBox, bool ShowScale, bool ShowScaleLine, float LengthMeters)
{
    public float MetresPerTick => FighterAltitudeTape.MetresPerTickFor(LengthMeters);
    public float HalfLength => LengthMeters / 2f;
    public float OutlinedStrokeWidth => LineThicknessMeters + 2f * LineOutlineThicknessMeters;
    public float SmallestFontSize => MathF.Min(ValueFontSize, MathF.Min(UnitFontSize, TickFontSize));
    public bool DrawScaleLine => ShowScale && ShowScaleLine;
    public bool DrawConnector => ShowScale && ShowBox;
}

// A mirror image of the speed tape for the right of the HUD: ticks point outward (right), labels sit right of the ticks, and the
// readout box sits left of the scale, toward the open center. Ticks are every 1 m of altitude with a label every 5 m.
internal static class FighterAltitudeTape
{
    private const int HalfWindowMeters = 6;
    public const int TickCount = 2 * HalfWindowMeters + 1;
    // Same physical length as the speed tape by default, so the two sides of the HUD match.
    public static readonly HudFloatSetting Length = new(0.416f, 0.10f, 0.60f);
    private const int MajorIntervalMeters = 5;
    // A 12 m window always holds at most three multiples of 5.
    public const int MajorLabelCount = (TickCount - 1) / MajorIntervalMeters + 1;
    // Reserve a stable width through -99.9 m. Longer readings can expand the box.
    public const int CompactReadoutDigits = 3;
    public const int CompactReadoutLength = CompactReadoutDigits + 2;
    private const float IndexBoxRight = -0.015f;
    private const float ReadoutGap = 0.006f;
    private const float ReadoutPaddingX = 0.008f;
    private const float ReadoutPaddingY = 0.006f;

    internal readonly record struct Tick(double AltitudeMeters, float Y, bool Major);
    internal readonly record struct Readout(float Left, float Right, float HalfHeight, float ValueX, float UnitX);

    public static float MetresPerTickFor(float lengthMeters) => lengthMeters / (2 * HalfWindowMeters);

    // The box grows leftward from just left of the scale line. The value reads first, then its unit.
    public static Readout FitReadout(Vector2 valueSize, Vector2 unitSize, float outlinedStrokeWidth)
    {
        float insetX = ReadoutPaddingX + outlinedStrokeWidth / 2f;
        float insetY = ReadoutPaddingY + outlinedStrokeWidth / 2f;
        float unitRight = IndexBoxRight - insetX;
        float valueRight = unitRight - unitSize.X - ReadoutGap;
        return new Readout(valueRight - valueSize.X - insetX, IndexBoxRight,
            MathF.Max(valueSize.Y, unitSize.Y) / 2f + insetY, valueRight - valueSize.X / 2f, unitRight - unitSize.X / 2f);
    }

    // Unlike speed, altitude can be negative, so ticks below zero are drawn.
    public static Tick? GetTick(double altitudeMeters, int slot, float metresPerTick)
    {
        // At extreme values the tick interval can be smaller than double precision.
        if (!double.IsFinite(altitudeMeters) || Math.Abs(altitudeMeters) >= (1L << 53) - HalfWindowMeters ||
            (uint)slot >= TickCount)
            return null;
        double mark = Math.Floor(altitudeMeters) + (slot - HalfWindowMeters);
        double delta = mark - altitudeMeters;
        if (Math.Abs(delta) > HalfWindowMeters)
            return null;
        return new Tick(mark, (float)delta * metresPerTick, mark % MajorIntervalMeters == 0);
    }

    public static string FormatIndex(float? altitudeMeters)
    {
        if (altitudeMeters is not { } value || !float.IsFinite(value))
            return "—";
        double rounded = Math.Round(value, 1);
        // Small negative heights round to an unsigned zero.
        if (rounded == 0)
            return "0.0";
        return rounded.ToString(Math.Abs(rounded) < 999.95 ? "F1" : "0.0E+0", CultureInfo.InvariantCulture);
    }

    public static string FormatTick(double altitudeMeters) =>
        altitudeMeters == 0 ? "0" :
        altitudeMeters.ToString(Math.Abs(altitudeMeters) < 1000 ? "F0" : "0.0E+0", CultureInfo.InvariantCulture);
}
