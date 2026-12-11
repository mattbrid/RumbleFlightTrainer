using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppRUMBLE.MoveSystem;

namespace RumbleFlightTrainer;

/// <summary>
/// Finds the compiler-generated coroutine classes inside CombatManager's closure classes by lookup at run time.
/// Binding generators name these nested types differently: the original 0.6 bindings keep the C# names such as
/// <c>__ProcessPlayerHitEvent_g__MasterClient_0_d</c>, while the patched Il2CppInterop output used by the
/// MelonLoader 0.7.3 patch kit calls them <c>ObjectCompilerGenerated...Disposable0</c>, <c>...1</c> and so on, numbered
/// in the order the original names sort. A compile-time reference to either spelling fails to load under the other.
/// Game updates also renumber the closure classes themselves (<c>__c__DisplayClass92_0</c>), because the C# compiler
/// numbers them by method order: adding one method to CombatManager shifts every later number.
/// </summary>
internal sealed class CombatRoutine
{
    private const BindingFlags AnyNested = BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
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
        var candidates = modifier.GetNestedTypes(AnyNested).Where(type =>
            type.GetMethod("MoveNext", AnyInstance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null)
                ?.ReturnType == typeof(bool) &&
            type.GetProperty("__4__this", AnyInstance)?.PropertyType == modifier &&
            type.GetProperty("processor", AnyInstance)?.PropertyType == typeof(IProcessor) &&
            type.GetProperty("config", AnyInstance)?.PropertyType == typeof(StackConfiguration)).ToArray();
        if (candidates.Length == 1)
            return Wrap(candidates[0], candidates[0].FullName ?? modifier.Name, out description);

        description = $"found {candidates.Length} matching {modifier.Name} coroutines";
        return null;
    }

    /// <summary>
    /// The C# name the game was compiled with, e.g. <c>&lt;&lt;ProcessPlayerHitEvent&gt;g__MasterClient|0&gt;d</c>, which
    /// does not depend on the binding generator. The patch kit's generator records it in an ObfuscatedName attribute
    /// when it renames a type; otherwise the IL2CPP runtime still knows it. Null when neither source is available.
    /// </summary>
    public static string? OriginalName(Type type)
    {
        try
        {
            foreach (var attribute in type.GetCustomAttributesData())
            {
                if (attribute.AttributeType.Name is "ObfuscatedNameAttribute" or "OriginalNameAttribute"
                    && attribute.ConstructorArguments.Count > 0
                    && attribute.ConstructorArguments[attribute.ConstructorArguments.Count - 1].Value is string full)
                {
                    int nested = full.LastIndexOf('+');
                    return nested >= 0 ? full[(nested + 1)..] : full;
                }
            }
        }
        catch
        {
            // Fall through to the runtime's own name.
        }
        return NativeName(type);
    }

    // Read through reflection so a different Il2CppInterop build only costs this fallback, never the mod's load.
    private static Func<Type, IntPtr>? classPointer;
    private static Func<IntPtr, IntPtr>? className;
    private static bool nativeLookupResolved;

    private static string? NativeName(Type type)
    {
        try
        {
            if (!nativeLookupResolved)
            {
                nativeLookupResolved = true;
                var runtime = typeof(Il2CppObjectBase).Assembly;
                var store = runtime.GetType("Il2CppInterop.Runtime.Il2CppClassPointerStore")
                    ?.GetMethod("GetNativeClassPointer", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Type) }, null);
                var name = runtime.GetType("Il2CppInterop.Runtime.IL2CPP")
                    ?.GetMethod("il2cpp_class_get_name", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(IntPtr) }, null);
                if (store?.ReturnType == typeof(IntPtr) && name?.ReturnType == typeof(IntPtr))
                {
                    classPointer = store.CreateDelegate<Func<Type, IntPtr>>();
                    className = name.CreateDelegate<Func<IntPtr, IntPtr>>();
                }
            }
            if (classPointer is null || className is null)
                return null;
            var pointer = classPointer(type);
            if (pointer == IntPtr.Zero)
                return null;
            var text = className(pointer);
            return text == IntPtr.Zero ? null : System.Runtime.InteropServices.Marshal.PtrToStringUTF8(text);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Finds a CombatManager coroutine by the name the game compiled it with: local function
    /// <paramref name="localFunction"/> of method <paramref name="method"/>. Matches the kit's original-name attribute,
    /// the runtime's own class name, or the 0.6 generator's spelled-out name, so neither closure renumbering nor sibling
    /// routines nor the binding generator change which type it picks.
    /// </summary>
    public static CombatRoutine? FindByOriginalName(string method, string localFunction, string eventProperty, out string description)
    {
        var original = new Regex($"^<<{Regex.Escape(method)}>g__{Regex.Escape(localFunction)}\\|[0-9_]+>d$");
        var spelled = new Regex($"^_?_{Regex.Escape(method)}_g__{Regex.Escape(localFunction)}_[0-9_]+_d$");
        var matches = new List<(Type Type, string Name)>();
        bool anyNamed = false;
        foreach (var closure in typeof(CombatManager).GetNestedTypes(AnyNested))
        {
            foreach (var nested in closure.GetNestedTypes(AnyNested))
            {
                if (spelled.IsMatch(nested.Name))
                {
                    anyNamed = true;
                    matches.Add((nested, nested.Name));
                    continue;
                }
                var name = OriginalName(nested);
                if (name is null)
                    continue;
                anyNamed = true;
                if (original.IsMatch(name))
                    matches.Add((nested, name));
            }
        }

        if (matches.Count != 1)
        {
            description = !anyNamed
                ? "original names are not available from these bindings"
                : $"found {matches.Count} CombatManager routines named {method}.{localFunction}, expected 1";
            return null;
        }

        var (type, found) = matches[0];
        var routine = Wrap(type, $"{type.DeclaringType!.Name}.{type.Name} ({found})", out description);
        return routine is not null && routine.AttachEventReader(eventProperty, ref description) ? routine : null;
    }

    /// <summary>
    /// Finds a CombatManager coroutine by the event its closure class holds, not by the closure class's number. Inside
    /// that closure the routine is still picked by position, so this is the fallback and cross-check for
    /// <see cref="FindByOriginalName"/>. The closure is the one CombatManager nested type that has
    /// <paramref name="eventProperty"/> and no MoveNext and passes <paramref name="closureShape"/>.
    /// </summary>
    public static CombatRoutine? FindByEvent(string eventProperty, Func<Type, bool> closureShape, string originalName,
        int generatedIndex, int generatedCount, out string description)
    {
        var closures = typeof(CombatManager).GetNestedTypes(AnyNested)
            .Where(type => type.GetProperty(eventProperty, BindingFlags.Public | BindingFlags.Instance) is not null && closureShape(type)
                // The outer coroutine (_ProcessPlayerHitEvent_d__92) also holds the event as its parameter. Only the closure
                // class, which has no MoveNext of its own, holds the routines.
                && type.GetMethod("MoveNext", AnyInstance) is null)
            .ToArray();
        if (closures.Length != 1)
        {
            description = $"found {closures.Length} CombatManager closure classes holding {eventProperty}, expected 1";
            return null;
        }

        var routine = Find(closures[0].Name, originalName, generatedIndex, generatedCount, out description);
        return routine is not null && routine.AttachEventReader(eventProperty, ref description) ? routine : null;
    }

    private bool AttachEventReader(string eventProperty, ref string description)
    {
        var closure = Type.DeclaringType!;
        var property = closure.GetProperty(eventProperty, BindingFlags.Public | BindingFlags.Instance);
        if (property is null)
        {
            description = $"{description}: its closure {closure.Name} has no {eventProperty}";
            return false;
        }
        if (!typeof(Il2CppObjectBase).IsAssignableFrom(property.PropertyType))
        {
            description = $"{closure.Name}.{eventProperty} is a {property.PropertyType.Name}, not an IL2CPP object";
            return false;
        }

        var instance = Expression.Parameter(typeof(object));
        var closureValue = Expression.Convert(Expression.Property(Expression.Convert(instance, Type), "__4__this"), closure);
        readEvent = Expression.Lambda<Func<object, Il2CppObjectBase?>>(
            Expression.Convert(Expression.Property(closureValue, property), typeof(Il2CppObjectBase)), instance).Compile();
        return true;
    }

    private Func<object, Il2CppObjectBase?>? readEvent;

    /// <summary>The event held by the closure of a running routine found with <see cref="FindByOriginalName"/> or <see cref="FindByEvent"/>.</summary>
    public Il2CppObjectBase? ReadEvent(object routine) => readEvent?.Invoke(routine);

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
        var moveNext = type.GetMethod("MoveNext", AnyInstance | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
        var ownerProperty = type.GetProperty("__4__this", AnyInstance);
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
