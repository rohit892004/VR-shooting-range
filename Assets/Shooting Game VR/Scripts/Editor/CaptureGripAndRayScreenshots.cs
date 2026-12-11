using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Captures Play Mode verification screenshots for:
    /// 1) Right Hand gripping Hand Gun (left-side, right-side, and 3/4 views) with Grip=1 closed fist,
    /// 2) Empty Right Hand aiming UIRayOrigin + LineRenderer + reticle dot at SettingsMenuCanvas.
    /// </summary>
    public static class CaptureGripAndRayScreenshots
    {
        private const string OutputDir = @"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153\scratch\screenshots";
        private static int step;
        private static double nextStepTime;
        private static bool batchExitOnFinish;

        [MenuItem("Tools/VR Shooting/Capture Grip And Ray Screenshots")]
        public static void RunMenu()
        {
            StartCapture(exitEditorWhenDone: false);
        }

        public static void RunBatchMode()
        {
            StartCapture(exitEditorWhenDone: true);
        }

        private static void StartCapture(bool exitEditorWhenDone)
        {
            batchExitOnFinish = exitEditorWhenDone;
            step = 0;
            nextStepTime = 0d;

            Directory.CreateDirectory(OutputDir);
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity", OpenSceneMode.Single);

            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
            EditorApplication.isPlaying = true;
        }

        private static void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying)
                return;

            double now = EditorApplication.timeSinceStartup;
            if (now < nextStepTime)
                return;

            if (step == 0)
            {
                step = 1;
                nextStepTime = now + 0.35;
                return;
            }

            GameObject player = GameObject.Find("VR Player");
            CustomHand rightHand = FindHand(player, CustomHand.HandSide.Right);
            CustomHand leftHand = FindHand(player, CustomHand.HandSide.Left);
            GameObject handGunGo = GameObject.Find("Hand Gun");
            GameObject menuGo = GameObject.Find("SettingsMenuCanvas");

            if (rightHand == null || handGunGo == null || menuGo == null)
            {
                Debug.LogError("[CaptureGripAndRayScreenshots] Missing VR Player, Hand Gun, or SettingsMenuCanvas.");
                Finish(1);
                return;
            }

            if (step == 1)
            {
                foreach (Behaviour b in player.GetComponentsInChildren<Behaviour>(true))
                {
                    if (b != null && b.GetType().Name == "TrackedPoseDriver")
                        b.enabled = false;
                }

                // Keep VR Player away from UI/colliders and hold Right Hand in natural forward aiming pose
                rightHand.transform.position = new Vector3(0.4f, 1.45f, 0.3f);
                rightHand.transform.rotation = Quaternion.identity;
                if (leftHand != null)
                {
                    leftHand.transform.position = new Vector3(-0.35f, 1.35f, 0.3f);
                    leftHand.transform.rotation = Quaternion.identity;
                }

                Animator handAnim = rightHand.GetComponentInChildren<Animator>(true);
                if (handAnim != null)
                {
                    var animateScript = handAnim.GetComponent<AnimateHandOnInput>();
                    if (animateScript != null) animateScript.enabled = false;
                    handAnim.SetFloat("Grip", 1f);
                    handAnim.SetFloat("Trigger", 0f);
                    handAnim.Update(0.5f);
                }

                CustomGrabbable pistolGrab = handGunGo.GetComponent<CustomGrabbable>();
                handGunGo.transform.position = rightHand.GrabAttachPoint.position;
                handGunGo.transform.rotation = rightHand.GrabAttachPoint.rotation;
                Physics.SyncTransforms();
                rightHand.Grab(pistolGrab);

                step = 2;
                nextStepTime = now + 0.45;
                return;
            }

            if (step == 2)
            {
                Animator handAnim = rightHand.GetComponentInChildren<Animator>(true);
                if (handAnim != null)
                {
                    handAnim.SetFloat("Grip", 1f);
                    handAnim.SetFloat("Trigger", 0f);
                    handAnim.Update(0.1f);
                }

                Vector3 center = handGunGo.transform.position + handGunGo.transform.forward * 0.04f + handGunGo.transform.up * 0.045f;

                // Left-side view (-X looking +X, matching reference screenshot orientation)
                RenderToPng(
                    center - rightHand.transform.right * 0.34f,
                    center,
                    Path.Combine(OutputDir, "pistol_grab_side_left.png"));

                // Right-side view (+X looking -X) to inspect trigger finger & palm heel on backstrap
                RenderToPng(
                    center + rightHand.transform.right * 0.34f,
                    center,
                    Path.Combine(OutputDir, "pistol_grab_side_right.png"));

                // 3/4 view (front-left-above)
                RenderToPng(
                    center + (-rightHand.transform.right * 0.24f + rightHand.transform.up * 0.14f + rightHand.transform.forward * 0.22f),
                    center,
                    Path.Combine(OutputDir, "pistol_grab_3q.png"));

                // Release pistol & point empty hand directly at SettingsMenuCanvas center/button
                rightHand.Release();
                if (handAnim != null)
                {
                    handAnim.SetFloat("Grip", 0f);
                    handAnim.SetFloat("Trigger", 0f);
                    handAnim.Update(0.5f);
                }

                Vector3 menuCenter = menuGo.transform.position;
                Vector3 handPos = menuCenter - menuGo.transform.forward * 1.15f + menuGo.transform.right * 0.18f - Vector3.up * 0.12f;
                rightHand.transform.position = handPos;
                rightHand.transform.LookAt(menuCenter);

                WorldSpaceUIRayPointer ray = rightHand.GetComponent<WorldSpaceUIRayPointer>();
                if (ray != null)
                    ray.StepPointer();

                step = 3;
                nextStepTime = now + 0.25;
                return;
            }

            if (step == 3)
            {
                WorldSpaceUIRayPointer ray = rightHand.GetComponent<WorldSpaceUIRayPointer>();
                if (ray != null)
                    ray.StepPointer();

                Vector3 menuCenter = menuGo.transform.position;
                Vector3 mid = Vector3.Lerp(rightHand.transform.position, menuCenter, 0.50f);
                Vector3 camPos = rightHand.transform.position + menuGo.transform.right * 0.65f + Vector3.up * 0.25f - menuGo.transform.forward * 0.30f;
                RenderToPng(camPos, mid, Path.Combine(OutputDir, "ui_ray_pointing.png"));

                Debug.Log($"[CaptureGripAndRayScreenshots] Saved screenshots to {OutputDir}");
                Finish(0);
            }
        }

        private static CustomHand FindHand(GameObject player, CustomHand.HandSide side)
        {
            if (player == null) return null;
            foreach (CustomHand h in player.GetComponentsInChildren<CustomHand>(true))
            {
                if (h.Side == side) return h;
            }
            return null;
        }

        private static void RenderToPng(Vector3 camPos, Vector3 lookAtPos, string filePath)
        {
            const int width = 1280;
            const int height = 720;

            GameObject camGo = new GameObject("TempScreenshotCam");
            Camera cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.28f, 0.31f, 0.35f, 1f);
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 50f;
            cam.fieldOfView = 45f;
            cam.transform.position = camPos;
            cam.transform.LookAt(lookAtPos, Vector3.up);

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
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(camGo);

            File.WriteAllBytes(filePath, tex.EncodeToPNG());
            Object.DestroyImmediate(tex);
        }

        private static void Finish(int exitCode)
        {
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.isPlaying = false;
            if (batchExitOnFinish)
                EditorApplication.Exit(exitCode);
        }
    }
}
