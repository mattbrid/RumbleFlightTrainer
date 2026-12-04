using System.Reflection;
using MelonLoader;
using MelonLoader.Utils;

namespace RumbleFlightTrainer;

internal sealed class TrainerPreferences
{
    // Settings live in their own file. Builds before 1.4.0 kept them in UserData/MelonPreferences.cfg.
    public static readonly string ConfigPath = Path.Combine(MelonEnvironment.UserDataDirectory, "RumbleFlightTrainer", "config.cfg");
    private const string CategoryPrefix = "RumbleFlightTrainer";

    // True on the first start without config.cfg: settings are read from MelonPreferences.cfg as before and moved afterwards.
    private readonly bool moveFromMelonPreferences = !File.Exists(ConfigPath);
    private bool configLoaded;

    public readonly MelonPreferences_Category General;
    public readonly MelonPreferences_Category PhysicsHud;
    public readonly MelonPreferences_Category IronBootsHud;
    public readonly MelonPreferences_Category SlipBallHud;
    public readonly MelonPreferences_Category FlickDisplay;
    public readonly Dictionary<HudInstrumentDefinition, MelonPreferences_Category> Instruments;
    public readonly MelonPreferences_Category LegacyPitchBank;

    public TrainerPreferences()
    {
        General = Category("RumbleFlightTrainer", "General");
        PhysicsHud = Category("RumbleFlightTrainer_PhysicsHud", "Physics");
        IronBootsHud = Category("RumbleFlightTrainer_IronBootsHud", "Iron Boots");
        SlipBallHud = Category("RumbleFlightTrainer_SlipBallHud", "Slip Ball");
        // The tab is labelled "Flick"; the section keeps its original name so saved settings carry over.
        FlickDisplay = Category("RumbleFlightTrainer_FlickDisplay", "Flick");
        Instruments = HudInstrumentCatalog.Definitions.ToDictionary(instrument => instrument,
            instrument => Category(instrument.PreferenceSection, instrument.DisplayName));
        // The old shared Pitch & Bank section, read once to move its values to the two tabs (PitchBankSettings).
        LegacyPitchBank = Category(PitchBankSettings.LegacySection, "Pitch & Bank (old)", isHidden: true);
    }

    // Creates a category in config.cfg, or in MelonPreferences.cfg until the first start moves the settings. Create every
    // category before its first entry, because an entry takes its saved value from the category's file when it is created.
    public MelonPreferences_Category Category(string identifier, string displayName, bool isHidden = false)
    {
        bool exists = MelonPreferences.GetCategory(identifier) is not null;
        var category = MelonPreferences.CreateCategory(identifier, displayName, isHidden);
        if (!exists && !moveFromMelonPreferences)
        {
            // MelonLoader reads a file only when it is loaded. Without that, every entry takes its default and the next save
            // writes the defaults over the file and drops its other sections. All categories share one file, so load it once.
            category.SetFilePath(ConfigPath, autoload: !configLoaded, printmsg: false);
            configLoaded = true;
        }
        return category;
    }

    // Call once after the first read of the settings. On the first start of this build, every Flight Trainer section is
    // moved from MelonPreferences.cfg to config.cfg with the values just read, and both files are saved. Later starts only
    // drop sections an older build may have written back to MelonPreferences.cfg; MelonLoader saves that file on quit.
    public void FinishLoading(MelonLogger.Instance logger)
    {
        var ours = MelonPreferences.Categories.Where(category => category.Identifier.StartsWith(CategoryPrefix, StringComparison.Ordinal))
            .ToArray();
        if (moveFromMelonPreferences)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            foreach (var category in ours)
                category.SetFilePath(ConfigPath, autoload: false, printmsg: false);
        }
        int removed = RemoveFromMelonPreferences(ours.Select(category => category.Identifier), logger);
        if (moveFromMelonPreferences)
        {
            MelonPreferences.Save();
            TrainerLog.Info(removed > 0
                ? $"Moved Flight Trainer settings from MelonPreferences.cfg to {ConfigPath}."
                : $"Flight Trainer settings are saved in {ConfigPath}.");
        }
    }

    // MelonLoader has no public call that removes a section from MelonPreferences.cfg, so this uses its internal default file.
    // If that changes, the old sections stay behind unused and nothing else is affected.
    private static int RemoveFromMelonPreferences(IEnumerable<string> identifiers, MelonLogger.Instance logger)
    {
        try
        {
            var file = typeof(MelonPreferences).GetField("DefaultFile", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            var remove = file?.GetType().GetMethod("RemoveCategoryFromDocument", BindingFlags.NonPublic | BindingFlags.Instance);
            if (file is null || remove is null)
                return 0;
            return identifiers.Count(identifier => remove.Invoke(file, new object[] { identifier }) is true);
        }
        catch (Exception error)
        {
            logger.Warning($"Could not remove the old Flight Trainer sections from MelonPreferences.cfg: {error.Message}");
            return 0;
        }
    }

    public MelonPreferences_Category[] MenuCategories() =>
        new[] { General, PhysicsHud, IronBootsHud, SlipBallHud, FlickDisplay }
            .Concat(HudInstrumentCatalog.Definitions.Select(instrument => Instruments[instrument])).ToArray();

    public MelonPreferences_Entry<bool> ReadFlickDisplayEnabled() =>
        FlickDisplay.Entry("FlickDisplayEnabled", false,
            "Show Flick reference, controller target and structure orientation axes when the Flight HUD is active.");

    public MelonPreferences_Entry<T> HudEntry<T>(MelonPreferences_Category category, string key, T defaultValue,
        string description, string? oldIdentifier = null, (T Default, Func<T, T> Convert)? legacyFormat = null)
    {
        if (HudTabsMigrated.Value)
            return category.Entry(key, defaultValue, description);

        var legacy = General.CreateEntry(key, legacyFormat is { } format ? format.Default : defaultValue, is_hidden: true,
            dont_save_default: true, oldIdentifier: oldIdentifier);
        // A value already saved under the new section takes precedence over the legacy value.
        var entry = category.Entry(key, legacyFormat is { } conversion ? conversion.Convert(legacy.Value) : legacy.Value,
            description);
        entry.DefaultValue = defaultValue;
        return entry;
    }

    public MelonPreferences_Entry<bool> HudTabsMigrated =>
        General.Entry("HudTabsMigrated", false, "HUD settings copied to separate tabs.", is_hidden: true);
}

internal static class TrainerPreferenceEntries
{
    public static float ReadSlider(this MelonPreferences_Category category, string key, HudFloatSetting setting,
        int decimalPlaces, string description, MelonLogger.Instance logger,
        string? legacyKey = null, float legacyUnitFactor = 1f, float? initialValue = null)
    {
        var entry = category.GetEntry<float>(key);
        if (entry is null)
        {
            float initial = initialValue is { } value && setting.Accepts(value) ? value : setting.Default;
            if (legacyKey is not null)
            {
                var legacy = category.CreateEntry(legacyKey, setting.Default / legacyUnitFactor,
                    is_hidden: true, dont_save_default: true);
                float converted = legacy.Value * legacyUnitFactor;
                if (setting.Accepts(converted))
                    initial = converted;
            }
            entry = category.CreateEntry(key, initial, description: description,
                validator: TrainerSettingsMenu.CreateSlider(setting, decimalPlaces, logger));
            entry.DefaultValue = setting.Default;
        }
        if (setting.Accepts(entry.Value))
            return entry.Value;

        logger.Warning(FormattableString.Invariant(
            $"[{category.Identifier}] {key} was {entry.Value:G}, outside {setting.Minimum:G} to {setting.Maximum:G}. Using {setting.Default:G}."));
        return setting.Default;
    }

    // Uses UIFramework's default +/- float control (no slider validator). The range is enforced on read.
    public static float ReadStepper(this MelonPreferences_Category category, string key, HudFloatSetting setting,
        string description, MelonLogger.Instance logger)
    {
        var entry = category.GetEntry<float>(key);
        if (entry is null)
        {
            entry = category.CreateEntry(key, setting.Default, description: description);
            entry.DefaultValue = setting.Default;
        }
        if (setting.Accepts(entry.Value))
            return entry.Value;

        logger.Warning(FormattableString.Invariant(
            $"[{category.Identifier}] {key} was {entry.Value:G}, outside {setting.Minimum:G} to {setting.Maximum:G}. Using {setting.Default:G}."));
        return setting.Default;
    }

    // A placement offset in metres. Any finite saved value is used as it is, even one that moves the element out of view, and
    // nothing is written back. Only a non-finite value falls back to the default, without changing the saved value.
    public static float ReadOffset(this MelonPreferences_Category category, string key, float defaultValue, string description)
    {
        var entry = category.GetEntry<float>(key);
        if (entry is null)
        {
            entry = category.CreateEntry(key, defaultValue, description: description);
            entry.DefaultValue = defaultValue;
        }
        return float.IsFinite(entry.Value) ? entry.Value : defaultValue;
    }

    // The menu edits the original entry. Both startup and Save read that same object.
    public static MelonPreferences_Entry<T> Entry<T>(this MelonPreferences_Category category,
        string key, T defaultValue, string description, bool is_hidden = false, string? oldIdentifier = null) =>
        category.GetEntry<T>(key) ?? category.CreateEntry(key, defaultValue, description: description,
            is_hidden: is_hidden, oldIdentifier: oldIdentifier);
}
