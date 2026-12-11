using Project.Multiplayer;
using TMPro;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Project.Editor
{
    /// <summary>
    /// Creates NetworkedVRPlayer.prefab + DefaultNetworkPrefabs.asset, configures NetworkManager +
    /// UnityTransport + NetworkRangeGameState + NetworkLanSessionManager in SampleScene.unity,
    /// and builds a World-Space LanMultiplayerCanvas driven by Ray & Poke interactors.
    /// </summary>
    public static class SetupLanMultiplayer
    {
        private const string PlayerPrefabPath = "Assets/Shooting Game VR/Prefabs/NetworkedVRPlayer.prefab";
        private const string DefaultRootPrefabListPath = "Assets/DefaultNetworkPrefabs.asset";
        private const string LegacyPrefabListPath = "Assets/Shooting Game VR/Data/DefaultNetworkPrefabs.asset";
        private const string SampleScenePath = "Assets/Scenes/SampleScene.unity";

        [MenuItem("Tools/VR Shooting/Setup LAN Multiplayer Scene & Prefabs")]
        public static void RunMenu()
        {
            RunBatchMode();
            Debug.Log("[SetupLanMultiplayer] Configured NetworkManager, NetworkedVRPlayer.prefab, and LanMultiplayerCanvas.");
        }

        public static void RunBatchMode()
        {
            GameObject playerPrefab = CreateOrUpdateNetworkedPlayerPrefab();
            NetworkPrefabsList prefabsList = CreateOrUpdatePrefabsList(playerPrefab);

            Scene scene = EditorSceneManager.OpenScene(SampleScenePath, OpenSceneMode.Single);
            ConfigureSceneNetworking(playerPrefab, prefabsList);
            BuildLanMenuCanvas();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        private static GameObject CreateOrUpdateNetworkedPlayerPrefab()
        {
            GameObject root = new GameObject("NetworkedVRPlayer");
            root.AddComponent<NetworkObject>();
            root.AddComponent<NetworkVRPoseSync>();

            GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefabPath);
            GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PlayerPrefabPath);
            Object.DestroyImmediate(root);
            return saved != null ? saved : existing;
        }

        private static NetworkPrefabsList CreateOrUpdatePrefabsList(GameObject playerPrefab)
        {
            if (AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(LegacyPrefabListPath) != null)
                AssetDatabase.DeleteAsset(LegacyPrefabListPath);

            NetworkPrefabsList list = AssetDatabase.LoadAssetAtPath<NetworkPrefabsList>(DefaultRootPrefabListPath);
            if (list == null)
            {
                list = ScriptableObject.CreateInstance<NetworkPrefabsList>();
                AssetDatabase.CreateAsset(list, DefaultRootPrefabListPath);
            }

            // Deduplicate and ensure NetworkedVRPlayer is registered exactly once.
            int matches = 0;
            for (int i = list.PrefabList.Count - 1; i >= 0; i--)
            {
                NetworkPrefab entry = list.PrefabList[i];
                if (entry == null || entry.Prefab == null)
                {
                    list.Remove(entry);
                    continue;
                }
                if (entry.Prefab == playerPrefab)
                {
                    matches++;
                    if (matches > 1)
                        list.Remove(entry);
                }
            }

            if (matches == 0 && playerPrefab != null)
                list.Add(new NetworkPrefab { Prefab = playerPrefab });

            EditorUtility.SetDirty(list);
            return list;
        }

        private static void ConfigureSceneNetworking(GameObject playerPrefab, NetworkPrefabsList prefabsList)
        {
            GameObject nmGo = GameObject.Find("NetworkManager");
            if (nmGo == null)
                nmGo = new GameObject("NetworkManager");

            NetworkManager nm = nmGo.GetComponent<NetworkManager>();
            if (nm == null)
                nm = nmGo.AddComponent<NetworkManager>();

            UnityTransport transport = nmGo.GetComponent<UnityTransport>();
            if (transport == null)
                transport = nmGo.AddComponent<UnityTransport>();

            nm.NetworkConfig = nm.NetworkConfig ?? new NetworkConfig();
            nm.NetworkConfig.NetworkTransport = transport;
            nm.NetworkConfig.PlayerPrefab = playerPrefab;
            nm.NetworkConfig.EnableSceneManagement = true;
            nm.NetworkConfig.ForceSamePrefabs = false;
            nm.NetworkConfig.Prefabs.NetworkPrefabsLists.Clear();
            nm.NetworkConfig.Prefabs.NetworkPrefabsLists.Add(prefabsList);

            NetworkLanSessionManager lanMgr = nmGo.GetComponent<NetworkLanSessionManager>();
            if (lanMgr == null)
                lanMgr = nmGo.AddComponent<NetworkLanSessionManager>();

            // Host NetworkRangeGameState on a separate scene NetworkObject so NetworkObject sits cleanly
            GameObject stateGo = GameObject.Find("NetworkRangeGameState");
            if (stateGo == null)
                stateGo = new GameObject("NetworkRangeGameState");

            if (stateGo.GetComponent<NetworkObject>() == null)
                stateGo.AddComponent<NetworkObject>();

            NetworkRangeGameState gameState = stateGo.GetComponent<NetworkRangeGameState>();
            if (gameState == null)
                gameState = stateGo.AddComponent<NetworkRangeGameState>();

            TargetManager tm = Object.FindObjectOfType<TargetManager>();
            ProjectileSimulationManager sim = Object.FindObjectOfType<ProjectileSimulationManager>();
            gameState.SetDependencies(tm, sim);

            SerializedObject stateSo = new SerializedObject(gameState);
            stateSo.FindProperty("targetManager").objectReferenceValue = tm;
            stateSo.FindProperty("projectileSimulationManager").objectReferenceValue = sim;
            stateSo.ApplyModifiedPropertiesWithoutUndo();

            SerializedObject lanSo = new SerializedObject(lanMgr);
            lanSo.FindProperty("networkManager").objectReferenceValue = nm;
            lanSo.FindProperty("unityTransport").objectReferenceValue = transport;
            lanSo.FindProperty("rangeGameState").objectReferenceValue = gameState;
            lanSo.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(nmGo);
            EditorUtility.SetDirty(stateGo);
        }

        private static void BuildLanMenuCanvas()
        {
            GameObject old = GameObject.Find("LanMultiplayerCanvas");
            if (old != null)
                Object.DestroyImmediate(old);

            GameObject canvasGo = new GameObject("LanMultiplayerCanvas");
            canvasGo.layer = 5;
            Canvas canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            CanvasScaler scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 10f;
            canvasGo.AddComponent<GraphicRaycaster>();

            RectTransform crt = canvasGo.GetComponent<RectTransform>();
            crt.sizeDelta = new Vector2(560f, 640f);
            crt.localScale = Vector3.one * 0.00145f;
            crt.position = new Vector3(1.02f, 1.32f, 0.92f);
            crt.rotation = Quaternion.Euler(0f, 38f, 0f);

            Image panelBg = canvasGo.AddComponent<Image>();
            panelBg.color = new Color(0.08f, 0.11f, 0.16f, 0.92f);

            CreateLabel("Title", crt, "LAN MULTIPLAYER (2P)", new Vector2(0f, 275f), new Vector2(500f, 44f), 26f, FontStyles.Bold, TextAlignmentOptions.Center, new Color(0.35f, 0.85f, 1f));
            TMP_Text statusLabel = CreateLabel("StatusLabel", crt, "Status: Offline", new Vector2(0f, 224f), new Vector2(500f, 36f), 19f, FontStyles.Bold, TextAlignmentOptions.Center, Color.white);
            TMP_Text localIpLabel = CreateLabel("LocalIpLabel", crt, "My LAN IP: 127.0.0.1:7777", new Vector2(0f, 186f), new Vector2(500f, 30f), 18f, FontStyles.Normal, TextAlignmentOptions.Center, new Color(0.75f, 0.92f, 1f));
            TMP_Text joinIpLabel = CreateLabel("JoinIpLabel", crt, "Join IP: 127.0.0.1:7777", new Vector2(0f, 148f), new Vector2(500f, 30f), 19f, FontStyles.Bold, TextAlignmentOptions.Center, new Color(1f, 0.86f, 0.40f));

            TMP_InputField ipInput = CreateInputField("TargetIpInput", crt, new Vector2(0f, 98f), new Vector2(460f, 44f), "127.0.0.1");

            Button presetBtn = CreateButton("LocalhostPresetButton", crt, new Vector2(0f, 40f), new Vector2(460f, 42f), "Toggle 127.0.0.1 / 192.168.1.2");

            Button oct3Dec = CreateButton("Oct3DecButton", crt, new Vector2(-175f, -14f), new Vector2(105f, 42f), "Oct3 -");
            Button oct3Inc = CreateButton("Oct3IncButton", crt, new Vector2(-60f, -14f), new Vector2(105f, 42f), "Oct3 +");
            Button oct4Dec = CreateButton("Oct4DecButton", crt, new Vector2(60f, -14f), new Vector2(105f, 42f), "Oct4 -");
            Button oct4Inc = CreateButton("Oct4IncButton", crt, new Vector2(175f, -14f), new Vector2(105f, 42f), "Oct4 +");

            Button hostBtn = CreateButton("HostLanButton", crt, new Vector2(-120f, -76f), new Vector2(220f, 54f), "Host LAN");
            hostBtn.GetComponent<Image>().color = new Color(0.16f, 0.50f, 0.30f, 1f);

            Button joinBtn = CreateButton("JoinLanButton", crt, new Vector2(120f, -76f), new Vector2(220f, 54f), "Join LAN");
            joinBtn.GetComponent<Image>().color = new Color(0.18f, 0.42f, 0.68f, 1f);

            Button disconnectBtn = CreateButton("DisconnectButton", crt, new Vector2(0f, -144f), new Vector2(460f, 48f), "Disconnect Session");
            disconnectBtn.GetComponent<Image>().color = new Color(0.55f, 0.22f, 0.22f, 1f);

            Button spawnMovingBtn = CreateButton("SpawnMovingTargetsButton", crt, new Vector2(0f, -206f), new Vector2(460f, 46f), "Spawn Moving Targets (Host)");
            spawnMovingBtn.GetComponent<Image>().color = new Color(0.32f, 0.36f, 0.50f, 1f);

            NetworkLanSessionManager lanMgr = Object.FindObjectOfType<NetworkLanSessionManager>();
            LanConnectionMenuUI menu = canvasGo.AddComponent<LanConnectionMenuUI>();
            menu.ConfigureReferences(
                lanMgr,
                statusLabel,
                localIpLabel,
                ipInput,
                joinIpLabel,
                hostBtn,
                joinBtn,
                disconnectBtn,
                presetBtn,
                oct3Inc,
                oct3Dec,
                oct4Inc,
                oct4Dec,
                spawnMovingBtn);

            // Add BoxColliders matching each Selectable so WorldSpaceUIPokeInteractor also works up close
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

        private static Button CreateButton(string name, Transform parent, Vector2 anchoredPos, Vector2 size, string label)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            Image img = go.AddComponent<Image>();
            img.color = new Color(0.18f, 0.34f, 0.52f, 1f);
            Button btn = go.AddComponent<Button>();
            btn.targetGraphic = img;
            CreateLabel("Label", rt, label, Vector2.zero, size, 19f, FontStyles.Bold, TextAlignmentOptions.Center, Color.white);
            return btn;
        }

        private static TMP_InputField CreateInputField(string name, Transform parent, Vector2 anchoredPos, Vector2 size, string initialText)
        {
            GameObject go = CreateUIObject(name, parent, size);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchoredPosition = anchoredPos;
            Image bg = go.AddComponent<Image>();
            bg.color = new Color(0.14f, 0.18f, 0.25f, 1f);

            GameObject textArea = CreateUIObject("Text Area", rt, size - new Vector2(20f, 8f));
            textArea.AddComponent<RectMask2D>();
            TMP_Text textComp = CreateLabel("Text", textArea.transform, initialText, Vector2.zero, size - new Vector2(20f, 8f), 20f, FontStyles.Normal, TextAlignmentOptions.Center, Color.white);

            TMP_InputField input = go.AddComponent<TMP_InputField>();
            input.targetGraphic = bg;
            input.textViewport = textArea.GetComponent<RectTransform>();
            input.textComponent = textComp;
            input.text = initialText;
            return input;
        }
    }
}
