using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Editor
{
    public static class FixXROriginAndFloor
    {
        private const string VRPlayerPrefabPath = "Assets/Shooting Game VR/Prefabs/VR Player.prefab";

        [MenuItem("Tools/VR Shooting/Fix XR Origin Floor Height")]
        public static void Run()
        {
            FixPrefab();
            FixScene();
            AssetDatabase.SaveAssets();
        }

        private static void FixPrefab()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(VRPlayerPrefabPath);
            if (root == null) return;

            ApplyRigFix(root);

            PrefabUtility.SaveAsPrefabAsset(root, VRPlayerPrefabPath);
            PrefabUtility.UnloadPrefabContents(root);
        }

        private static void FixScene()
        {
            Scene scene = EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity", OpenSceneMode.Single);
            GameObject player = GameObject.Find("VR Player");
            if (player != null)
                ApplyRigFix(player);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
        }

        private static void ApplyRigFix(GameObject root)
        {
            root.transform.localPosition = new Vector3(root.transform.localPosition.x, 0f, root.transform.localPosition.z);

            XROrigin xrOrigin = root.GetComponent<XROrigin>();
            if (xrOrigin != null)
            {
                SerializedObject so = new SerializedObject(xrOrigin);
                so.FindProperty("m_RequestedTrackingOriginMode").enumValueIndex = (int)XROrigin.TrackingOriginMode.Floor;
                so.FindProperty("m_CameraYOffset").floatValue = 0f;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(xrOrigin);

                if (xrOrigin.CameraFloorOffsetObject != null)
                {
                    Vector3 offsetPos = xrOrigin.CameraFloorOffsetObject.transform.localPosition;
                    offsetPos.y = 0f;
                    xrOrigin.CameraFloorOffsetObject.transform.localPosition = offsetPos;
                }
            }

            CharacterController cc = root.GetComponent<CharacterController>();
            if (cc != null)
            {
                cc.center = new Vector3(0f, cc.height * 0.5f, 0f);
                EditorUtility.SetDirty(cc);
            }

            VRPlayerSettings settings = root.GetComponent<VRPlayerSettings>();
            if (settings != null)
            {
                SerializedObject sSo = new SerializedObject(settings);
                sSo.FindProperty("seatedMode").boolValue = false;
                sSo.FindProperty("standingCameraYOffset").floatValue = 0f;
                sSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(settings);
            }

            Debug.Log($"[FixXROriginAndFloor] Updated {root.name}: rootPos={root.transform.position}, trackingMode={xrOrigin?.RequestedTrackingOriginMode}, cameraYOffset={xrOrigin?.CameraYOffset}, offsetLocalY={xrOrigin?.CameraFloorOffsetObject?.transform.localPosition.y}");
        }
    }
}
