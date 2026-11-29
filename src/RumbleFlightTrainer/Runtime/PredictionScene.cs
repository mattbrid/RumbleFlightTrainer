using Il2CppRUMBLE.MoveSystem;
using MelonLoader;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RumbleFlightTrainer;

// A rigid body's physics state: the body's origin pose, its centre of mass, and its velocities.
internal readonly record struct PredictionState(Vector3 Position, Quaternion Rotation, Vector3 Com, Vector3 Velocity, Vector3 Spin);

// A proxy of one structure type inside the private physics scene.
internal sealed class ProxyBody
{
    public GameObject Object = null!;
    public Rigidbody Body = null!;
    public string Type = "";
    private static readonly Vector3 Parked = new(0f, -5000f, 0f);

    public void Reset(PredictionState state)
    {
        Body.isKinematic = false;
        Body.position = state.Position;
        Body.rotation = state.Rotation;
        Body.linearVelocity = state.Velocity;
        Body.angularVelocity = state.Spin;
        Body.WakeUp();
    }

    // Far below the map, at rest, where nothing touches it between runs.
    public void Park()
    {
        Body.isKinematic = true;
        Body.position = Parked;
    }
}

// A second physics scene (LocalPhysicsMode.Physics3D) holding copies of the map's static colliders and one proxy per
// structure type. The engine does not step it by itself: Step calls PhysicsScene.Simulate. It never touches the game's scene.
internal sealed class PredictionScene : IDisposable
{
    private const float CellMeters = 6f;
    private readonly MelonLogger.Instance logger;
    private Scene scene;
    private PhysicsScene physics;
    private readonly Dictionary<int, GameObject> statics = new();
    private readonly HashSet<int> rejected = new();
    private readonly HashSet<(int, int, int)> cells = new();
    private readonly Dictionary<string, ProxyBody> proxies = new();

    public PredictionScene(MelonLogger.Instance logger) => this.logger = logger;

    public bool Valid => scene.IsValid() && physics.IsValid();
    public int StaticCount => statics.Count;

    public bool Create()
    {
        if (Valid)
            return true;
        try
        {
            scene = SceneManager.CreateScene("RumbleFlightTrainer prediction", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            physics = scene.GetPhysicsScene();
            return Valid;
        }
        catch (Exception error)
        {
            logger.Warning($"Prediction scene could not be created: {error.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            if (scene.IsValid())
                SceneManager.UnloadSceneAsync(scene);
        }
        catch
        {
        }
        statics.Clear();
        rejected.Clear();
        cells.Clear();
        proxies.Clear();
        scene = default;
        physics = default;
    }

    public void Step(float seconds) => physics.Simulate(seconds);

    // Clones the map around a point once per cell. Returns how many new cells were built (at most `budget`).
    public int EnsureAround(Vector3 point, int budget)
    {
        var key = ((int)Mathf.Floor(point.x / CellMeters), (int)Mathf.Floor(point.y / CellMeters), (int)Mathf.Floor(point.z / CellMeters));
        if (budget <= 0 || !cells.Add(key))
            return 0;
        var centre = new Vector3((key.Item1 + 0.5f) * CellMeters, (key.Item2 + 0.5f) * CellMeters, (key.Item3 + 0.5f) * CellMeters);
        foreach (var collider in Physics.OverlapSphere(centre, CellMeters * 0.9f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!IsMapCollider(collider))
                continue;
            int id = collider.GetInstanceID();
            if (statics.ContainsKey(id) || rejected.Contains(id))
                continue;
            if (!CloneStatic(collider))
                rejected.Add(id);
        }
        return 1;
    }

    // A map surface: static, not a trigger, not a player hitbox, not part of a structure.
    private static bool IsMapCollider(Collider collider)
    {
        if (collider == null || collider.isTrigger || collider.attachedRigidbody != null)
            return false;
        if (collider.gameObject.layer == 22 || collider.name.StartsWith("Hitbox", StringComparison.Ordinal))
            return false;
        return collider.GetComponentInParent<Structure>() == null;
    }

    private bool CloneStatic(Collider source)
    {
        try
        {
            var go = new GameObject("p:" + source.name);
            SceneManager.MoveGameObjectToScene(go, scene);
            var t = source.transform;
            go.transform.SetPositionAndRotation(t.position, t.rotation);
            go.transform.localScale = t.lossyScale;
            go.layer = source.gameObject.layer;
            if (CopyCollider(source, go) == null)
            {
                UnityEngine.Object.Destroy(go);
                return false;
            }
            statics[source.GetInstanceID()] = go;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Collider? CopyCollider(Collider source, GameObject host)
    {
        Collider copy;
        var box = source.TryCast<BoxCollider>();
        var sphere = source.TryCast<SphereCollider>();
        var capsule = source.TryCast<CapsuleCollider>();
        var mesh = source.TryCast<MeshCollider>();
        if (box != null)
        {
            var c = host.AddComponent<BoxCollider>();
            c.center = box.center;
            c.size = box.size;
            copy = c;
        }
        else if (sphere != null)
        {
            var c = host.AddComponent<SphereCollider>();
            c.center = sphere.center;
            c.radius = sphere.radius;
            copy = c;
        }
        else if (capsule != null)
        {
            var c = host.AddComponent<CapsuleCollider>();
            c.center = capsule.center;
            c.radius = capsule.radius;
            c.height = capsule.height;
            c.direction = capsule.direction;
            copy = c;
        }
        else if (mesh != null && mesh.sharedMesh != null)
        {
            var c = host.AddComponent<MeshCollider>();
            c.convex = mesh.convex;
            c.sharedMesh = mesh.sharedMesh;
            copy = c;
        }
        else
            return null;
        copy.isTrigger = false;
        copy.sharedMaterial = source.sharedMaterial;
        copy.contactOffset = source.contactOffset;
        return copy;
    }

    // One proxy per structure type, built from the first structure of that type. Its mass properties, colliders and materials are
    // the live structure's. Parked until a run needs it.
    public ProxyBody? ProxyFor(Structure source)
    {
        string type = source.resourceName ?? source.gameObject.name;
        if (proxies.TryGetValue(type, out var known) && known.Object != null)
            return known;
        try
        {
            var live = source.Rigidbody;
            if (live == null)
                return null;
            var root = new GameObject("proxy:" + type);
            SceneManager.MoveGameObjectToScene(root, scene);
            root.transform.SetPositionAndRotation(live.transform.position, live.transform.rotation);
            root.transform.localScale = live.transform.lossyScale;
            root.layer = live.gameObject.layer;
            var rootScale = live.transform.lossyScale;
            int copied = 0;
            foreach (var collider in live.GetComponentsInChildren<Collider>())
            {
                if (collider == null || collider.isTrigger || collider.attachedRigidbody != live)
                    continue;
                GameObject host;
                if (collider.transform == live.transform)
                    host = root;
                else
                {
                    host = new GameObject("c:" + collider.name);
                    host.transform.SetParent(root.transform, false);
                    host.transform.SetPositionAndRotation(collider.transform.position, collider.transform.rotation);
                    var lossy = collider.transform.lossyScale;
                    host.transform.localScale = new Vector3(Safe(lossy.x, rootScale.x), Safe(lossy.y, rootScale.y), Safe(lossy.z, rootScale.z));
                    host.layer = collider.gameObject.layer;
                }
                if (CopyCollider(collider, host) != null)
                    copied++;
            }
            if (copied == 0)
            {
                UnityEngine.Object.Destroy(root);
                return null;
            }

            var rb = root.AddComponent<Rigidbody>();
            rb.mass = live.mass;
            rb.useGravity = live.useGravity;
            rb.linearDamping = live.linearDamping;
            rb.angularDamping = live.angularDamping;
            rb.maxAngularVelocity = live.maxAngularVelocity;
            rb.maxLinearVelocity = live.maxLinearVelocity;
            rb.maxDepenetrationVelocity = live.maxDepenetrationVelocity;
            rb.sleepThreshold = live.sleepThreshold;
            rb.solverIterations = live.solverIterations;
            rb.solverVelocityIterations = live.solverVelocityIterations;
            rb.collisionDetectionMode = live.collisionDetectionMode;
            rb.constraints = live.constraints;
            rb.isKinematic = false;
            rb.centerOfMass = live.centerOfMass;
            rb.inertiaTensor = live.inertiaTensor;
            rb.inertiaTensorRotation = live.inertiaTensorRotation;
            var proxy = new ProxyBody { Object = root, Body = rb, Type = type };
            proxy.Park();
            proxies[type] = proxy;
            return proxy;
        }
        catch (Exception error)
        {
            logger.Warning($"Prediction proxy for {type} could not be built: {error.Message}");
            return null;
        }
    }

    private static float Safe(float world, float parent) => Mathf.Abs(parent) < 1e-5f ? world : world / parent;
}
