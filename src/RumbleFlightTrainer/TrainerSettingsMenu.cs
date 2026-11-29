using MelonLoader;
using MelonLoader.Preferences;
using System.Collections;

namespace RumbleFlightTrainer;

internal static class TrainerSettingsMenu
{
    public static (ValueValidator Validator, Action<IEnumerable<(string Label, string Value)>> SetItems)?
        CreateDropdown(IEnumerable<(string Label, string Value)> items, MelonLogger.Instance logger)
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "UIFramework");
        if (assembly is null)
            return null;
        try
        {
            var descriptorType = assembly.GetType("UIFramework.UiExtensions.DynamicDropdownDescriptor", throwOnError: true)!;
            var itemType = assembly.GetType("UIFramework.UiExtensions.DropdownItem", throwOnError: true)!;
            var listType = typeof(List<>).MakeGenericType(itemType);
            var setItems = descriptorType.GetMethod("SetDropdownItems", new[] { listType })!;
            var validator = (ValueValidator)Activator.CreateInstance(descriptorType)!;
            Update(items);
            return (validator, Update);

            void Update(IEnumerable<(string Label, string Value)> options)
            {
                var list = (IList)Activator.CreateInstance(listType)!;
                foreach (var (label, value) in options)
                    list.Add(Activator.CreateInstance(itemType, label, value));
                setItems.Invoke(validator, new object[] { list });
            }
        }
        catch (Exception error)
        {
            logger.Warning($"Could not configure a UIFramework dropdown: {error.GetBaseException().Message}");
            return null;
        }
    }

    // UIFramework reads the entry's validator when it builds the category. Attach it at creation.
    public static ValueValidator? CreateSlider(HudFloatSetting range, int decimalPlaces, MelonLogger.Instance logger)
    {
        var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "UIFramework");
        if (assembly is null)
            return null;
        try
        {
            var type = assembly.GetType("UIFramework.UiExtensions.SliderDescriptor", throwOnError: true)!;
            var slider = (ValueValidator)Activator.CreateInstance(type)!;
            type.GetProperty("Min")!.SetValue(slider, range.Minimum);
            type.GetProperty("Max")!.SetValue(slider, range.Maximum);
            type.GetProperty("DecimalPlaces")!.SetValue(slider, decimalPlaces);
            return slider;
        }
        catch (Exception error)
        {
            logger.Warning($"Could not configure a UIFramework slider: {error.GetBaseException().Message}");
            return null;
        }
    }

    // Keep the optional UI assembly out of the trainer's load-time references.
    public static Action? Register(TrainerMod trainer, MelonPreferences_Category[] categories, Action onSaved)
    {
        var framework = MelonBase.RegisteredMelons.FirstOrDefault(mod => mod.Info.Name == "UIFramework");
        if (framework is null)
            return null;

        try
        {
            var ui = framework.MelonAssembly.Assembly.GetType("UIFramework.UI", throwOnError: true)!;
            var register = ui.GetMethod("RegisterMelon", new[] { typeof(MelonBase), typeof(MelonPreferences_Category[]) })
                ?? throw new MissingMethodException(ui.FullName, "RegisterMelon");
            var saved = register.ReturnType.GetEvent("OnModSaved")
                ?? throw new MissingMemberException(register.ReturnType.FullName, "OnModSaved");
            var model = register.Invoke(null, new object[] { trainer, categories });
            saved.AddEventHandler(model, onSaved);
            trainer.LoggerInstance.Msg($"Registered {categories.Length} settings tabs with UIFramework.");
            return () => saved.RemoveEventHandler(model, onSaved);
        }
        catch (Exception error)
        {
            trainer.LoggerInstance.Warning($"Could not register the UIFramework menu: {error.GetBaseException().Message}");
            return null;
        }
    }
}
