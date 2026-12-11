using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Separates index-finger trigger curl from the Base Layer grip/fist blend on both
    /// Left Hand Animator.controller and Right Hand Animator.controller by creating
    /// index-only AnimationClips, Transform AvatarMasks, and an override Index Trigger Layer
    /// driven independently by the "Trigger" parameter.
    /// </summary>
    public static class SetupHandTriggerAnimatorLayers
    {
        private const string AnimFolder = "Assets/Animated Hands/Animations";
        private const string RightControllerPath = AnimFolder + "/Right Hand Animator.controller";
        private const string LeftControllerPath = AnimFolder + "/Left Hand Animator.controller";
        private const string RightMaskPath = AnimFolder + "/RightIndexFingerMask.mask";
        private const string LeftMaskPath = AnimFolder + "/LeftIndexFingerMask.mask";
        private const string RightRestClipPath = AnimFolder + "/r_hand_index_rest.anim";
        private const string RightPullClipPath = AnimFolder + "/r_hand_index_pull.anim";
        private const string LeftRestClipPath = AnimFolder + "/l_hand_index_rest.anim";
        private const string LeftPullClipPath = AnimFolder + "/l_hand_index_pull.anim";
        private const string VRPlayerPrefabPath = "Assets/Shooting Game VR/Prefabs/VR Player.prefab";

        // Relaxed slightly-curled index pose resting right next to / beside the trigger at Trigger=0
        private static readonly Quaternion Index1RestRot = Quaternion.Euler(304f, 108f, 52f);
        private static readonly Quaternion Index2RestRot = Quaternion.Euler(0f, 0f, 324f);
        private static readonly Quaternion Index3RestRot = Quaternion.Euler(0f, 0f, 336f);

        // Curled index pose pressing directly onto the pistol trigger mesh at Trigger=1
        private static readonly Quaternion Index1PullRot = Quaternion.Euler(302f, 110f, 45f);
        private static readonly Quaternion Index2PullRot = Quaternion.Euler(0f, 0f, 306f);
        private static readonly Quaternion Index3PullRot = Quaternion.Euler(0f, 0f, 322f);

        [MenuItem("Tools/VR Shooting/Setup Hand Trigger Animator Layers")]
        public static void RunMenu()
        {
            RunBatchMode();
            Debug.Log("[SetupHandTriggerAnimatorLayers] Configured independent Index Trigger Layer on Left & Right Hand Animators.");
        }

        public static void RunBatchMode()
        {
            GameObject playerRoot = PrefabUtility.LoadPrefabContents(VRPlayerPrefabPath);
            if (playerRoot == null)
            {
                Debug.LogError("[SetupHandTriggerAnimatorLayers] Could not load VR Player prefab.");
                return;
            }

            try
            {
                Transform rightModel = FindHandModel(playerRoot, "Right Hand Model");
                Transform leftModel = FindHandModel(playerRoot, "Left Hand Model");

                if (rightModel != null)
                {
                    ConfigureHandAnimator(
                        rightModel,
                        RightControllerPath,
                        RightMaskPath,
                        RightRestClipPath,
                        RightPullClipPath,
                        "hands:b_r_index1",
                        "hands:b_r_index2",
                        "hands:b_r_index3");
                }

                if (leftModel != null)
                {
                    ConfigureHandAnimator(
                        leftModel,
                        LeftControllerPath,
                        LeftMaskPath,
                        LeftRestClipPath,
                        LeftPullClipPath,
                        "hands:b_l_index1",
                        "hands:b_l_index2",
                        "hands:b_l_index3");
                }

                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(playerRoot);
            }
        }

        private static Transform FindHandModel(GameObject root, string modelName)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == modelName)
                    return t;
            }
            return null;
        }

        private static void ConfigureHandAnimator(
            Transform handModelRoot,
            string controllerPath,
            string maskPath,
            string restClipPath,
            string pullClipPath,
            string idx1Name,
            string idx2Name,
            string idx3Name)
        {
            List<string> allPaths = new List<string>(32);
            CollectTransformPaths(handModelRoot, handModelRoot, allPaths);

            string p1 = FindBonePath(handModelRoot, idx1Name);
            string p2 = FindBonePath(handModelRoot, idx2Name);
            string p3 = FindBonePath(handModelRoot, idx3Name);

            AvatarMask mask = CreateOrUpdateMask(maskPath, allPaths, p1, p2, p3);
            AnimationClip restClip = CreateOrUpdateClip(restClipPath, p1, p2, p3, Index1RestRot, Index2RestRot, Index3RestRot);
            AnimationClip pullClip = CreateOrUpdateClip(pullClipPath, p1, p2, p3, Index1PullRot, Index2PullRot, Index3PullRot);

            AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (controller == null)
            {
                Debug.LogError($"[SetupHandTriggerAnimatorLayers] Missing AnimatorController at {controllerPath}");
                return;
            }

            // Ensure Base Layer drives Grip-based curl cleanly with explicit Weight 1
            AnimatorControllerLayer[] layers = controller.layers;
            const string layerName = "Index Trigger Layer";
            for (int i = layers.Length - 1; i >= 1; i--)
            {
                if (layers[i].name == layerName)
                    controller.RemoveLayer(i);
            }

            AnimatorStateMachine triggerSm = new AnimatorStateMachine
            {
                name = layerName,
                hideFlags = HideFlags.HideInHierarchy
            };
            AssetDatabase.AddObjectToAsset(triggerSm, controller);

            BlendTree triggerTree = new BlendTree
            {
                name = "Trigger Index Curl",
                blendType = BlendTreeType.Simple1D,
                blendParameter = "Trigger",
                useAutomaticThresholds = false,
                hideFlags = HideFlags.HideInHierarchy
            };
            AssetDatabase.AddObjectToAsset(triggerTree, controller);
            triggerTree.AddChild(restClip, 0f);
            triggerTree.AddChild(pullClip, 1f);

            AnimatorState triggerState = triggerSm.AddState("Trigger Index Blend", new Vector3(280f, 110f, 0f));
            triggerState.motion = triggerTree;
            triggerState.writeDefaultValues = false;
            triggerSm.defaultState = triggerState;

            AnimatorControllerLayer triggerLayer = new AnimatorControllerLayer
            {
                name = layerName,
                avatarMask = mask,
                blendingMode = AnimatorLayerBlendingMode.Override,
                defaultWeight = 1f,
                stateMachine = triggerSm
            };

            controller.AddLayer(triggerLayer);
            EditorUtility.SetDirty(controller);
        }

        private static void CollectTransformPaths(Transform root, Transform current, List<string> paths)
        {
            if (current != root)
                paths.Add(AnimationUtility.CalculateTransformPath(current, root));

            for (int i = 0; i < current.childCount; i++)
                CollectTransformPaths(root, current.GetChild(i), paths);
        }

        private static string FindBonePath(Transform root, string exactName)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == exactName)
                    return AnimationUtility.CalculateTransformPath(t, root);
            }
            return string.Empty;
        }

        private static AvatarMask CreateOrUpdateMask(string maskPath, List<string> allPaths, string p1, string p2, string p3)
        {
            AvatarMask mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(maskPath);
            if (mask == null)
            {
                mask = new AvatarMask();
                AssetDatabase.CreateAsset(mask, maskPath);
            }

            // Disable humanoid body parts so TransformMask controls exact bones cleanly
            for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++)
                mask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, false);

            mask.transformCount = allPaths.Count;
            for (int i = 0; i < allPaths.Count; i++)
            {
                string path = allPaths[i];
                bool active = path == p1 || path == p2 || path == p3;
                mask.SetTransformPath(i, path);
                mask.SetTransformActive(i, active);
            }

            EditorUtility.SetDirty(mask);
            return mask;
        }

        private static AnimationClip CreateOrUpdateClip(
            string clipPath,
            string p1,
            string p2,
            string p3,
            Quaternion q1,
            Quaternion q2,
            Quaternion q3)
        {
            AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            if (clip == null)
            {
                clip = new AnimationClip();
                AssetDatabase.CreateAsset(clip, clipPath);
            }

            clip.ClearCurves();
            SetConstantQuaternionCurve(clip, p1, q1);
            SetConstantQuaternionCurve(clip, p2, q2);
            SetConstantQuaternionCurve(clip, p3, q3);
            clip.EnsureQuaternionContinuity();

            EditorUtility.SetDirty(clip);
            return clip;
        }

        private static void SetConstantQuaternionCurve(AnimationClip clip, string path, Quaternion q)
        {
            if (string.IsNullOrEmpty(path))
                return;

            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.x", AnimationCurve.Constant(0f, 0.1f, q.x));
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.y", AnimationCurve.Constant(0f, 0.1f, q.y));
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.z", AnimationCurve.Constant(0f, 0.1f, q.z));
            clip.SetCurve(path, typeof(Transform), "m_LocalRotation.w", AnimationCurve.Constant(0f, 0.1f, q.w));
        }
    }
}
