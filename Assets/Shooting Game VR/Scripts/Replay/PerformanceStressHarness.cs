#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Project.Multiplayer;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace Project.Replay
{
    /// <summary>
    /// Gated debug/profiling stress harness (Editor & Development Build only — excluded from Release builds).
    /// Deterministically spawns 300 active pooled targets on screen and sustains 500 simultaneous live bullets
    /// alongside networked server hit resolution, rolling replay capture, and exact per-frame ProfilerRecorder sampling.
    /// </summary>
    public class PerformanceStressHarness : MonoBehaviour
    {
        private TargetManager targetManager;
        private ProjectileSimulationManager projectileManager;
        private NetworkRangeGameState rangeGameState;

        private bool stressActive;
        private int targetLoadCount = 300;
        private int sustainedBulletCount = 500;
        private int nextServerShotTick;
        private int serverShotId = 9000;
        private Vector3 cameraAimBasePos = new Vector3(0f, 1.55f, 0.4f);

        private ProfilerRecorder mainThreadRecorder;
        private ProfilerRecorder gcAllocBytesRecorder;
        private ProfilerRecorder gcAllocCountRecorder;
        private ProfilerRecorder targetUpdateRecorder;
        private ProfilerRecorder targetHitRecorder;
        private ProfilerRecorder bulletFixedUpdateRecorder;
        private ProfilerRecorder bulletResolveHitsRecorder;
        private ProfilerRecorder bulletSyncVisualsRecorder;
        private ProfilerRecorder serverHitRecorder;
        private ProfilerRecorder lagRewindRecorder;
        private ProfilerRecorder replayTickRecorder;
        private bool recordersStarted;

        private bool collectingSamples;
        public readonly List<MarkerSnapshot> CollectedSamples = new List<MarkerSnapshot>(512);
        public readonly List<double> CollectedUnityDeltaMs = new List<double>(512);

        public bool IsStressActive => stressActive;
        public int TargetLoadCount => targetLoadCount;
        public int SustainedBulletCount => sustainedBulletCount;

        public void BeginSampleCollection()
        {
            EnsureRecordersStarted();
            CollectedSamples.Clear();
            CollectedUnityDeltaMs.Clear();
            collectingSamples = true;
        }

        public void StopSampleCollection()
        {
            collectingSamples = false;
        }

        private void LateUpdate()
        {
            if (!collectingSamples)
                return;

            CollectedUnityDeltaMs.Add(Time.unscaledDeltaTime * 1000.0);
            CollectedSamples.Add(ReadLatestFrameMetrics());
        }

        private void Awake()
        {
            ResolveDependencies();
        }

        private void OnDestroy()
        {
            DisposeRecorders();
        }

        private void ResolveDependencies()
        {
            if (targetManager == null)
                targetManager = FindObjectOfType<TargetManager>();
            if (projectileManager == null)
                projectileManager = FindObjectOfType<ProjectileSimulationManager>();
            if (rangeGameState == null)
                rangeGameState = FindObjectOfType<NetworkRangeGameState>();
        }

        public void EnsureRecordersStarted()
        {
            if (recordersStarted)
                return;

            mainThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread", 256);
            gcAllocBytesRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 256);
            gcAllocCountRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocation In Frame Count", 256);

            targetUpdateRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "TargetManager.BatchedUpdate", 256);
            targetHitRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "TargetManager.RegisterHit", 256);
            bulletFixedUpdateRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "ProjectileSimulation.FixedUpdate", 256);
            bulletResolveHitsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "ProjectileSimulation.ResolveHits", 256);
            bulletSyncVisualsRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "ProjectileSimulation.SyncVisuals", 256);
            serverHitRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "NetworkRangeGameState.ServerHitResolution", 256);
            lagRewindRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "NetworkRangeGameState.LagCompRewind", 256);
            replayTickRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Scripts, "ReplaySystem.SampleTick", 256);
            recordersStarted = true;
        }

        private void DisposeRecorders()
        {
            if (!recordersStarted)
                return;

            mainThreadRecorder.Dispose();
            gcAllocBytesRecorder.Dispose();
            gcAllocCountRecorder.Dispose();
            targetUpdateRecorder.Dispose();
            targetHitRecorder.Dispose();
            bulletFixedUpdateRecorder.Dispose();
            bulletResolveHitsRecorder.Dispose();
            bulletSyncVisualsRecorder.Dispose();
            serverHitRecorder.Dispose();
            lagRewindRecorder.Dispose();
            replayTickRecorder.Dispose();
            recordersStarted = false;
        }

        public void ActivateStressLoad(int targetCount = 300, int bulletCount = 500)
        {
            ResolveDependencies();
            EnsureRecordersStarted();
            if (rangeGameState != null)
                rangeGameState.SetClockSyncInterval(0.5f);

            targetLoadCount = targetCount;
            sustainedBulletCount = bulletCount;
            stressActive = true;

            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                mainCam.transform.position = new Vector3(0f, 1.8f, -1.5f);
                mainCam.transform.LookAt(new Vector3(0f, 3.2f, 18f));
                cameraAimBasePos = mainCam.transform.position;
            }

            if (targetManager != null && targetManager.ActiveTargetCount < targetLoadCount)
            {
                int needed = targetLoadCount - targetManager.ActiveTargetCount;
                int cols = 20;
                int rows = 15;
                int poolTypes = Mathf.Max(1, targetManager.PoolTypeCount);

                for (int i = 0; i < needed; i++)
                {
                    int col = i % cols;
                    int row = (i / cols) % rows;
                    int layer = i / (cols * rows);
                    float x = (col - (cols - 1) * 0.5f) * 1.15f;
                    float y = 1.0f + row * 0.72f;
                    float z = 14.0f + layer * 2.5f + (row % 2) * 0.8f;

                    int prefabIndex = i % poolTypes;
                    targetManager.SpawnTarget(prefabIndex, new Vector3(x, y, z), Quaternion.Euler(0f, 180f, 0f), (i * 0.17f) % 6.283f);
                }
            }

            TopUpBulletsToSustainedCount();
        }

        public void StopStressLoad()
        {
            stressActive = false;
        }

        private void FixedUpdate()
        {
            if (!stressActive)
                return;

            TopUpBulletsToSustainedCount();

            // Exercise server-authoritative lag-compensated rewind + hit resolution under full load
            nextServerShotTick++;
            if ((nextServerShotTick == 15 || nextServerShotTick == 45) && rangeGameState != null && rangeGameState.IsServer && rangeGameState.IsSpawned)
            {
                double visualTime = System.Math.Max(0.0, rangeGameState.CurrentServerSimTime - 0.08);
                Vector3 origin = cameraAimBasePos + new Vector3(0f, 0.4f, 0.5f);
                Vector3 dir = new Vector3(0f, 0.05f, 1f).normalized;
                rangeGameState.HandleServerShotSubmission(
                    Unity.Netcode.NetworkManager.ServerClientId,
                    serverShotId++,
                    origin,
                    dir,
                    320f,
                    25f,
                    1 << 8,
                    0,
                    visualTime);
            }
        }

        private void TopUpBulletsToSustainedCount()
        {
            if (projectileManager == null)
                return;

            int active = projectileManager.ActiveBulletCount;
            if (active >= sustainedBulletCount)
                return;

            int toSpawn = sustainedBulletCount - active;
            int targetLayerMask = (1 << 0) | (1 << 8);
            for (int i = 0; i < toSpawn; i++)
            {
                int slot = (active + i) % 500;
                float yaw = ((slot % 25) - 12) * 0.032f;
                float pitch = ((slot / 25) - 9) * 0.018f;
                Vector3 dir = new Vector3(yaw, pitch, 1f).normalized;
                Vector3 spawnPos = new Vector3((slot % 10 - 4.5f) * 0.35f, 1.5f + (slot / 100) * 0.15f, 1.2f);
                projectileManager.SpawnBullet(
                    spawnPos,
                    dir,
                    120f,
                    15f,
                    targetLayerMask,
                    shooterRootInstanceId: 0,
                    lifetime: 1.5f,
                    isPredictedOnly: true);
            }
        }

        public struct MarkerSnapshot
        {
            public double mainThreadMs;
            public long gcAllocBytes;
            public long gcAllocCount;
            public double targetUpdateMs;
            public double targetHitMs;
            public double bulletFixedMs;
            public double bulletResolveHitsMs;
            public double bulletSyncVisualsMs;
            public double serverHitMs;
            public double lagRewindMs;
            public double replayTickMs;
        }

        public MarkerSnapshot ReadLatestFrameMetrics()
        {
            EnsureRecordersStarted();
            return new MarkerSnapshot
            {
                mainThreadMs = LastMs(in mainThreadRecorder),
                gcAllocBytes = LastVal(in gcAllocBytesRecorder),
                gcAllocCount = LastVal(in gcAllocCountRecorder),
                targetUpdateMs = LastMs(in targetUpdateRecorder),
                targetHitMs = LastMs(in targetHitRecorder),
                bulletFixedMs = LastMs(in bulletFixedUpdateRecorder),
                bulletResolveHitsMs = LastMs(in bulletResolveHitsRecorder),
                bulletSyncVisualsMs = LastMs(in bulletSyncVisualsRecorder),
                serverHitMs = LastMs(in serverHitRecorder),
                lagRewindMs = LastMs(in lagRewindRecorder),
                replayTickMs = LastMs(in replayTickRecorder)
            };
        }

        private static double LastMs(in ProfilerRecorder rec)
        {
            return rec.Valid && rec.LastValue > 0 ? rec.LastValue * 1e-6 : 0.0;
        }

        private static long LastVal(in ProfilerRecorder rec)
        {
            return rec.Valid ? rec.LastValue : 0L;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CheckCommandLineStressCapture()
        {
            string rawLogOut = null;
            string reportOut = null;
            bool autoStress = false;

            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-autostresscapture", StringComparison.OrdinalIgnoreCase))
                    autoStress = true;
                else if (string.Equals(args[i], "-stressprofileout", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    rawLogOut = args[i + 1];
                else if (string.Equals(args[i], "-stressreportout", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    reportOut = args[i + 1];
            }

            if (!autoStress)
                return;

            GameObject go = new GameObject("PerformanceStressHarness");
            DontDestroyOnLoad(go);
            PerformanceStressHarness harness = go.AddComponent<PerformanceStressHarness>();
            harness.StartCoroutine(harness.RunStandaloneCaptureRoutine(rawLogOut, reportOut));
        }

        private IEnumerator RunStandaloneCaptureRoutine(string rawProfilePath, string reportPath)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
            UnityEngine.XR.XRSettings.enabled = false;
            var activeDisplays = new List<UnityEngine.XR.XRDisplaySubsystem>(2);
            SubsystemManager.GetInstances(activeDisplays);
            for (int d = 0; d < activeDisplays.Count; d++)
            {
                if (activeDisplays[d] != null && activeDisplays[d].running)
                    activeDisplays[d].Stop();
            }

            yield return null;
            yield return null;

            ResolveDependencies();
            EnsureRecordersStarted();
            if (rangeGameState != null)
                rangeGameState.SetClockSyncInterval(0.5f);

            NetworkLanSessionManager lanMgr = FindObjectOfType<NetworkLanSessionManager>();
            if (lanMgr != null)
                lanMgr.StartLanHost();

            // Wait for 2nd LAN player (standalone client) up to 15s
            float waitStart = Time.realtimeSinceStartup;
            while ((lanMgr == null || lanMgr.ConnectedClientCount < 2) && (Time.realtimeSinceStartup - waitStart) < 15f)
                yield return null;

            int clientsBaseline = lanMgr != null ? lanMgr.ConnectedClientCount : 1;

            // Pre-spawn baseline targets and run a brief warmup before opening binary .raw log
            if (targetManager != null && targetManager.ActiveTargetCount == 0)
            {
                targetManager.SpawnTarget(0, new Vector3(-2f, 2.0f, 12f), Quaternion.Euler(0f, 180f, 0f), 0f);
                targetManager.SpawnTarget(1, new Vector3(0f, 1.8f, 13f), Quaternion.Euler(0f, 180f, 0f), 0.7f);
                targetManager.SpawnTarget(2, new Vector3(2f, 2.1f, 12f), Quaternion.Euler(0f, 180f, 0f), 1.4f);
            }
            for (int pre = 0; pre < 10; pre++) yield return null;

            // Warm up Mono JIT & Burst analytical hit resolver paths once during scene init (before Profiler capture)
            if (rangeGameState != null && rangeGameState.IsServer && rangeGameState.IsSpawned)
            {
                rangeGameState.HandleServerShotSubmission(
                    Unity.Netcode.NetworkManager.ServerClientId,
                    serverShotId++,
                    new Vector3(0f, 2.0f, -1.0f),
                    Vector3.forward,
                    320f,
                    25f,
                    (1 << 0) | (1 << 8),
                    0,
                    System.Math.Max(0.0, rangeGameState.CurrentServerSimTime - 0.08));
                yield return null;
            }
            nextServerShotTick = 0;

            if (!string.IsNullOrEmpty(rawProfilePath))
            {
                string dir = Path.GetDirectoryName(rawProfilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);
                if (File.Exists(rawProfilePath))
                    File.Delete(rawProfilePath);

                Profiler.maxUsedMemory = 64 * 1024 * 1024;
                Profiler.logFile = rawProfilePath;
                Profiler.enableBinaryLog = true;
                Profiler.enabled = true;
            }

            // Phase A: Record ~55 normal baseline frames inside the 300-frame .raw window
            int capturedFrameOffset = 0;
            BeginSampleCollection();
            while (capturedFrameOffset < 55)
            {
                capturedFrameOffset++;
                yield return null;
            }
            StopSampleCollection();

            int baselineMidFrame = 28;
            List<double> baselineMainMs = new List<double>(CollectedSamples.Count);
            List<double> baselineDeltaMs = new List<double>(CollectedUnityDeltaMs);
            for (int i = 0; i < CollectedSamples.Count; i++)
                if (CollectedSamples[i].mainThreadMs > 0.05) baselineMainMs.Add(CollectedSamples[i].mainThreadMs);

            // Phase B: Activate full stress load (300 active targets + 500 simultaneous live bullets + 2nd player)
            ActivateStressLoad(300, 500);

            // Warmup 20 frames so initial pool spawns / shader setup settle cleanly
            for (int w = 0; w < 20; w++)
            {
                capturedFrameOffset++;
                yield return null;
            }

            int stressStartRelFrame = capturedFrameOffset;
            int maxTargets = 0;
            int maxBullets = 0;
            int maxClients = clientsBaseline;

            // Keep total recorded frames <= 265 (< 300) so ALL Baseline + Stress frames fit inside .raw
            BeginSampleCollection();
            while (capturedFrameOffset < 260)
            {
                capturedFrameOffset++;
                if (targetManager != null) maxTargets = Mathf.Max(maxTargets, targetManager.ActiveTargetCount);
                if (projectileManager != null) maxBullets = Mathf.Max(maxBullets, projectileManager.ActiveBulletCount);
                if (lanMgr != null) maxClients = Mathf.Max(maxClients, lanMgr.ConnectedClientCount);
                yield return null;
            }
            StopSampleCollection();
            int stressEndRelFrame = capturedFrameOffset - 1;

            if (!string.IsNullOrEmpty(rawProfilePath))
            {
                Profiler.enabled = false;
                yield return null;
                yield return null;
                Profiler.enableBinaryLog = false;
                Profiler.logFile = string.Empty;
                yield return null;
            }

            StopStressLoad();

            List<double> stressMainMs = new List<double>(CollectedSamples.Count);
            List<double> targetUpdMs = new List<double>(CollectedSamples.Count);
            List<double> targetHitMs = new List<double>(CollectedSamples.Count);
            List<double> bulletFixedMs = new List<double>(CollectedSamples.Count);
            List<double> bulletResolveMs = new List<double>(CollectedSamples.Count);
            List<double> bulletSyncMs = new List<double>(CollectedSamples.Count);
            List<double> serverHitMs = new List<double>(CollectedSamples.Count);
            List<double> lagRewindMs = new List<double>(CollectedSamples.Count);
            List<double> replayMs = new List<double>(CollectedSamples.Count);

            int zeroGcConsec = 0;
            int maxZeroGcConsec = 0;
            for (int i = 0; i < CollectedSamples.Count; i++)
            {
                MarkerSnapshot s = CollectedSamples[i];
                if (s.mainThreadMs > 0.05) stressMainMs.Add(s.mainThreadMs);
                targetUpdMs.Add(s.targetUpdateMs);
                targetHitMs.Add(s.targetHitMs);
                bulletFixedMs.Add(s.bulletFixedMs);
                bulletResolveMs.Add(s.bulletResolveHitsMs);
                bulletSyncMs.Add(s.bulletSyncVisualsMs);
                serverHitMs.Add(s.serverHitMs);
                lagRewindMs.Add(s.lagRewindMs);
                replayMs.Add(s.replayTickMs);

                if (s.gcAllocBytes == 0)
                {
                    zeroGcConsec++;
                    if (zeroGcConsec > maxZeroGcConsec) maxZeroGcConsec = zeroGcConsec;
                }
                else
                {
                    zeroGcConsec = 0;
                }
            }

            double avgStressMain = Avg(stressMainMs);
            double maxStressMain = Max(stressMainMs);
            double avgStressDelta = Avg(CollectedUnityDeltaMs);
            double worstStressDelta = Max(CollectedUnityDeltaMs);
            double avgBaselineMain = Avg(baselineMainMs);
            double avgBaselineDelta = Avg(baselineDeltaMs);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== STANDALONE DEVELOPMENT BUILD PERFORMANCE PROOF ===");
            sb.AppendLine($"MaxObservedActiveTargets: {maxTargets}");
            sb.AppendLine($"MaxObservedLiveBullets: {maxBullets}");
            sb.AppendLine($"MaxObservedLanClientsConnected: {maxClients}");
            sb.AppendLine($"LastRewindCulledCandidates: {(targetManager != null ? targetManager.LastRewindCandidateCount : -1)} / {maxTargets}");
            sb.AppendLine($"BaselineSampleFrames: {baselineDeltaMs.Count}");
            sb.AppendLine($"BaselineAvgMainThreadMs: {avgBaselineMain:F3} ms ({(avgBaselineMain > 0 ? 1000.0 / avgBaselineMain : 0):F2} FPS)");
            sb.AppendLine($"BaselineAvgFrameDeltaMs: {avgBaselineDelta:F3} ms ({(avgBaselineDelta > 0 ? 1000.0 / avgBaselineDelta : 0):F2} FPS)");
            sb.AppendLine($"StressSampleFrames: {CollectedDeltaCountOrSamples(CollectedUnityDeltaMs.Count)}");
            sb.AppendLine($"StressAvgMainThreadMs: {avgStressMain:F3} ms ({(avgStressMain > 0 ? 1000.0 / avgStressMain : 0):F2} FPS)");
            sb.AppendLine($"StressMaxMainThreadMs: {maxStressMain:F3} ms");
            sb.AppendLine($"StressAvgFrameDeltaMs: {avgStressDelta:F3} ms ({(avgStressDelta > 0 ? 1000.0 / avgStressDelta : 0):F2} FPS)");
            sb.AppendLine($"StressWorstFrameDeltaMs: {worstStressDelta:F3} ms");
            sb.AppendLine($"ConsecutiveZeroGcRecorderFrames: {maxZeroGcConsec}");
            sb.AppendLine($"RelativeFrames: baseline={baselineMidFrame}, stressStart={stressStartRelFrame}, stressEnd={stressEndRelFrame}");
            sb.AppendLine("--- Per-System Average ProfilerRecorder Timings ---");
            sb.AppendLine($"  TargetManager.BatchedUpdate:        {Avg(targetUpdMs):F4} ms (max {Max(targetUpdMs):F4} ms)");
            sb.AppendLine($"  TargetManager.RegisterHit:          {Avg(targetHitMs):F4} ms (max {Max(targetHitMs):F4} ms)");
            sb.AppendLine($"  ProjectileSimulation.FixedUpdate:   {Avg(bulletFixedMs):F4} ms (max {Max(bulletFixedMs):F4} ms)");
            sb.AppendLine($"  ProjectileSimulation.ResolveHits:   {Avg(bulletResolveMs):F4} ms (max {Max(bulletResolveMs):F4} ms)");
            sb.AppendLine($"  ProjectileSimulation.SyncVisuals:   {Avg(bulletSyncMs):F4} ms (max {Max(bulletSyncMs):F4} ms)");
            sb.AppendLine($"  NetworkRangeGameState.ServerHitRes: {Avg(serverHitMs):F4} ms (max {Max(serverHitMs):F4} ms)");
            sb.AppendLine($"  NetworkRangeGameState.LagCompRewind:{Avg(lagRewindMs):F4} ms (max {Max(lagRewindMs):F4} ms)");
            sb.AppendLine($"  ReplaySystem.SampleTick:            {Avg(replayMs):F4} ms (max {Max(replayMs):F4} ms)");
            sb.AppendLine($"RawBinaryProfilePath: {rawProfilePath}");

            if (!string.IsNullOrEmpty(reportPath))
            {
                string rdir = Path.GetDirectoryName(reportPath);
                if (!string.IsNullOrEmpty(rdir) && !Directory.Exists(rdir))
                    Directory.CreateDirectory(rdir);
                File.WriteAllText(reportPath, sb.ToString());
            }

            if (lanMgr != null)
                lanMgr.DisconnectSession();

            yield return null;
            Application.Quit(0);
        }

        private static int CollectedDeltaCountOrSamples(int count) => count;

        private static double Avg(List<double> list)
        {
            if (list == null || list.Count == 0) return 0.0;
            double s = 0.0;
            for (int i = 0; i < list.Count; i++) s += list[i];
            return s / list.Count;
        }

        private static double Max(List<double> list)
        {
            if (list == null || list.Count == 0) return 0.0;
            double m = double.MinValue;
            for (int i = 0; i < list.Count; i++) if (list[i] > m) m = list[i];
            return m;
        }
    }
}
#endif
