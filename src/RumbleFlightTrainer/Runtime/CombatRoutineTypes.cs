using System.Linq.Expressions;
using System.Reflection;
using Il2CppRUMBLE.MoveSystem;

namespace RumbleFlightTrainer;

/// <summary>
/// Finds the compiler-generated coroutine classes inside CombatManager's closure classes by lookup at run time.
/// Binding generators name these nested types differently: the original 0.6 bindings keep the C# names such as
/// <c>__ProcessPlayerHitEvent_g__MasterClient_0_d</c>, while the patched Il2CppInterop output used by the
/// MelonLoader 0.7.3 patch kit calls them <c>ObjectCompilerGenerated...Disposable0</c>, <c>...1</c> and so on, numbered
/// in the order the original names sort. A compile-time reference to either spelling fails to load under the other.
/// </summary>
internal sealed class CombatRoutine
{
    private const BindingFlags AnyNested = BindingFlags.Public | BindingFlags.NonPublic;
    private const string GeneratedPrefix = "ObjectCompilerGenerated";

    private readonly Func<object, object?> owner;

    private CombatRoutine(Type type, Func<object, object?> owner)
    {
        Type = type;
        this.owner = owner;
    }

    public Type Type { get; }

    public object? Owner(object routine) => owner(routine);

    public static CombatRoutine? Find(Type modifier, out string description)
    {
        const BindingFlags instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var candidates = modifier.GetNestedTypes(AnyNested).Where(type =>
            type.GetMethod("MoveNext", instance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null)
                ?.ReturnType == typeof(bool) &&
            type.GetProperty("__4__this", instance)?.PropertyType == modifier &&
            type.GetProperty("processor", instance)?.PropertyType == typeof(IProcessor) &&
            type.GetProperty("config", instance)?.PropertyType == typeof(StackConfiguration)).ToArray();
        if (candidates.Length == 1)
            return Wrap(candidates[0], candidates[0].FullName ?? modifier.Name, out description);

        description = $"found {candidates.Length} matching {modifier.Name} coroutines";
        return null;
    }

    /// <summary>
    /// Returns the nested type, or null when neither the original name nor the numbered replacement can be trusted.
    /// <paramref name="generatedCount"/> is how many sibling coroutine classes the closure class holds; a different
    /// count means the numbered fallback cannot be matched to the intended routine.
    /// </summary>
    public static CombatRoutine? Find(string closureClass, string originalName, int generatedIndex, int generatedCount,
        out string description)
    {
        var closure = typeof(CombatManager).GetNestedType(closureClass, AnyNested);
        if (closure is null)
        {
            description = $"{closureClass} is missing";
            return null;
        }

        var nested = closure.GetNestedTypes(AnyNested);
        var type = nested.FirstOrDefault(t => t.Name == originalName);
        if (type is not null)
            return Wrap(type, $"{closureClass}.{originalName}", out description);

        var generated = nested.Where(t => t.Name.StartsWith(GeneratedPrefix, StringComparison.Ordinal))
            .OrderBy(NameSuffix).ToArray();
        if (generated.Length != generatedCount || generatedIndex >= generated.Length)
        {
            description = $"{closureClass} has {generated.Length} generated routine types, expected {generatedCount}";
            return null;
        }

        type = generated[generatedIndex];
        return Wrap(type, $"{closureClass}.{type.Name} (stands in for {originalName})", out description);
    }

    private static int NameSuffix(Type type)
    {
        int end = type.Name.Length;
        int start = end;
        while (start > 0 && char.IsDigit(type.Name[start - 1]))
            start--;
        return int.TryParse(type.Name.AsSpan(start, end - start), out int value) ? value : -1;
    }

    private static CombatRoutine? Wrap(Type type, string description, out string result)
    {
        var moveNext = type.GetMethod("MoveNext", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance
            | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
        var ownerProperty = type.GetProperty("__4__this", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (moveNext is null || ownerProperty is null || ownerProperty.PropertyType != type.DeclaringType)
        {
            result = $"{description} lacks MoveNext or an __4__this of its closure class";
            return null;
        }

        var instance = Expression.Parameter(typeof(object));
        var read = Expression.Lambda<Func<object, object?>>(
            Expression.Property(Expression.Convert(instance, type), ownerProperty), instance).Compile();
        result = description;
        return new CombatRoutine(type, read);
    }
}
