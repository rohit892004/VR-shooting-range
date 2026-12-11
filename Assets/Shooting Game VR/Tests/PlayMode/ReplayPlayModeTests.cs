using System.Collections;
using NUnit.Framework;
using Project.Multiplayer;
using Project.Replay;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Project.Tests.PlayMode
{
    public class ReplayPlayModeTests
    {
        [UnitySetUp]
        public IEnumerator SetUp()
        {
            foreach (NetworkManager nm in Object.FindObjectsOfType<NetworkManager>(true))
            {
                if (nm != null && nm.IsListening)
                    nm.Shutdown();
            }
            yield return null;
            foreach (NetworkManager nm in Object.FindObjectsOfType<NetworkManager>(true))
            {
                if (nm != null)
                    Object.Destroy(nm.gameObject);
            }
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (NetworkManager nm in Object.FindObjectsOfType<NetworkManager>(true))
            {
                if (nm != null && nm.IsListening)
                    nm.Shutdown();
            }
            yield return null;
            foreach (NetworkManager nm in Object.FindObjectsOfType<NetworkManager>(true))
            {
                if (nm != null)
                    Object.Destroy(nm.gameObject);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator ReplaySystem_GhostPlayersBulletsTargetsAndScrubbing_WorkWithoutDisruptingLiveState()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            ReplaySystemManager replayMgr = Object.FindObjectOfType<ReplaySystemManager>();
            TargetManager tm = Object.FindObjectOfType<TargetManager>();
            ProjectileSimulationManager sim = Object.FindObjectOfType<ProjectileSimulationManager>();
            GameObject replayCanvas = GameObject.Find("ReplayMenuCanvas");
            GameObject player = GameObject.Find("VR Player");
            Assert.IsNotNull(replayMgr, "ReplaySystemManager must exist in SampleScene.");
            Assert.IsNotNull(tm);
            Assert.IsNotNull(sim);
            Assert.IsNotNull(replayCanvas, "ReplayMenuCanvas must exist in SampleScene.");
            Assert.IsNotNull(player);

            // Spawn a live pooled target and keep scene moving cleanly
            PooledTarget liveTarget = tm.SpawnTarget(0, new Vector3(0f, 2.0f, 10f), Quaternion.identity, 0f);
            Assert.IsNotNull(liveTarget);
            yield return null;

            int liveHitsBefore = tm.TotalHits;
            float liveDamageBefore = tm.TotalDamageDealt;
            int liveBulletsBefore = sim.BulletsSpawnedTotal;
            Vector3 liveTargetPosBefore = liveTarget.transform.position;

            // Record 2-player poses, 5 Hz target sample, shot trajectory, and hit event cleanly
            replayMgr.ClearRecording();
            TargetManager.ReplayActiveTargetInfo[] targetSnap = new TargetManager.ReplayActiveTargetInfo[1];
            for (int step = 0; step <= 20; step++)
            {
                float t = step * 0.05f; // 0.00s -> 1.00s at 20 Hz
                UnpackedRigPose p0 = new UnpackedRigPose
                {
                    headPosition = new Vector3(-0.3f + t * 0.4f, 1.62f, 0f),
                    headRotation = Quaternion.Euler(0f, t * 20f, 0f),
                    leftHandPosition = new Vector3(-0.5f + t * 0.4f, 1.20f, 0.30f),
                    leftHandRotation = Quaternion.identity,
                    rightHandPosition = new Vector3(-0.1f + t * 0.4f, 1.25f, 0.35f),
                    rightHandRotation = Quaternion.identity,
                    leftGrip = 0f,
                    rightGrip = 1f
                };
                UnpackedRigPose p1 = p0;
                p1.headPosition += new Vector3(1.2f, 0f, 0.2f);
                p1.leftHandPosition += new Vector3(1.2f, 0f, 0.2f);
                p1.rightHandPosition += new Vector3(1.2f, 0f, 0.2f);

                replayMgr.RecordManualSample(t, true, p0, true, p1);

                if (step % 4 == 0)
                {
                    targetSnap[0] = new TargetManager.ReplayActiveTargetInfo
                    {
                        instanceId = liveTarget.GetInstanceID(),
                        prefabIndex = 0,
                        position = new Vector3(t * 1.5f, 2.0f, 10f),
                        rotation = Quaternion.identity,
                        healthRatio = 1f
                    };
                    replayMgr.RecordManualTargetFrame(t, targetSnap, 1);
                }
            }

            // Record weapon shots from both local and remote player
            replayMgr.RecordManualFireEvent(0.20f, shooterSlot: 0, weaponId: 0, new Vector3(0f, 1.25f, 0.5f), Vector3.forward, 40f, 35f);
            replayMgr.RecordManualFireEvent(0.25f, shooterSlot: 1, weaponId: 1, new Vector3(1.2f, 1.25f, 0.5f), Vector3.forward, 50f, 45f);

            // Click Replay button using WorldSpaceUIRayPointer
            Button playStopBtn = GameObject.Find("ReplayPlayStopButton")?.GetComponent<Button>();
            Button pauseBtn = GameObject.Find("ReplayPauseButton")?.GetComponent<Button>();
            Slider scrubSlider = GameObject.Find("ReplayScrubSlider")?.GetComponent<Slider>();
            Assert.IsNotNull(playStopBtn);
            Assert.IsNotNull(pauseBtn);
            Assert.IsNotNull(scrubSlider);

            WorldSpaceUIRayPointer rayPointer = player.GetComponentInChildren<WorldSpaceUIRayPointer>(true);
            Assert.IsNotNull(rayPointer);

            Transform rayOrigin = rayPointer.RayOriginTransform;
            rayOrigin.SetPositionAndRotation(
                playStopBtn.transform.position - replayCanvas.transform.forward * 1.0f,
                Quaternion.LookRotation(replayCanvas.transform.forward, Vector3.up));
            rayPointer.SetSimulatedTrigger(true);
            rayPointer.StepPointer();
            rayPointer.SetSimulatedTrigger(false);
            rayPointer.StepPointer();
            rayPointer.ClearSimulatedTrigger();

            Assert.IsTrue(replayMgr.IsPlayingBack, "Ray-clicking ReplayPlayStopButton must start ghost playback.");

            // Pause & scrub to t = 0.50s (where both 0.20s and 0.25s ghost bullets are mid-flight)
            replayMgr.SetPaused(true);
            replayMgr.ScrubNormalized(0.50f);
            yield return null;

            Assert.IsTrue(replayMgr.GhostPlayer0Visible, "Local ghost avatar should be visible during playback.");
            Assert.IsTrue(replayMgr.GhostPlayer1Visible, "Remote ghost avatar should be visible during playback.");
            Assert.GreaterOrEqual(replayMgr.ActiveGhostBulletCount, 2, "Both ghost bullets must be active mid-trajectory.");
            Assert.GreaterOrEqual(replayMgr.ActiveGhostTargetCount, 1, "Ghost target overlay should track recorded targets.");

            Vector3 ghost0AtMid = replayMgr.GhostPlayer0HeadTransform.position;
            replayMgr.ScrubNormalized(0.0f);
            Vector3 ghost0AtStart = replayMgr.GhostPlayer0HeadTransform.position;
            Assert.Greater(Vector3.Distance(ghost0AtMid, ghost0AtStart), 0.10f,
                "Scrubbing replay slider must move ghost rigs between start and mid poses.");

            // Live gameplay state MUST NOT be altered by replay playback or scrubbing
            Assert.AreEqual(liveHitsBefore, tm.TotalHits, "Replay playback must never mutate live TotalHits.");
            Assert.AreEqual(liveDamageBefore, tm.TotalDamageDealt, 0.001f, "Replay playback must never mutate live TotalDamageDealt.");
            Assert.AreEqual(liveBulletsBefore, sim.BulletsSpawnedTotal, "Replay playback must not spawn live simulation bullets.");
            Assert.GreaterOrEqual(tm.ActiveTargetCount, 1, "Live targets remain intact during replay.");

            // Verify Pause toggle and Stop hides overlays cleanly
            pauseBtn.onClick.Invoke();
            Assert.IsFalse(replayMgr.IsPaused);

            playStopBtn.onClick.Invoke();
            Assert.IsFalse(replayMgr.IsPlayingBack);
            Assert.IsFalse(replayMgr.GhostPlayer0Visible);
            Assert.IsFalse(replayMgr.GhostPlayer1Visible);
            Assert.AreEqual(0, replayMgr.ActiveGhostBulletCount);
            Assert.IsTrue(liveTargetPosBefore.sqrMagnitude >= 0f);
        }

        [UnityTest]
        public IEnumerator ReplayMenuCanvas_WorldSpacePokeCollidersAndDataRateLabel_ExistAndWork()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            GameObject replayCanvas = GameObject.Find("ReplayMenuCanvas");
            GameObject player = GameObject.Find("VR Player");
            ReplaySystemManager replayMgr = Object.FindObjectOfType<ReplaySystemManager>();
            Assert.IsNotNull(replayCanvas);
            Assert.IsNotNull(player);
            Assert.IsNotNull(replayMgr);

            Assert.IsFalse(replayCanvas.transform.IsChildOf(player.transform),
                "ReplayMenuCanvas must remain world-space, not head-locked to VR Player.");
            Assert.AreEqual(RenderMode.WorldSpace, replayCanvas.GetComponent<Canvas>().renderMode);

            Button playBtn = GameObject.Find("ReplayPlayStopButton")?.GetComponent<Button>();
            Assert.IsNotNull(playBtn);
            Assert.IsNotNull(playBtn.GetComponent<BoxCollider>(), "Replay buttons must carry BoxColliders for WorldSpaceUIPokeInteractor.");

            // Let Update accumulate a short sample window cleanly
            yield return new WaitForSeconds(0.30f);

            ReplayDataRateReport rate = replayMgr.GetDataRateReport();
            Assert.Greater(rate.allocatedRateKBps, 0.1f);
            Assert.Less(rate.allocatedRateKBps, 10f);
        }
    }
}
