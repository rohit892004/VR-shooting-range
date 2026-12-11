using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    public class GrabReliabilityAndBallisticsPlayModeTests
    {
        [UnityTest]
        public IEnumerator GrabReliability_ForgivenessWindowAndSpringJoint_TenOutOfTenSucceed()
        {
            GameObject handGo = new GameObject("GrabTestHand");
            SphereCollider handTrigger = handGo.AddComponent<SphereCollider>();
            handTrigger.isTrigger = true;
            handTrigger.radius = 0.16f;
            CustomHand hand = handGo.AddComponent<CustomHand>();

            GameObject itemGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
            itemGo.name = "GrabTestWeapon";
            itemGo.transform.localScale = new Vector3(0.08f, 0.14f, 0.22f);
            Rigidbody itemRb = itemGo.AddComponent<Rigidbody>();
            itemRb.useGravity = false;
            CustomGrabbable grabbable = itemGo.AddComponent<CustomGrabbable>();

            yield return null;

            int successes = 0;
            const int attempts = 10;

            for (int i = 0; i < attempts; i++)
            {
                // Place object at noisy off-center positions up to 14cm from hand center (previously failed at 10cm!)
                float offset = 0.04f + (i * 0.01f); // 0.04m .. 0.13m
                handGo.transform.position = new Vector3(0f, 1.2f, 0f);
                itemGo.transform.position = new Vector3(offset, 1.2f, 0f);
                itemGo.transform.rotation = Quaternion.identity;
                Physics.SyncTransforms();
                yield return new WaitForFixedUpdate();

                if (hand.TryGrab())
                {
                    // Verify spring-damper joint & unparented GrabAnchor + Interpolate/ContinuousDynamic
                    ConfigurableJoint joint = hand.ActiveJoint;
                    Assert.IsNotNull(joint);
                    Assert.IsNull(joint.transform.parent, "GrabAnchor must stay unparented so TrackedPoseDriver never teleports it.");
                    Assert.AreEqual(4500f, joint.xDrive.positionSpring, 1f);
                    Assert.AreEqual(150f, joint.xDrive.positionDamper, 1f);
                    Assert.AreEqual(900f, joint.slerpDrive.positionSpring, 1f);
                    Assert.AreEqual(RigidbodyInterpolation.Interpolate, itemRb.interpolation);
                    Assert.AreEqual(CollisionDetectionMode.ContinuousDynamic, itemRb.collisionDetectionMode);
                    successes++;
                    hand.Release();
                }

                yield return new WaitForFixedUpdate();
            }

            Assert.AreEqual(attempts, successes, $"Expected 10/10 reliable grabs across noisy offsets, got {successes}/{attempts}.");

            Object.Destroy(handGo);
            Object.Destroy(itemGo);
        }

        [UnityTest]
        public IEnumerator BulletPipeline_FireAttemptToTargetHit_CountsAllStagesEndToEnd()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;
            yield return null;

            GameObject handGunGo = GameObject.Find("Hand Gun");
            GunController gun = handGunGo.GetComponentInChildren<GunController>(true);
            CustomGrabbable gunGrab = handGunGo.GetComponent<CustomGrabbable>();
            CustomMagazineSocket sock = handGunGo.GetComponentInChildren<CustomMagazineSocket>(true);
            ProjectileSimulationManager sim = Object.FindObjectOfType<ProjectileSimulationManager>();
            TargetManager tm = Object.FindObjectOfType<TargetManager>();

            Assert.IsNotNull(gun);
            Assert.IsNotNull(sim);
            Assert.IsNotNull(tm);

            Magazine mag = null;
            foreach (Magazine m in Object.FindObjectsOfType<Magazine>())
            {
                if (!m.name.Contains("Rifle")) { mag = m; break; }
            }
            Assert.IsNotNull(mag);

            if (!sock.HasMagazine)
            {
                mag.transform.position = sock.transform.position;
                mag.transform.rotation = sock.transform.rotation;
                Assert.IsTrue(sock.TrySnapCandidate(mag.GetComponent<CustomGrabbable>()));
            }

            // Wait past PistolDefinition.reloadDuration (0.25s)
            yield return new WaitForSeconds(0.35f);

            // Rack slide to chamber round
            gun.RackSlide();
            Assert.IsTrue(gun.HasChamberedRound);

            // Aim Hand Gun's barrelLocation directly at Standing Target hit zone collider center
            GameObject target = GameObject.Find("Standing Target");
            Assert.IsNotNull(target);
            TargetHitZone hitZone = target.GetComponentInChildren<TargetHitZone>();
            Collider targetCol = hitZone != null && hitZone.ZoneCollider != null
                ? hitZone.ZoneCollider
                : target.GetComponentInChildren<Collider>();
            Assert.IsNotNull(targetCol, "Standing Target must have an active hit-zone Collider.");
            gunGrab.Rb.isKinematic = true;

            Transform barrel = gun.BarrelTransform;
            // First align barrel.forward along +Z, then place the muzzle 1.2m directly in front of bounds.center
            Quaternion alignForward = Quaternion.FromToRotation(barrel.forward, Vector3.forward);
            handGunGo.transform.rotation = alignForward * handGunGo.transform.rotation;
            Physics.SyncTransforms();

            Vector3 targetAimPoint = targetCol.bounds.center;
            Vector3 desiredMuzzlePos = targetAimPoint - Vector3.forward * 1.2f;
            handGunGo.transform.position += desiredMuzzlePos - barrel.position;
            Physics.SyncTransforms();

            int attemptsBefore = gun.FireAttemptsTotal;
            int spawnedBefore = sim.BulletsSpawnedTotal;
            int rayHitsBefore = sim.RaycastHitsTotal;
            int targetHitsBefore = tm.TotalHits;

            gun.SetTriggerHeld(true);
            gun.SetTriggerHeld(false);
            if (gun.IsJammed)
            {
                gun.RackSlide();
                gun.SetTriggerHeld(true);
                gun.SetTriggerHeld(false);
            }

            yield return new WaitForSeconds(0.25f);

            int attemptsDelta = gun.FireAttemptsTotal - attemptsBefore;
            int spawnedDelta = sim.BulletsSpawnedTotal - spawnedBefore;
            int rayHitsDelta = sim.RaycastHitsTotal - rayHitsBefore;
            int targetHitsDelta = tm.TotalHits - targetHitsBefore;

            Debug.Log($"[GrabAndBallisticsPlayMode] Pipeline Counts -> FireAttempts={attemptsDelta}, BulletsSpawned={spawnedDelta}, RaycastHits={rayHitsDelta}, TargetHitsRegistered={targetHitsDelta}");

            Assert.GreaterOrEqual(attemptsDelta, 1);
            Assert.GreaterOrEqual(spawnedDelta, 1);
            Assert.GreaterOrEqual(rayHitsDelta, 1);
            Assert.GreaterOrEqual(targetHitsDelta, 1);
        }

        [UnityTest]
        public IEnumerator UIRayPointer_VisibleWhenFree_HiddenWhenHoldingWeapon()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            GameObject player = GameObject.Find("VR Player");
            CustomHand[] hands = player.GetComponentsInChildren<CustomHand>(true);
            CustomHand hand = hands[0];
            WorldSpaceUIRayPointer ray = hand.GetComponent<WorldSpaceUIRayPointer>();
            Assert.IsNotNull(ray);

            Vector3 initialPos = hand.transform.position;
            Quaternion initialRot = hand.transform.rotation;

            ray.StepPointer();
            Assert.IsTrue(ray.IsRayVisible, "Ray pointer beam must be visible when hand is free and near/facing SettingsMenuCanvas.");

            // Hold Hand Gun -> ray hides automatically
            GameObject handGunGo = GameObject.Find("Hand Gun");
            CustomGrabbable gunGrab = handGunGo.GetComponent<CustomGrabbable>();
            hand.transform.position = gunGrab.transform.position;
            Assert.IsTrue(hand.Grab(gunGrab));
            ray.StepPointer();
            Assert.IsFalse(ray.IsRayVisible, "Ray pointer must hide while hand holds a weapon.");

            hand.Release();
            hand.transform.SetPositionAndRotation(initialPos, initialRot);
            ray.StepPointer();
            Assert.IsTrue(ray.IsRayVisible, "Ray pointer must reappear after releasing weapon while near/facing UI.");
        }
    }
}
