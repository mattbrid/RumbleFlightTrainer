using System.Reflection;
using System.Text.RegularExpressions;
using Il2CppRUMBLE.MoveSystem;
using Il2CppRUMBLE.Utilities;
using UnityEngine;

namespace RumbleFlightTrainer;

/// <summary>
/// The fields of the Hold and Flick modifier coroutines the trainer reads. The coroutine's own locals are named by the
/// compiler as <c>_head_5__2</c>, where the trailing number is the local's slot and changes whenever the game adds or
/// reorders a local, so they are matched by name and type with any number. The core fields (processor, configuration,
/// closure, structure, body and reach) are required; every other field is optional, and a missing one only turns off the
/// readings that need it, which <see cref="Missing"/> lists.
/// </summary>
internal sealed class ModifierRoutineBindings
{
    private readonly CombatRoutine routine;
    private readonly PropertyInfo processor, configuration, display, structure, body, reach, reachOffset;
    private readonly PropertyInfo? head, velocityPid, hand, leftHand, rightHand, target, angularPid, rootYaw, chest;
    private readonly List<string> missing = new();

    private ModifierRoutineBindings(CombatRoutine routine, Type modifier, bool flick)
    {
        this.routine = routine;
        var type = routine.Type;
        processor = Require<IProcessor>(type, "processor");
        configuration = Require<StackConfiguration>(type, "config");
        display = Closure(type, modifier) ?? throw new MissingMemberException(type.FullName, "__8__N (closure)");
        var closure = display.PropertyType;
        structure = Require<Structure>(closure, "structure");
        body = Require<Rigidbody>(closure, "rb");
        reach = Require<float>(closure, "n");
        reachOffset = Require<float>(closure, "n2");
        head = Local<Transform>(type, flick ? "head" : "headTransform");
        velocityPid = Local<PIDControllerVelocity>(type, "velocityPIDController");
        if (flick)
        {
            leftHand = Optional<Transform>(closure, "leftHand");
            rightHand = Optional<Transform>(closure, "rightHand");
            target = Local<Quaternion>(type, "targetFlickRotation");
            angularPid = Local<PIDControllerAngularVelocity>(type, "angularVelocityPIDController");
            // The chest yaw the target update uses, cached by the coroutine, and the chest transform it comes from.
            rootYaw = Local<float>(type, "currentRootY");
            chest = Optional<Transform>(closure, "chest");
        }
        else
            hand = Local<Transform>(type, "handTransform");
    }

    public static ModifierRoutineBindings? Find(Type modifier, out string description)
    {
        try
        {
            var routine = CombatRoutine.Find(modifier, out description);
            if (routine is null)
                return null;
            var bindings = new ModifierRoutineBindings(routine, modifier, modifier == typeof(FlickModifier));
            if (bindings.missing.Count > 0)
                description += $" (missing {string.Join(", ", bindings.missing)})";
            return bindings;
        }
        catch (Exception error)
        {
            description = error.Message;
            return null;
        }
    }

    public Type Type => routine.Type;
    /// <summary>The optional fields these bindings could not find; empty when everything was found.</summary>
    public IReadOnlyList<string> Missing => missing;
    public bool HasTarget => target is not null;

    public T Modifier<T>(object instance) where T : class => (T)routine.Owner(instance)!;
    public IProcessor? Processor(object instance) => (IProcessor?)processor.GetValue(instance);
    public StackConfiguration? Configuration(object instance) => (StackConfiguration?)configuration.GetValue(instance);
    public object? Display(object instance) => display.GetValue(instance);
    public Structure? Structure(object? closure) => closure is null ? null : (Structure?)structure.GetValue(closure);
    public Rigidbody? Body(object? closure) => closure is null ? null : (Rigidbody?)body.GetValue(closure);
    public float Reach(object? closure) => closure is null ? 0f : (float)reach.GetValue(closure)!;
    public float ReachOffset(object? closure) => closure is null ? 0f : (float)reachOffset.GetValue(closure)!;
    public Transform? Head(object instance) => (Transform?)head?.GetValue(instance);
    public Transform? Hand(object instance) => (Transform?)hand?.GetValue(instance);
    public Transform? LeftHand(object? closure) => closure is null ? null : (Transform?)leftHand?.GetValue(closure);
    public Transform? RightHand(object? closure) => closure is null ? null : (Transform?)rightHand?.GetValue(closure);
    /// <summary>The flick's target rotation. Throws when it could not be bound; check <see cref="HasTarget"/> first.</summary>
    public Quaternion Target(object instance) => target is not null ? (Quaternion)target.GetValue(instance)!
        : throw new InvalidOperationException("the flick target rotation is not available in this game version");
    public PIDControllerVelocity? VelocityPid(object instance) => (PIDControllerVelocity?)velocityPid?.GetValue(instance);
    public PIDControllerAngularVelocity? AngularPid(object instance) => (PIDControllerAngularVelocity?)angularPid?.GetValue(instance);
    public float? RootYaw(object instance) => rootYaw?.GetValue(instance) is float yaw && float.IsFinite(yaw) ? yaw : null;
    public Transform? Chest(object? closure) => closure is null ? null : (Transform?)chest?.GetValue(closure);

    private static PropertyInfo Require<T>(Type type, string name)
    {
        var property = type.GetProperty(name);
        return property?.PropertyType == typeof(T) ? property
            : throw new MissingMemberException(type.FullName, $"{name} ({typeof(T).Name})");
    }

    private PropertyInfo? Optional<T>(Type type, string name)
    {
        var property = type.GetProperty(name);
        if (property?.PropertyType == typeof(T))
            return property;
        missing.Add(name);
        return null;
    }

    /// <summary>A hoisted local <c>_name_5__N</c> of type <typeparamref name="T"/>, whatever its slot number.</summary>
    private PropertyInfo? Local<T>(Type type, string name)
    {
        var pattern = new Regex($"^_{Regex.Escape(name)}_5__[0-9]+$");
        var matches = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(T) && (pattern.IsMatch(property.Name) || property.Name == name))
            .ToArray();
        if (matches.Length == 1)
            return matches[0];
        missing.Add(name);
        return null;
    }

    /// <summary>The coroutine's reference to its closure class (<c>__8__1</c>), found by its type rather than its number.</summary>
    private static PropertyInfo? Closure(Type type, Type modifier)
    {
        var candidates = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType.DeclaringType == modifier
                && property.PropertyType.GetProperty("structure")?.PropertyType == typeof(Structure)
                && property.PropertyType.GetProperty("rb")?.PropertyType == typeof(Rigidbody))
            .ToArray();
        if (candidates.Length == 1)
            return candidates[0];
        var numbered = new Regex("^__8__[0-9]+$");
        return candidates.FirstOrDefault(property => numbered.IsMatch(property.Name));
    }
}
