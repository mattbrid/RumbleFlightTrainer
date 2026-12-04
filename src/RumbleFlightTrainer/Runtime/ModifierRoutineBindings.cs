using System.Reflection;
using Il2CppRUMBLE.MoveSystem;
using Il2CppRUMBLE.Utilities;
using UnityEngine;

namespace RumbleFlightTrainer;

internal sealed class ModifierRoutineBindings
{
    private readonly CombatRoutine routine;
    private readonly PropertyInfo processor, configuration, display, structure, body, reach, reachOffset, head, velocityPid;
    private readonly PropertyInfo? hand, leftHand, rightHand, target, angularPid;

    private ModifierRoutineBindings(CombatRoutine routine, bool flick)
    {
        this.routine = routine;
        var type = routine.Type;
        processor = Require<IProcessor>(type, "processor");
        configuration = Require<StackConfiguration>(type, "config");
        display = type.GetProperty("__8__1") ?? throw new MissingMemberException(type.FullName, "__8__1");
        var closure = display.PropertyType;
        structure = Require<Structure>(closure, "structure");
        body = Require<Rigidbody>(closure, "rb");
        reach = Require<float>(closure, "n");
        reachOffset = Require<float>(closure, "n2");
        head = Require<Transform>(type, flick ? "_head_5__2" : "_headTransform_5__3");
        velocityPid = Require<PIDControllerVelocity>(type, flick ? "_velocityPIDController_5__3" : "_velocityPIDController_5__2");
        if (flick)
        {
            leftHand = Require<Transform>(closure, "leftHand");
            rightHand = Require<Transform>(closure, "rightHand");
            target = Require<Quaternion>(type, "_targetFlickRotation_5__6");
            var candidate = type.GetProperty("_angularVelocityPIDController_5__4");
            if (candidate?.PropertyType == typeof(PIDControllerAngularVelocity))
                angularPid = candidate;
        }
        else
            hand = Require<Transform>(type, "_handTransform_5__4");
    }

    public static ModifierRoutineBindings? Find(Type modifier, out string description)
    {
        try
        {
            var routine = CombatRoutine.Find(modifier, out description);
            return routine is null ? null : new ModifierRoutineBindings(routine, modifier == typeof(FlickModifier));
        }
        catch (Exception error)
        {
            description = error.Message;
            return null;
        }
    }

    public Type Type => routine.Type;
    public T Modifier<T>(object instance) where T : class => (T)routine.Owner(instance)!;
    public IProcessor? Processor(object instance) => (IProcessor?)processor.GetValue(instance);
    public StackConfiguration? Configuration(object instance) => (StackConfiguration?)configuration.GetValue(instance);
    public object? Display(object instance) => display.GetValue(instance);
    public Structure? Structure(object? closure) => closure is null ? null : (Structure?)structure.GetValue(closure);
    public Rigidbody? Body(object? closure) => closure is null ? null : (Rigidbody?)body.GetValue(closure);
    public float Reach(object? closure) => closure is null ? 0f : (float)reach.GetValue(closure)!;
    public float ReachOffset(object? closure) => closure is null ? 0f : (float)reachOffset.GetValue(closure)!;
    public Transform? Head(object instance) => (Transform?)head.GetValue(instance);
    public Transform? Hand(object instance) => (Transform?)hand?.GetValue(instance);
    public Transform? LeftHand(object? closure) => closure is null ? null : (Transform?)leftHand?.GetValue(closure);
    public Transform? RightHand(object? closure) => closure is null ? null : (Transform?)rightHand?.GetValue(closure);
    public Quaternion Target(object instance) => (Quaternion)target!.GetValue(instance)!;
    public PIDControllerVelocity? VelocityPid(object instance) => (PIDControllerVelocity?)velocityPid.GetValue(instance);
    public PIDControllerAngularVelocity? AngularPid(object instance) => (PIDControllerAngularVelocity?)angularPid?.GetValue(instance);

    private static PropertyInfo Require<T>(Type type, string name)
    {
        var property = type.GetProperty(name);
        return property?.PropertyType == typeof(T) ? property
            : throw new MissingMemberException(type.FullName, $"{name} ({typeof(T).Name})");
    }
}
