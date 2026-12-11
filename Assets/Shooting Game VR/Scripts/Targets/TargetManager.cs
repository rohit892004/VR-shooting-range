using System;
using System.Collections.Generic;
using Project.Core;
using TMPro;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Jobs;

/// <summary>
/// Manages pooled targets, per-zone hit resolution, visible/audible hit reactions,
/// and a single batched Burst IJobParallelForTransform movement & stagger update loop.
/// </summary>
public class TargetManager : MonoBehaviour
{
    public const int DefaultMaxActiveTargets = 512;

    private static readonly ProfilerMarker UpdateTargetsMarker =
        new ProfilerMarker("TargetManager.BatchedUpdate");
    private static readonly ProfilerMarker RegisterHitMarker =
        new ProfilerMarker("TargetManager.RegisterHit");

    [Serializable]
    public struct TargetPoolConfig
    {
        public PooledTarget prefab;
        [Min(0)] public int prewarmCount;
    }

    public struct TargetSimState
    {
        public int behaviourType; // 0=Strafe, 1=PopUp, 2=ZigZag, 3=Armoured
        public float3 basePosition;
        public quaternion baseRotation;
        public float3 rightAxis;
        public float3 upAxis;
        public float3 knockbackDir;
        public float elapsedTime;
        public float phaseOffset;
        public float paramA; // strafeDist / popUpHeight / zigZagWidth / armouredDist
        public float paramB; // strafeSpeed / popUpRiseDur / zigZagSpeed / armouredSpeed
        public float paramC; // popUpVisibleDur / zigZagVertAmp
        public float paramD; // popUpHiddenDur
        public float health;
        public float maxHealth;
        public float staggerAngle;
        public float knockbackAmount;
        public float staggerRecoverySpeed;
        public float boundingRadius;
    }

    private struct PendingRespawn
    {
        public int prefabIndex;
        public Vector3 position;
        public Quaternion rotation;
        public float respawnAtTime;
        public float phaseOffset;
    }

    public struct TargetHitTelemetry
    {
        public PooledTarget target;
        public TargetHitZone hitZone;
        public TargetHitZone.ZoneKind zoneKind;
        public float incomingDamage;
        public float appliedDamage;
        public float remainingHealth;
        public bool defeated;
        public Vector3 hitPoint;
        public int targetInstanceId;
    }

    public struct ReplayActiveTargetInfo
    {
        public int instanceId;
        public int prefabIndex;
        public Vector3 position;
        public Quaternion rotation;
        public float healthRatio;
        public int behaviourType;
    }

    public struct TargetSnapshotRecord
    {
        public int poolPrefabIndex;
        public Vector3 basePosition;
        public Quaternion baseRotation;
        public float phaseOffset;
        public float elapsedTime;
        public float health;
        public float maxHealth;
        public int flippedZoneMask;
    }

    [Header("Legacy Target Colliders (Backwards Compatible)")]
    [Tooltip("Optional standalone target colliders without PooledTarget/TargetHitZone.")]
    [SerializeField] private Collider[] targetColliders;

    [Header("Target Pools (6 Target Prefabs)")]
    [Min(64)] [SerializeField] private int maxActiveTargets = DefaultMaxActiveTargets;
    [SerializeField] private TargetPoolConfig[] poolConfigs;

    [Header("Audio")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip metalHitSound;
    [SerializeField] private AudioClip weakPointHitSound;
    [SerializeField] private AudioClip armourHitSound;
    [SerializeField] private AudioClip defeatSound;

    [Header("UI")]
    [SerializeField] private TMP_Text scoreText;

    private readonly HashSet<int> registeredTargetIds = new HashSet<int>();
    private readonly List<Collider> orderedStaticColliders = new List<Collider>(64);
    private readonly Dictionary<int, int> staticColliderIdToIndex = new Dictionary<int, int>(64);
    private readonly Dictionary<int, TargetHitZone> hitZoneLookup = new Dictionary<int, TargetHitZone>(512);
    private readonly List<PendingRespawn> pendingRespawns = new List<PendingRespawn>(64);

    // Pre-allocated rolling history ring buffer for server-side lag compensation (zero GC per frame)
    public const int HistoryRingCapacity = 64;
    public const int MaxZonesPerTarget = 8;
    public const double MaxLagCompensationWindowSeconds = 0.50;

    private struct RewindZoneShape
    {
        public byte shapeType; // 0=none, 1=Box, 2=Sphere, 3=Capsule
        public int layerMaskBit;
        public float3 localPosFromRoot;
        public quaternion localRotFromRoot;
        public float3 localScaleInRoot;
        public float3 center;
        public float3 sizeOrParams;
    }

    private struct AnalyticalTargetHit
    {
        public byte hit;
        public byte candidatePassed;
        public int zoneIndex;
        public float pathDistance;
        public float3 worldPoint;
        public float3 worldNormal;
        public float3 impactDir;
    }

    private double[] historyTimes;
    private int[] historyCounts;
    private NativeArray<float3> historyPosNative;
    private NativeArray<quaternion> historyRotNative;
    private NativeArray<float3> rewoundPosNative;
    private NativeArray<quaternion> rewoundRotNative;
    private NativeArray<float3> presentPosNative;
    private NativeArray<quaternion> presentRotNative;
    private NativeArray<byte> broadphaseCandidateMask;
    private NativeArray<RewindZoneShape> targetZoneShapes;
    private NativeArray<int> targetZoneCounts;
    private NativeArray<AnalyticalTargetHit> analyticalTargetHits;
    private int[] rewindCandidateIndices;
    private int rewindCandidateCount;
    private int historyWriteCursor;
    private int historySampleCount;
    private bool isRewound;

    public int LastRewindCandidateCount { get; private set; }
    public int StaticTargetCount => orderedStaticColliders.Count;
    public bool IsPooledTargetCollider(Collider col) => col != null && hitZoneLookup.ContainsKey(col.GetInstanceID());

    private bool multiplayerClientMode;
    private bool multiplayerServerMode;

    private ObjectPool<PooledTarget>[] pools;
    private Transform poolRoot;

    private NativeArray<TargetSimState> targetStates;
    private TransformAccessArray targetTransforms;
    private PooledTarget[] activeTargets;
    private bool buffersAllocated;
    private int activeCount;

    private AudioSource weakPointAudioSource;
    private AudioSource armourAudioSource;

    private int totalHits;
    private float totalDamageDealt;
    private int targetsDefeated;
    private int bestHits;
    private float bestDamageDealt;
    private bool highScoreDirty;

    public int TotalHits => totalHits;
    public float TotalDamageDealt => totalDamageDealt;
    public int BestHits => bestHits;
    public int TargetsDefeated => targetsDefeated;
    public int ActiveTargetCount => activeCount;
    public int PoolTypeCount => pools != null ? pools.Length : 0;

    public event Action<TargetHitTelemetry> TargetHitResolved;
    public event Action<PooledTarget> AuthoritativeTargetSpawned;
    public event Action<int> AuthoritativeTargetDespawning;

    private void Awake()
    {
        AllocateSimulationBuffers();
        SetupAudioSources();
        InitializePools();
        RebuildTargetLookup();
    }

    private void Start()
    {
        RegisterExistingSceneTargets();
        SaveDataV2 saved = SaveSystem.LoadFromFile(SaveSystem.GetDefaultSavePath(), out _);
        bestHits = saved.scoreData.bestHits;
        bestDamageDealt = saved.scoreData.bestDamage;
        if (scoreText)
            scoreText.SetText("{0}", totalHits);
    }

    private void OnDestroy()
    {
        SaveHighScoreIfDirty();

        if (poolRoot != null)
            Destroy(poolRoot.gameObject);

        DisposeSimulationBuffers();
    }

    public void SaveHighScoreIfDirty()
    {
        if (!highScoreDirty)
            return;

        highScoreDirty = false;
        string path = SaveSystem.GetDefaultSavePath();
        SaveDataV2 data = SaveSystem.LoadFromFile(path, out _);
        if (bestHits > data.scoreData.bestHits)
            data.scoreData.bestHits = bestHits;
        if (bestDamageDealt > data.scoreData.bestDamage)
            data.scoreData.bestDamage = bestDamageDealt;
        SaveSystem.SaveToFile(path, data);
    }

    private void UpdateBestScoreRecord()
    {
        if (totalHits > bestHits)
        {
            bestHits = totalHits;
            highScoreDirty = true;
        }
        if (totalDamageDealt > bestDamageDealt)
        {
            bestDamageDealt = totalDamageDealt;
            highScoreDirty = true;
        }
    }

    private void Update()
    {
        if (!multiplayerClientMode)
            ProcessPendingRespawns();

        if (!buffersAllocated || activeCount <= 0)
            return;

        using (UpdateTargetsMarker.Auto())
        {
            UpdateTargetsJob job = new UpdateTargetsJob
            {
                states = targetStates,
                dt = Time.deltaTime
            };

            JobHandle handle = job.Schedule(targetTransforms);
            handle.Complete();
        }
    }

    public void ConfigurePools(TargetPoolConfig[] configs)
    {
        poolConfigs = configs;
        if (poolRoot != null)
        {
            Destroy(poolRoot.gameObject);
            poolRoot = null;
        }
        InitializePools();
    }

    public int GetTotalPooledCreatedCount()
    {
        if (pools == null)
            return 0;

        int sum = 0;
        for (int i = 0; i < pools.Length; i++)
        {
            if (pools[i] != null)
                sum += pools[i].CountAll;
        }
        return sum;
    }

    public int GetPoolInactiveCount(int prefabIndex)
    {
        if (pools == null || prefabIndex < 0 || prefabIndex >= pools.Length || pools[prefabIndex] == null)
            return 0;
        return pools[prefabIndex].CountInactive;
    }

    public void PrewarmPool(int prefabIndex, int totalCount)
    {
        if (pools == null || prefabIndex < 0 || prefabIndex >= pools.Length || pools[prefabIndex] == null)
            return;

        pools[prefabIndex].Prewarm(totalCount);
        RegisterTargetHierarchy(poolRoot.gameObject);
    }

    public PooledTarget SpawnTarget(int prefabIndex, Vector3 position, Quaternion rotation, float phaseOffset = -1f)
    {
        if (pools == null || prefabIndex < 0 || prefabIndex >= pools.Length || pools[prefabIndex] == null)
            return null;

        if (activeCount >= maxActiveTargets)
            return null;

        PooledTarget target = pools[prefabIndex].Get();
        if (target == null)
            return null;

        target.PoolPrefabIndex = prefabIndex;
        target.PrepareForSpawn(position, rotation);

        if (phaseOffset < 0f)
            phaseOffset = (activeCount * 0.73f) % 6.283f;

        RegisterActiveTarget(target, position, rotation, phaseOffset);
        AuthoritativeTargetSpawned?.Invoke(target);
        return target;
    }

    public void DespawnTarget(PooledTarget target, bool scheduleRespawn = false)
    {
        if (target == null)
            return;

        int idx = target.ActiveSimulationIndex;
        if (idx >= 0 && idx < activeCount && activeTargets[idx] == target)
        {
            AuthoritativeTargetDespawning?.Invoke(idx);
            TargetSimState state = targetStates[idx];
            if (scheduleRespawn && !multiplayerClientMode && target.AutoRespawn && target.PoolPrefabIndex >= 0)
            {
                pendingRespawns.Add(new PendingRespawn
                {
                    prefabIndex = target.PoolPrefabIndex,
                    position = state.basePosition,
                    rotation = state.baseRotation,
                    respawnAtTime = Time.time + target.RespawnDelay,
                    phaseOffset = state.phaseOffset
                });
            }

            RemoveActiveAtSwapBack(idx);
        }

        target.PrepareForPoolRelease();

        if (pools != null && target.PoolPrefabIndex >= 0 && target.PoolPrefabIndex < pools.Length && pools[target.PoolPrefabIndex] != null)
            pools[target.PoolPrefabIndex].Release(target);
        else
            target.gameObject.SetActive(false);
    }

    public int CopyActiveTargetsInfoNoAlloc(ReplayActiveTargetInfo[] buffer)
    {
        if (buffer == null || buffer.Length == 0 || !buffersAllocated || activeCount <= 0)
            return 0;

        int count = Mathf.Min(activeCount, buffer.Length);
        for (int i = 0; i < count; i++)
        {
            PooledTarget target = activeTargets[i];
            TargetSimState state = targetStates[i];
            float maxHp = Mathf.Max(0.01f, state.maxHealth);

            buffer[i] = new ReplayActiveTargetInfo
            {
                instanceId = target != null ? target.GetInstanceID() : i,
                prefabIndex = target != null ? target.PoolPrefabIndex : -1,
                position = target != null ? target.transform.position : (Vector3)state.basePosition,
                rotation = target != null ? target.transform.rotation : (Quaternion)state.baseRotation,
                healthRatio = Mathf.Clamp01(state.health / maxHp),
                behaviourType = state.behaviourType
            };
        }

        return count;
    }

    public bool TryGetActiveTargetState(PooledTarget target, out TargetSimState state)
    {
        if (target != null && target.ActiveSimulationIndex >= 0 && target.ActiveSimulationIndex < activeCount)
        {
            state = targetStates[target.ActiveSimulationIndex];
            return true;
        }

        state = default;
        return false;
    }

    public void RebuildTargetLookup()
    {
        registeredTargetIds.Clear();
        orderedStaticColliders.Clear();
        staticColliderIdToIndex.Clear();

        if (targetColliders != null)
        {
            for (int i = 0; i < targetColliders.Length; i++)
            {
                Collider col = targetColliders[i];
                if (col == null)
                    continue;
                int id = col.GetInstanceID();
                if (registeredTargetIds.Add(id))
                {
                    staticColliderIdToIndex[id] = orderedStaticColliders.Count;
                    orderedStaticColliders.Add(col);
                }
            }
        }

        // Also register static/unpacked scene targets placed under this TargetManager on the Target layer
        // (PooledTarget instances register via hitZoneLookup so they are excluded here).
        int targetLayer = LayerMask.NameToLayer("Target");
        if (targetLayer >= 0)
        {
            Collider[] childColliders = GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < childColliders.Length; i++)
            {
                Collider col = childColliders[i];
                if (col == null || col.gameObject.layer != targetLayer)
                    continue;
                if (poolRoot != null && col.transform.IsChildOf(poolRoot))
                    continue;
                if (col.GetComponentInParent<PooledTarget>() != null)
                    continue;
                int id = col.GetInstanceID();
                if (registeredTargetIds.Add(id))
                {
                    staticColliderIdToIndex[id] = orderedStaticColliders.Count;
                    orderedStaticColliders.Add(col);
                }
            }
        }
    }

    public void SetMultiplayerState(bool isServer, bool isClientOnly)
    {
        multiplayerServerMode = isServer;
        multiplayerClientMode = isClientOnly;
    }

    public void SetScoreTotals(int hits, float damage, int defeated)
    {
        totalHits = Mathf.Max(0, hits);
        totalDamageDealt = Mathf.Max(0f, damage);
        targetsDefeated = Mathf.Max(0, defeated);
        UpdateBestScoreRecord();
        if (scoreText)
            scoreText.SetText("{0}", totalHits);
    }

    public bool TryDescribeHitCollider(Collider hitCollider, out bool isPooledZone, out int targetIndex, out int zoneIndex)
    {
        isPooledZone = false;
        targetIndex = -1;
        zoneIndex = -1;
        if (hitCollider == null)
            return false;

        int id = hitCollider.GetInstanceID();
        if (hitZoneLookup.TryGetValue(id, out TargetHitZone zone) && zone != null)
        {
            PooledTarget owner = zone.OwnerTarget;
            if (owner != null && owner.ActiveSimulationIndex >= 0 && owner.ActiveSimulationIndex < activeCount)
            {
                isPooledZone = true;
                targetIndex = owner.ActiveSimulationIndex;
                TargetHitZone[] zones = owner.HitZones;
                if (zones != null)
                {
                    for (int i = 0; i < zones.Length; i++)
                    {
                        if (zones[i] == zone)
                        {
                            zoneIndex = i;
                            break;
                        }
                    }
                }
                return zoneIndex >= 0;
            }
        }

        if (staticColliderIdToIndex.TryGetValue(id, out int staticIdx))
        {
            isPooledZone = false;
            targetIndex = staticIdx;
            zoneIndex = -1;
            return true;
        }

        return false;
    }

    public void ApplyAuthoritativeStaticHit(int staticColliderIndex, float incomingDamage, int authoritativeHits, float authoritativeDamage, int authoritativeDefeated)
    {
        if (staticColliderIndex >= 0 && staticColliderIndex < orderedStaticColliders.Count)
        {
            Collider col = orderedStaticColliders[staticColliderIndex];
            if (col != null)
                PlayAudio(audioSource, metalHitSound);
        }

        SetScoreTotals(authoritativeHits, authoritativeDamage, authoritativeDefeated);
    }

    public void ApplyAuthoritativePooledHit(
        int activeTargetIndex,
        int hitZoneIndex,
        float incomingDamage,
        Vector3 hitDirection,
        int authoritativeHits,
        float authoritativeDamage,
        int authoritativeDefeated,
        bool authoritativeDefeatedThisHit)
    {
        SetScoreTotals(authoritativeHits, authoritativeDamage, authoritativeDefeated);

        if (activeTargetIndex < 0 || activeTargetIndex >= activeCount)
            return;

        PooledTarget target = activeTargets[activeTargetIndex];
        if (target == null)
            return;

        TargetHitZone zone = null;
        TargetHitZone[] zones = target.HitZones;
        if (zones != null && hitZoneIndex >= 0 && hitZoneIndex < zones.Length)
            zone = zones[hitZoneIndex];

        if (zone != null)
            zone.TriggerZoneReaction();

        float mult = zone != null ? zone.DamageMultiplier : 1f;
        float appliedDamage = Mathf.Max(0f, incomingDamage * mult);

        TargetSimState state = targetStates[activeTargetIndex];
        state.health = Mathf.Max(0f, state.health - appliedDamage);
        TargetHitZone.ZoneKind kind = zone != null ? zone.Kind : TargetHitZone.ZoneKind.Standard;
        float kickAngle = kind == TargetHitZone.ZoneKind.WeakPoint
            ? target.WeakPointStaggerAngle
            : (kind == TargetHitZone.ZoneKind.Armour ? target.ArmourStaggerAngle : target.StandardStaggerAngle);
        state.staggerAngle = Mathf.Clamp(state.staggerAngle + kickAngle, -45f, 45f);
        state.knockbackDir = hitDirection.sqrMagnitude > 1e-5f ? hitDirection.normalized : -state.rightAxis;
        state.knockbackAmount = target.KnockbackDistance * (kind == TargetHitZone.ZoneKind.Armour ? 0.5f : 1f);
        targetStates[activeTargetIndex] = state;

        if (authoritativeDefeatedThisHit)
            PlayAudio(weakPointAudioSource, defeatSound != null ? defeatSound : metalHitSound);
        else if (kind == TargetHitZone.ZoneKind.WeakPoint)
            PlayAudio(weakPointAudioSource, weakPointHitSound != null ? weakPointHitSound : metalHitSound);
        else if (kind == TargetHitZone.ZoneKind.Armour)
            PlayAudio(armourAudioSource, armourHitSound != null ? armourHitSound : metalHitSound);
        else
            PlayAudio(audioSource, metalHitSound);

        if (authoritativeDefeatedThisHit)
            DespawnTarget(target, scheduleRespawn: false);
    }

    public void ExportActiveTargetSnapshot(List<TargetSnapshotRecord> outRecords)
    {
        if (outRecords == null)
            return;

        outRecords.Clear();
        for (int i = 0; i < activeCount; i++)
        {
            PooledTarget target = activeTargets[i];
            if (target == null)
                continue;

            TargetSimState s = targetStates[i];
            int flippedMask = 0;
            TargetHitZone[] zones = target.HitZones;
            if (zones != null)
            {
                int limit = Mathf.Min(31, zones.Length);
                for (int z = 0; z < limit; z++)
                {
                    if (zones[z] != null && zones[z].HasFlippedVisual)
                        flippedMask |= (1 << z);
                }
            }

            outRecords.Add(new TargetSnapshotRecord
            {
                poolPrefabIndex = target.PoolPrefabIndex,
                basePosition = s.basePosition,
                baseRotation = s.baseRotation,
                phaseOffset = s.phaseOffset,
                elapsedTime = s.elapsedTime,
                health = s.health,
                maxHealth = s.maxHealth,
                flippedZoneMask = flippedMask
            });
        }
    }

    public void ApplyAuthoritativeSnapshot(
        IReadOnlyList<TargetSnapshotRecord> snapshot,
        int authoritativeHits,
        float authoritativeDamage,
        int authoritativeDefeated)
    {
        pendingRespawns.Clear();

        for (int i = activeCount - 1; i >= 0; i--)
        {
            if (activeTargets[i] != null)
                DespawnTarget(activeTargets[i], scheduleRespawn: false);
        }

        if (snapshot != null)
        {
            for (int i = 0; i < snapshot.Count; i++)
            {
                TargetSnapshotRecord rec = snapshot[i];
                PooledTarget spawned = SpawnTarget(rec.poolPrefabIndex, rec.basePosition, rec.baseRotation, rec.phaseOffset);
                if (spawned == null)
                    continue;

                int idx = spawned.ActiveSimulationIndex;
                if (idx >= 0 && idx < activeCount)
                {
                    TargetSimState s = targetStates[idx];
                    s.elapsedTime = rec.elapsedTime;
                    s.health = rec.health;
                    s.maxHealth = rec.maxHealth;
                    targetStates[idx] = s;
                }

                TargetHitZone[] zones = spawned.HitZones;
                if (zones != null)
                {
                    int limit = Mathf.Min(31, zones.Length);
                    for (int z = 0; z < limit; z++)
                    {
                        if (zones[z] != null)
                            zones[z].SetFlippedVisual((rec.flippedZoneMask & (1 << z)) != 0);
                    }
                }
            }
        }

        SetScoreTotals(authoritativeHits, authoritativeDamage, authoritativeDefeated);
        ClearHistory();
    }

    public void ClearHistory()
    {
        historyWriteCursor = 0;
        historySampleCount = 0;
        isRewound = false;
    }

    /// <summary>
    /// Records current active target poses into the persistent NativeArray rolling ring buffer via Burst.
    /// </summary>
    public void CaptureHistoryFrame(double simTime)
    {
        if (!buffersAllocated || historyTimes == null || !historyPosNative.IsCreated)
            return;

        int slot = historyWriteCursor;
        historyTimes[slot] = simTime;
        historyCounts[slot] = activeCount;
        int stride = maxActiveTargets;
        int baseIdx = slot * stride;

        if (activeCount > 0 && targetTransforms.isCreated)
        {
            var captureJob = new CaptureHistoryTransformsJob
            {
                writeBaseIndex = baseIdx,
                activeCount = activeCount,
                historyPositions = historyPosNative,
                historyRotations = historyRotNative,
                presentPositions = presentPosNative,
                presentRotations = presentRotNative
            };
            JobHandle h = captureJob.ScheduleReadOnly(targetTransforms, 32);
            h.Complete();
        }

        historyWriteCursor = (slot + 1) % HistoryRingCapacity;
        if (historySampleCount < HistoryRingCapacity)
            historySampleCount++;
    }

    /// <summary>
    /// Temporarily rewinds active target transforms to interpolated poses at querySimTime (clamped within 0.50s window).
    /// Must be paired with RestoreTargetsFromRewind().
    /// </summary>
    public bool TryRewindTargetsToTime(double querySimTime, out double appliedSimTime)
    {
        return TryRewindTargetsInternal(
            querySimTime,
            cullByTrajectory: false,
            default,
            default,
            0f,
            default,
            default,
            0f,
            0f,
            out appliedSimTime);
    }

    /// <summary>
    /// Burst-computes rewound target poses from the persistent NativeArray ring buffer, culls non-overlapping
    /// targets via broad-phase bounding spheres, and resolves the exact earliest zone hit analytically in Burst
    /// without mutating Transforms or calling Physics.SyncTransforms().
    /// </summary>
    public bool TryResolveAnalyticalRewindHit(
        double querySimTime,
        Vector3 shotOrigin,
        Vector3 shotDirection,
        float shotSpeed,
        Vector3 gravity,
        Vector3 windForce,
        float airDrag,
        float maxFlightTime,
        int collisionLayerMask,
        float maxDistanceCutoff,
        out double appliedSimTime,
        out Collider hitCollider,
        out Vector3 hitPoint,
        out Vector3 hitNormal,
        out Vector3 hitDirection)
    {
        appliedSimTime = querySimTime;
        hitCollider = null;
        hitPoint = default;
        hitNormal = Vector3.up;
        hitDirection = shotDirection.normalized;
        LastRewindCandidateCount = 0;

        if (!buffersAllocated || historySampleCount <= 0 || activeCount <= 0 || !historyPosNative.IsCreated)
            return false;

        int newestSlot = (historyWriteCursor - 1 + HistoryRingCapacity) % HistoryRingCapacity;
        int oldestSlot = historySampleCount < HistoryRingCapacity ? 0 : historyWriteCursor;

        double newestTime = historyTimes[newestSlot];
        double minAllowedTime = newestTime - MaxLagCompensationWindowSeconds;
        double oldestTime = System.Math.Max(historyTimes[oldestSlot], minAllowedTime);
        double clampedTime = System.Math.Min(System.Math.Max(querySimTime, oldestTime), newestTime);
        appliedSimTime = clampedTime;

        int slotA = oldestSlot;
        int slotB = newestSlot;
        for (int k = 0; k < historySampleCount - 1; k++)
        {
            int cur = (oldestSlot + k) % HistoryRingCapacity;
            int nxt = (oldestSlot + k + 1) % HistoryRingCapacity;
            if (historyTimes[cur] <= clampedTime && clampedTime <= historyTimes[nxt])
            {
                slotA = cur;
                slotB = nxt;
                break;
            }
        }

        double timeA = historyTimes[slotA];
        double timeB = historyTimes[slotB];
        int countA = historyCounts[slotA];
        int countB = historyCounts[slotB];
        int stride = maxActiveTargets;
        int applyCount = Mathf.Min(activeCount, Mathf.Min(countA, countB));
        if (applyCount <= 0)
            return false;

        ComputeBallistic8Segments(
            (float3)shotOrigin,
            (float3)shotDirection,
            math.max(5f, shotSpeed),
            (float3)gravity,
            (float3)windForce,
            math.max(0f, airDrag),
            math.max(0.05f, maxFlightTime),
            out float3 sp0, out float3 sp1, out float3 sp2, out float3 sp3, out float3 sp4,
            out float3 sp5, out float3 sp6, out float3 sp7, out float3 sp8,
            out float d0, out float d1, out float d2, out float d3, out float d4,
            out float d5, out float d6, out float d7);

        float tAlpha = 0f;
        double denom = timeB - timeA;
        if (denom > 1e-6)
            tAlpha = math.saturate((float)((clampedTime - timeA) / denom));

        var job = new AnalyticalRewindHitJob
        {
            slotABase = slotA * stride,
            slotBBase = slotB * stride,
            tAlpha = tAlpha,
            collisionLayerMask = collisionLayerMask,
            maxDistanceCutoff = maxDistanceCutoff,
            sp0 = sp0, sp1 = sp1, sp2 = sp2, sp3 = sp3, sp4 = sp4,
            sp5 = sp5, sp6 = sp6, sp7 = sp7, sp8 = sp8,
            d0 = d0, d1 = d1, d2 = d2, d3 = d3, d4 = d4,
            d5 = d5, d6 = d6, d7 = d7,
            historyPositions = historyPosNative,
            historyRotations = historyRotNative,
            states = targetStates,
            zoneShapes = targetZoneShapes,
            zoneCounts = targetZoneCounts,
            hitResults = analyticalTargetHits
        };

        JobHandle handle = job.Schedule(applyCount, 32);
        handle.Complete();

        int candidatesEvaluated = 0;
        int bestTarget = -1;
        AnalyticalTargetHit bestHit = default;
        bestHit.pathDistance = float.MaxValue;

        for (int i = 0; i < applyCount; i++)
        {
            AnalyticalTargetHit r = analyticalTargetHits[i];
            if (r.candidatePassed != 0)
                candidatesEvaluated++;

            if (r.hit == 0 || r.pathDistance >= bestHit.pathDistance || r.pathDistance > maxDistanceCutoff)
                continue;

            PooledTarget target = activeTargets[i];
            if (target == null)
                continue;

            TargetHitZone[] zones = target.HitZones;
            if (zones == null || r.zoneIndex < 0 || r.zoneIndex >= zones.Length)
                continue;

            TargetHitZone z = zones[r.zoneIndex];
            if (z == null || z.ZoneCollider == null || !z.ZoneCollider.enabled || !z.ZoneCollider.gameObject.activeInHierarchy)
                continue;

            bestTarget = i;
            bestHit = r;
        }

        LastRewindCandidateCount = candidatesEvaluated;
        if (bestTarget >= 0)
        {
            hitCollider = activeTargets[bestTarget].HitZones[bestHit.zoneIndex].ZoneCollider;
            hitPoint = (Vector3)bestHit.worldPoint;
            hitNormal = (Vector3)bestHit.worldNormal;
            hitDirection = (Vector3)bestHit.impactDir;
            return true;
        }

        return false;
    }

    private static void ComputeBallistic8Segments(
        float3 origin,
        float3 direction,
        float speed,
        float3 gravity,
        float3 windForce,
        float airDrag,
        float maxFlightTime,
        out float3 p0, out float3 p1, out float3 p2, out float3 p3, out float3 p4,
        out float3 p5, out float3 p6, out float3 p7, out float3 p8,
        out float cumD0, out float cumD1, out float cumD2, out float cumD3, out float cumD4,
        out float cumD5, out float cumD6, out float cumD7)
    {
        float3 pos = origin;
        float3 vel = math.normalizesafe(direction, new float3(0f, 0f, 1f)) * speed;
        float3 accel = gravity + windForce;
        const int subSteps = 16;
        float dt = maxFlightTime / subSteps;
        float dragMul = airDrag > 0f ? math.max(0f, 1f - airDrag * dt) : 1f;

        p0 = origin;
        p1 = origin; p2 = origin; p3 = origin; p4 = origin;
        p5 = origin; p6 = origin; p7 = origin; p8 = origin;
        cumD0 = 0f;

        for (int s = 1; s <= subSteps; s++)
        {
            float3 nextVel = (vel + accel * dt) * dragMul;
            pos += (vel + nextVel) * (0.5f * dt);
            vel = nextVel;
            if (s == 2) p1 = pos;
            else if (s == 4) p2 = pos;
            else if (s == 6) p3 = pos;
            else if (s == 8) p4 = pos;
            else if (s == 10) p5 = pos;
            else if (s == 12) p6 = pos;
            else if (s == 14) p7 = pos;
            else if (s == 16) p8 = pos;
        }

        cumD1 = math.distance(p0, p1);
        cumD2 = cumD1 + math.distance(p1, p2);
        cumD3 = cumD2 + math.distance(p2, p3);
        cumD4 = cumD3 + math.distance(p3, p4);
        cumD5 = cumD4 + math.distance(p4, p5);
        cumD6 = cumD5 + math.distance(p5, p6);
        cumD7 = cumD6 + math.distance(p6, p7);
    }

    /// <summary>
    /// Burst-computes rewound target poses from the NativeArray ring buffer, broad-phase culls targets
    /// against the shot's ballistic trajectory, and temporarily moves/syncs only candidate transforms near the shot.
    /// Must be paired with RestoreTargetsFromRewind().
    /// </summary>
    public bool TryRewindTargetsForShot(
        double querySimTime,
        Vector3 shotOrigin,
        Vector3 shotDirection,
        float shotSpeed,
        Vector3 gravity,
        Vector3 windForce,
        float airDrag,
        float maxFlightTime,
        out double appliedSimTime)
    {
        return TryRewindTargetsInternal(
            querySimTime,
            cullByTrajectory: true,
            (float3)shotOrigin,
            (float3)shotDirection,
            shotSpeed,
            (float3)gravity,
            (float3)windForce,
            airDrag,
            maxFlightTime,
            out appliedSimTime);
    }

    private bool TryRewindTargetsInternal(
        double querySimTime,
        bool cullByTrajectory,
        float3 shotOrigin,
        float3 shotDirection,
        float shotSpeed,
        float3 gravity,
        float3 windForce,
        float airDrag,
        float maxFlightTime,
        out double appliedSimTime)
    {
        appliedSimTime = querySimTime;
        if (!buffersAllocated || historySampleCount <= 0 || activeCount <= 0 || isRewound || !historyPosNative.IsCreated)
            return false;

        int newestSlot = (historyWriteCursor - 1 + HistoryRingCapacity) % HistoryRingCapacity;
        int oldestSlot = historySampleCount < HistoryRingCapacity
            ? 0
            : historyWriteCursor;

        double newestTime = historyTimes[newestSlot];
        double minAllowedTime = newestTime - MaxLagCompensationWindowSeconds;
        double oldestTime = System.Math.Max(historyTimes[oldestSlot], minAllowedTime);
        double clampedTime = System.Math.Min(System.Math.Max(querySimTime, oldestTime), newestTime);
        appliedSimTime = clampedTime;

        int slotA = oldestSlot;
        int slotB = newestSlot;
        for (int k = 0; k < historySampleCount - 1; k++)
        {
            int cur = (oldestSlot + k) % HistoryRingCapacity;
            int nxt = (oldestSlot + k + 1) % HistoryRingCapacity;
            if (historyTimes[cur] <= clampedTime && clampedTime <= historyTimes[nxt])
            {
                slotA = cur;
                slotB = nxt;
                break;
            }
        }

        double timeA = historyTimes[slotA];
        double timeB = historyTimes[slotB];
        int countA = historyCounts[slotA];
        int countB = historyCounts[slotB];
        int stride = maxActiveTargets;
        int applyCount = Mathf.Min(activeCount, Mathf.Min(countA, countB));

        if (applyCount <= 0)
        {
            rewindCandidateCount = 0;
            LastRewindCandidateCount = 0;
            isRewound = true;
            return true;
        }

        // Compute 4-segment ballistic chord points once for Burst broad-phase culling
        float3 p0 = shotOrigin;
        float3 p1 = p0, p2 = p0, p3 = p0, p4 = p0;
        if (cullByTrajectory)
        {
            ComputeBallisticPolylinePoints(
                shotOrigin,
                shotDirection,
                math.max(5f, shotSpeed),
                gravity,
                windForce,
                math.max(0f, airDrag),
                math.max(0.05f, maxFlightTime),
                out p1,
                out p2,
                out p3,
                out p4);
        }

        JobHandle presentHandle = default;
        if (targetTransforms.isCreated)
        {
            var presentJob = new CapturePresentTransformsJob
            {
                activeCount = applyCount,
                presentPositions = presentPosNative,
                presentRotations = presentRotNative
            };
            presentHandle = presentJob.ScheduleReadOnly(targetTransforms, 32);
        }

        float tAlpha = 0f;
        double denom = timeB - timeA;
        if (denom > 1e-6)
            tAlpha = math.saturate((float)((clampedTime - timeA) / denom));

        var rewindJob = new RewindAndBroadphaseCullJob
        {
            slotABase = slotA * stride,
            slotBBase = slotB * stride,
            tAlpha = tAlpha,
            cullByTrajectory = cullByTrajectory ? (byte)1 : (byte)0,
            segP0 = p0,
            segP1 = p1,
            segP2 = p2,
            segP3 = p3,
            segP4 = p4,
            historyPositions = historyPosNative,
            historyRotations = historyRotNative,
            presentPositions = presentPosNative,
            states = targetStates,
            rewoundPositions = rewoundPosNative,
            rewoundRotations = rewoundRotNative,
            candidateMask = broadphaseCandidateMask
        };

        JobHandle rewindHandle = rewindJob.Schedule(applyCount, 32, presentHandle);
        rewindHandle.Complete();

        rewindCandidateCount = 0;
        for (int i = 0; i < applyCount; i++)
        {
            if (broadphaseCandidateMask[i] == 0)
                continue;

            PooledTarget target = activeTargets[i];
            if (target == null)
                continue;

            rewindCandidateIndices[rewindCandidateCount++] = i;
            target.transform.SetPositionAndRotation((Vector3)rewoundPosNative[i], (Quaternion)rewoundRotNative[i]);
        }

        LastRewindCandidateCount = rewindCandidateCount;
        if (rewindCandidateCount > 0)
            Physics.SyncTransforms();

        isRewound = true;
        return true;
    }

    private static void ComputeBallisticPolylinePoints(
        float3 origin,
        float3 direction,
        float speed,
        float3 gravity,
        float3 windForce,
        float airDrag,
        float maxFlightTime,
        out float3 p1,
        out float3 p2,
        out float3 p3,
        out float3 p4)
    {
        float3 pos = origin;
        float3 vel = math.normalizesafe(direction, new float3(0f, 0f, 1f)) * speed;
        float3 accel = gravity + windForce;
        const int subSteps = 16;
        float dt = maxFlightTime / subSteps;
        float dragMul = airDrag > 0f ? math.max(0f, 1f - airDrag * dt) : 1f;

        p1 = origin;
        p2 = origin;
        p3 = origin;

        for (int s = 1; s <= subSteps; s++)
        {
            vel = (vel + accel * dt) * dragMul;
            pos += vel * dt;
            if (s == 4) p1 = pos;
            else if (s == 8) p2 = pos;
            else if (s == 12) p3 = pos;
        }
        p4 = pos;
    }

    public void RestoreTargetsFromRewind()
    {
        if (!isRewound)
            return;

        for (int k = 0; k < rewindCandidateCount; k++)
        {
            int idx = rewindCandidateIndices[k];
            if (idx >= 0 && idx < activeCount)
            {
                PooledTarget target = activeTargets[idx];
                if (target != null)
                    target.transform.SetPositionAndRotation((Vector3)presentPosNative[idx], (Quaternion)presentRotNative[idx]);
            }
        }

        if (rewindCandidateCount > 0)
            Physics.SyncTransforms();

        rewindCandidateCount = 0;
        isRewound = false;
    }

    public bool TryGetFirstActiveElapsedTime(out float elapsed)
    {
        if (buffersAllocated && activeCount > 0)
        {
            elapsed = targetStates[0].elapsedTime;
            return true;
        }
        elapsed = 0f;
        return false;
    }

    public void OffsetActiveElapsedTimes(float deltaSeconds)
    {
        if (!buffersAllocated || activeCount <= 0 || Mathf.Approximately(deltaSeconds, 0f))
            return;

        for (int i = 0; i < activeCount; i++)
        {
            TargetSimState s = targetStates[i];
            s.elapsedTime = Mathf.Max(0f, s.elapsedTime + deltaSeconds);
            targetStates[i] = s;
        }
    }

    public static void InterpolatePose(
        Vector3 posA,
        Quaternion rotA,
        double timeA,
        Vector3 posB,
        Quaternion rotB,
        double timeB,
        double queryTime,
        out Vector3 outPos,
        out Quaternion outRot)
    {
        double span = timeB - timeA;
        if (span <= 1e-6)
        {
            outPos = posB;
            outRot = rotB;
            return;
        }

        float t = Mathf.Clamp01((float)((queryTime - timeA) / span));
        outPos = Vector3.Lerp(posA, posB, t);
        outRot = Quaternion.Slerp(rotA, rotB, t);
    }

    public bool IsRegisteredTarget(Collider col)
    {
        if (col == null)
            return false;

        int id = col.GetInstanceID();
        return hitZoneLookup.ContainsKey(id) || registeredTargetIds.Contains(id);
    }

    public void RegisterHit(Collider hitCollider)
    {
        RegisterHit(hitCollider, 1f, hitCollider != null ? hitCollider.transform.position : Vector3.zero, Vector3.forward);
    }

    public void RegisterHit(Collider hitCollider, float damage)
    {
        RegisterHit(hitCollider, damage, hitCollider != null ? hitCollider.transform.position : Vector3.zero, Vector3.forward);
    }

    public void RegisterHit(Collider hitCollider, float incomingDamage, Vector3 hitPoint, Vector3 hitDirection)
    {
        using (RegisterHitMarker.Auto())
        {
            if (hitCollider == null)
                return;

            int colId = hitCollider.GetInstanceID();
            if (hitZoneLookup.TryGetValue(colId, out TargetHitZone zone) && zone != null)
            {
                ResolveHitZoneImpact(zone, incomingDamage, hitPoint, hitDirection);
                return;
            }

            if (!registeredTargetIds.Contains(colId))
                return;

            totalHits++;
            if (incomingDamage > 0f)
                totalDamageDealt += incomingDamage;
            UpdateBestScoreRecord();

            if (scoreText)
                scoreText.text = totalHits.ToString();

            PlayAudio(audioSource, metalHitSound);

            TargetHitResolved?.Invoke(new TargetHitTelemetry
            {
                target = null,
                hitZone = null,
                zoneKind = TargetHitZone.ZoneKind.Standard,
                incomingDamage = incomingDamage,
                appliedDamage = incomingDamage,
                remainingHealth = 1f,
                defeated = false,
                hitPoint = hitPoint,
                targetInstanceId = colId
            });
        }
    }

    private void ResolveHitZoneImpact(TargetHitZone zone, float incomingDamage, Vector3 hitDirection)
    {
        ResolveHitZoneImpact(zone, incomingDamage, zone != null ? zone.transform.position : Vector3.zero, hitDirection);
    }

    private void ResolveHitZoneImpact(TargetHitZone zone, float incomingDamage, Vector3 hitPoint, Vector3 hitDirection)
    {
        PooledTarget target = zone.OwnerTarget;
        float appliedDamage = Mathf.Max(0f, incomingDamage * zone.DamageMultiplier);

        totalHits++;
        totalDamageDealt += appliedDamage;
        UpdateBestScoreRecord();

        if (scoreText)
            scoreText.SetText("{0}", totalHits);

        zone.TriggerZoneReaction();

        float remainingHealth = 0f;
        bool defeated = false;

        if (target != null && target.ActiveSimulationIndex >= 0 && target.ActiveSimulationIndex < activeCount)
        {
            int idx = target.ActiveSimulationIndex;
            TargetSimState state = targetStates[idx];
            state.health = Mathf.Max(0f, state.health - appliedDamage);
            remainingHealth = state.health;

            // Apply visible spring stagger + knockback reaction
            float kickAngle = zone.Kind == TargetHitZone.ZoneKind.WeakPoint
                ? target.WeakPointStaggerAngle
                : (zone.Kind == TargetHitZone.ZoneKind.Armour ? target.ArmourStaggerAngle : target.StandardStaggerAngle);
            state.staggerAngle = Mathf.Clamp(state.staggerAngle + kickAngle, -45f, 45f);
            state.knockbackDir = hitDirection.sqrMagnitude > 1e-5f ? hitDirection.normalized : -state.rightAxis;
            state.knockbackAmount = target.KnockbackDistance * (zone.Kind == TargetHitZone.ZoneKind.Armour ? 0.5f : 1f);

            targetStates[idx] = state;

            if (state.health <= 0f)
            {
                defeated = true;
                targetsDefeated++;
            }
        }

        // Play audible reaction scaled by zone type / defeat
        if (defeated)
        {
            PlayAudio(weakPointAudioSource, defeatSound != null ? defeatSound : metalHitSound);
        }
        else if (zone.Kind == TargetHitZone.ZoneKind.WeakPoint)
        {
            PlayAudio(weakPointAudioSource, weakPointHitSound != null ? weakPointHitSound : metalHitSound);
        }
        else if (zone.Kind == TargetHitZone.ZoneKind.Armour)
        {
            PlayAudio(armourAudioSource, armourHitSound != null ? armourHitSound : metalHitSound);
        }
        else
        {
            PlayAudio(audioSource, metalHitSound);
        }

        TargetHitResolved?.Invoke(new TargetHitTelemetry
        {
            target = target,
            hitZone = zone,
            zoneKind = zone.Kind,
            incomingDamage = incomingDamage,
            appliedDamage = appliedDamage,
            remainingHealth = remainingHealth,
            defeated = defeated,
            hitPoint = hitPoint,
            targetInstanceId = target != null ? target.GetInstanceID() : zone.GetInstanceID()
        });

        if (defeated && target != null)
            DespawnTarget(target, scheduleRespawn: true);
    }

    private void RegisterExistingSceneTargets()
    {
        PooledTarget[] sceneTargets = FindObjectsOfType<PooledTarget>(false);
        for (int i = 0; i < sceneTargets.Length; i++)
        {
            PooledTarget target = sceneTargets[i];
            if (target == null || target.ActiveSimulationIndex >= 0)
                continue;

            if (poolRoot != null && target.transform.IsChildOf(poolRoot))
                continue;

            if (target.PoolPrefabIndex < 0)
                target.PoolPrefabIndex = GuessPrefabIndex(target.name);

            RegisterActiveTarget(target, target.transform.position, target.transform.rotation, (i * 1.15f) % 6.283f);
        }
    }

    private void RegisterActiveTarget(PooledTarget target, Vector3 basePos, Quaternion baseRot, float phaseOffset)
    {
        if (!buffersAllocated || activeCount >= maxActiveTargets || target == null)
            return;

        RegisterTargetHierarchy(target.gameObject);

        int idx = activeCount;
        target.ActiveSimulationIndex = idx;
        activeTargets[idx] = target;
        targetTransforms.Add(target.transform);

        float paramA = target.StrafeDistance;
        float paramB = target.StrafeSpeed;
        float paramC = 0f;
        float paramD = 0f;

        switch (target.Behaviour)
        {
            case PooledTarget.TargetBehaviourType.PopUp:
                paramA = target.PopUpHeight;
                paramB = target.PopUpRiseDuration;
                paramC = target.PopUpVisibleDuration;
                paramD = target.PopUpHiddenDuration;
                break;
            case PooledTarget.TargetBehaviourType.ZigZag:
                paramA = target.ZigZagWidth;
                paramB = target.ZigZagSpeed;
                paramC = target.ZigZagVerticalAmplitude;
                break;
            case PooledTarget.TargetBehaviourType.Armoured:
                paramA = target.ArmouredSwayDistance;
                paramB = target.ArmouredSwaySpeed;
                break;
        }

        targetStates[idx] = new TargetSimState
        {
            behaviourType = (int)target.Behaviour,
            basePosition = basePos,
            baseRotation = baseRot,
            rightAxis = baseRot * Vector3.right,
            upAxis = baseRot * Vector3.up,
            knockbackDir = baseRot * Vector3.forward,
            elapsedTime = 0f,
            phaseOffset = phaseOffset,
            paramA = paramA,
            paramB = paramB,
            paramC = paramC,
            paramD = paramD,
            health = target.MaxHealth,
            maxHealth = target.MaxHealth,
            staggerAngle = 0f,
            knockbackAmount = 0f,
            staggerRecoverySpeed = target.StaggerRecoverySpeed,
            boundingRadius = target.LocalBoundingRadius
        };

        PopulateTargetZoneShapes(idx, target);
        activeCount = idx + 1;
    }

    private void PopulateTargetZoneShapes(int targetIdx, PooledTarget target)
    {
        if (!targetZoneShapes.IsCreated || !targetZoneCounts.IsCreated || target == null)
            return;

        TargetHitZone[] zones = target.HitZones;
        int zCount = zones != null ? Mathf.Min(MaxZonesPerTarget, zones.Length) : 0;
        targetZoneCounts[targetIdx] = zCount;

        int baseOffset = targetIdx * MaxZonesPerTarget;
        Transform rootT = target.transform;
        Vector3 rootScale = rootT.lossyScale;

        for (int z = 0; z < zCount; z++)
        {
            RewindZoneShape shape = default;
            TargetHitZone hz = zones[z];
            Collider col = hz != null ? hz.ZoneCollider : null;
            if (col != null)
            {
                Transform ct = col.transform;
                shape.layerMaskBit = 1 << col.gameObject.layer;
                shape.localPosFromRoot = rootT.InverseTransformPoint(ct.position);
                shape.localRotFromRoot = Quaternion.Inverse(rootT.rotation) * ct.rotation;
                Vector3 cs = ct.lossyScale;
                shape.localScaleInRoot = new float3(
                    Mathf.Abs(rootScale.x) > 1e-4f ? cs.x / rootScale.x : 1f,
                    Mathf.Abs(rootScale.y) > 1e-4f ? cs.y / rootScale.y : 1f,
                    Mathf.Abs(rootScale.z) > 1e-4f ? cs.z / rootScale.z : 1f);

                if (col is BoxCollider box)
                {
                    shape.shapeType = 1;
                    shape.center = box.center;
                    shape.sizeOrParams = box.size;
                }
                else if (col is SphereCollider sphere)
                {
                    shape.shapeType = 2;
                    shape.center = sphere.center;
                    shape.sizeOrParams = new float3(sphere.radius, 0f, 0f);
                }
                else if (col is CapsuleCollider cap)
                {
                    shape.shapeType = 3;
                    shape.center = cap.center;
                    shape.sizeOrParams = new float3(cap.radius, Mathf.Max(0f, cap.height * 0.5f - cap.radius), cap.direction);
                }
            }

            targetZoneShapes[baseOffset + z] = shape;
        }
    }

    private void RemoveActiveAtSwapBack(int index)
    {
        int last = activeCount - 1;
        if (index < 0 || index > last)
            return;

        if (index != last)
        {
            targetStates[index] = targetStates[last];
            activeTargets[index] = activeTargets[last];
            if (activeTargets[index] != null)
                activeTargets[index].ActiveSimulationIndex = index;

            if (targetZoneCounts.IsCreated && targetZoneShapes.IsCreated)
            {
                targetZoneCounts[index] = targetZoneCounts[last];
                int dstBase = index * MaxZonesPerTarget;
                int srcBase = last * MaxZonesPerTarget;
                for (int z = 0; z < MaxZonesPerTarget; z++)
                    targetZoneShapes[dstBase + z] = targetZoneShapes[srcBase + z];
            }
        }

        activeTargets[last] = null;
        targetTransforms.RemoveAtSwapBack(index);
        activeCount = last;
    }

    private void ProcessPendingRespawns()
    {
        if (pendingRespawns.Count == 0)
            return;

        float now = Time.time;
        for (int i = pendingRespawns.Count - 1; i >= 0; i--)
        {
            PendingRespawn req = pendingRespawns[i];
            if (now >= req.respawnAtTime)
            {
                pendingRespawns.RemoveAt(i);
                SpawnTarget(req.prefabIndex, req.position, req.rotation, req.phaseOffset);
            }
        }
    }

    private void InitializePools()
    {
        GameObject rootGo = new GameObject("TargetPoolRoot");
        rootGo.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        rootGo.transform.localScale = Vector3.one;
        poolRoot = rootGo.transform;

        if (poolConfigs == null || poolConfigs.Length == 0)
        {
            pools = Array.Empty<ObjectPool<PooledTarget>>();
            return;
        }

        pools = new ObjectPool<PooledTarget>[poolConfigs.Length];
        for (int i = 0; i < poolConfigs.Length; i++)
        {
            TargetPoolConfig cfg = poolConfigs[i];
            if (cfg.prefab == null)
                continue;

            int prefabIdx = i;
            PooledTarget prefabRef = cfg.prefab;
            pools[i] = new ObjectPool<PooledTarget>(
                () =>
                {
                    PooledTarget inst = Instantiate(prefabRef, poolRoot);
                    inst.PoolPrefabIndex = prefabIdx;
                    inst.CacheHierarchy();
                    RegisterTargetHierarchy(inst.gameObject);
                    return inst;
                },
                onGet: null,
                onRelease: t => t.PrepareForPoolRelease(),
                rootTransform: poolRoot,
                initialCapacity: Mathf.Max(0, cfg.prewarmCount));
        }
    }

    private void RegisterTargetHierarchy(GameObject root)
    {
        if (root == null)
            return;

        TargetHitZone[] zones = root.GetComponentsInChildren<TargetHitZone>(true);
        for (int i = 0; i < zones.Length; i++)
        {
            TargetHitZone z = zones[i];
            if (z == null || z.ZoneCollider == null)
                continue;

            int colId = z.ZoneCollider.GetInstanceID();
            hitZoneLookup[colId] = z;
            registeredTargetIds.Add(colId);
        }
    }

    private int GuessPrefabIndex(string targetName)
    {
        if (poolConfigs == null)
            return -1;

        for (int i = 0; i < poolConfigs.Length; i++)
        {
            if (poolConfigs[i].prefab != null && targetName.StartsWith(poolConfigs[i].prefab.name, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    private void AllocateSimulationBuffers()
    {
        if (buffersAllocated)
            return;

        maxActiveTargets = Mathf.Max(64, maxActiveTargets);
        targetStates = new NativeArray<TargetSimState>(maxActiveTargets, Allocator.Persistent);
        targetTransforms = new TransformAccessArray(maxActiveTargets);
        activeTargets = new PooledTarget[maxActiveTargets];

        historyTimes = new double[HistoryRingCapacity];
        historyCounts = new int[HistoryRingCapacity];
        historyPosNative = new NativeArray<float3>(HistoryRingCapacity * maxActiveTargets, Allocator.Persistent);
        historyRotNative = new NativeArray<quaternion>(HistoryRingCapacity * maxActiveTargets, Allocator.Persistent);
        rewoundPosNative = new NativeArray<float3>(maxActiveTargets, Allocator.Persistent);
        rewoundRotNative = new NativeArray<quaternion>(maxActiveTargets, Allocator.Persistent);
        presentPosNative = new NativeArray<float3>(maxActiveTargets, Allocator.Persistent);
        presentRotNative = new NativeArray<quaternion>(maxActiveTargets, Allocator.Persistent);
        broadphaseCandidateMask = new NativeArray<byte>(maxActiveTargets, Allocator.Persistent);
        targetZoneShapes = new NativeArray<RewindZoneShape>(maxActiveTargets * MaxZonesPerTarget, Allocator.Persistent);
        targetZoneCounts = new NativeArray<int>(maxActiveTargets, Allocator.Persistent);
        analyticalTargetHits = new NativeArray<AnalyticalTargetHit>(maxActiveTargets, Allocator.Persistent);
        rewindCandidateIndices = new int[maxActiveTargets];
        rewindCandidateCount = 0;
        LastRewindCandidateCount = 0;
        historyWriteCursor = 0;
        historySampleCount = 0;
        isRewound = false;

        buffersAllocated = true;
    }

    private void DisposeSimulationBuffers()
    {
        if (!buffersAllocated)
            return;

        if (targetStates.IsCreated)
            targetStates.Dispose();
        if (targetTransforms.isCreated)
            targetTransforms.Dispose();
        if (historyPosNative.IsCreated)
            historyPosNative.Dispose();
        if (historyRotNative.IsCreated)
            historyRotNative.Dispose();
        if (rewoundPosNative.IsCreated)
            rewoundPosNative.Dispose();
        if (rewoundRotNative.IsCreated)
            rewoundRotNative.Dispose();
        if (presentPosNative.IsCreated)
            presentPosNative.Dispose();
        if (presentRotNative.IsCreated)
            presentRotNative.Dispose();
        if (broadphaseCandidateMask.IsCreated)
            broadphaseCandidateMask.Dispose();
        if (targetZoneShapes.IsCreated)
            targetZoneShapes.Dispose();
        if (targetZoneCounts.IsCreated)
            targetZoneCounts.Dispose();
        if (analyticalTargetHits.IsCreated)
            analyticalTargetHits.Dispose();
        activeTargets = null;
        rewindCandidateIndices = null;
        buffersAllocated = false;
        activeCount = 0;
    }

    private void SetupAudioSources()
    {
        if (audioSource == null)
            audioSource = GetComponent<AudioSource>();

        if (weakPointAudioSource == null)
        {
            weakPointAudioSource = gameObject.AddComponent<AudioSource>();
            weakPointAudioSource.playOnAwake = false;
            weakPointAudioSource.spatialBlend = audioSource != null ? audioSource.spatialBlend : 0f;
            weakPointAudioSource.pitch = 1.35f;
        }

        if (armourAudioSource == null)
        {
            armourAudioSource = gameObject.AddComponent<AudioSource>();
            armourAudioSource.playOnAwake = false;
            armourAudioSource.spatialBlend = audioSource != null ? audioSource.spatialBlend : 0f;
            armourAudioSource.pitch = 0.72f;
        }
    }

    private static void PlayAudio(AudioSource source, AudioClip clip)
    {
        if (source != null && clip != null)
            source.PlayOneShot(clip);
    }

    [BurstCompile]
    private struct UpdateTargetsJob : IJobParallelForTransform
    {
        public NativeArray<TargetSimState> states;
        public float dt;

        public void Execute(int index, TransformAccess transform)
        {
            TargetSimState s = states[index];
            s.elapsedTime += dt;
            float t = s.elapsedTime;

            float3 moveOffset = float3.zero;

            switch (s.behaviourType)
            {
                case 0: // Strafe: constant-speed ping-pong along lateral track
                {
                    float period = math.max(0.1f, 4f * math.max(0.1f, s.paramA) / math.max(0.1f, s.paramB));
                    float u = math.frac((t + s.phaseOffset) / period);
                    float tri = 1f - 2f * math.abs(u - 0.5f); // [0..1..0]
                    float lateral = (tri * 2f - 1f) * s.paramA;
                    moveOffset = s.rightAxis * lateral;
                    break;
                }

                case 1: // PopUp: rise from cover, hold exposed, retreat, stay hidden
                {
                    float riseDur = math.max(0.05f, s.paramB);
                    float visDur = math.max(0.05f, s.paramC);
                    float hidDur = math.max(0.05f, s.paramD);
                    float cycle = 2f * riseDur + visDur + hidDur;
                    float cycleTime = math.fmod(t + s.phaseOffset * 0.25f, cycle);

                    float factor;
                    if (cycleTime < riseDur)
                    {
                        float p = cycleTime / riseDur;
                        factor = p * p * (3f - 2f * p); // smoothstep rise
                    }
                    else if (cycleTime < riseDur + visDur)
                    {
                        factor = 1f;
                    }
                    else if (cycleTime < 2f * riseDur + visDur)
                    {
                        float p = 1f - (cycleTime - riseDur - visDur) / riseDur;
                        factor = p * p * (3f - 2f * p); // smoothstep retreat
                    }
                    else
                    {
                        factor = 0f;
                    }

                    moveOffset = s.upAxis * ((factor - 1f) * s.paramA);
                    break;
                }

                case 2: // ZigZag: irregular multi-frequency lateral & vertical weave
                {
                    float wt = t * s.paramB + s.phaseOffset;
                    float lateralWave = 0.58f * math.sin(wt)
                                      + 0.29f * math.sin(wt * 2.37f + 1.1f)
                                      + 0.13f * math.cos(wt * 3.91f + 0.4f);
                    float vertWave = math.sin(wt * 1.73f + 0.7f);
                    moveOffset = s.rightAxis * (lateralWave * s.paramA)
                               + s.upAxis * (vertWave * s.paramC);
                    break;
                }

                case 3: // Armoured: slow heavy lateral pace
                {
                    float sway = math.sin(t * s.paramB + s.phaseOffset) * s.paramA;
                    moveOffset = s.rightAxis * sway;
                    break;
                }
            }

            float decay = math.exp(-math.max(1f, s.staggerRecoverySpeed) * dt);
            s.staggerAngle *= decay;
            s.knockbackAmount *= decay;
            states[index] = s;

            transform.position = s.basePosition + moveOffset + s.knockbackDir * s.knockbackAmount;
            transform.rotation = math.mul(s.baseRotation, quaternion.AxisAngle(new float3(1f, 0f, 0f), math.radians(s.staggerAngle)));
        }
    }

    [BurstCompile]
    private struct CaptureHistoryTransformsJob : IJobParallelForTransform
    {
        [ReadOnly] public int writeBaseIndex;
        [ReadOnly] public int activeCount;

        [NativeDisableParallelForRestriction] public NativeArray<float3> historyPositions;
        [NativeDisableParallelForRestriction] public NativeArray<quaternion> historyRotations;
        [NativeDisableParallelForRestriction] public NativeArray<float3> presentPositions;
        [NativeDisableParallelForRestriction] public NativeArray<quaternion> presentRotations;

        public void Execute(int index, TransformAccess transform)
        {
            if (index >= activeCount)
                return;

            float3 pos = transform.position;
            quaternion rot = transform.rotation;
            historyPositions[writeBaseIndex + index] = pos;
            historyRotations[writeBaseIndex + index] = rot;
            presentPositions[index] = pos;
            presentRotations[index] = rot;
        }
    }

    [BurstCompile]
    private struct CapturePresentTransformsJob : IJobParallelForTransform
    {
        [ReadOnly] public int activeCount;

        [NativeDisableParallelForRestriction] public NativeArray<float3> presentPositions;
        [NativeDisableParallelForRestriction] public NativeArray<quaternion> presentRotations;

        public void Execute(int index, TransformAccess transform)
        {
            if (index >= activeCount)
                return;

            presentPositions[index] = transform.position;
            presentRotations[index] = transform.rotation;
        }
    }

    [BurstCompile]
    private struct RewindAndBroadphaseCullJob : IJobParallelFor
    {
        [ReadOnly] public int slotABase;
        [ReadOnly] public int slotBBase;
        [ReadOnly] public float tAlpha;
        [ReadOnly] public byte cullByTrajectory;
        [ReadOnly] public float3 segP0;
        [ReadOnly] public float3 segP1;
        [ReadOnly] public float3 segP2;
        [ReadOnly] public float3 segP3;
        [ReadOnly] public float3 segP4;

        [ReadOnly] public NativeArray<float3> historyPositions;
        [ReadOnly] public NativeArray<quaternion> historyRotations;
        [ReadOnly] public NativeArray<float3> presentPositions;
        [ReadOnly] public NativeArray<TargetSimState> states;

        public NativeArray<float3> rewoundPositions;
        public NativeArray<quaternion> rewoundRotations;
        public NativeArray<byte> candidateMask;

        public void Execute(int index)
        {
            float3 posA = historyPositions[slotABase + index];
            quaternion rotA = historyRotations[slotABase + index];
            float3 posB = historyPositions[slotBBase + index];
            quaternion rotB = historyRotations[slotBBase + index];

            float3 rewoundPos = math.lerp(posA, posB, tAlpha);
            if (math.dot(rotA.value, rotB.value) < 0f)
                rotB.value = -rotB.value;
            quaternion rewoundRot = math.nlerp(rotA, rotB, tAlpha);

            rewoundPositions[index] = rewoundPos;
            rewoundRotations[index] = rewoundRot;

            if (cullByTrajectory == 0)
            {
                candidateMask[index] = 1;
                return;
            }

            float radius = math.max(0.6f, states[index].boundingRadius);
            float rSq = radius * radius;
            float3 presentPos = presentPositions[index];

            float minDistRewound = MinDistSqTo4Segments(rewoundPos, segP0, segP1, segP2, segP3, segP4);
            if (minDistRewound <= rSq)
            {
                candidateMask[index] = 1;
                return;
            }

            float minDistPresent = MinDistSqTo4Segments(presentPos, segP0, segP1, segP2, segP3, segP4);
            candidateMask[index] = minDistPresent <= rSq ? (byte)1 : (byte)0;
        }

        private static float MinDistSqTo4Segments(float3 p, float3 a, float3 b, float3 c, float3 d, float3 e)
        {
            float m = DistSqPointSegment(p, a, b);
            m = math.min(m, DistSqPointSegment(p, b, c));
            m = math.min(m, DistSqPointSegment(p, c, d));
            m = math.min(m, DistSqPointSegment(p, d, e));
            return m;
        }

        private static float DistSqPointSegment(float3 p, float3 a, float3 b)
        {
            float3 ab = b - a;
            float lenSq = math.lengthsq(ab);
            if (lenSq <= 1e-8f)
                return math.lengthsq(p - a);
            float t = math.saturate(math.dot(p - a, ab) / lenSq);
            float3 proj = a + ab * t;
            return math.lengthsq(p - proj);
        }
    }

    [BurstCompile]
    private struct AnalyticalRewindHitJob : IJobParallelFor
    {
        [ReadOnly] public int slotABase;
        [ReadOnly] public int slotBBase;
        [ReadOnly] public float tAlpha;
        [ReadOnly] public int collisionLayerMask;
        [ReadOnly] public float maxDistanceCutoff;
        [ReadOnly] public float3 sp0, sp1, sp2, sp3, sp4, sp5, sp6, sp7, sp8;
        [ReadOnly] public float d0, d1, d2, d3, d4, d5, d6, d7;

        [ReadOnly] public NativeArray<float3> historyPositions;
        [ReadOnly] public NativeArray<quaternion> historyRotations;
        [ReadOnly] public NativeArray<TargetSimState> states;
        [ReadOnly] public NativeArray<RewindZoneShape> zoneShapes;
        [ReadOnly] public NativeArray<int> zoneCounts;

        [WriteOnly] public NativeArray<AnalyticalTargetHit> hitResults;

        public void Execute(int index)
        {
            AnalyticalTargetHit result = default;

            float3 posA = historyPositions[slotABase + index];
            quaternion rotA = historyRotations[slotABase + index];
            float3 posB = historyPositions[slotBBase + index];
            quaternion rotB = historyRotations[slotBBase + index];

            float3 rewoundPos = math.lerp(posA, posB, tAlpha);
            if (math.dot(rotA.value, rotB.value) < 0f)
                rotB.value = -rotB.value;
            quaternion rewoundRot = math.nlerp(rotA, rotB, tAlpha);

            float radius = math.max(0.6f, states[index].boundingRadius);
            float rSq = radius * radius;
            float minBroadSq = math.min(
                DistSqPtSeg(rewoundPos, sp0, sp4),
                DistSqPtSeg(rewoundPos, sp4, sp8));

            if (minBroadSq > rSq)
            {
                hitResults[index] = result;
                return;
            }

            result.candidatePassed = 1;
            int zCount = zoneCounts[index];
            int baseZ = index * MaxZonesPerTarget;
            float bestDist = maxDistanceCutoff > 0f ? maxDistanceCutoff : float.MaxValue;

            for (int seg = 0; seg < 8; seg++)
            {
                GetSegment(seg, out float3 sa, out float3 sb, out float baseDist);
                if (baseDist >= bestDist)
                    break;

                float segLen = math.distance(sa, sb);
                if (segLen <= 1e-5f)
                    continue;

                if (DistSqPtSeg(rewoundPos, sa, sb) > rSq)
                    continue;

                float3 segDir = (sb - sa) / segLen;
                for (int z = 0; z < zCount; z++)
                {
                    RewindZoneShape shape = zoneShapes[baseZ + z];
                    if (shape.shapeType == 0 || (shape.layerMaskBit & collisionLayerMask) == 0)
                        continue;

                    if (IntersectSegmentWithShape(sa, sb, rewoundPos, rewoundRot, shape, out float tSeg, out float3 wPoint, out float3 wNorm))
                    {
                        float totalDist = baseDist + tSeg * segLen;
                        if (totalDist < bestDist)
                        {
                            bestDist = totalDist;
                            result.hit = 1;
                            result.zoneIndex = z;
                            result.pathDistance = totalDist;
                            result.worldPoint = wPoint;
                            result.worldNormal = wNorm;
                            result.impactDir = segDir;
                        }
                    }
                }
            }

            hitResults[index] = result;
        }

        private void GetSegment(int idx, out float3 a, out float3 b, out float cumD)
        {
            switch (idx)
            {
                case 0: a = sp0; b = sp1; cumD = d0; break;
                case 1: a = sp1; b = sp2; cumD = d1; break;
                case 2: a = sp2; b = sp3; cumD = d2; break;
                case 3: a = sp3; b = sp4; cumD = d3; break;
                case 4: a = sp4; b = sp5; cumD = d4; break;
                case 5: a = sp5; b = sp6; cumD = d5; break;
                case 6: a = sp6; b = sp7; cumD = d6; break;
                default: a = sp7; b = sp8; cumD = d7; break;
            }
        }

        private static bool IntersectSegmentWithShape(
            float3 sa,
            float3 sb,
            float3 targetPos,
            quaternion targetRot,
            RewindZoneShape shape,
            out float tHit,
            out float3 worldPoint,
            out float3 worldNormal)
        {
            tHit = 0f;
            worldPoint = default;
            worldNormal = new float3(0f, 1f, 0f);

            float3 colWorldPos = targetPos + math.mul(targetRot, shape.localPosFromRoot);
            quaternion colWorldRot = math.mul(targetRot, shape.localRotFromRoot);
            quaternion invRot = math.conjugate(colWorldRot);

            float3 sx = new float3(
                math.abs(shape.localScaleInRoot.x) > 1e-4f ? shape.localScaleInRoot.x : 1f,
                math.abs(shape.localScaleInRoot.y) > 1e-4f ? shape.localScaleInRoot.y : 1f,
                math.abs(shape.localScaleInRoot.z) > 1e-4f ? shape.localScaleInRoot.z : 1f);
            float3 invScale = 1f / sx;

            float3 la = math.mul(invRot, sa - colWorldPos) * invScale;
            float3 lb = math.mul(invRot, sb - colWorldPos) * invScale;
            float3 ld = lb - la;

            float3 localNorm = new float3(0f, 0f, 1f);
            bool hit = false;

            if (shape.shapeType == 1) // BoxCollider
            {
                float3 half = shape.sizeOrParams * 0.5f;
                float3 bMin = shape.center - half;
                float3 bMax = shape.center + half;
                hit = IntersectSegmentAABB(la, ld, bMin, bMax, out tHit, out localNorm);
            }
            else if (shape.shapeType == 2) // SphereCollider
            {
                hit = IntersectSegmentSphere(la - shape.center, ld, shape.sizeOrParams.x, out tHit, out localNorm);
            }
            else if (shape.shapeType == 3) // CapsuleCollider
            {
                float r = shape.sizeOrParams.x;
                float h = shape.sizeOrParams.y;
                int dir = (int)shape.sizeOrParams.z;
                float3 axis = dir == 0 ? new float3(1f, 0f, 0f) : (dir == 1 ? new float3(0f, 1f, 0f) : new float3(0f, 0f, 1f));
                float3 cA = shape.center - axis * h;
                float3 cB = shape.center + axis * h;
                hit = IntersectSegmentCapsule(la, ld, cA, cB, axis, r, out tHit, out localNorm);
            }

            if (!hit)
                return false;

            float3 localHit = la + ld * tHit;
            worldPoint = colWorldPos + math.mul(colWorldRot, localHit * sx);
            worldNormal = math.normalizesafe(math.mul(colWorldRot, localNorm * invScale), new float3(0f, 1f, 0f));
            return true;
        }

        private static bool IntersectSegmentAABB(float3 orig, float3 dir, float3 bMin, float3 bMax, out float tHit, out float3 norm)
        {
            tHit = 0f;
            float tmin = 0f;
            float tmax = 1f;
            int hitAxis = -1;
            float hitSign = 0f;
            norm = -math.normalizesafe(dir, new float3(0f, 0f, 1f));

            // X
            if (math.abs(dir.x) < 1e-8f)
            {
                if (orig.x < bMin.x || orig.x > bMax.x) return false;
            }
            else
            {
                float inv = 1f / dir.x;
                float t1 = (bMin.x - orig.x) * inv;
                float t2 = (bMax.x - orig.x) * inv;
                float sgn = -1f;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; sgn = 1f; }
                if (t1 > tmin) { tmin = t1; hitAxis = 0; hitSign = sgn; }
                if (t2 < tmax) tmax = t2;
                if (tmin > tmax) return false;
            }

            // Y
            if (math.abs(dir.y) < 1e-8f)
            {
                if (orig.y < bMin.y || orig.y > bMax.y) return false;
            }
            else
            {
                float inv = 1f / dir.y;
                float t1 = (bMin.y - orig.y) * inv;
                float t2 = (bMax.y - orig.y) * inv;
                float sgn = -1f;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; sgn = 1f; }
                if (t1 > tmin) { tmin = t1; hitAxis = 1; hitSign = sgn; }
                if (t2 < tmax) tmax = t2;
                if (tmin > tmax) return false;
            }

            // Z
            if (math.abs(dir.z) < 1e-8f)
            {
                if (orig.z < bMin.z || orig.z > bMax.z) return false;
            }
            else
            {
                float inv = 1f / dir.z;
                float t1 = (bMin.z - orig.z) * inv;
                float t2 = (bMax.z - orig.z) * inv;
                float sgn = -1f;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; sgn = 1f; }
                if (t1 > tmin) { tmin = t1; hitAxis = 2; hitSign = sgn; }
                if (t2 < tmax) tmax = t2;
                if (tmin > tmax) return false;
            }

            tHit = tmin;
            if (hitAxis == 0) norm = new float3(hitSign, 0f, 0f);
            else if (hitAxis == 1) norm = new float3(0f, hitSign, 0f);
            else if (hitAxis == 2) norm = new float3(0f, 0f, hitSign);
            return true;
        }

        private static bool IntersectSegmentSphere(float3 m, float3 d, float r, out float tHit, out float3 norm)
        {
            tHit = 0f;
            norm = new float3(0f, 1f, 0f);
            float a = math.dot(d, d);
            if (a <= 1e-9f) return false;
            float b = math.dot(m, d);
            float c = math.dot(m, m) - r * r;
            if (c <= 0f)
            {
                tHit = 0f;
                norm = math.normalizesafe(m, -math.normalizesafe(d));
                return true;
            }
            if (b > 0f) return false;
            float discr = b * b - a * c;
            if (discr < 0f) return false;
            float t = (-b - math.sqrt(discr)) / a;
            if (t < 0f || t > 1f) return false;
            tHit = t;
            norm = math.normalizesafe(m + d * t, new float3(0f, 1f, 0f));
            return true;
        }

        private static bool IntersectSegmentCapsule(float3 orig, float3 d, float3 p, float3 q, float3 axis, float r, out float tHit, out float3 norm)
        {
            tHit = 2f;
            norm = new float3(0f, 1f, 0f);
            bool hit = false;

            if (IntersectSegmentSphere(orig - p, d, r, out float tA, out float3 nA) && tA < tHit)
            { tHit = tA; norm = nA; hit = true; }
            if (IntersectSegmentSphere(orig - q, d, r, out float tB, out float3 nB) && tB < tHit)
            { tHit = tB; norm = nB; hit = true; }

            float3 ab = q - p;
            float3 m = orig - p;
            float abDotD = math.dot(ab, d);
            float abDotM = math.dot(ab, m);
            float abDotAb = math.dot(ab, ab);
            if (abDotAb > 1e-6f)
            {
                float a = abDotAb * math.dot(d, d) - abDotD * abDotD;
                if (a > 1e-8f)
                {
                    float b = abDotAb * math.dot(m, d) - abDotM * abDotD;
                    float c = abDotAb * (math.dot(m, m) - r * r) - abDotM * abDotM;
                    float discr = b * b - a * c;
                    if (discr >= 0f)
                    {
                        float t = (-b - math.sqrt(discr)) / a;
                        if (t >= 0f && t <= 1f && t < tHit)
                        {
                            float sProj = abDotM + t * abDotD;
                            if (sProj >= 0f && sProj <= abDotAb)
                            {
                                tHit = t;
                                float3 pt = orig + d * t;
                                float3 closest = p + ab * (sProj / abDotAb);
                                norm = math.normalizesafe(pt - closest, new float3(0f, 1f, 0f));
                                hit = true;
                            }
                        }
                    }
                }
            }

            return hit;
        }

        private static float DistSqPtSeg(float3 p, float3 a, float3 b)
        {
            float3 ab = b - a;
            float lenSq = math.lengthsq(ab);
            if (lenSq <= 1e-8f)
                return math.lengthsq(p - a);
            float t = math.saturate(math.dot(p - a, ab) / lenSq);
            float3 proj = a + ab * t;
            return math.lengthsq(p - proj);
        }
    }
}
