using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    public class InteractionAndTargetPlayModeTests
    {
        [UnityTest]
        public IEnumerator CustomGrabbable_GrabAndRelease_TransfersHandVelocity()
        {
            GameObject handGo = new GameObject("TestCustomHand");
            CustomHand hand = handGo.AddComponent<CustomHand>();

            GameObject grabbableGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            grabbableGo.name = "TestGrabbable";
            Rigidbody rb = grabbableGo.AddComponent<Rigidbody>();
            rb.useGravity = false;
            CustomGrabbable grabbable = grabbableGo.AddComponent<CustomGrabbable>();

            handGo.transform.position = Vector3.zero;
            grabbableGo.transform.position = Vector3.zero;
            hand.ResetVelocityHistory();

            yield return null;

            Assert.IsTrue(hand.Grab(grabbable), "Expected hand to grab CustomGrabbable.");
            Assert.IsTrue(grabbable.IsHeld);

            // Move the hand at 5 m/s along +X across >= 0.12s of frames so LateUpdate PoseSample records velocity
            Vector3 velocity = new Vector3(5f, 0f, 0f);
            float movedDuration = 0f;
            int safetyFrames = 0;
            while (movedDuration < 0.12f && safetyFrames < 60)
            {
                float dt = Time.deltaTime > 0f ? Time.deltaTime : 0.02f;
                handGo.transform.position += velocity * dt;
                movedDuration += dt;
                safetyFrames++;
                yield return null;
            }
            // Wait one extra frame so the final LateUpdate pose sample is committed before Release()
            yield return null;

            hand.Release();
            Assert.IsFalse(grabbable.IsHeld);
            Assert.Greater(rb.velocity.x, 1.0f, $"Expected released object to inherit +X hand velocity, got {rb.velocity}");

            Object.Destroy(handGo);
            Object.Destroy(grabbableGo);
        }

        [UnityTest]
        public IEnumerator TargetManager_SpawnAndDespawn_MaintainsPoolCountAndResetsState()
        {
            GameObject managerGo = new GameObject("TestTargetManager");
            TargetManager tm = managerGo.AddComponent<TargetManager>();

            // Create a minimal PooledTarget prefab template (inactive so it acts cleanly as a prefab source)
            GameObject templateGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            templateGo.name = "TestStrafeTargetTemplate";
            templateGo.SetActive(false);
            PooledTarget templateTarget = templateGo.AddComponent<PooledTarget>();
            templateTarget.ConfigureBehaviour(
                PooledTarget.TargetBehaviourType.Strafe,
                health: 120f,
                strafeDist: 2f,
                strafeSpd: 1.5f);

            TargetHitZone zone = templateGo.AddComponent<TargetHitZone>();
            zone.Configure(TargetHitZone.ZoneKind.Standard, 1f);

            // Wire TargetPoolConfig via reflection/SerializedObject or Initialize? Wait: SerializedObject is UnityEditor-only,
            // so instead expose SetPoolConfigs / Prewarm runtime helper or check if we should add ConfigurePools on TargetManager!
            tm.ConfigurePools(new[]
            {
                new TargetManager.TargetPoolConfig { prefab = templateTarget, prewarmCount = 4 }
            });

            yield return null;

            int baselineCreated = tm.GetTotalPooledCreatedCount();
            Assert.AreEqual(4, baselineCreated);

            PooledTarget spawned = tm.SpawnTarget(0, new Vector3(0f, 5f, 10f), Quaternion.identity, 0f);
            Assert.IsNotNull(spawned);
            Assert.AreEqual(1, tm.ActiveTargetCount);

            // Advance movement and deal non-lethal damage via RegisterHit
            for (int i = 0; i < 5; i++)
                yield return null;

            tm.RegisterHit(spawned.HitZones[0].ZoneCollider, 50f, spawned.transform.position, Vector3.forward);
            Assert.IsTrue(tm.TryGetActiveTargetState(spawned, out var damagedState));
            Assert.AreEqual(70f, damagedState.health, 0.1f);
            Assert.Greater(damagedState.elapsedTime, 0f);

            // Despawn back to pool and immediately respawn
            tm.DespawnTarget(spawned, scheduleRespawn: false);
            Assert.AreEqual(0, tm.ActiveTargetCount);
            Assert.AreEqual(4, tm.GetPoolInactiveCount(0));

            PooledTarget reused = tm.SpawnTarget(0, new Vector3(2f, 5f, 10f), Quaternion.identity, 0f);
            Assert.IsNotNull(reused);
            Assert.AreEqual(baselineCreated, tm.GetTotalPooledCreatedCount(), "Pool must not Instantiate during gameplay reuse.");
            Assert.IsTrue(tm.TryGetActiveTargetState(reused, out var resetState));
            Assert.AreEqual(120f, resetState.health, 0.01f);
            Assert.AreEqual(0f, resetState.elapsedTime, 0.01f);
            Assert.AreEqual(0f, resetState.staggerAngle, 0.01f);

            Object.Destroy(managerGo);
            Object.Destroy(templateGo);
        }
    }
}
