using MelonLoader;

namespace RumbleFlightTrainer;

internal sealed class TrainerPreferences
{
    public readonly MelonPreferences_Category General = MelonPreferences.CreateCategory("RumbleFlightTrainer", "General");
    public readonly MelonPreferences_Category PhysicsHud = MelonPreferences.CreateCategory("RumbleFlightTrainer_PhysicsHud", "Physics");
    public readonly MelonPreferences_Category IronBootsHud = MelonPreferences.CreateCategory("RumbleFlightTrainer_IronBootsHud", "Iron Boots");
    public readonly Dictionary<HudInstrumentDefinition, MelonPreferences_Category> Instruments =
        HudInstrumentCatalog.Definitions.ToDictionary(instrument => instrument,
            instrument => MelonPreferences.CreateCategory(instrument.PreferenceSection, instrument.DisplayName));

    public MelonPreferences_Category[] MenuCategories() =>
        new[] { General, PhysicsHud, IronBootsHud }
            .Concat(HudInstrumentCatalog.Definitions.Select(instrument => Instruments[instrument])).ToArray();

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

    // The menu edits the original entry. Both startup and Save read that same object.
    public static MelonPreferences_Entry<T> Entry<T>(this MelonPreferences_Category category,
        string key, T defaultValue, string description, bool is_hidden = false, string? oldIdentifier = null) =>
        category.GetEntry<T>(key) ?? category.CreateEntry(key, defaultValue, description: description,
            is_hidden: is_hidden, oldIdentifier: oldIdentifier);
}
