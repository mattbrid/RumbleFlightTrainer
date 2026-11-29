using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MelonLoader;
using MelonLoader.Utils;

namespace RumbleFlightTrainer;

internal sealed record HudPaletteColors(HudRgb Player, HudRgb Warning, HudRgb[] Structures);

internal sealed class HudPaletteSettings
{
    private const string DefaultPaletteId = "neon";
    private const int NeonPlayerIndex = 4;
    // Fingerprint of the original generated presets, ignoring line endings and outer whitespace.
    private const string OriginalPresetFileHash = "7AE6C80C7900DC60B26030FF20A7EAAED5E0F3CD63974F223D7F95A6ABCA5101";
    private sealed record PaletteFile(int Version, PaletteDefinition?[]? Palettes);
    private sealed record PaletteDefinition(string? Id, string? Name, string? Warning, SwatchDefinition?[]? Colors);
    private sealed record SwatchDefinition(string? Name, string? Hex);
    private sealed record Palette(string Id, string Name, HudRgb Warning, Swatch[] Colors);
    private sealed record Swatch(string Name, HudRgb Color);

    private readonly Palette[] palettes;
    private readonly Palette defaultPalette;
    private readonly MelonPreferences_Entry<string> paletteEntry;
    private readonly MelonPreferences_Entry<string> playerEntry;
    private readonly Action<IEnumerable<(string Label, string Value)>>? setPlayerItems;
    private readonly MelonLogger.Instance logger;
    private Palette displayedPalette;

    public HudPaletteSettings(MelonPreferences_Category category, MelonLogger.Instance logger)
    {
        this.logger = logger;
        palettes = Load(Path.Combine(MelonEnvironment.UserDataDirectory, "RumbleFlightTrainer", "HudPalettes.json"), logger.Warning);
        defaultPalette = Array.Find(palettes, palette => palette.Id == DefaultPaletteId) ?? palettes[0];
        var paletteMenu = TrainerSettingsMenu.CreateDropdown(palettes.Select(palette => (palette.Name, palette.Id)), logger);
        paletteEntry = category.CreateEntry("HudPalette", defaultPalette.Id, display_name: "HUD Palette",
            description: "Colors for Physics and Iron Boots. Choose a player color after selecting a palette.",
            validator: paletteMenu?.Validator);
        displayedPalette = FindPalette(paletteEntry.Value);
        paletteEntry.Value = paletteEntry.EditedValue = displayedPalette.Id;

        var playerMenu = TrainerSettingsMenu.CreateDropdown(PlayerItems(displayedPalette), logger);
        playerEntry = category.CreateEntry("HudPlayerColor", SlotValue(DefaultPlayerIndex(displayedPalette)), display_name: "Player Color",
            description: "Palette color for the player collider and combined impulse. Structures use the other colors.",
            validator: playerMenu?.Validator);
        playerEntry.DefaultValue = SlotValue(DefaultPlayerIndex(defaultPalette));
        playerEntry.Value = playerEntry.EditedValue = SlotValue(PlayerIndex(displayedPalette, playerEntry.Value));
        setPlayerItems = playerMenu?.SetItems;
    }

    public HudPaletteColors Read()
    {
        var palette = FindPalette(paletteEntry.Value);
        int player = PlayerIndex(palette, playerEntry.Value);
        return new(palette.Colors[player].Color, palette.Warning,
            palette.Colors.Where((_, index) => index != player).Select(swatch => swatch.Color).ToArray());
    }

    public void RefreshPlayerChoices()
    {
        string editedPalette = paletteEntry.EditedValue;
        if (setPlayerItems is null || editedPalette == displayedPalette.Id)
            return;
        var palette = FindPalette(editedPalette);
        if (ReferenceEquals(palette, displayedPalette))
            return;

        displayedPalette = palette;
        playerEntry.EditedValue = SlotValue(PlayerIndex(palette, playerEntry.EditedValue));
        try
        {
            setPlayerItems(PlayerItems(palette));
        }
        catch (Exception error)
        {
            logger.Warning($"Could not refresh UIFramework player colors: {error.GetBaseException().Message}");
        }
    }

    private Palette FindPalette(string? id) => Array.Find(palettes, palette => palette.Id == id) ?? defaultPalette;

    private static int PlayerIndex(Palette palette, string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int slot) &&
        slot >= 1 && slot <= palette.Colors.Length ? slot - 1 : DefaultPlayerIndex(palette);

    private static int DefaultPlayerIndex(Palette palette) =>
        palette.Id == DefaultPaletteId && palette.Colors.Length > NeonPlayerIndex ? NeonPlayerIndex : 0;

    private static string SlotValue(int index) => (index + 1).ToString(CultureInfo.InvariantCulture);

    private static IEnumerable<(string Label, string Value)> PlayerItems(Palette palette) =>
        palette.Colors.Select((swatch, index) => ($"{swatch.Name} ({swatch.Color})", SlotValue(index)));

    private static Palette[] Load(string path, Action<string> warn)
    {
        using var resource = typeof(HudPaletteSettings).Assembly.GetManifestResourceStream("RumbleFlightTrainer.HudPalettes.json")
            ?? throw new InvalidOperationException("The built-in HUD palettes are missing.");
        using var reader = new StreamReader(resource);
        string builtIn = reader.ReadToEnd();
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(file);
                writer.Write(builtIn);
                return Parse(builtIn);
            }
            string saved = File.ReadAllText(path);
            string normalized = saved.Replace("\r\n", "\n").Trim();
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
            if (hash == OriginalPresetFileHash)
            {
                File.WriteAllText(path, builtIn);
                return Parse(builtIn);
            }
            return Parse(saved);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            warn($"Could not load {path}. Using built-in HUD palettes. {error.Message}");
            return Parse(builtIn);
        }
    }

    private static Palette[] Parse(string json)
    {
        var document = JsonSerializer.Deserialize<PaletteFile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (document is not { Version: 1, Palettes.Length: > 0 })
            throw new FormatException("Expected version 1 and at least one palette.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var palettes = new List<Palette>();
        foreach (var entry in document.Palettes)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.Name) || !ids.Add(entry.Id))
                throw new FormatException("Every palette needs a unique id and a display name.");
            if (!HudRgb.TryParse(entry.Warning, out var warning) || entry.Colors is not { Length: >= 2 and <= 16 })
                throw new FormatException($"Palette '{entry.Id}' needs a warning hex color and 2 to 16 swatches.");

            var usedColors = new HashSet<HudRgb> { warning };
            var colors = new List<Swatch>();
            foreach (var swatch in entry.Colors)
            {
                if (swatch is null || string.IsNullOrWhiteSpace(swatch.Name) ||
                    !HudRgb.TryParse(swatch.Hex, out var color) || !usedColors.Add(color))
                    throw new FormatException($"Palette '{entry.Id}' needs named, distinct hex swatches that differ from its warning color.");
                colors.Add(new(swatch.Name, color));
            }
            palettes.Add(new(entry.Id, entry.Name, warning, colors.ToArray()));
        }
        return palettes.ToArray();
    }
}
