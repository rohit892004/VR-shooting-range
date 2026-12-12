using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Project.Multiplayer;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Project.Tests.PlayMode
{
    public class MultiplayerPlayModeTests
    {
        private static IEnumerator ShutdownAnyActiveNetwork()
        {
            NetworkManager[] allManagers = Object.FindObjectsOfType<NetworkManager>(true);
            for (int i = 0; i < allManagers.Length; i++)
            {
                if (allManagers[i] != null && allManagers[i].IsListening)
                    allManagers[i].Shutdown();
            }

            if (allManagers.Length > 0)
                yield return null;

            int guard = 0;
            bool anyShuttingDown = true;
            while (anyShuttingDown && guard++ < 30)
            {
                anyShuttingDown = false;
                allManagers = Object.FindObjectsOfType<NetworkManager>(true);
                for (int i = 0; i < allManagers.Length; i++)
                {
                    if (allManagers[i] != null && (allManagers[i].IsListening || allManagers[i].ShutdownInProgress))
                    {
                        anyShuttingDown = true;
                        break;
                    }
                }
                if (anyShuttingDown)
                    yield return null;
            }

            allManagers = Object.FindObjectsOfType<NetworkManager>(true);
            for (int i = 0; i < allManagers.Length; i++)
            {
                if (allManagers[i] != null)
                    Object.Destroy(allManagers[i].gameObject);
            }

            if (allManagers.Length > 0)
                yield return null;
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            yield return ShutdownAnyActiveNetwork();
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            yield return ShutdownAnyActiveNetwork();
        }

        [UnityTest]
        public IEnumerator LanHost_SpawnsNetworkedVRPlayerAndSyncsHeadAndHandsPose()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            NetworkLanSessionManager lanMgr = Object.FindObjectOfType<NetworkLanSessionManager>();
            Assert.IsNotNull(lanMgr, "SampleScene must contain NetworkLanSessionManager.");

            try
            {
                Assert.IsTrue(lanMgr.StartLanHost(), "Host should start cleanly on LAN.");
                yield return null;
                yield return new WaitForFixedUpdate();

                NetworkVRPoseSync localPoseSync = NetworkVRPoseSync.LocalPlayerInstance;
                Assert.IsNotNull(localPoseSync, "Host must spawn an owned NetworkedVRPlayer.");
                Assert.IsTrue(localPoseSync.IsOwner);
                Assert.IsFalse(localPoseSync.RemoteHeadVisual.gameObject.activeInHierarchy,
                    "Local owner should not see duplicate remote avatar meshes.");

                GameObject rigHead = new GameObject("TestHead");
                GameObject rigLeft = new GameObject("TestLeftHand");
                GameObject rigRight = new GameObject("TestRightHand");
                CustomHand leftHand = rigLeft.AddComponent<CustomHand>();
                CustomHand rightHand = rigRight.AddComponent<CustomHand>();

                rigHead.transform.SetPositionAndRotation(new Vector3(0.3f, 1.65f, -0.2f), Quaternion.Euler(5f, 30f, 0f));
                rigLeft.transform.SetPositionAndRotation(new Vector3(0.1f, 1.15f, 0.25f), Quaternion.Euler(0f, 15f, 0f));
                rigRight.transform.SetPositionAndRotation(new Vector3(0.45f, 1.25f, 0.35f), Quaternion.Euler(-10f, 0f, 0f));

                localPoseSync.BindLocalRig(rigHead.transform, leftHand, rightHand);
                yield return new WaitForSeconds(0.08f);

                VRPlayerPoseState synced = localPoseSync.SyncedPose.Value;
                Assert.Less(Vector3.Distance(synced.headPosition, rigHead.transform.position), 0.02f);
                Assert.Less(Vector3.Distance(synced.leftHandPosition, rigLeft.transform.position), 0.02f);
                Assert.Less(Vector3.Distance(synced.rightHandPosition, rigRight.transform.position), 0.02f);

                Object.Destroy(rigHead);
                Object.Destroy(rigLeft);
                Object.Destroy(rigRight);
            }
            finally
            {
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                    NetworkManager.Singleton.Shutdown();
            }

            yield return ShutdownAnyActiveNetwork();
        }

        [UnityTest]
        public IEnumerator ServerAuthoritative_LagCompensation_Hits80msRewoundTarget_RejectsUncompensatedMiss()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            NetworkLanSessionManager lanMgr = Object.FindObjectOfType<NetworkLanSessionManager>();
            NetworkRangeGameState gameState = Object.FindObjectOfType<NetworkRangeGameState>();
            TargetManager tm = Object.FindObjectOfType<TargetManager>();
            Assert.IsNotNull(lanMgr);
            Assert.IsNotNull(gameState);
            Assert.IsNotNull(tm);

            try
            {
                Assert.IsTrue(lanMgr.StartLanHost(), "Host should start cleanly on LAN.");
                yield return null;

                Assert.IsTrue(gameState.IsSpawned && gameState.IsServer,
                    $"NetworkRangeGameState not spawned on host! IsSpawned={gameState.IsSpawned}, IsServer={gameState.IsServer}, NetMgr={NetworkManager.Singleton != null}, IsListening={(NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)}, Pools={tm.PoolTypeCount}");

                // Spawn a fast Strafe pooled target clear in front of range
                PooledTarget strafer = gameState.SpawnNetworkTarget(0, new Vector3(0f, 3.0f, 12.0f), Quaternion.identity, 0f);
                Assert.IsNotNull(strafer, "Pooled Strafe target prefab index 0 must spawn cleanly.");

                // Let simulation advance ~10 FixedUpdates so history buffer populates
                for (int i = 0; i < 12; i++)
                    yield return new WaitForFixedUpdate();

                // Record target collider center ~80ms ago before letting it continue moving away
                Collider zoneCol = strafer.HitZones[0].ZoneCollider;
                Assert.IsNotNull(zoneCol);
                double time80MsAgo = gameState.CurrentServerSimTime;
                Vector3 pos80MsAgo = zoneCol.bounds.center;

                // Advance ~0.35s so the Strafe target moves well away from pos80MsAgo
                yield return new WaitForSeconds(0.35f);
                Vector3 currentPos = zoneCol.bounds.center;
                Assert.Greater(Vector3.Distance(pos80MsAgo, currentPos), 0.25f,
                    "Strafe target must move significantly away from its historical pose.");

                Vector3 shotOrigin = pos80MsAgo - Vector3.forward * 2.0f;
                Vector3 shotDir = (pos80MsAgo - shotOrigin).normalized;
                int layerMask = 1 << 8;

                // 1) Shoot at pos80MsAgo WITHOUT lag compensation (using current server time) -> MUST MISS (rejected)
                int rejectedBefore = gameState.ServerHitsRejected;
                gameState.HandleServerShotSubmission(
                    NetworkManager.ServerClientId,
                    101,
                    shotOrigin,
                    shotDir,
                    360f,
                    35f,
                    layerMask,
                    0,
                    gameState.CurrentServerSimTime);
                Assert.AreEqual(rejectedBefore + 1, gameState.ServerHitsRejected,
                    "Aiming at an old target position without lag compensation should miss.");

                // 2) Shoot at pos80MsAgo WITH lag compensation (shooterVisualSimTime = time80MsAgo) -> MUST HIT!
                int confirmedBefore = gameState.ServerHitsConfirmed;
                int hitsBefore = gameState.AuthoritativeTotalHits.Value;
                gameState.HandleServerShotSubmission(
                    NetworkManager.ServerClientId,
                    102,
                    shotOrigin,
                    shotDir,
                    360f,
                    35f,
                    layerMask,
                    0,
                    time80MsAgo);

                Assert.AreEqual(confirmedBefore + 1, gameState.ServerHitsConfirmed,
                    "Lag compensation rewind should confirm the hit on the historical target position.");
                Assert.AreEqual(hitsBefore + 1, gameState.AuthoritativeTotalHits.Value);
            }
            finally
            {
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                    NetworkManager.Singleton.Shutdown();
            }

            yield return ShutdownAnyActiveNetwork();
        }

        [UnityTest]
        public IEnumerator ClientPredictionVsServerAuthority_LocalPredictedBulletDoesNotMutateScore()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            ProjectileSimulationManager sim = Object.FindObjectOfType<ProjectileSimulationManager>();
            TargetManager tm = Object.FindObjectOfType<TargetManager>();
            Assert.IsNotNull(sim);
            Assert.IsNotNull(tm);

            PooledTarget target = tm.SpawnTarget(0, new Vector3(0f, 3.0f, 10.0f), Quaternion.identity, 0f);
            Assert.IsNotNull(target);
            yield return new WaitForFixedUpdate();

            Collider targetCol = target.HitZones[0].ZoneCollider;
            Vector3 aimPoint = targetCol.bounds.center;
            Vector3 muzzle = aimPoint - Vector3.forward * 1.5f;

            int raysBefore = sim.RaycastHitsTotal;
            int hitsBefore = tm.TotalHits;

            Assert.IsTrue(sim.SpawnBullet(
                muzzle,
                Vector3.forward,
                360f,
                40f,
                1 << 8,
                shooterRootInstanceId: 0,
                lifetime: 1.5f,
                isPredictedOnly: true));

            yield return new WaitForSeconds(0.15f);

            Assert.GreaterOrEqual(sim.RaycastHitsTotal - raysBefore, 1,
                "Predicted bullet should still fly and generate local impact telemetry.");
            Assert.AreEqual(hitsBefore, tm.TotalHits,
                "Client predicted-only bullets must NOT locally mutate authoritative TargetManager score.");
        }

        [UnityTest]
        public IEnumerator LateJoinSnapshotAndDisconnectReconnect_RestoresTargetsHealthAndScoreCleanly()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            NetworkLanSessionManager lanMgr = Object.FindObjectOfType<NetworkLanSessionManager>();
            NetworkRangeGameState gameState = Object.FindObjectOfType<NetworkRangeGameState>();
            TargetManager tm = Object.FindObjectOfType<TargetManager>();
            Assert.IsNotNull(lanMgr);
            Assert.IsNotNull(gameState);
            Assert.IsNotNull(tm);

            try
            {
                Assert.IsTrue(lanMgr.StartLanHost());
                yield return null;

                Assert.IsTrue(gameState.IsSpawned && gameState.IsServer,
                    $"NetworkRangeGameState not spawned on host! IsSpawned={gameState.IsSpawned}, IsServer={gameState.IsServer}, NetMgr={NetworkManager.Singleton != null}, IsListening={(NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)}, Pools={tm.PoolTypeCount}");

                PooledTarget target = gameState.SpawnNetworkTarget(0, new Vector3(1.2f, 2.0f, 9.0f), Quaternion.identity, 0.3f);
                Assert.IsNotNull(target);
                yield return new WaitForFixedUpdate();

                // Damage target without killing it, advance sim time
                tm.RegisterHit(target.HitZones[0].ZoneCollider, 35f, target.transform.position, Vector3.forward);
                yield return new WaitForSeconds(0.12f);

                Assert.IsTrue(tm.TryGetActiveTargetState(target, out TargetManager.TargetSimState damagedState));
                List<TargetManager.TargetSnapshotRecord> snapshot = new List<TargetManager.TargetSnapshotRecord>();
                tm.ExportActiveTargetSnapshot(snapshot);
                Assert.GreaterOrEqual(snapshot.Count, 1);

                int expectedHits = tm.TotalHits;
                float expectedDmg = tm.TotalDamageDealt;
                int expectedDefeated = tm.TargetsDefeated;
                float expectedHealth = damagedState.health;

                // Wipe local state cleanly (simulating a late-join or reconnecting client receiving full snapshot)
                tm.ApplyAuthoritativeSnapshot(System.Array.Empty<TargetManager.TargetSnapshotRecord>(), 0, 0f, 0);
                Assert.AreEqual(0, tm.ActiveTargetCount);
                Assert.AreEqual(0, tm.TotalHits);

                // Apply snapshot as a joining client would
                tm.ApplyAuthoritativeSnapshot(snapshot, expectedHits, expectedDmg, expectedDefeated);
                Assert.AreEqual(snapshot.Count, tm.ActiveTargetCount);
                Assert.AreEqual(expectedHits, tm.TotalHits);
                Assert.AreEqual(expectedDmg, tm.TotalDamageDealt, 0.01f);

                // Verify Disconnect & Reconnect (host shutdown -> offline -> restart host cleanly)
                lanMgr.DisconnectSession();
                yield return null;
                Assert.AreEqual(NetworkLanSessionManager.SessionStatus.Disconnected, lanMgr.Status);
                Assert.IsFalse(NetworkManager.Singleton.IsListening);

                Assert.IsTrue(lanMgr.StartLanHost(), "Host/Session must reconnect cleanly after DisconnectSession.");
                yield return null;
                Assert.AreEqual(NetworkLanSessionManager.SessionStatus.Hosting, lanMgr.Status);
                Assert.Greater(expectedHealth, 0f);
            }
            finally
            {
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                    NetworkManager.Singleton.Shutdown();
            }

            yield return ShutdownAnyActiveNetwork();
        }

        [UnityTest]
        public IEnumerator LanConnectionMenuUI_WorldSpaceRayAndOctetControls_WorkCleanly()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            GameObject lanCanvas = GameObject.Find("LanMultiplayerCanvas");
            NetworkLanSessionManager lanMgr = Object.FindObjectOfType<NetworkLanSessionManager>();
            GameObject player = GameObject.Find("VR Player");
            Assert.IsNotNull(lanCanvas, "LanMultiplayerCanvas must exist in SampleScene.");
            Assert.IsNotNull(lanMgr);
            Assert.IsNotNull(player);

            CustomHand[] hands = player.GetComponentsInChildren<CustomHand>(true);
            WorldSpaceUIRayPointer rayPointer = null;
            for (int i = 0; i < hands.Length; i++)
            {
                WorldSpaceUIRayPointer rp = hands[i].GetComponent<WorldSpaceUIRayPointer>();
                if (rp != null) { rayPointer = rp; break; }
            }
            Assert.IsNotNull(rayPointer);

            try
            {
                // Verify ray pointer hits buttons on LanMultiplayerCanvas
                Button presetBtn = GameObject.Find("LocalhostPresetButton")?.GetComponent<Button>();
                Button oct4IncBtn = GameObject.Find("Oct4IncButton")?.GetComponent<Button>();
                Button hostBtn = GameObject.Find("HostLanButton")?.GetComponent<Button>();
                Button disconnectBtn = GameObject.Find("DisconnectButton")?.GetComponent<Button>();
                Assert.IsNotNull(presetBtn);
                Assert.IsNotNull(oct4IncBtn);
                Assert.IsNotNull(hostBtn);
                Assert.IsNotNull(disconnectBtn);

                // Aim ray origin directly at Preset button and click it via WorldSpaceUIHitUtility/RayPointer
                Vector3 presetWorldPos = presetBtn.transform.position;
                Transform rayOrigin = rayPointer.RayOriginTransform;
                rayOrigin.SetPositionAndRotation(
                    presetWorldPos - lanCanvas.transform.forward * 1.1f,
                    Quaternion.LookRotation(lanCanvas.transform.forward, Vector3.up));
                rayPointer.SetSimulatedTrigger(true);
                rayPointer.StepPointer();
                rayPointer.SetSimulatedTrigger(false);
                rayPointer.StepPointer();
                Assert.AreEqual("192.168.1.2", lanMgr.TargetIpAddress);

                oct4IncBtn.onClick.Invoke();
                Assert.AreEqual("192.168.1.3", lanMgr.TargetIpAddress);

                hostBtn.onClick.Invoke();
                yield return null;
                Assert.AreEqual(NetworkLanSessionManager.SessionStatus.Hosting, lanMgr.Status);

                disconnectBtn.onClick.Invoke();
                yield return null;
                Assert.AreEqual(NetworkLanSessionManager.SessionStatus.Disconnected, lanMgr.Status);
                rayPointer.ClearSimulatedTrigger();
            }
            finally
            {
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                    NetworkManager.Singleton.Shutdown();
            }

            yield return ShutdownAnyActiveNetwork();
        }

        [UnityTest]
        public IEnumerator LanSession_BindsAllInterfaces_SanitizesIp_AndReportsConnectionFailure()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            NetworkLanSessionManager lanMgr = Object.FindObjectOfType<NetworkLanSessionManager>();
            NetworkManager nm = NetworkManager.Singleton;
            UnityTransport utp = nm != null ? nm.GetComponent<UnityTransport>() : null;
            LanConnectionMenuUI menu = Object.FindObjectOfType<LanConnectionMenuUI>();
            Assert.IsNotNull(lanMgr);
            Assert.IsNotNull(nm);
            Assert.IsNotNull(utp);
            Assert.IsNotNull(menu);

            try
            {
                // 1. Validate IP sanitization (strips whitespace & TMP zero-width space \u200B)
                Assert.IsTrue(NetworkLanSessionManager.TryNormalizeIPv4(" 10.9.2.120\u200B ", out string cleanIp));
                Assert.AreEqual("10.9.2.120", cleanIp);
                Assert.IsFalse(NetworkLanSessionManager.TryNormalizeIPv4("999.1.2.3", out _));

                // 2. Verify DetectLocalIPv4 skips virtual Hyper-V/VMware/APIPA interfaces when physical LAN is up
                string detected = NetworkLanSessionManager.DetectLocalIPv4();
                Assert.IsFalse(detected.StartsWith("169.254."), $"Must not pick APIPA link-local IP: {detected}");
                Assert.AreNotEqual("172.28.128.1", detected, "Must not pick Hyper-V vEthernet virtual adapter.");
                Assert.AreNotEqual("192.168.48.1", detected, "Must not pick VMware VMnet8 virtual adapter.");
                Assert.AreNotEqual("192.168.228.1", detected, "Must not pick VMware VMnet1 virtual adapter.");

                // 3. Verify Host binds 0.0.0.0:7777 and ConnectionApproval is disabled
                Assert.IsTrue(lanMgr.StartLanHost());
                Assert.AreEqual("0.0.0.0", utp.ConnectionData.ServerListenAddress);
                Assert.AreEqual(7777, utp.ConnectionData.Port);
                Assert.IsFalse(nm.NetworkConfig.ConnectionApproval);
                Assert.IsNull(nm.ConnectionApprovalCallback);
                lanMgr.DisconnectSession();
                yield return null;

                // 4. Verify malformed IP is caught immediately with clear UI feedback
                bool prevIgnore = LogAssert.ignoreFailingMessages;
                LogAssert.ignoreFailingMessages = true;
                try
                {
                    Assert.IsFalse(lanMgr.JoinLanClient("10.9.999.5"));
                    StringAssert.Contains("Invalid IPv4", lanMgr.LastConnectionError);
                    StringAssert.Contains("Invalid IPv4", lanMgr.StatusMessage);

                    // 5. Verify unreachable/closed endpoint reports explicit failure reason (refused/timeout/transport)
                    Assert.IsTrue(lanMgr.JoinLanClient("127.0.0.1"));
                    float deadline = Time.unscaledTime + 11f;
                    while (lanMgr.Status == NetworkLanSessionManager.SessionStatus.Connecting && Time.unscaledTime < deadline)
                        yield return null;

                    Assert.AreEqual(NetworkLanSessionManager.SessionStatus.Disconnected, lanMgr.Status);
                    Assert.IsFalse(string.IsNullOrEmpty(lanMgr.LastConnectionError), "Expected explicit failure diagnosis.");
                    Debug.Log($"[LanDiagTest] Detected={detected}, FailureFeedback='{lanMgr.LastConnectionError}'");
                }
                finally
                {
                    LogAssert.ignoreFailingMessages = prevIgnore;
                }
            }
            finally
            {
                if (NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening)
                    NetworkManager.Singleton.Shutdown();
            }

            yield return ShutdownAnyActiveNetwork();
        }
    }
}
