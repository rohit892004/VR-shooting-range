using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;

/// <summary>
/// Central Job System + Burst ballistic simulation manager.
/// Runs swept RaycastCommand collision checks in FixedUpdate for up to maxBullets
/// with NativeArray bullet state, pooled BulletVisual instances, and zero per-frame GC allocations.
/// </summary>
public class ProjectileSimulationManager : MonoBehaviour
{
    public const int DefaultMaxBullets = 2048;

    private static readonly ProfilerMarker SimulateFixedUpdateMarker =
        new ProfilerMarker("ProjectileSimulation.FixedUpdate");
    private static readonly ProfilerMarker ScheduleJobsMarker =
        new ProfilerMarker("ProjectileSimulation.ScheduleBatch");
    private static readonly ProfilerMarker ResolveHitsMarker =
        new ProfilerMarker("ProjectileSimulation.ResolveHits");
    private static readonly ProfilerMarker SyncVisualsMarker =
        new ProfilerMarker("ProjectileSimulation.SyncVisuals");
    private static readonly ProfilerMarker ServerShotSyncMarker =
        new ProfilerMarker("ProjectileSimulation.ServerShotSync");

    public struct SimulatedBullet
    {
        public float3 position;
        public float3 previousPosition;
        public float3 tentativeNextPosition;
        public float3 velocity;
        public float damage;
        public float age;
        public float maxLifetime;
        public int collisionLayerMask;
        public int shooterRootInstanceId;
        public int lastHitColliderInstanceId;
        public int visualId;
        public byte penetrationCount;
        public byte ricochetCount;
        public byte hitThisStep;
        public byte isAlive;
        public byte isPredictedOnly;
    }

    public struct ServerShotResult
    {
        public bool hitTarget;
        public Collider hitCollider;
        public Vector3 hitPoint;
        public Vector3 hitNormal;
        public Vector3 hitDirection;
        public float impactDamage;
        public int raycastHitCount;
        public float maxTravelDistance;
    }

    public struct BulletVisualPose
    {
        public float3 position;
        public quaternion rotation;
        public int visualId;
        public byte active;
    }

    public struct BulletImpactTelemetry
    {
        public SurfaceMaterial.SurfaceType surfaceType;
        public SurfaceMaterial.ImpactOutcome outcome;
        public Vector3 impactPoint;
        public Vector3 surfaceNormal;
        public float incomingDamage;
        public float remainingDamage;
        public int colliderInstanceId;
        public int penetrationCount;
        public int ricochetCount;
    }

    private struct ColliderCacheEntry
    {
        public Collider collider;
        public Rigidbody rigidbody;
        public SurfaceMaterial surfaceMaterial;
        public int rootInstanceId;
    }

    [Header("Dependencies & Capacity")]
    [SerializeField] private TargetManager targetManager;
    [Min(64)] [SerializeField] private int maxBullets = DefaultMaxBullets;
    [Min(16)] [SerializeField] private int initialVisualPoolSize = 768;

    [Header("Ballistic Environment")]
    [SerializeField] private Vector3 gravity = new Vector3(0f, -9.81f, 0f);
    [SerializeField] private Vector3 windForce = new Vector3(1.5f, 0f, 0f);
    [Min(0f)] [SerializeField] private float airDrag = 0f;
    [Min(0.5f)] [SerializeField] private float defaultBulletLifetime = 5f;
    [Min(1f)] [SerializeField] private float minBulletSpeed = 5f;
    [Min(0.1f)] [SerializeField] private float minBulletDamage = 0.5f;
    [Min(0f)] [SerializeField] private float impactImpulseScale = 0.02f;

    [Header("Visual Tracer Prefab (Optional)")]
    [SerializeField] private BulletVisual bulletVisualPrefab;
    [SerializeField] private Color tracerColor = new Color(1f, 0.78f, 0.28f, 1f);

    private NativeArray<SimulatedBullet> bullets;
    private NativeArray<RaycastCommand> rayCommands;
    private NativeArray<RaycastHit> rayResults;
    private NativeArray<BulletVisualPose> visualPoses;
    private bool buffersAllocated;
    private int activeBulletCount;

    private ObjectPool<BulletVisual> visualPool;
    private BulletVisual[] visualsById;
    private int nextVisualId;
    private Transform visualPoolRoot;
    private Mesh generatedBulletMesh;
    private Material generatedTracerMaterial;
    private Material generatedTrailMaterial;

    [Header("Debug Telemetry")]
    [SerializeField] private bool logBallisticTelemetry;

    private readonly Dictionary<int, ColliderCacheEntry> colliderCache = new Dictionary<int, ColliderCacheEntry>(256);
    private readonly RaycastHit[] serverRayHitBuffer = new RaycastHit[16];

    public int ActiveBulletCount => activeBulletCount;
    public int MaxBullets => maxBullets;
    public int BulletsSpawnedTotal { get; private set; }
    public int RaycastHitsTotal { get; private set; }
    public int VisualPoolInactiveCount => visualPool != null ? visualPool.CountInactive : 0;
    public int VisualPoolActiveCount => visualPool != null ? visualPool.CountActive : 0;
    public int VisualPoolTotalCreated => visualPool != null ? visualPool.CountAll : 0;
    public Vector3 Gravity => gravity;
    public Vector3 WindForce => windForce;
    public float AirDrag => airDrag;

    public event Action<BulletImpactTelemetry> BulletImpacted;

    public void SetTargetManager(TargetManager manager)
    {
        targetManager = manager;
    }

    private TargetManager ResolveTargetManager()
    {
        if (targetManager == null)
            targetManager = FindObjectOfType<TargetManager>();
        return targetManager;
    }

    private void Awake()
    {
        ResolveTargetManager();
        AllocateNativeBuffers();
        InitializeVisualPool();
    }

    private void Start()
    {
        RefreshColliderCache();
    }

    private void OnDestroy()
    {
        DisposeNativeBuffers();

        if (generatedBulletMesh != null)
            Destroy(generatedBulletMesh);
        if (generatedTracerMaterial != null)
            Destroy(generatedTracerMaterial);
        if (generatedTrailMaterial != null)
            Destroy(generatedTrailMaterial);
    }

    public void SetGravity(Vector3 newGravity)
    {
        gravity = newGravity;
    }

    public void SetWindForce(Vector3 newWindForce)
    {
        windForce = newWindForce;
    }

    /// <summary>
    /// Pre-caches scene Colliders, Rigidbodies, and SurfaceMaterial components so hit resolution causes zero GC allocations.
    /// </summary>
    public void RefreshColliderCache()
    {
        colliderCache.Clear();
        Collider[] allColliders = FindObjectsOfType<Collider>(true);
        for (int i = 0; i < allColliders.Length; i++)
            RegisterCollider(allColliders[i]);
    }

    public void RegisterCollider(Collider col)
    {
        if (col == null)
            return;

        int id = col.GetInstanceID();
        SurfaceMaterial surface = col.GetComponent<SurfaceMaterial>();
        if (surface == null)
            surface = col.GetComponentInParent<SurfaceMaterial>();

        colliderCache[id] = new ColliderCacheEntry
        {
            collider = col,
            rigidbody = col.attachedRigidbody,
            surfaceMaterial = surface,
            rootInstanceId = col.transform.root.GetInstanceID()
        };
    }

    public bool SpawnBullet(
        Vector3 position,
        Vector3 direction,
        float speed,
        float damage,
        int collisionLayerMask,
        int shooterRootInstanceId = 0,
        float lifetime = -1f,
        bool isPredictedOnly = false)
    {
        if (!buffersAllocated)
            AllocateNativeBuffers();
        if (visualPool == null)
            InitializeVisualPool();

        if (activeBulletCount >= maxBullets)
            return false;

        Vector3 normDir = direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector3.forward;
        Quaternion rot = Quaternion.LookRotation(normDir, Vector3.up);
        float3 initialVel = (float3)(normDir * Mathf.Max(minBulletSpeed, speed));

        int assignedVisualId = -1;
        BulletVisual visual = visualPool.Get();
        if (visual != null)
        {
            assignedVisualId = visual.PoolId;
            visual.OnSpawned(position, rot);
        }

        int index = activeBulletCount;
        bullets[index] = new SimulatedBullet
        {
            position = position,
            previousPosition = position,
            tentativeNextPosition = position,
            velocity = initialVel,
            damage = damage,
            age = 0f,
            maxLifetime = lifetime > 0f ? lifetime : defaultBulletLifetime,
            collisionLayerMask = collisionLayerMask,
            shooterRootInstanceId = shooterRootInstanceId,
            lastHitColliderInstanceId = 0,
            visualId = assignedVisualId,
            penetrationCount = 0,
            ricochetCount = 0,
            hitThisStep = 0,
            isAlive = 1,
            isPredictedOnly = isPredictedOnly ? (byte)1 : (byte)0
        };

        activeBulletCount = index + 1;
        BulletsSpawnedTotal++;
        if (logBallisticTelemetry)
            Debug.Log($"[ProjectileSim] Bullet spawned #{BulletsSpawnedTotal}: pos={position}, dir={normDir}, speed={speed}, mask={collisionLayerMask}");
        return true;
    }

    public void ClearAllBullets()
    {
        for (int i = 0; i < activeBulletCount; i++)
        {
            int visualId = bullets[i].visualId;
            if (visualId >= 0 && visualId < visualsById.Length && visualsById[visualId] != null)
                visualPool.Release(visualsById[visualId]);
        }

        activeBulletCount = 0;
    }

    public bool TryGetActiveBullet(int index, out SimulatedBullet bullet)
    {
        if (index >= 0 && index < activeBulletCount)
        {
            bullet = bullets[index];
            return true;
        }

        bullet = default;
        return false;
    }

    private void FixedUpdate()
    {
        SimulateStep(Time.fixedDeltaTime);
    }

    public void SimulateStep(float dt)
    {
        if (!buffersAllocated || activeBulletCount <= 0)
            return;

        using (SimulateFixedUpdateMarker.Auto())
        {
            int count = activeBulletCount;

            JobHandle prepareHandle;
            JobHandle rayHandle;
            JobHandle resolveHandle;

            using (ScheduleJobsMarker.Auto())
            {
                PrepareBulletStepJob prepareJob = new PrepareBulletStepJob
                {
                    bullets = bullets,
                    rayCommands = rayCommands,
                    physicsScene = Physics.defaultPhysicsScene,
                    gravity = gravity,
                    windAcceleration = windForce,
                    airDrag = airDrag,
                    dt = dt
                };

                prepareHandle = prepareJob.Schedule(count, 32);

                rayHandle = RaycastCommand.ScheduleBatch(
                    rayCommands.GetSubArray(0, count),
                    rayResults.GetSubArray(0, count),
                    32,
                    prepareHandle);

                ResolveNonHitBulletsJob resolveJob = new ResolveNonHitBulletsJob
                {
                    bullets = bullets,
                    rayResults = rayResults,
                    visualPoses = visualPoses
                };

                resolveHandle = resolveJob.Schedule(count, 32, rayHandle);
            }

            resolveHandle.Complete();

            using (ResolveHitsMarker.Auto())
            {
                ResolveMainThreadHits(count);
            }

            using (SyncVisualsMarker.Auto())
            {
                SyncVisualTransforms();
            }
        }
    }

    private void ResolveMainThreadHits(int simulatedCount)
    {
        for (int i = 0; i < simulatedCount; i++)
        {
            SimulatedBullet b = bullets[i];
            if (b.isAlive == 0 || b.hitThisStep == 0)
                continue;

            RaycastHit hit = rayResults[i];
            int colId = hit.colliderInstanceID;
            if (colId == 0)
                continue;

            ColliderCacheEntry entry = GetOrCacheCollider(colId, hit);
            if (entry.collider == null)
            {
                b.position = b.tentativeNextPosition;
                bullets[i] = b;
                continue;
            }

            Vector3 vel = b.velocity;
            float speed = vel.magnitude;
            Vector3 dir = speed > 1e-5f ? vel / speed : Vector3.forward;

            // Ignore shooter's own gun colliders cleanly without losing flight path.
            if ((b.shooterRootInstanceId != 0 && entry.rootInstanceId == b.shooterRootInstanceId) ||
                (colId == b.lastHitColliderInstanceId && hit.distance < 0.03f))
            {
                b.position = hit.point + dir * 0.005f;
                b.lastHitColliderInstanceId = colId;
                bullets[i] = b;
                continue;
            }

            if (entry.rigidbody != null && !entry.rigidbody.isKinematic)
            {
                float impulse = speed * impactImpulseScale;
                entry.rigidbody.AddForceAtPosition(dir * impulse, hit.point, ForceMode.Impulse);
            }

            TargetManager tm = ResolveTargetManager();
            RaycastHitsTotal++;
            if (logBallisticTelemetry)
                Debug.Log($"[ProjectileSim] RaycastHit #{RaycastHitsTotal}: col={entry.collider.name} (layer={entry.collider.gameObject.layer}), dmg={b.damage}");

            if (tm != null && b.damage > 0f && b.isPredictedOnly == 0)
                tm.RegisterHit(entry.collider, b.damage, hit.point, dir);

            SurfaceMaterial.SurfaceType surfaceType = SurfaceMaterial.SurfaceType.Default;
            SurfaceMaterial.ImpactOutcome outcome = SurfaceMaterial.ImpactOutcome.Stop;
            Vector3 nextOrigin = hit.point;
            Vector3 nextVel = Vector3.zero;
            float nextDamage = b.damage;

            if (entry.surfaceMaterial != null)
            {
                surfaceType = entry.surfaceMaterial.Type;
                entry.surfaceMaterial.EvaluateImpact(
                    dir,
                    hit.normal,
                    entry.collider,
                    hit.point,
                    b.damage,
                    speed,
                    b.penetrationCount,
                    b.ricochetCount,
                    out outcome,
                    out nextOrigin,
                    out nextVel,
                    out nextDamage);
            }

            float incomingDamage = b.damage;

            if (outcome == SurfaceMaterial.ImpactOutcome.Penetrate &&
                nextDamage >= minBulletDamage &&
                nextVel.sqrMagnitude >= minBulletSpeed * minBulletSpeed)
            {
                b.previousPosition = hit.point;
                b.position = nextOrigin;
                b.velocity = nextVel;
                b.damage = nextDamage;
                b.penetrationCount++;
                b.lastHitColliderInstanceId = colId;
                b.hitThisStep = 0;
                bullets[i] = b;
            }
            else if (outcome == SurfaceMaterial.ImpactOutcome.Ricochet &&
                     nextDamage >= minBulletDamage &&
                     nextVel.sqrMagnitude >= minBulletSpeed * minBulletSpeed)
            {
                b.previousPosition = hit.point;
                b.position = nextOrigin;
                b.velocity = nextVel;
                b.damage = nextDamage;
                b.ricochetCount++;
                b.lastHitColliderInstanceId = colId;
                b.hitThisStep = 0;
                bullets[i] = b;
            }
            else
            {
                outcome = SurfaceMaterial.ImpactOutcome.Stop;
                b.position = hit.point;
                b.isAlive = 0;
                b.hitThisStep = 0;
                bullets[i] = b;
            }

            UpdateVisualPoseEntry(i, ref b);

            BulletImpacted?.Invoke(new BulletImpactTelemetry
            {
                surfaceType = surfaceType,
                outcome = outcome,
                impactPoint = hit.point,
                surfaceNormal = hit.normal,
                incomingDamage = incomingDamage,
                remainingDamage = outcome == SurfaceMaterial.ImpactOutcome.Stop ? 0f : nextDamage,
                colliderInstanceId = colId,
                penetrationCount = b.penetrationCount,
                ricochetCount = b.ricochetCount
            });
        }

        // Swap-back compact dead bullets while releasing pooled visuals.
        int writeIdx = 0;
        for (int i = 0; i < simulatedCount; i++)
        {
            SimulatedBullet b = bullets[i];
            if (b.isAlive == 0)
            {
                ReleaseBulletVisual(b.visualId);
                continue;
            }

            if (writeIdx != i)
            {
                bullets[writeIdx] = b;
                visualPoses[writeIdx] = visualPoses[i];
            }
            writeIdx++;
        }

        activeBulletCount = writeIdx;
    }

    private void SyncVisualTransforms()
    {
        for (int i = 0; i < activeBulletCount; i++)
        {
            BulletVisualPose pose = visualPoses[i];
            if (pose.active == 0)
                continue;

            int vid = pose.visualId;
            if (vid >= 0 && vid < visualsById.Length && visualsById[vid] != null)
                visualsById[vid].UpdatePose(pose.position, pose.rotation);
        }
    }

    private void UpdateVisualPoseEntry(int index, ref SimulatedBullet b)
    {
        float3 vel = b.velocity;
        float speedSq = math.lengthsq(vel);
        quaternion rot = speedSq > 1e-6f
            ? quaternion.LookRotationSafe(math.normalize(vel), new float3(0f, 1f, 0f))
            : quaternion.identity;

        visualPoses[index] = new BulletVisualPose
        {
            position = b.position,
            rotation = rot,
            visualId = b.visualId,
            active = b.isAlive
        };
    }

    private ColliderCacheEntry GetOrCacheCollider(int colliderInstanceId, RaycastHit hit)
    {
        if (colliderCache.TryGetValue(colliderInstanceId, out ColliderCacheEntry cached) && cached.collider != null)
            return cached;

        Collider col = hit.collider;
        if (col != null)
        {
            RegisterCollider(col);
            if (colliderCache.TryGetValue(colliderInstanceId, out cached))
                return cached;
        }

        return default;
    }

    private void ReleaseBulletVisual(int visualId)
    {
        if (visualId < 0 || visualsById == null || visualId >= visualsById.Length)
            return;

        BulletVisual visual = visualsById[visualId];
        if (visual != null)
            visualPool.Release(visual);
    }

    private void AllocateNativeBuffers()
    {
        if (buffersAllocated)
            return;

        int cap = Mathf.Max(64, maxBullets);
        maxBullets = cap;

        bullets = new NativeArray<SimulatedBullet>(cap, Allocator.Persistent);
        rayCommands = new NativeArray<RaycastCommand>(cap, Allocator.Persistent);
        rayResults = new NativeArray<RaycastHit>(cap, Allocator.Persistent);
        visualPoses = new NativeArray<BulletVisualPose>(cap, Allocator.Persistent);
        buffersAllocated = true;
    }

    private void DisposeNativeBuffers()
    {
        if (!buffersAllocated)
            return;

        if (bullets.IsCreated) bullets.Dispose();
        if (rayCommands.IsCreated) rayCommands.Dispose();
        if (rayResults.IsCreated) rayResults.Dispose();
        if (visualPoses.IsCreated) visualPoses.Dispose();
        buffersAllocated = false;
        activeBulletCount = 0;
    }

    private void InitializeVisualPool()
    {
        if (visualPool != null)
            return;

        visualsById = new BulletVisual[maxBullets];
        nextVisualId = 0;

        GameObject rootGo = new GameObject("BulletVisualPool");
        rootGo.transform.SetParent(transform, false);
        visualPoolRoot = rootGo.transform;

        int warmup = Mathf.Clamp(initialVisualPoolSize, 16, maxBullets);
        visualPool = new ObjectPool<BulletVisual>(
            CreateBulletVisualInstance,
            onGet: null,
            onRelease: v => v.OnDespawned(),
            rootTransform: visualPoolRoot,
            initialCapacity: warmup);
    }

    private BulletVisual CreateBulletVisualInstance()
    {
        if (nextVisualId >= visualsById.Length)
            return null;

        BulletVisual instance;
        if (bulletVisualPrefab != null)
        {
            instance = Instantiate(bulletVisualPrefab, visualPoolRoot);
        }
        else
        {
            instance = CreateDefaultBulletVisual();
        }

        int id = nextVisualId++;
        instance.PoolId = id;
        visualsById[id] = instance;
        return instance;
    }

    private BulletVisual CreateDefaultBulletVisual()
    {
        EnsureGeneratedTracerAssets();

        GameObject go = new GameObject("PooledBulletVisual");
        go.transform.SetParent(visualPoolRoot, false);

        GameObject meshChild = new GameObject("Mesh");
        meshChild.transform.SetParent(go.transform, false);
        meshChild.transform.localScale = new Vector3(0.01f, 0.01f, 0.09f);

        MeshFilter mf = meshChild.AddComponent<MeshFilter>();
        mf.sharedMesh = generatedBulletMesh;

        MeshRenderer mr = meshChild.AddComponent<MeshRenderer>();
        mr.sharedMaterial = generatedTracerMaterial;
        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        mr.receiveShadows = false;

        TrailRenderer tr = go.AddComponent<TrailRenderer>();
        tr.time = 0.06f;
        tr.startWidth = 0.012f;
        tr.endWidth = 0.002f;
        tr.minVertexDistance = 0.05f;
        tr.sharedMaterial = generatedTrailMaterial;
        tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        tr.receiveShadows = false;
        tr.emitting = true;

        return go.AddComponent<BulletVisual>();
    }

    private void EnsureGeneratedTracerAssets()
    {
        if (generatedBulletMesh == null)
        {
            GameObject tempCube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            generatedBulletMesh = Instantiate(tempCube.GetComponent<MeshFilter>().sharedMesh);
            Destroy(tempCube);
        }

        Shader unlitShader = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlitShader == null)
            unlitShader = Shader.Find("Sprites/Default");

        if (generatedTracerMaterial == null && unlitShader != null)
        {
            generatedTracerMaterial = new Material(unlitShader);
            generatedTracerMaterial.color = tracerColor;
        }

        if (generatedTrailMaterial == null && unlitShader != null)
        {
            generatedTrailMaterial = new Material(unlitShader);
            generatedTrailMaterial.color = new Color(tracerColor.r, tracerColor.g, tracerColor.b, 0.65f);
        }
    }

    /// <summary>
    /// Pure trapezoidal ballistic step integrating gravity, wind acceleration, and linear drag.
    /// <summary>
    /// Synchronously resolves a shot across sub-steps matching StepBallisticState while targets are rewound
    /// for server-authoritative lag compensation. Reuses SurfaceMaterial penetration & ricochet logic.
    /// </summary>
    public ServerShotResult ResolveServerShotSynchronously(
        Vector3 origin,
        Vector3 direction,
        float speed,
        float damage,
        int collisionLayerMask,
        int shooterRootInstanceId,
        float maxFlightTime = 0.40f,
        bool excludePooledTargets = false)
    {
        using (ServerShotSyncMarker.Auto())
        {
            return ResolveServerShotSynchronouslyInternal(
                origin, direction, speed, damage, collisionLayerMask, shooterRootInstanceId, maxFlightTime, excludePooledTargets);
        }
    }

    private ServerShotResult ResolveServerShotSynchronouslyInternal(
        Vector3 origin,
        Vector3 direction,
        float speed,
        float damage,
        int collisionLayerMask,
        int shooterRootInstanceId,
        float maxFlightTime,
        bool excludePooledTargets)
    {
        ServerShotResult result = default;
        result.maxTravelDistance = float.MaxValue;
        TargetManager tm = ResolveTargetManager();

        float3 pos = origin;
        float3 normDir = math.normalizesafe(direction, new float3(0f, 0f, 1f));
        float3 vel = normDir * math.max(minBulletSpeed, speed);
        float remainingDamage = damage;
        float traveledDist = 0f;
        int penCount = 0;
        int ricoCount = 0;
        int lastColliderId = 0;

        float dt = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : (1f / 72f);
        int maxSteps = Mathf.Clamp(Mathf.CeilToInt(maxFlightTime / dt), 1, 64);

        for (int step = 0; step < maxSteps; step++)
        {
            StepBallisticState(pos, vel, gravity, windForce, airDrag, dt, out float3 nextPos, out float3 nextVel);
            float3 delta = nextPos - pos;
            float dist = math.length(delta);
            if (dist <= 1e-6f)
            {
                pos = nextPos;
                vel = nextVel;
                continue;
            }

            Vector3 stepDir = (Vector3)(delta / dist);
            bool hasHit;
            RaycastHit hit = default;
            if (!excludePooledTargets)
            {
                hasHit = Physics.Raycast((Vector3)pos, stepDir, out hit, dist, collisionLayerMask, QueryTriggerInteraction.Ignore);
            }
            else
            {
                int hitCount = Physics.RaycastNonAlloc((Vector3)pos, stepDir, serverRayHitBuffer, dist, collisionLayerMask, QueryTriggerInteraction.Ignore);
                float bestD = float.MaxValue;
                hasHit = false;
                for (int h = 0; h < hitCount; h++)
                {
                    RaycastHit cand = serverRayHitBuffer[h];
                    if (cand.collider == null || (tm != null && tm.IsPooledTargetCollider(cand.collider)))
                        continue;
                    if (cand.distance < bestD)
                    {
                        bestD = cand.distance;
                        hit = cand;
                        hasHit = true;
                    }
                }
            }

            if (!hasHit)
            {
                traveledDist += dist;
                pos = nextPos;
                vel = nextVel;
                continue;
            }

            int colId = hit.collider != null ? hit.collider.GetInstanceID() : 0;
            if (colId == 0)
            {
                pos = nextPos;
                vel = nextVel;
                continue;
            }

            ColliderCacheEntry entry = GetOrCacheCollider(colId, hit);
            if ((shooterRootInstanceId != 0 && entry.rootInstanceId == shooterRootInstanceId) ||
                (colId == lastColliderId && hit.distance < 0.03f))
            {
                pos = (float3)(hit.point + stepDir * 0.005f);
                lastColliderId = colId;
                vel = nextVel;
                continue;
            }

            result.raycastHitCount++;
            Vector3 impactDir = math.lengthsq(vel) > 1e-5f ? (Vector3)math.normalize(vel) : stepDir;

            if (tm != null && tm.IsRegisteredTarget(entry.collider))
            {
                result.hitTarget = true;
                result.hitCollider = entry.collider;
                result.hitPoint = hit.point;
                result.hitNormal = hit.normal;
                result.hitDirection = impactDir;
                result.impactDamage = remainingDamage;
                result.maxTravelDistance = traveledDist + hit.distance;
                return result;
            }

            SurfaceMaterial.ImpactOutcome outcome = SurfaceMaterial.ImpactOutcome.Stop;
            Vector3 nextOrigin = hit.point;
            Vector3 outVel = Vector3.zero;
            float outDamage = remainingDamage;

            if (entry.surfaceMaterial != null)
            {
                entry.surfaceMaterial.EvaluateImpact(
                    impactDir,
                    hit.normal,
                    entry.collider,
                    hit.point,
                    remainingDamage,
                    math.length(vel),
                    penCount,
                    ricoCount,
                    out outcome,
                    out nextOrigin,
                    out outVel,
                    out outDamage);
            }

            if (outcome == SurfaceMaterial.ImpactOutcome.Penetrate &&
                outDamage >= minBulletDamage &&
                outVel.sqrMagnitude >= minBulletSpeed * minBulletSpeed)
            {
                pos = nextOrigin;
                vel = outVel;
                remainingDamage = outDamage;
                penCount++;
                lastColliderId = colId;
            }
            else if (outcome == SurfaceMaterial.ImpactOutcome.Ricochet &&
                     outDamage >= minBulletDamage &&
                     outVel.sqrMagnitude >= minBulletSpeed * minBulletSpeed)
            {
                pos = nextOrigin;
                vel = outVel;
                remainingDamage = outDamage;
                ricoCount++;
                lastColliderId = colId;
            }
            else
            {
                result.maxTravelDistance = traveledDist + hit.distance;
                break;
            }
        }

        if (result.maxTravelDistance == float.MaxValue)
            result.maxTravelDistance = traveledDist;

        return result;
    }

    /// <summary>
    /// Shared between Burst job execution and EditMode unit tests.
    /// </summary>
    public static void StepBallisticState(
        float3 position,
        float3 velocity,
        float3 gravity,
        float3 windAcceleration,
        float airDrag,
        float dt,
        out float3 newPosition,
        out float3 newVelocity)
    {
        float3 accel = gravity + windAcceleration - velocity * airDrag;
        newVelocity = velocity + accel * dt;
        newPosition = position + (velocity + newVelocity) * (0.5f * dt);
    }

    [BurstCompile]
    private struct PrepareBulletStepJob : IJobParallelFor
    {
        public NativeArray<SimulatedBullet> bullets;
        [WriteOnly] public NativeArray<RaycastCommand> rayCommands;

        public PhysicsScene physicsScene;
        public float3 gravity;
        public float3 windAcceleration;
        public float airDrag;
        public float dt;

        public void Execute(int index)
        {
            SimulatedBullet b = bullets[index];
            b.age += dt;
            b.previousPosition = b.position;

            StepBallisticState(
                b.position,
                b.velocity,
                gravity,
                windAcceleration,
                airDrag,
                dt,
                out float3 nextPos,
                out float3 newVelocity);

            float3 delta = nextPos - b.position;
            float dist = math.length(delta);
            float3 dir = dist > 1e-6f
                ? (delta / dist)
                : math.normalizesafe(newVelocity, new float3(0f, 0f, 1f));

            b.velocity = newVelocity;
            b.tentativeNextPosition = nextPos;
            b.hitThisStep = 0;
            bullets[index] = b;

            QueryParameters queryParams = new QueryParameters(
                b.collisionLayerMask,
                false,
                QueryTriggerInteraction.Ignore,
                false);

            rayCommands[index] = new RaycastCommand(
                physicsScene,
                b.previousPosition,
                dir,
                queryParams,
                math.max(dist, 0.0001f));
        }
    }

    [BurstCompile]
    private struct ResolveNonHitBulletsJob : IJobParallelFor
    {
        public NativeArray<SimulatedBullet> bullets;
        [ReadOnly] public NativeArray<RaycastHit> rayResults;
        [WriteOnly] public NativeArray<BulletVisualPose> visualPoses;

        public void Execute(int index)
        {
            SimulatedBullet b = bullets[index];
            RaycastHit hit = rayResults[index];

            if (hit.colliderInstanceID == 0)
            {
                b.position = b.tentativeNextPosition;
                b.hitThisStep = 0;
                if (b.age >= b.maxLifetime)
                    b.isAlive = 0;
            }
            else
            {
                b.position = hit.point;
                b.hitThisStep = 1;
            }

            bullets[index] = b;

            float speedSq = math.lengthsq(b.velocity);
            quaternion rot = speedSq > 1e-6f
                ? quaternion.LookRotationSafe(math.normalize(b.velocity), new float3(0f, 1f, 0f))
                : quaternion.identity;

            visualPoses[index] = new BulletVisualPose
            {
                position = b.position,
                rotation = rot,
                visualId = b.visualId,
                active = b.isAlive
            };
        }
    }
}
