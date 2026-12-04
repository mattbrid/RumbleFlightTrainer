using System.Globalization;
using System.Numerics;

namespace RumbleFlightTrainer;

internal readonly record struct SpeedTapeStyle(float LineThicknessMeters, float ValueFontSize, float UnitFontSize,
    float TickFontSize, bool ShowScaleLine, float LineOutlineThicknessMeters, float TextOutlineWidth,
    HudRgb LineColor, HudRgb TextColor, bool ShowBox, bool ShowScale, float LengthMeters)
{
    public float MetresPerTick => FighterSpeedTape.MetresPerTickFor(LengthMeters);
    public float HalfLength => LengthMeters / 2f;
    public float OutlinedStrokeWidth => LineThicknessMeters + 2f * LineOutlineThicknessMeters;
    public float SmallestFontSize => MathF.Min(ValueFontSize, MathF.Min(UnitFontSize, TickFontSize));
    public const bool DefaultShowBox = true;
    public const bool DefaultShowScale = true;
    public const bool DefaultShowScaleLine = true;
    public bool DrawScaleLine => ShowScale && ShowScaleLine;
    public bool DrawConnector => ShowScale && ShowBox;

    public static SpeedTapeStyle Default => new(FlightInstrumentStyle.LineThickness.Default, FlightInstrumentStyle.ValueFont.Default,
        FlightInstrumentStyle.UnitFont.Default, FlightInstrumentStyle.TickFont.Default, DefaultShowScaleLine,
        FlightInstrumentStyle.LineOutline.Default, FlightInstrumentStyle.TextOutline.Default, FlightInstrumentStyle.Color,
        FlightInstrumentStyle.Color, DefaultShowBox, DefaultShowScale, FighterSpeedTape.Length.Default);
}

internal static class FighterSpeedTape
{
    public static Vector3 ConvertLegacyOffset(float x, float y, Vector3 mainHudOffset)
    {
        // The previous renderer used a -0.32 m anchor plus the main HUD shift and the personal offsets. Any finite offset carries over.
        var oldPosition = mainHudOffset + new Vector3(-0.32f + LegacyAxis(x), LegacyAxis(y), 0);
        return oldPosition - HudInstrumentCatalog.Speed.PanelAnchor!.Value;

        static float LegacyAxis(float value) => float.IsFinite(value) ? value : 0;
    }
    public const float MetresPerTick = 0.018f;
    private const int HalfWindowMps = 6;
    public const int TickCount = 2 * HalfWindowMps + 1;
    public const float HalfHeight = HalfWindowMps * MetresPerTick;
    // Physical height of the scale in metres. The 12 m/s window stretches to fit; MetresPerTick is the 0.216 m original scale.
    public static readonly HudFloatSetting Length = new(0.416f, 0.10f, 0.60f);

    public static float MetresPerTickFor(float lengthMeters) => lengthMeters / (2 * HalfWindowMps);
    private const int MajorIntervalMps = 5;
    public const int MajorLabelCount = (TickCount - 1) / MajorIntervalMps + 1;
    public const int CompactReadoutDigits = 3;
    public const int CompactReadoutLength = CompactReadoutDigits + 1;
    private const float IndexBoxLeft = 0.015f;
    private const float ReadoutGap = 0.006f;
    private const float ReadoutPaddingX = 0.008f;
    private const float ReadoutPaddingY = 0.006f;

    internal readonly record struct Tick(double SpeedMps, float Y, bool Major);
    internal readonly record struct Readout(float Left, float Right, float HalfHeight, float ValueX, float UnitX);

    public static Readout FitReadout(Vector2 valueSize, Vector2 unitSize, float outlinedStrokeWidth)
    {
        float insetX = ReadoutPaddingX + outlinedStrokeWidth / 2f;
        float insetY = ReadoutPaddingY + outlinedStrokeWidth / 2f;
        float valueLeft = IndexBoxLeft + insetX;
        float unitLeft = valueLeft + valueSize.X + ReadoutGap;
        return new Readout(IndexBoxLeft, unitLeft + unitSize.X + insetX,
            MathF.Max(valueSize.Y, unitSize.Y) / 2f + insetY, valueLeft + valueSize.X / 2f, unitLeft + unitSize.X / 2f);
    }

    public static Tick? GetTick(double speedMps, int slot, float metresPerTick = MetresPerTick)
    {
        // At extreme values the tick interval can be smaller than double precision.
        if (!double.IsFinite(speedMps) || speedMps < 0 || speedMps >= (1L << 53) - HalfWindowMps ||
            (uint)slot >= TickCount)
            return null;
        double mark = Math.Floor(speedMps) + (slot - HalfWindowMps);
        double delta = mark - speedMps;
        if (mark < 0 || Math.Abs(delta) > HalfWindowMps)
            return null;
        return new Tick(mark, (float)delta * metresPerTick, mark % MajorIntervalMps == 0);
    }

    public static string FormatIndex(double? speedMps) => speedMps is { } value
        ? value.ToString(value < 999.95 ? "F1" : "0.0E+0", CultureInfo.InvariantCulture) : "—";

    public static string FormatTick(double speedMps) =>
        speedMps.ToString(speedMps < 1000 ? "F0" : "0.0E+0", CultureInfo.InvariantCulture);
}
