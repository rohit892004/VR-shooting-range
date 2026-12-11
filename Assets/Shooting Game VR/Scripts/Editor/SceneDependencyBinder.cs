using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Editor
{
    public static class SceneDependencyBinder
    {
        [MenuItem("Tools/VR Shooting/Wire Scene Dependencies")]
        public static void WireAll()
        {
            WireVRPlayerPrefab();

            Scene scene = EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity", OpenSceneMode.Single);

            TargetManager tm = Object.FindObjectOfType<TargetManager>(true);
            ProjectileSimulationManager sim = Object.FindObjectOfType<ProjectileSimulationManager>(true);
            VRPlayerSettings settings = Object.FindObjectOfType<VRPlayerSettings>(true);

            if (sim != null && tm != null)
            {
                SerializedObject simSo = new SerializedObject(sim);
                simSo.FindProperty("targetManager").objectReferenceValue = tm;
                simSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(sim);
            }

            if (sim != null)
            {
                foreach (GunController gun in Object.FindObjectsOfType<GunController>(true))
                {
                    SerializedObject gunSo = new SerializedObject(gun);
                    gunSo.FindProperty("projectileSimulationManager").objectReferenceValue = sim;
                    gunSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(gun);
                }
            }

            if (settings != null)
            {
                foreach (CustomHand hand in Object.FindObjectsOfType<CustomHand>(true))
                {
                    SerializedObject hSo = new SerializedObject(hand);
                    hSo.FindProperty("playerSettings").objectReferenceValue = settings;
                    hSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(hand);
                }

                foreach (HandednessMirror mirror in Object.FindObjectsOfType<HandednessMirror>(true))
                {
                    SerializedObject mSo = new SerializedObject(mirror);
                    mSo.FindProperty("playerSettings").objectReferenceValue = settings;
                    mSo.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(mirror);
                }
            }

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[SceneDependencyBinder] Wired ProjectileSimulationManager, TargetManager, GunControllers, CustomHands, and HandednessMirrors cleanly.");
        }

        private static void WireVRPlayerPrefab()
        {
            string prefabPath = "Assets/Shooting Game VR/Prefabs/VR Player.prefab";
            GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
            if (root == null) return;

            VRPlayerSettings settings = root.GetComponentInChildren<VRPlayerSettings>(true);
            if (settings != null)
            {
                foreach (CustomHand hand in root.GetComponentsInChildren<CustomHand>(true))
                {
                    SerializedObject hSo = new SerializedObject(hand);
                    hSo.FindProperty("playerSettings").objectReferenceValue = settings;
                    hSo.ApplyModifiedPropertiesWithoutUndo();
                }

                foreach (HandednessMirror mirror in root.GetComponentsInChildren<HandednessMirror>(true))
                {
                    SerializedObject mSo = new SerializedObject(mirror);
                    mSo.FindProperty("playerSettings").objectReferenceValue = settings;
                    mSo.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            PrefabUtility.UnloadPrefabContents(root);
        }
    }
}
