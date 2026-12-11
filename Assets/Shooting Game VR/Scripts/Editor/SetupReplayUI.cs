using Project.Multiplayer;
using Project.Replay;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    /// <summary>
    /// Creates ReplaySystemManager and a world-space ReplayMenuCanvas driven by
    /// WorldSpaceUIRayPointer and WorldSpaceUIPokeInteractor in SampleScene.unity.
    /// </summary>
    public static class SetupReplayUI
    {
        private const string SampleScenePath = "Assets/Scenes/SampleScene.unity";

        [MenuItem("Tools/VR Shooting/Setup Replay System & World-Space UI")]
        public static void RunMenu()
        {
            RunBatchMode();
            Debug.Log("[SetupReplayUI] Configured ReplaySystemManager and ReplayMenuCanvas in SampleScene.");
        }

        public static void RunBatchMode()
        {
            Scene scene = EditorSceneManager.OpenScene(SampleScenePath, OpenSceneMode.Single);

            ReplaySystemManager mgr = ConfigureReplayManager();
            BuildReplayMenuCanvas(mgr);

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        private static ReplaySystemManager ConfigureReplayManager()
        {
            GameObject go = GameObject.Find("ReplaySystemManager");
            if (go == null)
                go = new GameObject("ReplaySystemManager");

            ReplaySystemManager mgr = go.GetComponent<ReplaySystemManager>();
            if (mgr == null)
                mgr = go.AddComponent<ReplaySystemManager>();

            TargetManager tm = Object.FindObjectOfType<TargetManager>(true);
            ProjectileSimulationManager sim = Object.FindObjectOfType<ProjectileSimulationManager>(true);
            NetworkRangeGameState netState = Object.FindObjectOfType<NetworkRangeGameState>(true);

            mgr.SetDependencies(tm, sim, netState);

            SerializedObject so = new SerializedObject(mgr);
            so.FindProperty("targetManager").objectReferenceValue = tm;
            so.FindProperty("projectileSimulationManager").objectReferenceValue = sim;
            so.FindProperty("rangeGameState").objectReferenceValue = netState;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(mgr);
            return mgr;
        }

        private static void BuildReplayMenuCanvas(ReplaySystemManager mgr)
        {
            GameObject old = GameObject.Find("ReplayMenuCanvas");
            if (old != null)
                Object.DestroyImmediate(old);

            GameObject canvasGo = new GameObject("ReplayMenuCanvas");
            canvasGo.layer = 5;
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 10f;
            canvasGo.AddComponent<GraphicRaycaster>();

            RectTransform crt = canvasGo.GetComponent<RectTransform>();
            crt.sizeDelta = new Vector2(460f, 360f);
            crt.localScale = Vector3.one * 0.00145f;
            crt.position = new Vector3(1.36f, 1.32f, 0.25f);
            crt.rotation = Quaternion.Euler(0f, 62f, 0f);

            Image bg = canvasGo.AddComponent<Image>();
            bg.color = new Color(0.07f, 0.11f, 0.16f, 0.92f);

            CreateLabel("Title", crt, "REPLAY (30s BUFFER)", new Vector2(0f, 142f), new Vector2(420f, 36f), 24f, FontStyles.Bold, TextAlignmentOptions.Center, new Color(0.35f, 0.92f, 1f));
            TMP_Text statusLbl = CreateLabel("StatusLabel", crt, "State: RECORDING (0.0s / 30s)", new Vector2(0f, 102f), new Vector2(420f, 30f), 18f, FontStyles.Bold, TextAlignmentOptions.Center, Color.white);
            TMP_Text statsLbl = CreateLabel("StatsLabel", crt, "Ring Alloc: 0 KB (0.00 KB/s)\nLive Rate: 0.00 KB/s", new Vector2(0f, 52f), new Vector2(420f, 54f), 16f, FontStyles.Normal, TextAlignmentOptions.Center, new Color(0.76f, 0.92f, 1f));

            Slider scrubSlider = CreateSlider("ReplayScrubSlider", crt, new Vector2(0f, -6f), new Vector2(400f, 34f));

            Button playStopBtn = CreateButton("ReplayPlayStopButton", crt, new Vector2(-105f, -76f), new Vector2(195f, 52f), "Replay Last 30s", out TMP_Text playStopTxt);
            playStopBtn.GetComponent<Image>().color = new Color(0.14f, 0.50f, 0.62f, 1f);

            Button pauseResumeBtn = CreateButton("ReplayPauseButton", crt, new Vector2(105f, -76f), new Vector2(195f, 52f), "Pause", out TMP_Text pauseTxt);
            pauseResumeBtn.GetComponent<Image>().color = new Color(0.28f, 0.34f, 0.48f, 1f);

            CreateLabel("HintLabel", crt, "Ghost Players + Pooled Ghost Bullets (Non-Destructive)", new Vector2(0f, -142f), new Vector2(420f, 30f), 14f, FontStyles.Italic, TextAlignmentOptions.Center, new Color(0.75f, 0.80f, 0.88f));

            ReplayMenuUI ui = canvasGo.AddComponent<ReplayMenuUI>();
            ui.ConfigureReferences(
                mgr,
                statusLbl,
                statsLbl,
                playStopBtn,
                playStopTxt,
                pauseResumeBtn,
                pauseTxt,
                scrubSlider);

            // Add BoxColliders matching Selectables for close-range WorldSpaceUIPokeInteractor
            foreach (Selectable sel in canvasGo.GetComponentsInChildren<Selectable>(true))
            {
                RectTransform srt = sel.GetComponent<RectTransform>();
                BoxCollider box = sel.gameObject.GetComponent<BoxCollider>();
                if (box == null)
                    box = sel.gameObject.AddComponent<BoxCollider>();
                box.size = new Vector3(srt.sizeDelta.x, srt.sizeDelta.y, 14f);
                box.center = Vector3.zero;
            }

            EditorUtility.SetDirty(canvasGo);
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
            string name,
            Transform parent,
            string text,
            Vector2 anchoredPos,
            Vector2 size,
            float fontSize,
            FontStyles style,
            TextAlignmentOptions alignment,
            Color color)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.alignment = alignment;
            tmp.color = color;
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

            textComp = CreateLabel("Label", rt, label, Vector2.zero, size, 19f, FontStyles.Bold, TextAlignmentOptions.Center, Color.white);
            return btn;
        }

        private static Slider CreateSlider(string name, Transform parent, Vector2 anchoredPos, Vector2 size)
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
            fillAreaRt.offsetMin = new Vector2(6f, 6f);
            fillAreaRt.offsetMax = new Vector2(-6f, -6f);

            GameObject fill = CreateUIObject("Fill", fillAreaRt, Vector2.zero);
            RectTransform fillRt = fill.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = Vector2.one;
            fillRt.offsetMin = Vector2.zero;
            fillRt.offsetMax = Vector2.zero;
            Image fillImg = fill.AddComponent<Image>();
            fillImg.color = new Color(0.25f, 0.82f, 0.96f, 1f);

            GameObject handleArea = CreateUIObject("Handle Slide Area", rt, Vector2.zero);
            RectTransform handleAreaRt = handleArea.GetComponent<RectTransform>();
            handleAreaRt.anchorMin = Vector2.zero;
            handleAreaRt.anchorMax = Vector2.one;
            handleAreaRt.offsetMin = new Vector2(10f, 0f);
            handleAreaRt.offsetMax = new Vector2(-10f, 0f);

            GameObject handle = CreateUIObject("Handle", handleAreaRt, new Vector2(22f, 36f));
            Image handleImg = handle.AddComponent<Image>();
            handleImg.color = Color.white;

            Slider slider = go.AddComponent<Slider>();
            slider.fillRect = fillRt;
            slider.handleRect = handle.GetComponent<RectTransform>();
            slider.targetGraphic = handleImg;
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.value = 0f;
            return slider;
        }
    }
}
