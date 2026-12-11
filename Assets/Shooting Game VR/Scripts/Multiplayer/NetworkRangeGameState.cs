using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Profiling;
using UnityEngine;

namespace Project.Multiplayer
{
    /// <summary>
    /// Server-authoritative game state & lag-compensated hit resolver for 2-player LAN VR shooting.
    /// Synchronizes score, moving target simulation clock, pooled spawns/despawns, and late-join/reconnect snapshots.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class NetworkRangeGameState : NetworkBehaviour
    {
        private static readonly ProfilerMarker ServerHitResolutionMarker =
            new ProfilerMarker("NetworkRangeGameState.ServerHitResolution");
        private static readonly ProfilerMarker LagCompRewindMarker =
            new ProfilerMarker("NetworkRangeGameState.LagCompRewind");

        [Header("Scene References (Auto-Resolved if Unassigned)")]
        [SerializeField] private TargetManager targetManager;
        [SerializeField] private ProjectileSimulationManager projectileSimulationManager;

        [Header("Lag Compensation")]
        [Min(0.05f)] [SerializeField] private float maxRewindSeconds = 0.50f;
        [SerializeField] private float serverClockSyncInterval = 0.10f;

        public readonly NetworkVariable<int> AuthoritativeTotalHits =
            new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public readonly NetworkVariable<float> AuthoritativeTotalDamage =
            new NetworkVariable<float>(0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public readonly NetworkVariable<int> AuthoritativeTargetsDefeated =
            new NetworkVariable<int>(0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public readonly NetworkVariable<double> AuthoritativeSimTime =
            new NetworkVariable<double>(0.0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly List<TargetManager.TargetSnapshotRecord> snapshotBuffer =
            new List<TargetManager.TargetSnapshotRecord>(64);
        private readonly Dictionary<int, bool> pendingPredictedShots = new Dictionary<int, bool>(64);
        private readonly ulong[] singleTargetClientIds = new ulong[1];

        private int nextLocalShotId = 1;
        private double serverSimTime;
        private double localVisualSimTime;
        private float nextClockBroadcastTime;
        private bool serverEventsHooked;

        public double CurrentServerSimTime => IsServer ? serverSimTime : AuthoritativeSimTime.Value;
        public double CurrentClientVisualSimTime => IsServer ? serverSimTime : localVisualSimTime;

        public int ServerShotsProcessed { get; private set; }
        public int ServerHitsConfirmed { get; private set; }
        public int ServerHitsRejected { get; private set; }
        public int ClientPredictionsConfirmed { get; private set; }
        public int ClientPredictionsRejected { get; private set; }
        public int LateJoinSnapshotsSent { get; private set; }
        public int LateJoinSnapshotsReceived { get; private set; }
        public double LastRewindUsedSimTime { get; private set; }

        public event Action<int, bool> ClientShotPredictionResolved;
        public event Action<ulong, Vector3, Vector3, float, float> RemoteShotReceived;

        public void SetClockSyncInterval(float intervalSeconds)
        {
            serverClockSyncInterval = Mathf.Max(0.05f, intervalSeconds);
        }

        public void SetDependencies(TargetManager tm, ProjectileSimulationManager sim)
        {
            targetManager = tm;
            projectileSimulationManager = sim;
        }

        private void Awake()
        {
            ResolveDependencies();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            ResolveDependencies();

            serverSimTime = AuthoritativeSimTime.Value;
            localVisualSimTime = serverSimTime;

            if (targetManager != null)
                targetManager.SetMultiplayerState(IsServer, !IsServer);

            if (IsServer)
            {
                if (targetManager != null)
                {
                    AuthoritativeTotalHits.Value = targetManager.TotalHits;
                    AuthoritativeTotalDamage.Value = targetManager.TotalDamageDealt;
                    AuthoritativeTargetsDefeated.Value = targetManager.TargetsDefeated;
                }

                HookServerCallbacks();
            }
            else
            {
                AuthoritativeTotalHits.OnValueChanged += OnAuthoritativeScoreChanged;
                AuthoritativeTotalDamage.OnValueChanged += OnAuthoritativeFloatChanged;
                AuthoritativeTargetsDefeated.OnValueChanged += OnAuthoritativeScoreChanged;
                AuthoritativeSimTime.OnValueChanged += OnServerSimTimeUpdated;

                if (targetManager != null)
                {
                    targetManager.SetScoreTotals(
                        AuthoritativeTotalHits.Value,
                        AuthoritativeTotalDamage.Value,
                        AuthoritativeTargetsDefeated.Value);
                }
            }
        }

        public override void OnNetworkDespawn()
        {
            UnhookServerCallbacks();

            AuthoritativeTotalHits.OnValueChanged -= OnAuthoritativeScoreChanged;
            AuthoritativeTotalDamage.OnValueChanged -= OnAuthoritativeFloatChanged;
            AuthoritativeTargetsDefeated.OnValueChanged -= OnAuthoritativeScoreChanged;
            AuthoritativeSimTime.OnValueChanged -= OnServerSimTimeUpdated;

            if (targetManager != null)
                targetManager.SetMultiplayerState(false, false);

            pendingPredictedShots.Clear();
            base.OnNetworkDespawn();
        }

        private void OnDestroy()
        {
            UnhookServerCallbacks();
        }

        private void FixedUpdate()
        {
            if (!IsSpawned)
                return;

            ResolveDependencies();

            if (IsServer)
            {
                serverSimTime += Time.fixedDeltaTime;
                localVisualSimTime = serverSimTime;

                if (targetManager != null)
                    targetManager.CaptureHistoryFrame(serverSimTime);

                if (Time.unscaledTime >= nextClockBroadcastTime && targetManager != null)
                {
                    nextClockBroadcastTime = Time.unscaledTime + serverClockSyncInterval;
                    AuthoritativeSimTime.Value = serverSimTime;
                    if (targetManager.TryGetFirstActiveElapsedTime(out float firstElapsed))
                        SyncTargetClockClientRpc(firstElapsed, serverSimTime);
                }
            }
            else
            {
                localVisualSimTime += Time.fixedDeltaTime;
            }
        }

        public int RegisterLocalPredictedShot()
        {
            int id = nextLocalShotId++;
            if (pendingPredictedShots.Count > 128)
                pendingPredictedShots.Clear();
            pendingPredictedShots[id] = false;
            return id;
        }

        public void MarkLocalShotPredictedHit(int shotId)
        {
            if (pendingPredictedShots.ContainsKey(shotId))
                pendingPredictedShots[shotId] = true;
        }

        public void HandleServerShotSubmission(
            ulong shooterClientId,
            int clientShotId,
            Vector3 origin,
            Vector3 direction,
            float speed,
            float damage,
            int collisionLayerMask,
            int shooterRootInstanceId,
            double shooterVisualSimTime)
        {
            if (!IsServer)
                return;

            using (ServerHitResolutionMarker.Auto())
            {
                ResolveDependencies();
                ServerShotsProcessed++;

                bool confirmedHit = false;
                bool isPooledZone = false;
                int targetIdx = -1;
                int zoneIdx = -1;
                bool defeated = false;
                Vector3 hitPoint = origin + direction.normalized * 10f;
                Vector3 hitNormal = Vector3.up;
                Vector3 hitDir = direction.normalized;
                float impactDamage = damage;

                // Broadcast remote tracer so the other player sees this shot visually
                SpawnRemoteTracerClientRpc(shooterClientId, origin, direction, speed, damage, collisionLayerMask);

                if (projectileSimulationManager != null && targetManager != null)
                {
                    double currentSim = serverSimTime;
                    double clampedTime = Math.Min(Math.Max(shooterVisualSimTime, currentSim - maxRewindSeconds), currentSim);

                    ProjectileSimulationManager.ServerShotResult serverShot;
                    using (LagCompRewindMarker.Auto())
                    {
                        bool checkStaticEnv = (collisionLayerMask & ~(1 << 8)) != 0 || targetManager.StaticTargetCount > 0;
                        float staticMaxDist = float.MaxValue;
                        if (checkStaticEnv)
                        {
                            serverShot = projectileSimulationManager.ResolveServerShotSynchronously(
                                origin,
                                direction,
                                speed,
                                damage,
                                collisionLayerMask,
                                shooterRootInstanceId,
                                0.40f,
                                excludePooledTargets: true);
                            staticMaxDist = serverShot.maxTravelDistance;
                        }
                        else
                        {
                            serverShot = default;
                        }

                        if (targetManager.TryResolveAnalyticalRewindHit(
                                clampedTime,
                                origin,
                                direction,
                                speed,
                                projectileSimulationManager.Gravity,
                                projectileSimulationManager.WindForce,
                                projectileSimulationManager.AirDrag,
                                0.40f,
                                collisionLayerMask,
                                staticMaxDist,
                                out double appliedRewind,
                                out Collider rewoundCol,
                                out Vector3 rewoundPoint,
                                out Vector3 rewoundNormal,
                                out Vector3 rewoundDir))
                        {
                            LastRewindUsedSimTime = appliedRewind;
                            serverShot.hitTarget = true;
                            serverShot.hitCollider = rewoundCol;
                            serverShot.hitPoint = rewoundPoint;
                            serverShot.hitNormal = rewoundNormal;
                            serverShot.hitDirection = rewoundDir;
                            serverShot.impactDamage = damage;
                        }
                        else
                        {
                            LastRewindUsedSimTime = currentSim;
                        }
                    }

                    if (serverShot.hitTarget && serverShot.hitCollider != null &&
                        targetManager.TryDescribeHitCollider(serverShot.hitCollider, out isPooledZone, out targetIdx, out zoneIdx))
                    {
                        confirmedHit = true;
                        hitPoint = serverShot.hitPoint;
                        hitNormal = serverShot.hitNormal;
                        hitDir = serverShot.hitDirection;
                        impactDamage = serverShot.impactDamage;

                        int defeatedBefore = targetManager.TargetsDefeated;
                        targetManager.RegisterHit(serverShot.hitCollider, impactDamage, hitPoint, hitDir);
                        defeated = targetManager.TargetsDefeated > defeatedBefore;

                        AuthoritativeTotalHits.Value = targetManager.TotalHits;
                        AuthoritativeTotalDamage.Value = targetManager.TotalDamageDealt;
                        AuthoritativeTargetsDefeated.Value = targetManager.TargetsDefeated;

                        if (isPooledZone)
                        {
                            BroadcastPooledHitClientRpc(
                                targetIdx,
                                zoneIdx,
                                impactDamage,
                                hitDir,
                                AuthoritativeTotalHits.Value,
                                AuthoritativeTotalDamage.Value,
                                AuthoritativeTargetsDefeated.Value,
                                defeated);
                        }
                        else
                        {
                            BroadcastStaticHitClientRpc(
                                targetIdx,
                                impactDamage,
                                AuthoritativeTotalHits.Value,
                                AuthoritativeTotalDamage.Value,
                                AuthoritativeTargetsDefeated.Value);
                        }
                    }
                }

                if (confirmedHit)
                    ServerHitsConfirmed++;
                else
                    ServerHitsRejected++;

                singleTargetClientIds[0] = shooterClientId;
                ClientRpcParams shooterOnly = new ClientRpcParams
                {
                    Send = new ClientRpcSendParams { TargetClientIds = singleTargetClientIds }
                };
                NotifyShotOutcomeClientRpc(clientShotId, confirmedHit, AuthoritativeTotalHits.Value, shooterOnly);
            }
        }

        /// <summary>
        /// Spawns a synchronized moving target across host and connected clients (server only).
        /// </summary>
        public PooledTarget SpawnNetworkTarget(int prefabIndex, Vector3 position, Quaternion rotation, float phaseOffset = -1f)
        {
            if (!IsServer || targetManager == null)
                return null;

            return targetManager.SpawnTarget(prefabIndex, position, rotation, phaseOffset);
        }

        [ClientRpc]
        private void SpawnRemoteTracerClientRpc(
            ulong shooterClientId,
            Vector3 origin,
            Vector3 direction,
            float speed,
            float damage,
            int collisionLayerMask)
        {
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClientId == shooterClientId)
                return;

            RemoteShotReceived?.Invoke(shooterClientId, origin, direction, speed, damage);

            ResolveDependencies();
            if (projectileSimulationManager != null)
            {
                projectileSimulationManager.SpawnBullet(
                    origin,
                    direction,
                    speed,
                    damage,
                    collisionLayerMask,
                    shooterRootInstanceId: 0,
                    lifetime: 3f,
                    isPredictedOnly: true);
            }
        }

        [ClientRpc]
        private void BroadcastStaticHitClientRpc(
            int staticColliderIndex,
            float incomingDamage,
            int authoritativeHits,
            float authoritativeDamage,
            int authoritativeDefeated)
        {
            if (IsServer)
                return;

            ResolveDependencies();
            if (targetManager != null)
            {
                targetManager.ApplyAuthoritativeStaticHit(
                    staticColliderIndex,
                    incomingDamage,
                    authoritativeHits,
                    authoritativeDamage,
                    authoritativeDefeated);
            }
        }

        [ClientRpc]
        private void BroadcastPooledHitClientRpc(
            int activeTargetIndex,
            int hitZoneIndex,
            float incomingDamage,
            Vector3 hitDirection,
            int authoritativeHits,
            float authoritativeDamage,
            int authoritativeDefeated,
            bool defeatedThisHit)
        {
            if (IsServer)
                return;

            ResolveDependencies();
            if (targetManager != null)
            {
                targetManager.ApplyAuthoritativePooledHit(
                    activeTargetIndex,
                    hitZoneIndex,
                    incomingDamage,
                    hitDirection,
                    authoritativeHits,
                    authoritativeDamage,
                    authoritativeDefeated,
                    defeatedThisHit);
            }
        }

        [ClientRpc]
        private void NotifyShotOutcomeClientRpc(int clientShotId, bool confirmedHit, int serverTotalHits, ClientRpcParams clientRpcParams = default)
        {
            pendingPredictedShots.Remove(clientShotId);

            if (confirmedHit)
                ClientPredictionsConfirmed++;
            else
                ClientPredictionsRejected++;

            if (!IsServer && targetManager != null && targetManager.TotalHits != serverTotalHits)
            {
                targetManager.SetScoreTotals(
                    serverTotalHits,
                    AuthoritativeTotalDamage.Value,
                    AuthoritativeTargetsDefeated.Value);
            }

            ClientShotPredictionResolved?.Invoke(clientShotId, confirmedHit);
        }

        [ClientRpc]
        private void SyncTargetClockClientRpc(float serverFirstTargetElapsed, double serverSimTime)
        {
            if (IsServer)
                return;

            localVisualSimTime = serverSimTime;
            if (targetManager != null && targetManager.TryGetFirstActiveElapsedTime(out float localElapsed))
            {
                float drift = serverFirstTargetElapsed - localElapsed;
                if (Mathf.Abs(drift) > 0.03f)
                    targetManager.OffsetActiveElapsedTimes(drift);
            }
        }

        [ClientRpc]
        private void SyncTargetSpawnClientRpc(int prefabIndex, Vector3 pos, Quaternion rot, float phaseOffset)
        {
            if (IsServer)
                return;

            ResolveDependencies();
            if (targetManager != null)
                targetManager.SpawnTarget(prefabIndex, pos, rot, phaseOffset);
        }

        [ClientRpc]
        private void ApplyLateJoinSnapshotClientRpc(NetworkMatchSnapshot snapshot, ClientRpcParams clientRpcParams = default)
        {
            if (IsServer)
                return;

            ResolveDependencies();
            localVisualSimTime = snapshot.authoritativeSimTime;

            if (targetManager != null)
            {
                snapshotBuffer.Clear();
                if (snapshot.targets != null)
                {
                    for (int i = 0; i < snapshot.targets.Length; i++)
                    {
                        NetworkTargetSnapshotItem item = snapshot.targets[i];
                        snapshotBuffer.Add(new TargetManager.TargetSnapshotRecord
                        {
                            poolPrefabIndex = item.poolPrefabIndex,
                            basePosition = item.basePosition,
                            baseRotation = item.baseRotation,
                            phaseOffset = item.phaseOffset,
                            elapsedTime = item.elapsedTime,
                            health = item.health,
                            maxHealth = item.maxHealth,
                            flippedZoneMask = item.flippedZoneMask
                        });
                    }
                }

                targetManager.ApplyAuthoritativeSnapshot(
                    snapshotBuffer,
                    snapshot.totalHits,
                    snapshot.totalDamage,
                    snapshot.targetsDefeated);
            }

            LateJoinSnapshotsReceived++;
        }

        private void HookServerCallbacks()
        {
            if (serverEventsHooked)
                return;

            serverEventsHooked = true;
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback += OnServerClientConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback += OnServerClientDisconnected;
            }

            if (targetManager != null)
                targetManager.AuthoritativeTargetSpawned += OnServerTargetSpawned;
        }

        private void UnhookServerCallbacks()
        {
            if (!serverEventsHooked)
                return;

            serverEventsHooked = false;
            if (NetworkManager.Singleton != null)
            {
                NetworkManager.Singleton.OnClientConnectedCallback -= OnServerClientConnected;
                NetworkManager.Singleton.OnClientDisconnectCallback -= OnServerClientDisconnected;
            }

            if (targetManager != null)
                targetManager.AuthoritativeTargetSpawned -= OnServerTargetSpawned;
        }

        private void OnServerClientConnected(ulong clientId)
        {
            if (!IsServer || NetworkManager.Singleton == null || clientId == NetworkManager.ServerClientId)
                return;

            SendFullSnapshotToClient(clientId);
        }

        private void OnServerClientDisconnected(ulong clientId)
        {
            if (!IsServer)
                return;

            // Host keeps running seamlessly when remote client disconnects.
            Debug.Log($"[NetworkRangeGameState] Client {clientId} disconnected; host session remains active.");
        }

        private void OnServerTargetSpawned(PooledTarget target)
        {
            if (!IsServer || target == null || targetManager == null)
                return;

            if (targetManager.TryGetActiveTargetState(target, out TargetManager.TargetSimState state))
            {
                SyncTargetSpawnClientRpc(
                    target.PoolPrefabIndex,
                    state.basePosition,
                    state.baseRotation,
                    state.phaseOffset);
            }
        }

        public void SendFullSnapshotToClient(ulong clientId)
        {
            if (!IsServer)
                return;

            ResolveDependencies();
            NetworkMatchSnapshot payload = new NetworkMatchSnapshot
            {
                totalHits = AuthoritativeTotalHits.Value,
                totalDamage = AuthoritativeTotalDamage.Value,
                targetsDefeated = AuthoritativeTargetsDefeated.Value,
                authoritativeSimTime = IsServer ? serverSimTime : AuthoritativeSimTime.Value,
                targets = Array.Empty<NetworkTargetSnapshotItem>()
            };

            if (targetManager != null)
            {
                targetManager.ExportActiveTargetSnapshot(snapshotBuffer);
                NetworkTargetSnapshotItem[] arr = new NetworkTargetSnapshotItem[snapshotBuffer.Count];
                for (int i = 0; i < snapshotBuffer.Count; i++)
                {
                    TargetManager.TargetSnapshotRecord r = snapshotBuffer[i];
                    arr[i] = new NetworkTargetSnapshotItem
                    {
                        poolPrefabIndex = r.poolPrefabIndex,
                        basePosition = r.basePosition,
                        baseRotation = r.baseRotation,
                        phaseOffset = r.phaseOffset,
                        elapsedTime = r.elapsedTime,
                        health = r.health,
                        maxHealth = r.maxHealth,
                        flippedZoneMask = r.flippedZoneMask
                    };
                }
                payload.targets = arr;
            }

            ClientRpcParams targetOnly = new ClientRpcParams
            {
                Send = new ClientRpcSendParams { TargetClientIds = new[] { clientId } }
            };
            ApplyLateJoinSnapshotClientRpc(payload, targetOnly);
            LateJoinSnapshotsSent++;
        }

        private void OnAuthoritativeScoreChanged(int previousValue, int newValue)
        {
            if (IsServer || targetManager == null)
                return;

            targetManager.SetScoreTotals(
                AuthoritativeTotalHits.Value,
                AuthoritativeTotalDamage.Value,
                AuthoritativeTargetsDefeated.Value);
        }

        private void OnAuthoritativeFloatChanged(float previousValue, float newValue)
        {
            if (IsServer || targetManager == null)
                return;

            targetManager.SetScoreTotals(
                AuthoritativeTotalHits.Value,
                AuthoritativeTotalDamage.Value,
                AuthoritativeTargetsDefeated.Value);
        }

        private void OnServerSimTimeUpdated(double previousValue, double newValue)
        {
            if (IsServer)
                return;

            // Keep client visual sim time gently anchored to authoritative clock
            if (Math.Abs(newValue - localVisualSimTime) > 0.08)
                localVisualSimTime = newValue;
        }

        private void ResolveDependencies()
        {
            if (targetManager == null)
                targetManager = FindObjectOfType<TargetManager>();
            if (projectileSimulationManager == null)
                projectileSimulationManager = FindObjectOfType<ProjectileSimulationManager>();
        }
    }
}
