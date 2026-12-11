using System.Collections;
using NUnit.Framework;
using Project.Core;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace Project.Tests.PlayMode
{
    public class ComfortUIAndSettingsPlayModeTests
    {
        [UnityTest]
        public IEnumerator SettingsMenu_RayAndPokeInteraction_WorkWithoutHeadLockedCanvases()
        {
            AsyncOperation loadOp = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!loadOp.isDone)
                yield return null;

            // Let Start() initialize menu + pools
            yield return null;
            yield return null;

            GameObject player = GameObject.Find("VR Player");
            Assert.IsNotNull(player, "VR Player not found in SampleScene.");

            // Requirement: Nothing in the UI locked to player's head (no head-anchored Canvases)
            Canvas[] playerCanvases = player.GetComponentsInChildren<Canvas>(true);
            Assert.AreEqual(0, playerCanvases.Length, "Found Canvas inside VR Player hierarchy; world-space UI must not be head-locked.");

            GameObject menuGo = GameObject.Find("SettingsMenuCanvas");
            Assert.IsNotNull(menuGo, "SettingsMenuCanvas not found in SampleScene.");
            Canvas menuCanvas = menuGo.GetComponent<Canvas>();
            Assert.AreEqual(RenderMode.WorldSpace, menuCanvas.renderMode);

            SettingsMenuController menuCtrl = menuGo.GetComponent<SettingsMenuController>();
            VRLocomotion loco = Object.FindObjectOfType<VRLocomotion>();
            VRPlayerSettings settings = Object.FindObjectOfType<VRPlayerSettings>();
            Assert.IsNotNull(menuCtrl);
            Assert.IsNotNull(loco);
            Assert.IsNotNull(settings);

            // Prevent overwriting user's real persistent save during test
            string tempSave = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"playmode_save_{System.Guid.NewGuid():N}.json");
            menuCtrl.SetCustomSavePath(tempSave);

            // Ensure clean initial state (Smooth, Vignette off, Right-handed, Standing)
            loco.SetTurnMode(TurnMode.Smooth);
            loco.SetComfortVignetteEnabled(false);
            settings.SetLeftHandedMode(false);
            settings.SetSeatedMode(false);
            menuCtrl.RefreshUI();

            WorldSpaceUIRayPointer[] rayPointers = player.GetComponentsInChildren<WorldSpaceUIRayPointer>(true);
            WorldSpaceUIPokeInteractor[] pokeInteractors = player.GetComponentsInChildren<WorldSpaceUIPokeInteractor>(true);
            Assert.GreaterOrEqual(rayPointers.Length, 2);
            Assert.GreaterOrEqual(pokeInteractors.Length, 2);

            WorldSpaceUIRayPointer offHandRay = rayPointers[0];
            WorldSpaceUIPokeInteractor offHandPoke = pokeInteractors[0];

            // 1. RAY INTERACTION TEST: Aim ray from 1.2m away at TurnModeButton and click via simulated trigger
            Button turnBtn = menuGo.transform.Find("Background/TurnModeButton").GetComponent<Button>();
            Vector3 turnBtnWorld = turnBtn.transform.position;
            offHandRay.transform.position = turnBtnWorld + menuCanvas.transform.forward * -1.2f;
            offHandRay.transform.rotation = Quaternion.LookRotation((turnBtnWorld - offHandRay.transform.position).normalized, Vector3.up);
            WorldSpaceUIHitUtility.RefreshCanvases();

            offHandRay.SetSimulatedTrigger(true);
            offHandRay.StepPointer();
            Assert.IsTrue(offHandRay.IsRayVisible, "Ray beam should be visible when free hand aims at world-space button.");
            Assert.AreSame(turnBtn, offHandRay.HoveredSelectable);

            offHandRay.SetSimulatedTrigger(false);
            offHandRay.StepPointer();
            offHandRay.ClearSimulatedTrigger();

            Assert.AreEqual(TurnMode.Snap, loco.CurrentTurnMode, "Clicking TurnModeButton via ray should switch TurnMode to Snap.");

            // Ray drag on SnapAngleSlider toward right side
            Slider snapSlider = menuGo.transform.Find("Background/SnapAngleSlider").GetComponent<Slider>();
            RectTransform sliderRt = snapSlider.transform as RectTransform;
            Vector3 sliderRightWorld = sliderRt.TransformPoint(new Vector3(sliderRt.rect.xMax * 0.8f, 0f, 0f));
            offHandRay.transform.position = sliderRightWorld + menuCanvas.transform.forward * -1.2f;
            offHandRay.transform.rotation = Quaternion.LookRotation((sliderRightWorld - offHandRay.transform.position).normalized, Vector3.up);

            float beforeAngle = loco.SnapTurnAngle;
            offHandRay.SetSimulatedTrigger(true);
            offHandRay.StepPointer();
            offHandRay.SetSimulatedTrigger(false);
            offHandRay.StepPointer();
            offHandRay.ClearSimulatedTrigger();
            Assert.Greater(loco.SnapTurnAngle, beforeAngle, "Ray-dragging SnapAngleSlider should increase SnapTurnAngle.");

            // 2. POKE INTERACTION TEST: Press fingertip directly onto VignetteToggle, LeftHandedToggle, SeatedToggle
            Toggle vigToggle = menuGo.transform.Find("Background/VignetteToggle").GetComponent<Toggle>();
            Vector3 vigWorld = vigToggle.transform.position;
            // Approach from front (-forward of UI plane) to contact point
            offHandPoke.StepPokeAt(vigWorld - menuCanvas.transform.forward * 0.10f);
            offHandPoke.StepPokeAt(vigWorld - menuCanvas.transform.forward * 0.005f);
            Assert.IsTrue(loco.ComfortVignetteEnabled, "Poking VignetteToggle should enable ComfortVignette.");
            offHandPoke.StepPokeAt(vigWorld - menuCanvas.transform.forward * 0.10f);

            // Wait past pokeCooldown (0.2s) and poke LeftHandedToggle & SeatedToggle
            yield return new WaitForSecondsRealtime(0.25f);
            Toggle leftToggle = menuGo.transform.Find("Background/LeftHandedToggle").GetComponent<Toggle>();
            offHandPoke.StepPokeAt(leftToggle.transform.position - menuCanvas.transform.forward * 0.005f);
            Assert.IsTrue(settings.LeftHandedMode, "Poking LeftHandedToggle should enable LeftHandedMode.");
            offHandPoke.StepPokeAt(leftToggle.transform.position - menuCanvas.transform.forward * 0.10f);

            yield return new WaitForSecondsRealtime(0.25f);
            Toggle seatedToggle = menuGo.transform.Find("Background/SeatedToggle").GetComponent<Toggle>();
            offHandPoke.StepPokeAt(seatedToggle.transform.position - menuCanvas.transform.forward * 0.005f);
            Assert.IsTrue(settings.SeatedMode, "Poking SeatedToggle should enable SeatedMode.");

            // Save check
            Assert.IsTrue(System.IO.File.Exists(tempSave), "Changing settings should persist SaveDataV2 JSON.");
            SaveDataV2 persisted = SaveSystem.LoadFromFile(tempSave, out _);
            Assert.AreEqual(TurnMode.Snap, persisted.turnMode);
            Assert.IsTrue(persisted.comfortVignetteEnabled);
            Assert.IsTrue(persisted.leftHandedMode);
            Assert.IsTrue(persisted.seatedMode);

            if (System.IO.File.Exists(tempSave))
                System.IO.File.Delete(tempSave);
        }

        [UnityTest]
        public IEnumerator Locomotion_SnapSmoothAndVignette_SwitchIndependentlyAtRuntime()
        {
            GameObject rig = new GameObject("TestVRRig");
            GameObject head = new GameObject("TestHead");
            head.transform.SetParent(rig.transform, false);
            ComfortVignette vignette = head.AddComponent<ComfortVignette>();
            VRLocomotion loco = rig.AddComponent<VRLocomotion>();
            loco.SetComfortVignette(vignette);

            yield return null;

            // Smooth turn rotates continuously
            loco.SetTurnMode(TurnMode.Smooth);
            loco.SetSmoothTurnSpeed(90f);
            float yawStart = rig.transform.eulerAngles.y;
            Assert.IsTrue(loco.ApplyTurnInput(new Vector2(1f, 0f), 0.2f));
            float smoothDelta = Mathf.DeltaAngle(yawStart, rig.transform.eulerAngles.y);
            Assert.AreEqual(18f, smoothDelta, 0.5f);

            // Switch to Snap turn (45 deg): one flick = 45 deg, holding stick = 0 deg until reset
            loco.SetTurnMode(TurnMode.Snap);
            loco.SetSnapTurnAngle(45f);
            float yawBeforeSnap = rig.transform.eulerAngles.y;
            Assert.IsTrue(loco.ApplyTurnInput(new Vector2(1f, 0f), 0.02f));
            Assert.AreEqual(45f, Mathf.DeltaAngle(yawBeforeSnap, rig.transform.eulerAngles.y), 0.5f);
            Assert.IsFalse(loco.ApplyTurnInput(new Vector2(1f, 0f), 0.02f), "Held stick must not repeatedly snap before release.");
            loco.ApplyTurnInput(Vector2.zero, 0.02f); // Reset stick
            Assert.IsTrue(loco.ApplyTurnInput(new Vector2(-1f, 0f), 0.02f));
            Assert.AreEqual(0f, Mathf.DeltaAngle(yawBeforeSnap, rig.transform.eulerAngles.y), 0.5f);

            // Comfort Vignette toggles independently of turn mode
            loco.SetComfortVignetteEnabled(true);
            loco.SetSimulatedInput(new Vector2(0f, 1f), Vector2.zero);
            yield return new WaitForSeconds(0.15f);
            Assert.Greater(vignette.CurrentIntensity, 0.2f, "Vignette should darken periphery during motion when enabled.");

            loco.SetComfortVignetteEnabled(false);
            yield return new WaitForSeconds(0.25f);
            Assert.AreEqual(0f, vignette.CurrentIntensity, 0.02f, "Vignette should fade completely off when disabled.");
            loco.ClearSimulatedInput();

            Object.Destroy(rig);
        }

        [UnityTest]
        public IEnumerator XROrigin_FloorModeStandingStart_ZeroArtificialOffset_SeatedBoostOnlyWhenEnabled()
        {
            AsyncOperation loadOp = SceneManager.LoadSceneAsync(0, LoadSceneMode.Single);
            while (!loadOp.isDone)
                yield return null;

            yield return null;

            GameObject player = GameObject.Find("VR Player");
            Assert.IsNotNull(player);
            XROrigin xrOrigin = player.GetComponent<XROrigin>();
            VRPlayerSettings settings = player.GetComponent<VRPlayerSettings>();
            Assert.IsNotNull(xrOrigin);
            Assert.IsNotNull(settings);

            // 1. Root sits on floor Y = 0 and XROrigin uses Floor tracking origin
            Assert.AreEqual(0f, player.transform.position.y, 0.001f);
            Assert.AreEqual(XROrigin.TrackingOriginMode.Floor, xrOrigin.RequestedTrackingOriginMode);

            // Ensure standing mode cleanly yields 0 offset even after SettingsMenuController Start()
            settings.SetSeatedMode(false);
            Assert.IsFalse(settings.SeatedMode);
            Assert.AreEqual(0f, xrOrigin.CameraYOffset, 0.001f);
            Assert.AreEqual(0f, xrOrigin.CameraFloorOffsetObject.transform.localPosition.y, 0.001f);

            // Simulate Quest 3 OpenXR standing head pose (1.65m above real floor) -> world camera must equal 1.65m (no floating)
            xrOrigin.Camera.transform.localPosition = new Vector3(0f, 1.65f, 0f);
            Assert.AreEqual(1.65f, xrOrigin.Camera.transform.position.y, 0.001f);

            // Simulate seated Quest 3 pose (1.15m) with SeatedMode ON -> boosts CameraYOffset by +0.50m to restore 1.65m eye height
            xrOrigin.Camera.transform.localPosition = new Vector3(0f, 1.15f, 0f);
            settings.SetSeatedMode(true);
            Assert.AreEqual(0.50f, xrOrigin.CameraYOffset, 0.01f);
            Assert.AreEqual(1.65f, xrOrigin.Camera.transform.position.y, 0.01f);

            // Turning SeatedMode back OFF resets CameraYOffset cleanly to 0
            settings.SetSeatedMode(false);
            Assert.AreEqual(0f, xrOrigin.CameraYOffset, 0.001f);
            Assert.AreEqual(0f, xrOrigin.CameraFloorOffsetObject.transform.localPosition.y, 0.001f);
        }
    }
}
