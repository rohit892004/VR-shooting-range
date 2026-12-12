using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Editor
{
    /// <summary>
    /// Applies anatomically aligned GrabAnchor and UIRayOrigin transforms on VR Player hands
    /// and AttachTransform positions/rotations on Hand Gun and Rifle prefabs and SampleScene.
    /// </summary>
    public static class FixWeaponGripPoses
    {
        private const string VRPlayerPrefabPath = "Assets/Shooting Game VR/Prefabs/VR Player.prefab";
        private const string HandGunPrefabPath = "Assets/Shooting Game VR/Prefabs/Hand Gun.prefab";
        private const string RiflePrefabPath = "Assets/Shooting Game VR/Prefabs/Rifle.prefab";
        private const string SampleScenePath = "Assets/Scenes/SampleScene.unity";

        private static readonly Vector3 RightGrabAnchorLocalPos = new Vector3(0.028f, -0.028f, -0.026f);
        private static readonly Vector3 RightGrabAnchorLocalEuler = new Vector3(0f, -5f, 0f);
        private static readonly Vector3 LeftGrabAnchorLocalPos = new Vector3(-0.032f, -0.028f, -0.026f);
        private static readonly Vector3 LeftGrabAnchorLocalEuler = new Vector3(0f, 5f, 0f);

        private static readonly Vector3 RightRayOriginLocalPos = new Vector3(0.028f, -0.010f, 0.046f);
        private static readonly Vector3 LeftRayOriginLocalPos = new Vector3(-0.030f, -0.010f, 0.046f);

        private static readonly Vector3 PistolAttachLocalPos = new Vector3(0f, 0.034f, 0.0165f);
        // Manually tuned and visually verified (-55 deg X pitch in SampleScene.unity for Quest 3 controller ergonomics);
        // preserve this value so running this tool does not revert the verified grip pose.
        private static readonly Vector3 PistolAttachLocalEuler = new Vector3(-55f, 0f, 0f);
        private static readonly Vector3 RifleMainGripLocalPos = new Vector3(0f, -0.022f, -0.046f);
        private static readonly Vector3 RifleMainGripLocalEuler = new Vector3(-15f, 0f, 0f);
        private static readonly Vector3 RifleForegripLocalPos = new Vector3(0f, -0.020f, 0.280f);

        [MenuItem("Tools/VR Shooting/Fix Weapon Grip Poses")]
        public static void RunMenu()
        {
            ApplyToPrefab(VRPlayerPrefabPath, ApplyPlayerHandAnchors);
            ApplyToPrefab(RiflePrefabPath, ApplyRifleAttachTransforms);
            ApplyToActiveOrSampleScene(saveScene: false);
            AssetDatabase.SaveAssets();
            Debug.Log("[FixWeaponGripPoses] Applied weapon grip poses and UIRayOrigin transforms.");
        }

        public static void RunBatchMode()
        {
            ApplyToPrefab(VRPlayerPrefabPath, ApplyPlayerHandAnchors);
            ApplyToPrefab(RiflePrefabPath, ApplyRifleAttachTransforms);
            ApplyToActiveOrSampleScene(saveScene: true);
            AssetDatabase.SaveAssets();
        }

        private static void ApplyToPrefab(string prefabPath, System.Action<GameObject> mutator)
        {
            GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
            if (root == null)
                return;

            mutator(root);
            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            PrefabUtility.UnloadPrefabContents(root);
        }

        private static void ApplyToActiveOrSampleScene(bool saveScene)
        {
            Scene scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || scene.path != SampleScenePath)
                scene = EditorSceneManager.OpenScene(SampleScenePath, OpenSceneMode.Single);

            GameObject player = GameObject.Find("VR Player");
            if (player != null)
                ApplyPlayerHandAnchors(player);

            GameObject handGun = GameObject.Find("Hand Gun");
            if (handGun != null)
            {
                ApplyPistolAttachTransform(handGun);
                PrefabUtility.SaveAsPrefabAsset(handGun, HandGunPrefabPath);
            }

            GameObject rifle = GameObject.Find("Rifle");
            if (rifle != null)
                ApplyRifleAttachTransforms(rifle);

            EditorSceneManager.MarkSceneDirty(scene);
            if (saveScene)
                EditorSceneManager.SaveScene(scene);
        }

        private static void ApplyPlayerHandAnchors(GameObject playerRoot)
        {
            CustomHand[] hands = playerRoot.GetComponentsInChildren<CustomHand>(true);
            for (int i = 0; i < hands.Length; i++)
            {
                CustomHand hand = hands[i];
                bool isRight = hand.Side == CustomHand.HandSide.Right;

                Transform grabAnchor = FindOrCreateChild(hand.transform, "GrabAnchor");
                grabAnchor.localPosition = isRight ? RightGrabAnchorLocalPos : LeftGrabAnchorLocalPos;
                grabAnchor.localRotation = Quaternion.Euler(isRight ? RightGrabAnchorLocalEuler : LeftGrabAnchorLocalEuler);
                grabAnchor.localScale = Vector3.one;

                SerializedObject handSo = new SerializedObject(hand);
                SerializedProperty attachProp = handSo.FindProperty("grabAttachPoint");
                if (attachProp != null)
                {
                    attachProp.objectReferenceValue = grabAnchor;
                    handSo.ApplyModifiedPropertiesWithoutUndo();
                }

                Transform rayOrigin = FindOrCreateChild(hand.transform, "UIRayOrigin");
                rayOrigin.localPosition = isRight ? RightRayOriginLocalPos : LeftRayOriginLocalPos;
                rayOrigin.localRotation = Quaternion.identity;
                rayOrigin.localScale = Vector3.one;

                WorldSpaceUIRayPointer rayPointer = hand.GetComponent<WorldSpaceUIRayPointer>();
                if (rayPointer != null)
                {
                    SerializedObject raySo = new SerializedObject(rayPointer);
                    SerializedProperty originProp = raySo.FindProperty("rayOriginTransform");
                    SerializedProperty alwaysShowProp = raySo.FindProperty("alwaysShowBeamWhenFree");
                    if (originProp != null)
                        originProp.objectReferenceValue = rayOrigin;
                    if (alwaysShowProp != null)
                        alwaysShowProp.boolValue = false;
                    raySo.ApplyModifiedPropertiesWithoutUndo();
                }
            }
        }

        private static Transform FindOrCreateChild(Transform parent, string childName)
        {
            Transform existing = parent.Find(childName);
            if (existing != null)
                return existing;

            GameObject go = new GameObject(childName);
            existing = go.transform;
            existing.SetParent(parent, false);
            return existing;
        }

        private static void ApplyPistolAttachTransform(GameObject handGunRoot)
        {
            CustomGrabbable grabbable = handGunRoot.GetComponent<CustomGrabbable>();
            if (grabbable == null)
                return;

            Transform attach = grabbable.AttachTransform;
            if (attach == handGunRoot.transform)
            {
                Transform gunBody = handGunRoot.transform.Find("Gun Body");
                Transform parent = gunBody != null ? gunBody : handGunRoot.transform;
                GameObject go = new GameObject("AttachTransform");
                attach = go.transform;
                attach.SetParent(parent, false);
            }

            attach.name = "AttachTransform";
            attach.localPosition = PistolAttachLocalPos;
            attach.localRotation = Quaternion.Euler(PistolAttachLocalEuler);

            SerializedObject so = new SerializedObject(grabbable);
            SerializedProperty attachProp = so.FindProperty("attachTransform");
            if (attachProp != null)
            {
                attachProp.objectReferenceValue = attach;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private static void ApplyRifleAttachTransforms(GameObject rifleRoot)
        {
            Transform mainGrip = rifleRoot.transform.Find("MainGripAttach");
            if (mainGrip != null)
            {
                mainGrip.localPosition = RifleMainGripLocalPos;
                mainGrip.localRotation = Quaternion.Euler(RifleMainGripLocalEuler);
            }

            Transform foregrip = rifleRoot.transform.Find("ForegripAttach");
            if (foregrip != null)
            {
                foregrip.localPosition = RifleForegripLocalPos;
                foregrip.localRotation = Quaternion.identity;
            }
        }
    }
}
