using System.Globalization;

namespace RumbleFlightTrainer;

internal static class FlightInstrumentStyle
{
    public static readonly HudFloatSetting LineThickness = new(0.004f, 0.0005f, 0.008f);
    public static readonly HudFloatSetting LineOutline = new(0.001f, 0f, 0.004f);
    public static readonly HudFloatSetting TextOutline = new(1f, 0f, HudTextOutline.MaximumRequestedWidth);
    public static readonly HudFloatSetting ValueFont = new(12f, 2f, 20f);
    public static readonly HudFloatSetting UnitFont = new(6f, 2f, 20f);
    public static readonly HudFloatSetting TickFont = new(8f, 2f, 20f);
    public static readonly HudRgb Color = new(0, 255, 0);
}

internal readonly record struct HudRgb(byte R, byte G, byte B)
{
    // Keep the preview's named colors for import on startup.
    private enum LegacyColorPreset
    {
        Mint = 0xB8FFE0, Green = 0x00FF00, White = 0xFFFFFF, Amber = 0xFFBF00,
        Orange = 0xFF8000, Red = 0xFF0000, Yellow = 0xFFFF00, Cyan = 0x00FFFF,
        Blue = 0x0080FF, Pink = 0xFF80C0, Black = 0x000000
    }

    public static HudRgb? FromLegacyPreset(string value) =>
        Enum.TryParse<LegacyColorPreset>(value, ignoreCase: true, out var preset) && Enum.IsDefined(preset)
            ? FromRgb((uint)preset) : null;

    private static HudRgb FromRgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public override string ToString() => $"#{R:X2}{G:X2}{B:X2}";

    public static bool TryParse(string? text, out HudRgb color)
    {
        var digits = text.AsSpan().Trim();
        if (!digits.IsEmpty && digits[0] == '#')
            digits = digits[1..];
        color = default;
        if (digits.Length != 6 || !uint.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
            return false;
        color = FromRgb(rgb);
        return true;
    }
}
