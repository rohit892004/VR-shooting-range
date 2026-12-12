using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Project.Tests.PlayMode
{
    public class GrabPoseAlignmentPlayModeTests
    {
        private const string ScreenshotDir = @"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153\scratch\screenshots";
        [UnityTest]
        public IEnumerator PistolAndRifle_GrabPoses_AlignHandPalmAndBarrelNaturally()
        {
            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            GameObject player = GameObject.Find("VR Player");
            Assert.IsNotNull(player);

            CustomHand rightHand = null;
            CustomHand leftHand = null;
            foreach (CustomHand hand in player.GetComponentsInChildren<CustomHand>(true))
            {
                if (hand.Side == CustomHand.HandSide.Right) rightHand = hand;
                else if (hand.Side == CustomHand.HandSide.Left) leftHand = hand;
            }
            Assert.IsNotNull(rightHand);
            Assert.IsNotNull(leftHand);

            Assert.AreEqual("GrabAnchor", rightHand.GrabAttachPoint.name);
            Assert.AreEqual("GrabAnchor", leftHand.GrabAttachPoint.name);

            GameObject handGunGo = GameObject.Find("Hand Gun");
            Assert.IsNotNull(handGunGo);
            CustomGrabbable pistolGrab = handGunGo.GetComponent<CustomGrabbable>();
            GunController pistolController = handGunGo.GetComponentInChildren<GunController>(true);
            Assert.IsNotNull(pistolGrab);
            Assert.IsNotNull(pistolController);

            // Verify pistol AttachTransform matches grip handle center & manually tuned -55 deg X pitch.
            // Note: AttachTransform localRotation (-55, 0, 0) in SampleScene.unity was manually tuned
            // and visually verified for Quest 3 controller ergonomics; treat it as the source of truth
            // and do NOT revert it to Quaternion.identity.
            Assert.AreEqual(0f, pistolGrab.AttachTransform.localPosition.x, 0.001f);
            Assert.AreEqual(0.034f, pistolGrab.AttachTransform.localPosition.y, 0.002f);
            Assert.AreEqual(0.0165f, pistolGrab.AttachTransform.localPosition.z, 0.002f);
            Quaternion expectedPistolAttachRot = Quaternion.Euler(-55f, 0f, 0f);
            Assert.Less(Quaternion.Angle(pistolGrab.AttachTransform.localRotation, expectedPistolAttachRot), 1.0f);

            rightHand.transform.position = new Vector3(0f, 1.4f, 0.5f);
            rightHand.transform.rotation = Quaternion.identity;
            handGunGo.transform.position = rightHand.GrabAttachPoint.position;
            Physics.SyncTransforms();

            Assert.IsTrue(rightHand.Grab(pistolGrab), "Right hand should grab Hand Gun.");
            for (int i = 0; i < 6; i++)
                yield return new WaitForFixedUpdate();

            Vector3 expectedRightBarrelDir = rightHand.GrabAttachPoint.rotation
                * (Quaternion.Inverse(pistolGrab.AttachTransform.localRotation) * Vector3.forward);
            float barrelDotRight = Vector3.Dot(pistolController.BarrelTransform.forward, expectedRightBarrelDir);
            Assert.Greater(barrelDotRight, 0.90f, $"Expected barrel aligned with -55 deg AttachTransform hold pose, dot={barrelDotRight}");

            Transform rightGripBone = FindChildRecursive(rightHand.transform, "hands:b_r_grip");
            Transform rightThumbTip = FindChildRecursive(rightHand.transform, "hands:b_r_thumb3");
            Transform rightWrist = FindChildRecursive(rightHand.transform, "hands:b_r_hand");
            Assert.IsNotNull(rightGripBone);
            Assert.IsNotNull(rightThumbTip);
            Assert.IsNotNull(rightWrist);

            Vector3 palmInPistol = handGunGo.transform.InverseTransformPoint(rightGripBone.position);
            Assert.Less(Mathf.Abs(palmInPistol.x), 0.015f, $"Right palm should wrap grip X center, got {palmInPistol}");
            Assert.That(palmInPistol.y, Is.InRange(0.015f, 0.065f), $"Right palm should sit on grip height, got {palmInPistol}");
            Assert.That(palmInPistol.z, Is.InRange(-0.01f, 0.03f), $"Right palm should wrap grip Z center, got {palmInPistol}");

            Vector3 wristInPistol = handGunGo.transform.InverseTransformPoint(rightWrist.position);
            Assert.Less(Mathf.Abs(wristInPistol.x), 0.025f, $"Right wrist should sit behind backstrap, got {wristInPistol}");
            Assert.Less(wristInPistol.z, -0.02f, $"Right wrist should sit behind grip backstrap, got {wristInPistol}");

            Vector3 thumbInPistol = handGunGo.transform.InverseTransformPoint(rightThumbTip.position);
            Assert.Less(thumbInPistol.x, -0.01f, $"Right thumb should rest along left side of slide, got {thumbInPistol}");
            Assert.That(thumbInPistol.y, Is.InRange(0.035f, 0.095f), $"Right thumb should sit at grip/frame height, got {thumbInPistol}");

            rightHand.Release();
            yield return new WaitForFixedUpdate();

            // Verify mirrored Left Hand grab on Hand Gun
            leftHand.transform.position = new Vector3(-0.3f, 1.4f, 0.5f);
            leftHand.transform.rotation = Quaternion.identity;
            handGunGo.transform.position = leftHand.GrabAttachPoint.position;
            Physics.SyncTransforms();

            Assert.IsTrue(leftHand.Grab(pistolGrab), "Left hand should grab Hand Gun.");
            for (int i = 0; i < 6; i++)
                yield return new WaitForFixedUpdate();

            Vector3 expectedLeftBarrelDir = leftHand.GrabAttachPoint.rotation
                * (Quaternion.Inverse(pistolGrab.AttachTransform.localRotation) * Vector3.forward);
            float barrelDotLeft = Vector3.Dot(pistolController.BarrelTransform.forward, expectedLeftBarrelDir);
            Assert.Greater(barrelDotLeft, 0.90f, $"Expected barrel aligned with -55 deg AttachTransform left-hand hold pose, dot={barrelDotLeft}");

            Transform leftGripBone = FindChildRecursive(leftHand.transform, "hands:b_l_grip");
            Assert.IsNotNull(leftGripBone);
            Vector3 leftPalmInPistol = handGunGo.transform.InverseTransformPoint(leftGripBone.position);
            Assert.Less(Mathf.Abs(leftPalmInPistol.x), 0.015f, $"Left palm should wrap grip X center, got {leftPalmInPistol}");
            Assert.That(leftPalmInPistol.y, Is.InRange(0.015f, 0.065f), $"Left palm should sit on grip height, got {leftPalmInPistol}");

            leftHand.Release();
            yield return new WaitForFixedUpdate();

            // Verify Rifle MainGripAttach & ForegripAttach two-handed hold
            GameObject rifleGo = GameObject.Find("Rifle");
            Assert.IsNotNull(rifleGo);
            CustomGrabbable rifleGrab = rifleGo.GetComponent<CustomGrabbable>();
            Assert.IsNotNull(rifleGrab);

            Assert.AreEqual(-0.022f, rifleGrab.AttachTransform.localPosition.y, 0.002f);
            Assert.AreEqual(-0.046f, rifleGrab.AttachTransform.localPosition.z, 0.002f);
            Assert.AreEqual(-0.020f, rifleGrab.SecondaryAttachTransform.localPosition.y, 0.002f);
            Assert.AreEqual(0.280f, rifleGrab.SecondaryAttachTransform.localPosition.z, 0.002f);

            rightHand.transform.position = new Vector3(0.2f, 1.4f, 0.2f);
            rightHand.transform.rotation = Quaternion.identity;
            rifleGo.transform.position = rightHand.GrabAttachPoint.position;
            Physics.SyncTransforms();

            Assert.IsTrue(rightHand.Grab(rifleGrab), "Right hand should grab Rifle primary grip.");
            yield return new WaitForFixedUpdate();

            leftHand.transform.position = rightHand.transform.position + Vector3.forward * 0.326f;
            leftHand.transform.rotation = Quaternion.identity;
            Physics.SyncTransforms();

            Assert.IsTrue(leftHand.Grab(rifleGrab), "Left hand should grab Rifle foregrip.");
            for (int i = 0; i < 6; i++)
                yield return new WaitForFixedUpdate();

            Assert.IsTrue(rifleGrab.IsTwoHandedHeld);
            Vector3 rightPalmInRifle = rifleGo.transform.InverseTransformPoint(rightGripBone.position);
            Assert.That(rightPalmInRifle.y, Is.InRange(-0.055f, 0.01f), $"Main palm should sit on Rifle PistolGrip, got {rightPalmInRifle}");
            Assert.That(rightPalmInRifle.z, Is.InRange(-0.075f, -0.02f), $"Main palm Z should match PistolGrip, got {rightPalmInRifle}");

            // Verify UIRayPointer originates from UIRayOrigin and hides when facing away from UI
            rightHand.Release();
            leftHand.Release();
            yield return new WaitForFixedUpdate();

            WorldSpaceUIRayPointer ray = rightHand.GetComponent<WorldSpaceUIRayPointer>();
            Assert.IsNotNull(ray);
            Transform rayOrigin = rightHand.transform.Find("UIRayOrigin");
            Assert.IsNotNull(rayOrigin, "Right Hand must have UIRayOrigin at index fingertip.");

            // Point away (downrange +Z far past SettingsMenuCanvas) -> ray hides cleanly
            rightHand.transform.position = new Vector3(0f, 1.3f, 5f);
            rightHand.transform.rotation = Quaternion.identity;
            ray.StepPointer();
            Assert.IsFalse(ray.IsRayVisible, "Ray should hide when facing away / not near SettingsMenuCanvas.");

            // Point at SettingsMenuCanvas -> ray activates promptly with LineRenderer
            GameObject menuGo = GameObject.Find("SettingsMenuCanvas");
            Assert.IsNotNull(menuGo);
            rightHand.transform.position = menuGo.transform.position + menuGo.transform.forward * -1.2f;
            rightHand.transform.LookAt(menuGo.transform.position);
            ray.StepPointer();
            Assert.IsTrue(ray.IsRayVisible, "Ray should appear when free hand faces SettingsMenuCanvas.");
        }

        [UnityTest]
        public IEnumerator RenderGripAndRayScreenshots_SavesVisualChecks()
        {
            Directory.CreateDirectory(ScreenshotDir);

            AsyncOperation load = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!load.isDone) yield return null;
            yield return null;

            GameObject player = GameObject.Find("VR Player");
            GameObject handGunGo = GameObject.Find("Hand Gun");
            GameObject menuGo = GameObject.Find("SettingsMenuCanvas");
            Assert.IsNotNull(player);
            Assert.IsNotNull(handGunGo);
            Assert.IsNotNull(menuGo);

            foreach (Behaviour b in player.GetComponentsInChildren<Behaviour>(true))
            {
                if (b != null && b.GetType().Name == "TrackedPoseDriver")
                    b.enabled = false;
            }

            CustomHand rightHand = null;
            CustomHand leftHand = null;
            foreach (CustomHand hand in player.GetComponentsInChildren<CustomHand>(true))
            {
                if (hand.Side == CustomHand.HandSide.Right) rightHand = hand;
                else if (hand.Side == CustomHand.HandSide.Left) leftHand = hand;
            }
            Assert.IsNotNull(rightHand);

            rightHand.transform.position = new Vector3(0.4f, 1.45f, 0.3f);
            rightHand.transform.rotation = Quaternion.identity;
            if (leftHand != null)
            {
                leftHand.transform.position = new Vector3(-0.35f, 0.85f, -0.25f);
                leftHand.transform.rotation = Quaternion.Euler(75f, 0f, 0f);
            }

            Animator handAnim = rightHand.GetComponentInChildren<Animator>(true);
            AnimateHandOnInput animInput = handAnim != null ? handAnim.GetComponent<AnimateHandOnInput>() : null;
            if (handAnim != null)
            {
                handAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                foreach (SkinnedMeshRenderer smr in rightHand.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    smr.updateWhenOffscreen = true;
            }
            // Verify held-but-not-firing state first (Grip=1, Trigger=0) via Animator Index Trigger Layer
            if (animInput != null)
            {
                animInput.SetManualInput(1f, 0f);
            }

            CustomGrabbable pistolGrab = handGunGo.GetComponent<CustomGrabbable>();
            GunController pistolController = handGunGo.GetComponentInChildren<GunController>(true);
            handGunGo.transform.position = rightHand.GrabAttachPoint.position;
            handGunGo.transform.rotation = rightHand.GrabAttachPoint.rotation;
            Physics.SyncTransforms();

            Assert.IsTrue(rightHand.Grab(pistolGrab));
            for (int i = 0; i < 12; i++)
                yield return new WaitForFixedUpdate();
            yield return null;
            yield return null;

            Transform rIdx3 = FindChildRecursive(rightHand.transform, "hands:b_r_index3");
            Transform rMid3 = FindChildRecursive(rightHand.transform, "hands:b_r_middle3");
            Transform triggerTransform = FindChildRecursive(handGunGo.transform, "Trigger");
            Assert.IsNotNull(rIdx3);
            Assert.IsNotNull(rMid3);
            Assert.IsNotNull(triggerTransform);

            Vector3 triggerLocal = handGunGo.transform.InverseTransformPoint(triggerTransform.position);
            Vector3 idxRestLocal = handGunGo.transform.InverseTransformPoint(rIdx3.position);
            Vector3 midRestLocal = handGunGo.transform.InverseTransformPoint(rMid3.position);
            Debug.Log($"[TriggerLayer] Trigger={triggerLocal:F4}, Rest(G=1,T=0) index3={idxRestLocal:F4}, middle3={midRestLocal:F4}");

            // Index finger at Trigger=0 must sit extended near trigger (clearly forward of wrapped middle finger)
            Assert.Greater(idxRestLocal.z, midRestLocal.z + 0.03f,
                $"Expected index3 at Trigger=0 to extend forward near trigger rather than wrap with middle3. idx={idxRestLocal}, mid={midRestLocal}");

            Vector3 center = handGunGo.transform.position + handGunGo.transform.forward * 0.04f + handGunGo.transform.up * 0.045f;
            RenderCameraToPng(center - rightHand.transform.right * 0.34f, center, Path.Combine(ScreenshotDir, "pistol_grab_side_left.png"));
            RenderCameraToPng(center + rightHand.transform.right * 0.34f, center, Path.Combine(ScreenshotDir, "pistol_grab_side_right.png"));
            RenderCameraToPng(
                center + (-rightHand.transform.right * 0.24f + rightHand.transform.up * 0.14f + rightHand.transform.forward * 0.22f),
                center,
                Path.Combine(ScreenshotDir, "pistol_grab_3q.png"));

            // Now press Trigger=1 and fire in sync
            if (pistolController != null)
            {
                CustomMagazineSocket sock = handGunGo.GetComponentInChildren<CustomMagazineSocket>(true);
                Magazine mag = null;
                foreach (Magazine m in Object.FindObjectsOfType<Magazine>())
                {
                    if (!m.name.Contains("Rifle")) { mag = m; break; }
                }
                if (sock != null && mag != null && !sock.HasMagazine)
                {
                    mag.transform.position = sock.transform.position;
                    mag.transform.rotation = sock.transform.rotation;
                    sock.TrySnapCandidate(mag.GetComponent<CustomGrabbable>());
                }
                yield return new WaitForSeconds(0.30f);
                pistolController.RackSlide();
                int attemptsBefore = pistolController.FireAttemptsTotal;

                if (animInput != null)
                    animInput.SetManualInput(1f, 1f);
                yield return null;
                yield return null;

                rightHand.TriggerHeldObject();
                yield return null;
                yield return null;

                Vector3 idxPullLocal = handGunGo.transform.InverseTransformPoint(rIdx3.position);
                Debug.Log($"[TriggerLayer] Pull(G=1,T=1) index3={idxPullLocal:F4}, FireAttemptsDelta={pistolController.FireAttemptsTotal - attemptsBefore}");
                Assert.GreaterOrEqual(pistolController.FireAttemptsTotal - attemptsBefore, 1, "Trigger pull should fire GunController in sync.");
                Assert.Less(idxPullLocal.z, idxRestLocal.z - 0.005f, "Index finger should curl back onto trigger when Trigger=1.");

                Vector3 pullCenter = handGunGo.transform.position + handGunGo.transform.forward * 0.04f + handGunGo.transform.up * 0.045f;
                RenderCameraToPng(pullCenter - rightHand.transform.right * 0.34f, pullCenter, Path.Combine(ScreenshotDir, "pistol_grab_trigger_pull.png"));
                RenderCameraToPng(pullCenter + rightHand.transform.right * 0.34f, pullCenter, Path.Combine(ScreenshotDir, "pistol_grab_trigger_pull_right.png"));
            }

            // Point empty hand at SettingsMenuCanvas and render ray + reticle
            rightHand.Release();
            if (animInput != null)
            {
                animInput.SetManualInput(0f, 0f);
                animInput.ClearManualInput();
            }
            if (handAnim != null)
            {
                handAnim.SetFloat("Grip", 0f);
                handAnim.SetFloat("Trigger", 0f);
                handAnim.Update(0.5f);
            }
            yield return null;

            Vector3 menuCenter = menuGo.transform.position;
            Vector3 handPos = menuCenter - menuGo.transform.forward * 1.15f + menuGo.transform.right * 0.18f - Vector3.up * 0.12f;
            rightHand.transform.position = handPos;
            rightHand.transform.LookAt(menuCenter);
            yield return null;

            WorldSpaceUIRayPointer ray = rightHand.GetComponent<WorldSpaceUIRayPointer>();
            Assert.IsNotNull(ray);
            ray.StepPointer();
            Assert.IsTrue(ray.IsRayVisible, "Ray should be visible when aiming empty hand at SettingsMenuCanvas.");

            Vector3 mid = Vector3.Lerp(rightHand.transform.position, menuCenter, 0.50f);
            Vector3 camPos = rightHand.transform.position + menuGo.transform.right * 0.65f + Vector3.up * 0.25f - menuGo.transform.forward * 0.30f;
            RenderCameraToPng(camPos, mid, Path.Combine(ScreenshotDir, "ui_ray_pointing.png"));
        }

        private static void RenderCameraToPng(Vector3 camPos, Vector3 lookAtPos, string filePath)
        {
            const int width = 1280;
            const int height = 720;

            GameObject camGo = new GameObject("PlayModeScreenshotCam");
            Camera cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.28f, 0.31f, 0.35f, 1f);
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 50f;
            cam.fieldOfView = 45f;
            cam.transform.position = camPos;
            cam.transform.LookAt(lookAtPos, Vector3.up);

            // Temporary key/fill light attached to screenshot camera so dark shadowed sides are clearly inspectable
            Light fillLight = camGo.AddComponent<Light>();
            fillLight.type = LightType.Directional;
            fillLight.intensity = 0.85f;
            fillLight.shadows = LightShadows.None;

            RenderTexture rt = new RenderTexture(width, height, 24);
            cam.targetTexture = rt;
            Texture2D tex = new Texture2D(width, height, TextureFormat.RGB24, false);

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            cam.Render();
            tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            tex.Apply();

            RenderTexture.active = prev;
            cam.targetTexture = null;
            rt.Release();
            Object.Destroy(rt);
            Object.Destroy(camGo);

            File.WriteAllBytes(filePath, tex.EncodeToPNG());
            Object.Destroy(tex);
        }

        private static Transform FindChildRecursive(Transform root, string exactName)
        {
            if (root.name == exactName)
                return root;

            for (int i = 0; i < root.childCount; i++)
            {
                Transform found = FindChildRecursive(root.GetChild(i), exactName);
                if (found != null)
                    return found;
            }

            return null;
        }
    }
}
