using System;
using System.Collections.Generic;
using Project.Core;
using Project.Multiplayer;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Profiling;
using UnityEngine;

namespace Project.Replay
{
    /// <summary>
    /// Records a rolling 30-second compact ring buffer of:
    /// - 20 Hz two-player VR head + dual-hand poses (local player + remote NetworkVRPoseSync)
    /// - Weapon fire events (origin, direction, speed, damage, timestamp, weapon type)
    /// - 5 Hz active target pose snapshots & target hit events
    /// Plays back translucent ghost players, pooled BulletVisual trajectories, ghost target overlays,
    /// and impact flashes as a non-invasive scrubbable overlay without touching live game state.
    /// </summary>
    public class ReplaySystemManager : MonoBehaviour
    {
        private static readonly ProfilerMarker SampleTickMarker = new ProfilerMarker("ReplaySystem.SampleTick");
        private static readonly ProfilerMarker RenderPlaybackMarker = new ProfilerMarker("ReplaySystem.RenderPlayback");
        [Header("Scene Dependencies (Auto-Resolved if Null)")]
        [SerializeField] private TargetManager targetManager;
        [SerializeField] private ProjectileSimulationManager projectileSimulationManager;
        [SerializeField] private NetworkRangeGameState rangeGameState;

        [Header("Recording Settings")]
        [Min(5f)] [SerializeField] private float rollingWindowSeconds = 30f;
        [Range(10f, 30f)] [SerializeField] private float poseSampleRateHz = 20f;
        [Range(2f, 15f)] [SerializeField] private float targetSampleRateHz = 5f;
        [SerializeField] private bool recordWhilePlayingBack = false;

        [Header("Playback Ghost Styling")]
        [SerializeField] private Color localGhostColor = new Color(0.20f, 0.85f, 1.0f, 0.42f);
        [SerializeField] private Color remoteGhostColor = new Color(0.95f, 0.45f, 1.0f, 0.42f);
        [SerializeField] private Color ghostBulletColor = new Color(0.30f, 0.96f, 1.0f, 0.90f);
        [SerializeField] private Color ghostTargetColor = new Color(0.45f, 0.90f, 1.0f, 0.25f);
        [SerializeField] private Color ghostHitFlashColor = new Color(1.0f, 0.92f, 0.25f, 0.72f);

        private ReplayRingRecorder recorder;

        // Zero-GC capture buffers
        private readonly TargetManager.ReplayActiveTargetInfo[] captureTargetBuffer = new TargetManager.ReplayActiveTargetInfo[64];
        private readonly TargetManager.ReplayActiveTargetInfo[] playbackTargetBuffer = new TargetManager.ReplayActiveTargetInfo[64];
        private readonly List<ReplayFireEvent> playbackFireScratch = new List<ReplayFireEvent>(64);
        private readonly List<ReplayTargetHitEvent> playbackHitScratch = new List<ReplayTargetHitEvent>(64);
        private readonly List<GunController> subscribedGuns = new List<GunController>(8);

        private Transform localHead;
        private CustomHand localLeftHand;
        private CustomHand localRightHand;

        private float simClock;
        private float nextPoseSampleTime;
        private float nextTargetSampleTime;
        private bool eventsSubscribed;

        // Playback state
        private bool isPlayingBack;
        private bool isPaused;
        private float playbackWindowStart;
        private float playbackWindowEnd;
        private float playbackCurrentTime;

        // Ghost pools & avatar visuals
        private Transform replayOverlayRoot;
        private GhostAvatarRig ghostRig0;
        private GhostAvatarRig ghostRig1;
        private ObjectPool<BulletVisual> ghostBulletPool;
        private readonly List<BulletVisual> activeGhostBullets = new List<BulletVisual>(64);
        private Mesh unitCubeMesh;
        private Mesh unitSphereMesh;
        private Mesh unitCapsuleMesh;
        private Material localGhostMat;
        private Material remoteGhostMat;
        private Material visorGhostMat;
        private Material ghostBulletMat;
        private Material ghostBulletTrailMat;
        private Material ghostTargetMat;
        private Material ghostHitFlashMat;

        private Transform[] ghostTargetMarkers;
        private Transform[] ghostHitMarkers;

        public bool IsPlayingBack => isPlayingBack;
        public bool IsPaused => isPaused;
        public float PlaybackDuration => Mathf.Max(0f, playbackWindowEnd - playbackWindowStart);
        public float PlaybackElapsed => Mathf.Max(0f, playbackCurrentTime - playbackWindowStart);
        public float PlaybackNormalized => PlaybackDuration > 1e-4f ? Mathf.Clamp01(PlaybackElapsed / PlaybackDuration) : 0f;
        public float PoseSampleRateHz => poseSampleRateHz;
        public float TargetSampleRateHz => targetSampleRateHz;
        public float RollingWindowSeconds => rollingWindowSeconds;
        public int ActiveGhostBulletCount => activeGhostBullets.Count;
        public int ActiveGhostTargetCount { get; private set; }
        public int ActiveGhostHitMarkerCount { get; private set; }
        public bool GhostPlayer0Visible => ghostRig0 != null && ghostRig0.root != null && ghostRig0.root.gameObject.activeSelf;
        public bool GhostPlayer1Visible => ghostRig1 != null && ghostRig1.root != null && ghostRig1.root.gameObject.activeSelf;

        public Transform GhostPlayer0HeadTransform => ghostRig0 != null ? ghostRig0.head : null;
        public Transform GhostPlayer1HeadTransform => ghostRig1 != null ? ghostRig1.head : null;

        public event Action ReplayStateChanged;

        private sealed class GhostAvatarRig
        {
            public Transform root;
            public Transform head;
            public Transform leftHand;
            public Transform rightHand;
        }

        public void SetDependencies(
            TargetManager tm,
            ProjectileSimulationManager sim,
            NetworkRangeGameState netState)
        {
            targetManager = tm;
            projectileSimulationManager = sim;
            rangeGameState = netState;
        }

        private void Awake()
        {
            ResolveDependencies();
            EnsureRecorderInitialized();
            EnsureOverlayVisualsCreated();
        }

        private void OnEnable()
        {
            SubscribeGameplayEvents();
        }

        private void OnDisable()
        {
            UnsubscribeGameplayEvents();
        }

        private void OnDestroy()
        {
            UnsubscribeGameplayEvents();
            recorder?.Dispose();
            recorder = null;

            if (unitCubeMesh != null) Destroy(unitCubeMesh);
            if (unitSphereMesh != null) Destroy(unitSphereMesh);
            if (unitCapsuleMesh != null) Destroy(unitCapsuleMesh);
            if (localGhostMat != null) Destroy(localGhostMat);
            if (remoteGhostMat != null) Destroy(remoteGhostMat);
            if (visorGhostMat != null) Destroy(visorGhostMat);
            if (ghostBulletMat != null) Destroy(ghostBulletMat);
            if (ghostBulletTrailMat != null) Destroy(ghostBulletTrailMat);
            if (ghostTargetMat != null) Destroy(ghostTargetMat);
            if (ghostHitFlashMat != null) Destroy(ghostHitFlashMat);
        }

        private void Update()
        {
            EnsureRecorderInitialized();

            if (!eventsSubscribed)
                SubscribeGameplayEvents();

            // Advance recording unless paused for review and background recording is disabled
            if (!isPlayingBack || recordWhilePlayingBack)
            {
                using (SampleTickMarker.Auto())
                {
                    simClock += Time.deltaTime;
                    SampleRecordingTick(simClock);
                }
            }

            if (isPlayingBack)
            {
                using (RenderPlaybackMarker.Auto())
                {
                    if (!isPaused)
                    {
                        playbackCurrentTime += Time.deltaTime;
                        if (playbackCurrentTime > playbackWindowEnd)
                            playbackCurrentTime = playbackWindowStart; // seamless loop until stopped
                    }

                    RenderPlaybackAtTime(playbackCurrentTime);
                }
            }
        }

        public void RecordManualSample(
            float timestamp,
            bool p0Active, in UnpackedRigPose p0,
            bool p1Active, in UnpackedRigPose p1)
        {
            EnsureRecorderInitialized();
            simClock = Mathf.Max(simClock, timestamp);
            recorder.RecordPoseFrame(timestamp, p0Active, p0, p1Active, p1);
        }

        public void RecordManualFireEvent(
            float timestamp,
            byte shooterSlot,
            byte weaponId,
            Vector3 origin,
            Vector3 direction,
            float speed,
            float damage)
        {
            EnsureRecorderInitialized();
            simClock = Mathf.Max(simClock, timestamp);
            recorder.RecordFireEvent(timestamp, shooterSlot, weaponId, origin, direction, speed, damage);
        }

        public void RecordManualTargetFrame(float timestamp, TargetManager.ReplayActiveTargetInfo[] targets, int count)
        {
            EnsureRecorderInitialized();
            simClock = Mathf.Max(simClock, timestamp);
            recorder.RecordTargetSnapshotFrame(timestamp, targets, count);
        }

        public void ClearRecording()
        {
            StopPlayback();
            EnsureRecorderInitialized();
            recorder.Clear();
            simClock = 0f;
            nextPoseSampleTime = 0f;
            nextTargetSampleTime = 0f;
            ReplayStateChanged?.Invoke();
        }

        public ReplayDataRateReport GetDataRateReport()
        {
            EnsureRecorderInitialized();
            return recorder.ComputeDataRateReport();
        }

        public bool StartPlayback()
        {
            EnsureRecorderInitialized();
            EnsureOverlayVisualsCreated();

            recorder.GetWindowRange(out float startT, out float endT);
            if (endT - startT <= 0.01f)
            {
                // Capture an immediate baseline sample so a newly loaded scene still reports valid state safely
                SampleRecordingTick(simClock);
                recorder.GetWindowRange(out startT, out endT);
            }

            playbackWindowStart = startT;
            playbackWindowEnd = Mathf.Max(startT + 0.05f, endT);
            playbackCurrentTime = playbackWindowStart;
            isPlayingBack = true;
            isPaused = false;

            if (replayOverlayRoot != null)
                replayOverlayRoot.gameObject.SetActive(true);

            RenderPlaybackAtTime(playbackCurrentTime);
            ReplayStateChanged?.Invoke();
            return true;
        }

        public void StopPlayback()
        {
            isPlayingBack = false;
            isPaused = false;
            HideAllPlaybackVisuals();
            ReplayStateChanged?.Invoke();
        }

        public void TogglePlayPause()
        {
            if (!isPlayingBack)
            {
                StartPlayback();
                return;
            }

            isPaused = !isPaused;
            ReplayStateChanged?.Invoke();
        }

        public void SetPaused(bool paused)
        {
            if (!isPlayingBack && !paused)
            {
                StartPlayback();
                return;
            }

            isPaused = paused;
            ReplayStateChanged?.Invoke();
        }

        public void ScrubNormalized(float normalized01)
        {
            if (!isPlayingBack)
                StartPlayback();

            float clamped = Mathf.Clamp01(normalized01);
            playbackCurrentTime = Mathf.Lerp(playbackWindowStart, playbackWindowEnd, clamped);
            RenderPlaybackAtTime(playbackCurrentTime);
            ReplayStateChanged?.Invoke();
        }

        private void SampleRecordingTick(float currentTime)
        {
            float poseInterval = 1f / Mathf.Max(1f, poseSampleRateHz);
            if (currentTime >= nextPoseSampleTime)
            {
                nextPoseSampleTime = currentTime + poseInterval;

                bool p0Active = TrySampleLocalPlayerPose(out UnpackedRigPose p0Pose);
                bool p1Active = TrySampleRemotePlayerPose(out UnpackedRigPose p1Pose);
                recorder.RecordPoseFrame(currentTime, p0Active, p0Pose, p1Active, p1Pose);
            }

            float targetInterval = 1f / Mathf.Max(1f, targetSampleRateHz);
            if (currentTime >= nextTargetSampleTime)
            {
                nextTargetSampleTime = currentTime + targetInterval;
                if (targetManager != null)
                {
                    int count = targetManager.CopyActiveTargetsInfoNoAlloc(captureTargetBuffer);
                    recorder.RecordTargetSnapshotFrame(currentTime, captureTargetBuffer, count);
                }
            }
        }

        private bool TrySampleLocalPlayerPose(out UnpackedRigPose pose)
        {
            ResolveLocalPlayerRig();
            if (localHead == null && localLeftHand == null && localRightHand == null)
            {
                pose = default;
                return false;
            }

            pose = new UnpackedRigPose
            {
                headPosition = localHead != null ? localHead.position : new Vector3(0f, 1.6f, 0f),
                headRotation = localHead != null ? localHead.rotation : Quaternion.identity,
                leftHandPosition = localLeftHand != null ? localLeftHand.transform.position : Vector3.zero,
                leftHandRotation = localLeftHand != null ? localLeftHand.transform.rotation : Quaternion.identity,
                rightHandPosition = localRightHand != null ? localRightHand.transform.position : Vector3.zero,
                rightHandRotation = localRightHand != null ? localRightHand.transform.rotation : Quaternion.identity,
                leftGrip = localLeftHand != null ? localLeftHand.GripValue : 0f,
                rightGrip = localRightHand != null ? localRightHand.GripValue : 0f
            };
            return true;
        }

        private bool TrySampleRemotePlayerPose(out UnpackedRigPose pose)
        {
            List<NetworkVRPoseSync> syncs = NetworkVRPoseSync.ActiveSyncInstances;
            for (int i = 0; i < syncs.Count; i++)
            {
                NetworkVRPoseSync sync = syncs[i];
                if (sync == null || !sync.IsSpawned || sync.IsOwner)
                    continue;

                VRPlayerPoseState remote = sync.LatestPose;
                pose = new UnpackedRigPose
                {
                    headPosition = remote.headPosition,
                    headRotation = remote.headRotation,
                    leftHandPosition = remote.leftHandPosition,
                    leftHandRotation = remote.leftHandRotation,
                    rightHandPosition = remote.rightHandPosition,
                    rightHandRotation = remote.rightHandRotation,
                    leftGrip = remote.leftGrip,
                    rightGrip = remote.rightGrip
                };
                return true;
            }

            pose = default;
            return false;
        }

        private void RenderPlaybackAtTime(float queryTime)
        {
            // 1. Interpolated ghost players
            if (recorder.SampleInterpolatedPoses(queryTime, out bool p0Valid, out UnpackedRigPose p0Pose, out bool p1Valid, out UnpackedRigPose p1Pose))
            {
                ApplyGhostRigPose(ghostRig0, p0Valid, p0Pose);
                ApplyGhostRigPose(ghostRig1, p1Valid, p1Pose);
            }
            else
            {
                ApplyGhostRigPose(ghostRig0, false, default);
                ApplyGhostRigPose(ghostRig1, false, default);
            }

            // 2. Deterministic ghost projectile trajectories using ProjectileSimulationManager.StepBallisticState
            ReturnAllActiveGhostBullets();
            recorder.CopyFireEventsInTimeRange(queryTime - 2.5f, queryTime, playbackFireScratch);

            Vector3 gravityVec = projectileSimulationManager != null ? projectileSimulationManager.Gravity : new Vector3(0f, -9.81f, 0f);
            Vector3 windVec = projectileSimulationManager != null ? projectileSimulationManager.WindForce : Vector3.zero;
            float stepDt = Mathf.Max(0.005f, Time.fixedDeltaTime);

            for (int i = 0; i < playbackFireScratch.Count; i++)
            {
                ReplayFireEvent ev = playbackFireScratch[i];
                float age = queryTime - ev.timestamp;
                if (age < 0f || age > ev.duration)
                    continue;

                EvaluateDeterministicTrajectory(
                    ev.origin,
                    ReplayCompactCodec.UnpackDirection(ev.packedDirection),
                    ev.muzzleSpeed,
                    age,
                    stepDt,
                    gravityVec,
                    windVec,
                    out Vector3 pos,
                    out Vector3 vel);

                BulletVisual bv = ghostBulletPool.Get();
                if (bv != null)
                {
                    Quaternion rot = vel.sqrMagnitude > 1e-5f ? Quaternion.LookRotation(vel.normalized, Vector3.up) : Quaternion.identity;
                    bv.OnSpawned(pos, rot);
                    activeGhostBullets.Add(bv);
                }
            }

            // 3. Interpolated ghost targets (non-colliding overlays)
            int targetCount = 0;
            if (recorder.SampleInterpolatedTargets(queryTime, playbackTargetBuffer, out int sampledCount))
                targetCount = Mathf.Min(sampledCount, ghostTargetMarkers.Length);

            for (int i = 0; i < ghostTargetMarkers.Length; i++)
            {
                Transform marker = ghostTargetMarkers[i];
                if (marker == null)
                    continue;

                if (i < targetCount)
                {
                    TargetManager.ReplayActiveTargetInfo info = playbackTargetBuffer[i];
                    marker.gameObject.SetActive(true);
                    marker.SetPositionAndRotation(info.position, info.rotation);
                    float s = 0.28f + 0.14f * Mathf.Clamp01(info.healthRatio);
                    marker.localScale = new Vector3(s, s * 1.4f, 0.08f);
                }
                else
                {
                    marker.gameObject.SetActive(false);
                }
            }
            ActiveGhostTargetCount = targetCount;

            // 4. Target impact hit flashes within 0.22s window
            recorder.CopyTargetHitEventsInTimeRange(queryTime - 0.22f, queryTime, playbackHitScratch);
            int hitVisibleCount = Mathf.Min(playbackHitScratch.Count, ghostHitMarkers.Length);
            for (int i = 0; i < ghostHitMarkers.Length; i++)
            {
                Transform hm = ghostHitMarkers[i];
                if (hm == null)
                    continue;

                if (i < hitVisibleCount)
                {
                    ReplayTargetHitEvent he = playbackHitScratch[i];
                    float age = Mathf.Clamp01((queryTime - he.timestamp) / 0.22f);
                    float radius = Mathf.Lerp(0.14f, 0.03f, age);
                    hm.gameObject.SetActive(true);
                    hm.position = new Vector3(
                        ReplayCompactCodec.DequantizeWorldCoord(he.hitPointX),
                        ReplayCompactCodec.DequantizeWorldCoord(he.hitPointY),
                        ReplayCompactCodec.DequantizeWorldCoord(he.hitPointZ));
                    hm.localScale = Vector3.one * radius;
                }
                else
                {
                    hm.gameObject.SetActive(false);
                }
            }
            ActiveGhostHitMarkerCount = hitVisibleCount;
        }

        private static void EvaluateDeterministicTrajectory(
            Vector3 origin,
            Vector3 direction,
            float speed,
            float elapsed,
            float stepDt,
            Vector3 gravity,
            Vector3 wind,
            out Vector3 outPos,
            out Vector3 outVel)
        {
            Unity.Mathematics.float3 pos = origin;
            Unity.Mathematics.float3 vel = (Unity.Mathematics.float3)(direction.normalized * Mathf.Max(5f, speed));
            Unity.Mathematics.float3 g = gravity;
            Unity.Mathematics.float3 w = wind;

            float remaining = Mathf.Max(0f, elapsed);
            int maxSteps = 200;
            while (remaining > 1e-5f && maxSteps-- > 0)
            {
                float dt = Mathf.Min(stepDt, remaining);
                ProjectileSimulationManager.StepBallisticState(pos, vel, g, w, 0f, dt, out Unity.Mathematics.float3 nextPos, out Unity.Mathematics.float3 nextVel);
                pos = nextPos;
                vel = nextVel;
                remaining -= dt;
            }

            outPos = pos;
            outVel = vel;
        }

        private void EnsureRecorderInitialized()
        {
            if (recorder != null && recorder.IsAllocated)
                return;

            recorder = new ReplayRingRecorder(rollingWindowSeconds, poseSampleRateHz, targetSampleRateHz);
        }

        private void ResolveDependencies()
        {
            if (targetManager == null)
                targetManager = FindObjectOfType<TargetManager>();
            if (projectileSimulationManager == null)
                projectileSimulationManager = FindObjectOfType<ProjectileSimulationManager>();
            if (rangeGameState == null)
                rangeGameState = FindObjectOfType<NetworkRangeGameState>();

            ResolveLocalPlayerRig();
        }

        private void ResolveLocalPlayerRig()
        {
            if (localHead != null && localLeftHand != null && localRightHand != null)
                return;

            VRPlayerSettings settings = FindObjectOfType<VRPlayerSettings>();
            GameObject playerRoot = settings != null ? settings.gameObject : GameObject.Find("VR Player");
            if (playerRoot == null)
                return;

            if (localHead == null)
            {
                Camera cam = playerRoot.GetComponentInChildren<Camera>(true);
                if (cam != null)
                    localHead = cam.transform;
            }

            foreach (CustomHand h in playerRoot.GetComponentsInChildren<CustomHand>(true))
            {
                if (h.Side == CustomHand.HandSide.Left && localLeftHand == null)
                    localLeftHand = h;
                else if (h.Side == CustomHand.HandSide.Right && localRightHand == null)
                    localRightHand = h;
            }
        }

        private void SubscribeGameplayEvents()
        {
            if (eventsSubscribed)
                return;

            ResolveDependencies();
            GunController[] guns = FindObjectsOfType<GunController>(true);
            subscribedGuns.Clear();
            for (int i = 0; i < guns.Length; i++)
            {
                if (guns[i] != null)
                {
                    guns[i].ShotFired += OnLocalGunShotFired;
                    subscribedGuns.Add(guns[i]);
                }
            }

            if (targetManager != null)
                targetManager.TargetHitResolved += OnTargetHitResolved;

            if (rangeGameState != null)
                rangeGameState.RemoteShotReceived += OnRemoteShotReceived;

            eventsSubscribed = true;
        }

        private void UnsubscribeGameplayEvents()
        {
            if (!eventsSubscribed)
                return;

            for (int i = 0; i < subscribedGuns.Count; i++)
            {
                if (subscribedGuns[i] != null)
                    subscribedGuns[i].ShotFired -= OnLocalGunShotFired;
            }
            subscribedGuns.Clear();

            if (targetManager != null)
                targetManager.TargetHitResolved -= OnTargetHitResolved;

            if (rangeGameState != null)
                rangeGameState.RemoteShotReceived -= OnRemoteShotReceived;

            eventsSubscribed = false;
        }

        private void OnLocalGunShotFired(GunController.ShotFireRequest req)
        {
            if (isPlayingBack && !recordWhilePlayingBack)
                return;

            byte weaponId = 0;
            if (req.gun != null && req.gun.Definition != null &&
                req.gun.Definition.displayName != null &&
                req.gun.Definition.displayName.IndexOf("rifle", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                weaponId = 1;
            }

            recorder.RecordFireEvent(simClock, shooterSlot: 0, weaponId, req.origin, req.direction, req.speed, req.damage);
        }

        private void OnRemoteShotReceived(ulong shooterClientId, Vector3 origin, Vector3 direction, float speed, float damage)
        {
            if (isPlayingBack && !recordWhilePlayingBack)
                return;

            recorder.RecordFireEvent(simClock, shooterSlot: 1, weaponId: 0, origin, direction, speed, damage);
        }

        private void OnTargetHitResolved(TargetManager.TargetHitTelemetry hit)
        {
            if (isPlayingBack && !recordWhilePlayingBack)
                return;

            recorder.RecordTargetHitEvent(
                simClock,
                hit.targetInstanceId,
                hit.hitPoint,
                (byte)hit.zoneKind,
                hit.defeated,
                hit.appliedDamage);
        }

        private void EnsureOverlayVisualsCreated()
        {
            if (replayOverlayRoot != null)
                return;

            GameObject rootGo = new GameObject("ReplayGhostOverlay");
            rootGo.transform.SetParent(transform, false);
            replayOverlayRoot = rootGo.transform;

            unitCubeMesh = ExtractPrimitiveMesh(PrimitiveType.Cube);
            unitSphereMesh = ExtractPrimitiveMesh(PrimitiveType.Sphere);
            unitCapsuleMesh = ExtractPrimitiveMesh(PrimitiveType.Capsule);

            localGhostMat = CreateTransparentMaterial(localGhostColor);
            remoteGhostMat = CreateTransparentMaterial(remoteGhostColor);
            visorGhostMat = CreateTransparentMaterial(new Color(0.08f, 0.25f, 0.35f, 0.65f));
            ghostBulletMat = CreateTransparentMaterial(ghostBulletColor);
            ghostBulletTrailMat = CreateTransparentMaterial(new Color(ghostBulletColor.r, ghostBulletColor.g, ghostBulletColor.b, 0.55f));
            ghostTargetMat = CreateTransparentMaterial(ghostTargetColor);
            ghostHitFlashMat = CreateTransparentMaterial(ghostHitFlashColor);

            ghostRig0 = CreateGhostAvatarRig("GhostPlayer0_Local", localGhostMat, visorGhostMat);
            ghostRig1 = CreateGhostAvatarRig("GhostPlayer1_Remote", remoteGhostMat, visorGhostMat);

            GameObject bulletPoolGo = new GameObject("GhostBulletPool");
            bulletPoolGo.transform.SetParent(replayOverlayRoot, false);
            ghostBulletPool = new ObjectPool<BulletVisual>(
                () => CreateGhostBulletVisual(bulletPoolGo.transform),
                onGet: null,
                onRelease: bv => bv.OnDespawned(),
                rootTransform: bulletPoolGo.transform,
                initialCapacity: 32);

            ghostTargetMarkers = new Transform[64];
            GameObject targetPoolGo = new GameObject("GhostTargetMarkers");
            targetPoolGo.transform.SetParent(replayOverlayRoot, false);
            for (int i = 0; i < ghostTargetMarkers.Length; i++)
            {
                GameObject m = CreateNoColliderMeshObject($"GhostTarget_{i}", unitCubeMesh, ghostTargetMat, targetPoolGo.transform);
                m.SetActive(false);
                ghostTargetMarkers[i] = m.transform;
            }

            ghostHitMarkers = new Transform[16];
            GameObject hitPoolGo = new GameObject("GhostHitMarkers");
            hitPoolGo.transform.SetParent(replayOverlayRoot, false);
            for (int i = 0; i < ghostHitMarkers.Length; i++)
            {
                GameObject h = CreateNoColliderMeshObject($"GhostHit_{i}", unitSphereMesh, ghostHitFlashMat, hitPoolGo.transform);
                h.SetActive(false);
                ghostHitMarkers[i] = h.transform;
            }

            HideAllPlaybackVisuals();
        }

        private GhostAvatarRig CreateGhostAvatarRig(string name, Material bodyMat, Material visorMat)
        {
            GameObject rigGo = new GameObject(name);
            rigGo.layer = 2; // Ignore Raycast
            rigGo.transform.SetParent(replayOverlayRoot, false);

            GameObject headGo = CreateNoColliderMeshObject("GhostHead", unitCapsuleMesh, bodyMat, rigGo.transform);
            headGo.transform.localScale = new Vector3(0.21f, 0.135f, 0.23f);

            GameObject visorGo = CreateNoColliderMeshObject("GhostVisor", unitCubeMesh, visorMat, headGo.transform);
            visorGo.transform.localPosition = new Vector3(0f, 0.12f, 0.38f);
            visorGo.transform.localScale = new Vector3(0.75f, 0.34f, 0.35f);

            GameObject leftGo = CreateNoColliderMeshObject("GhostLeftHand", unitCubeMesh, bodyMat, rigGo.transform);
            leftGo.transform.localScale = new Vector3(0.088f, 0.048f, 0.145f);

            GameObject rightGo = CreateNoColliderMeshObject("GhostRightHand", unitCubeMesh, bodyMat, rigGo.transform);
            rightGo.transform.localScale = new Vector3(0.088f, 0.048f, 0.145f);

            return new GhostAvatarRig
            {
                root = rigGo.transform,
                head = headGo.transform,
                leftHand = leftGo.transform,
                rightHand = rightGo.transform
            };
        }

        private BulletVisual CreateGhostBulletVisual(Transform parent)
        {
            GameObject go = new GameObject("GhostBulletVisual");
            go.layer = 2;
            go.transform.SetParent(parent, false);

            GameObject meshChild = CreateNoColliderMeshObject("Mesh", unitCubeMesh, ghostBulletMat, go.transform);
            meshChild.transform.localScale = new Vector3(0.015f, 0.015f, 0.12f);

            TrailRenderer tr = go.AddComponent<TrailRenderer>();
            tr.time = 0.09f;
            tr.startWidth = 0.014f;
            tr.endWidth = 0.002f;
            tr.minVertexDistance = 0.04f;
            tr.sharedMaterial = ghostBulletTrailMat;
            tr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            tr.receiveShadows = false;
            tr.emitting = true;

            return go.AddComponent<BulletVisual>();
        }

        private void ApplyGhostRigPose(GhostAvatarRig rig, bool visible, in UnpackedRigPose pose)
        {
            if (rig == null || rig.root == null)
                return;

            rig.root.gameObject.SetActive(visible);
            if (!visible)
                return;

            rig.head.SetPositionAndRotation(pose.headPosition, pose.headRotation);
            rig.leftHand.SetPositionAndRotation(pose.leftHandPosition, pose.leftHandRotation);
            rig.rightHand.SetPositionAndRotation(pose.rightHandPosition, pose.rightHandRotation);
        }

        private void ReturnAllActiveGhostBullets()
        {
            for (int i = 0; i < activeGhostBullets.Count; i++)
            {
                if (activeGhostBullets[i] != null)
                    ghostBulletPool.Release(activeGhostBullets[i]);
            }
            activeGhostBullets.Clear();
        }

        private void HideAllPlaybackVisuals()
        {
            ReturnAllActiveGhostBullets();
            if (ghostRig0 != null && ghostRig0.root != null) ghostRig0.root.gameObject.SetActive(false);
            if (ghostRig1 != null && ghostRig1.root != null) ghostRig1.root.gameObject.SetActive(false);

            if (ghostTargetMarkers != null)
            {
                for (int i = 0; i < ghostTargetMarkers.Length; i++)
                    if (ghostTargetMarkers[i] != null) ghostTargetMarkers[i].gameObject.SetActive(false);
            }
            if (ghostHitMarkers != null)
            {
                for (int i = 0; i < ghostHitMarkers.Length; i++)
                    if (ghostHitMarkers[i] != null) ghostHitMarkers[i].gameObject.SetActive(false);
            }

            ActiveGhostTargetCount = 0;
            ActiveGhostHitMarkerCount = 0;

            if (replayOverlayRoot != null)
                replayOverlayRoot.gameObject.SetActive(false);
        }

        private static GameObject CreateNoColliderMeshObject(string name, Mesh mesh, Material mat, Transform parent)
        {
            GameObject go = new GameObject(name);
            go.layer = 2;
            go.transform.SetParent(parent, false);
            MeshFilter mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;
            MeshRenderer mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go;
        }

        private static Mesh ExtractPrimitiveMesh(PrimitiveType type)
        {
            GameObject temp = GameObject.CreatePrimitive(type);
            Mesh m = Instantiate(temp.GetComponent<MeshFilter>().sharedMesh);
            Destroy(temp);
            return m;
        }

        private static Material CreateTransparentMaterial(Color color)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");

            Material mat = new Material(shader);
            mat.color = color;

            // Configure URP Transparent surface cleanly if properties exist
            if (mat.HasProperty("_Surface"))
                mat.SetFloat("_Surface", 1f);
            if (mat.HasProperty("_Blend"))
                mat.SetFloat("_Blend", 0f);
            if (mat.HasProperty("_SrcBlend"))
                mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (mat.HasProperty("_DstBlend"))
                mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (mat.HasProperty("_ZWrite"))
                mat.SetInt("_ZWrite", 0);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = 3000;
            return mat;
        }
    }
}
