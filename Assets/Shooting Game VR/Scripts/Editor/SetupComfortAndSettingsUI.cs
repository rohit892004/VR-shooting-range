using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    public static class SetupComfortAndSettingsUI
    {
        private const string VignetteMatPath = "Assets/Shooting Game VR/Materials/ComfortVignette.mat";

        [MenuItem("Tools/VR Shooting/Setup Comfort UI & Vignette")]
        public static void Run()
        {
            Material vigMat = EnsureVignetteMaterial();
            ConfigureVRPlayerPrefab(vigMat);

            Scene scene = EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity", OpenSceneMode.Single);
            ConfigureSceneRig(vigMat);
            BuildWorldSpaceSettingsMenu();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            Debug.Log("[SetupComfortAndSettingsUI] Configured ComfortVignette, Ray/Poke interactors, and World-Space SettingsMenuCanvas cleanly.");
        }

        private static Material EnsureVignetteMaterial()
        {
            Shader shader = Shader.Find("VR Shooting/ComfortVignette");
            if (shader == null)
                shader = Shader.Find("Universal Render Pipeline/Unlit");

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(VignetteMatPath);
            if (mat == null)
            {
                mat = new Material(shader);
                mat.SetColor("_Color", Color.black);
                mat.SetFloat("_Intensity", 0f);
                mat.SetFloat("_InnerRadius", 0.36f);
                mat.SetFloat("_OuterRadius", 0.78f);
                AssetDatabase.CreateAsset(mat, VignetteMatPath);
            }
            else
            {
                mat.shader = shader;
                EditorUtility.SetDirty(mat);
            }
            return mat;
        }

        private static void ConfigureVRPlayerPrefab(Material vigMat)
        {
            string prefabPath = "Assets/Shooting Game VR/Prefabs/VR Player.prefab";
            GameObject root = PrefabUtility.LoadPrefabContents(prefabPath);
            if (root == null) return;

            ApplyRigSetup(root, vigMat);

            PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            PrefabUtility.UnloadPrefabContents(root);
        }

        private static void ConfigureSceneRig(Material vigMat)
        {
            GameObject player = GameObject.Find("VR Player");
            if (player != null)
                ApplyRigSetup(player, vigMat);
        }

        private static void ApplyRigSetup(GameObject playerRoot, Material vigMat)
        {
            Camera cam = playerRoot.GetComponentInChildren<Camera>(true);
            ComfortVignette vig = null;
            if (cam != null)
            {
                vig = cam.GetComponent<ComfortVignette>();
                if (vig == null)
                    vig = cam.gameObject.AddComponent<ComfortVignette>();

                SerializedObject vSo = new SerializedObject(vig);
                vSo.FindProperty("vignetteMaterial").objectReferenceValue = vigMat;
                vSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(vig);
            }

            VRLocomotion loco = playerRoot.GetComponentInChildren<VRLocomotion>(true);
            if (loco != null && vig != null)
            {
                SerializedObject lSo = new SerializedObject(loco);
                lSo.FindProperty("comfortVignette").objectReferenceValue = vig;
                lSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(loco);
            }

            foreach (CustomHand hand in playerRoot.GetComponentsInChildren<CustomHand>(true))
            {
                if (hand.GetComponent<WorldSpaceUIRayPointer>() == null)
                    hand.gameObject.AddComponent<WorldSpaceUIRayPointer>();

                if (hand.GetComponent<WorldSpaceUIPokeInteractor>() == null)
                    hand.gameObject.AddComponent<WorldSpaceUIPokeInteractor>();

                WorldSpaceUIRayPointer ray = hand.GetComponent<WorldSpaceUIRayPointer>();
                SerializedObject rSo = new SerializedObject(ray);
                rSo.FindProperty("hand").objectReferenceValue = hand;
                rSo.FindProperty("rayOriginTransform").objectReferenceValue = hand.GrabAttachPoint;
                rSo.ApplyModifiedPropertiesWithoutUndo();

                WorldSpaceUIPokeInteractor poke = hand.GetComponent<WorldSpaceUIPokeInteractor>();
                SerializedObject pSo = new SerializedObject(poke);
                pSo.FindProperty("hand").objectReferenceValue = hand;
                pSo.FindProperty("pokePoint").objectReferenceValue = hand.GrabAttachPoint;
                pSo.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private static void BuildWorldSpaceSettingsMenu()
        {
            GameObject oldMenu = GameObject.Find("SettingsMenuCanvas");
            if (oldMenu != null)
                Object.DestroyImmediate(oldMenu);

            // Stationary world-space panel placed next to the player bench (never locked to player head)
            GameObject canvasGo = new GameObject("SettingsMenuCanvas");
            canvasGo.layer = 5; // UI
            canvasGo.transform.position = new Vector3(-0.95f, 1.35f, 0.95f);
            canvasGo.transform.rotation = Quaternion.Euler(0f, -38f, 0f);
            canvasGo.transform.localScale = Vector3.one * 0.0020f;

            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            Camera mainCam = Camera.main;
            if (mainCam != null)
                canvas.worldCamera = mainCam;

            RectTransform canvasRt = canvasGo.GetComponent<RectTransform>();
            canvasRt.sizeDelta = new Vector2(560f, 640f);

            canvasGo.AddComponent<GraphicRaycaster>();
            SettingsMenuController menuCtrl = canvasGo.AddComponent<SettingsMenuController>();

            // Panel backdrop
            GameObject panelGo = CreateUIObject("Background", canvasRt, new Vector2(560f, 640f));
            Image bgImg = panelGo.AddComponent<Image>();
            bgImg.color = new Color(0.08f, 0.10f, 0.14f, 0.92f);

            // Title
            TMP_Text title = CreateLabel("TitleText", panelGo.transform, "COMFORT & SETTINGS", new Vector2(0f, 278f), new Vector2(500f, 44f), 28f, FontStyles.Bold, TextAlignmentOptions.Center);
            title.color = new Color(0.35f, 0.85f, 1f, 1f);

            // 1. Turn Mode Button
            Button turnBtn = CreateButton("TurnModeButton", panelGo.transform, new Vector2(0f, 214f), new Vector2(460f, 48f), "Turn Mode: SMOOTH", out TMP_Text turnLabel);

            // 2. Snap Turn Angle Slider
            TMP_Text snapLabel = CreateLabel("SnapAngleLabel", panelGo.transform, "Snap Angle: 45 deg", new Vector2(0f, 156f), new Vector2(460f, 28f), 20f, FontStyles.Normal, TextAlignmentOptions.Left);
            Slider snapSlider = CreateSlider("SnapAngleSlider", panelGo.transform, new Vector2(0f, 120f), new Vector2(460f, 42f), 15f, 90f, 45f, true);

            // 3. Smooth Turn Speed Slider
            TMP_Text smoothLabel = CreateLabel("SmoothSpeedLabel", panelGo.transform, "Smooth Speed: 60 deg/s", new Vector2(0f, 68f), new Vector2(460f, 28f), 20f, FontStyles.Normal, TextAlignmentOptions.Left);
            Slider smoothSlider = CreateSlider("SmoothSpeedSlider", panelGo.transform, new Vector2(0f, 32f), new Vector2(460f, 42f), 20f, 180f, 60f, true);

            // 4. Comfort Vignette Toggle
            Toggle vigToggle = CreateToggle("VignetteToggle", panelGo.transform, new Vector2(0f, -26f), new Vector2(460f, 40f), "Comfort Vignette");

            // 5. Left-Handed Mode Toggle
            Toggle leftToggle = CreateToggle("LeftHandedToggle", panelGo.transform, new Vector2(0f, -78f), new Vector2(460f, 40f), "Left-Handed Mode");

            // 6. Seated Mode Toggle
            Toggle seatedToggle = CreateToggle("SeatedToggle", panelGo.transform, new Vector2(0f, -130f), new Vector2(460f, 40f), "Seated Mode");

            // 7. Recenter Height & Save Buttons
            Button recenterBtn = CreateButton("RecenterHeightButton", panelGo.transform, new Vector2(-118f, -195f), new Vector2(220f, 46f), "Recenter Height", out _);
            Button saveBtn = CreateButton("SaveButton", panelGo.transform, new Vector2(118f, -195f), new Vector2(220f, 46f), "Save Settings", out _);

            // 8. High Score Display
            TMP_Text highScoreText = CreateLabel("HighScoreText", panelGo.transform, "High Score: 0", new Vector2(0f, -260f), new Vector2(460f, 38f), 22f, FontStyles.Bold, TextAlignmentOptions.Center);
            highScoreText.color = new Color(1f, 0.85f, 0.3f, 1f);

            VRLocomotion loco = Object.FindObjectOfType<VRLocomotion>(true);
            VRPlayerSettings settings = Object.FindObjectOfType<VRPlayerSettings>(true);

            menuCtrl.ConfigureReferences(
                loco, settings,
                turnBtn, turnLabel,
                snapSlider, snapLabel,
                smoothSlider, smoothLabel,
                vigToggle, leftToggle, seatedToggle,
                recenterBtn, highScoreText, saveBtn);

            EditorUtility.SetDirty(menuCtrl);
        }

        private static GameObject CreateUIObject(string name, Transform parent, Vector2 size)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.sizeDelta = size;
            return go;
        }

        private static TMP_Text CreateLabel(
            string name, Transform parent, string text,
            Vector2 anchoredPos, Vector2 size, float fontSize,
            FontStyles style, TextAlignmentOptions alignment)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.alignment = alignment;
            tmp.color = Color.white;
            return tmp;
        }

        private static Button CreateButton(string name, Transform parent, Vector2 anchoredPos, Vector2 size, string label, out TMP_Text textComp)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;

            Image img = go.AddComponent<Image>();
            img.color = new Color(0.18f, 0.34f, 0.52f, 1f);

            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            textComp = CreateLabel("Label", rt, label, Vector2.zero, size, 21f, FontStyles.Bold, TextAlignmentOptions.Center);
            return btn;
        }

        private static Toggle CreateToggle(string name, Transform parent, Vector2 anchoredPos, Vector2 size, string label)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;

            Image hitBg = go.AddComponent<Image>();
            hitBg.color = new Color(0.14f, 0.17f, 0.23f, 0.85f);

            Toggle toggle = go.AddComponent<Toggle>();
            toggle.targetGraphic = hitBg;

            GameObject box = CreateUIObject("Background", rt, new Vector2(30f, 30f));
            RectTransform boxRt = box.GetComponent<RectTransform>();
            boxRt.anchorMin = new Vector2(0f, 0.5f);
            boxRt.anchorMax = new Vector2(0f, 0.5f);
            boxRt.anchoredPosition = new Vector2(26f, 0f);
            Image boxImg = box.AddComponent<Image>();
            boxImg.color = new Color(0.28f, 0.32f, 0.40f, 1f);

            GameObject check = CreateUIObject("Checkmark", boxRt, new Vector2(20f, 20f));
            Image checkImg = check.AddComponent<Image>();
            checkImg.color = new Color(0.25f, 0.90f, 0.45f, 1f);
            toggle.graphic = checkImg;

            CreateLabel("Label", rt, label, new Vector2(26f, 0f), new Vector2(size.x - 70f, size.y), 21f, FontStyles.Normal, TextAlignmentOptions.Left);
            return toggle;
        }

        private static Slider CreateSlider(string name, Transform parent, Vector2 anchoredPos, Vector2 size, float min, float max, float value, bool wholeNumbers)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;

            Image bg = go.AddComponent<Image>();
            bg.color = new Color(0.16f, 0.20f, 0.28f, 1f);

            GameObject fillArea = CreateUIObject("Fill Area", rt, Vector2.zero);
            RectTransform fillAreaRt = fillArea.GetComponent<RectTransform>();
            fillAreaRt.anchorMin = Vector2.zero;
            fillAreaRt.anchorMax = Vector2.one;
            fillAreaRt.offsetMin = new Vector2(6f, 4f);
            fillAreaRt.offsetMax = new Vector2(-6f, -4f);

            GameObject fill = CreateUIObject("Fill", fillAreaRt, Vector2.zero);
            RectTransform fillRt = fill.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0.5f, 1f);
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            Image fillImg = fill.AddComponent<Image>();
            fillImg.color = new Color(0.25f, 0.72f, 0.95f, 1f);

            GameObject handleArea = CreateUIObject("Handle Slide Area", rt, Vector2.zero);
            RectTransform handleAreaRt = handleArea.GetComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.offsetMin = new Vector2(10f, 0f);
            handleAreaRt.offsetMax = new Vector2(-10f, 0f);

            GameObject handle = CreateUIObject("Handle", handleAreaRt, new Vector2(22f, 34f));
            Image handleImg = handle.AddComponent<Image>();
            handleImg.color = Color.white;

            Slider slider = go.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handle.GetComponent<RectTransform>();
            slider.targetGraphic = handleImg;
            slider.direction = Slider.Direction.LeftToRight;
            slider.wholeNumbers = wholeNumbers;
            slider.minValue = min;
            slider.maxValue = max;
            slider.value = value;
            return slider;
        }
    }
}
