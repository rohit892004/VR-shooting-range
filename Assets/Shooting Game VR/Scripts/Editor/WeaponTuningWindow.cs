using UnityEditor;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Designer EditorWindow for tuning WeaponDefinition assets with live preview of
    /// recoil curves (one-handed vs two-handed scaled by weapon weight), RPM cadence,
    /// reload timing, and jam probability without entering Play mode.
    /// </summary>
    public class WeaponTuningWindow : EditorWindow
    {
        private WeaponDefinition selectedDefinition;
        private SerializedObject serializedDefinition;
        private float previewNormalizedTime;
        private bool previewTwoHanded;
        private Vector2 scrollPos;

        [MenuItem("Tools/VR Shooting/Weapon Tuning Window")]
        public static void Open()
        {
            WeaponTuningWindow window = GetWindow<WeaponTuningWindow>("Weapon Tuning");
            window.minSize = new Vector2(440f, 560f);
            window.Show();
        }

        private void OnEnable()
        {
            if (selectedDefinition == null)
            {
                string[] guids = AssetDatabase.FindAssets("t:WeaponDefinition");
                if (guids.Length > 0)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guids[0]);
                    SelectDefinition(AssetDatabase.LoadAssetAtPath<WeaponDefinition>(path));
                }
            }
        }

        private void SelectDefinition(WeaponDefinition def)
        {
            selectedDefinition = def;
            serializedDefinition = def != null ? new SerializedObject(def) : null;
        }

        private void OnGUI()
        {
            scrollPos = EditorGUILayout.BeginScrollView(scrollPos);

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("VR Shooting — Weapon Tuning & Recoil Preview", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            WeaponDefinition picked = (WeaponDefinition)EditorGUILayout.ObjectField(
                "Weapon Definition",
                selectedDefinition,
                typeof(WeaponDefinition),
                false);
            if (EditorGUI.EndChangeCheck())
                SelectDefinition(picked);

            if (selectedDefinition == null || serializedDefinition == null)
            {
                EditorGUILayout.HelpBox("Select or create a WeaponDefinition asset (Assets > Create > VR Shooting > Weapon Definition).", MessageType.Info);
                EditorGUILayout.EndScrollView();
                return;
            }

            serializedDefinition.Update();

            DrawEditableProperties();
            DrawCadenceAndReloadSummary();
            DrawLiveRecoilPreview();

            if (serializedDefinition.ApplyModifiedProperties())
                EditorUtility.SetDirty(selectedDefinition);

            EditorGUILayout.EndScrollView();
        }

        private void DrawEditableProperties()
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Configuration", EditorStyles.boldLabel);

            SerializedProperty prop = serializedDefinition.GetIterator();
            bool enterChildren = true;
            while (prop.NextVisible(enterChildren))
            {
                enterChildren = false;
                if (prop.name == "m_Script")
                    continue;
                EditorGUILayout.PropertyField(prop, true);
            }
        }

        private void DrawCadenceAndReloadSummary()
        {
            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Calculated Timing & Combat Metrics", EditorStyles.boldLabel);

            double intervalMs = selectedDefinition.GetShotIntervalSeconds() * 1000.0;
            double fireRatePerSec = selectedDefinition.roundsPerMinute / 60.0;
            double burstDurationMs = (Mathf.Max(1, selectedDefinition.burstCount) - 1) * intervalMs;
            double sustainedDps = selectedDefinition.damage * fireRatePerSec;
            float magDumpSeconds = (float)((Mathf.Max(1, selectedDefinition.magazineSize) - 1) * selectedDefinition.GetShotIntervalSeconds());

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"Shot Interval: {intervalMs:F1} ms ({fireRatePerSec:F2} shots/sec)");
                EditorGUILayout.LabelField($"Burst ({selectedDefinition.burstCount} rnd) Span: {burstDurationMs:F1} ms");
                EditorGUILayout.LabelField($"Magazine Dump ({selectedDefinition.magazineSize} rnd): {magDumpSeconds:F2} s");
                EditorGUILayout.LabelField($"Reload Lock Duration: {selectedDefinition.reloadDuration:F2} s");
                EditorGUILayout.LabelField($"Jam Risk Per Reload: {selectedDefinition.jamChancePerReload * 100f:F1}%");
                EditorGUILayout.LabelField($"Raw Burst DPS: {sustainedDps:F1} | Damage/Mag: {selectedDefinition.damage * selectedDefinition.magazineSize:F0}");
            }
        }

        private void DrawLiveRecoilPreview()
        {
            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Live Recoil Curve & Grip Comparison (Edit Mode Preview)", EditorStyles.boldLabel);

            previewTwoHanded = EditorGUILayout.Toggle("Preview Two-Handed Hold", previewTwoHanded);
            previewNormalizedTime = EditorGUILayout.Slider("Normalized Time (t)", previewNormalizedTime, 0f, 1f);

            selectedDefinition.EvaluateRecoil(previewNormalizedTime, false, out Vector3 onePos, out Quaternion oneRot);
            selectedDefinition.EvaluateRecoil(previewNormalizedTime, true, out Vector3 twoPos, out Quaternion twoRot);

            float currentTimeSec = previewNormalizedTime * selectedDefinition.recoilDuration;

            Rect plotRect = GUILayoutUtility.GetRect(100f, 120f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(plotRect, new Color(0.13f, 0.14f, 0.17f, 1f));

            DrawRecoilPlot(plotRect);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"At t = {currentTimeSec:F3}s / {selectedDefinition.recoilDuration:F3}s (Weight = {selectedDefinition.weaponWeight:F2} kg):");
                EditorGUILayout.LabelField($"  One-Handed -> Pos: ({onePos.x:F4}, {onePos.y:F4}, {onePos.z:F4}) m | Pitch: {WrapAngle(oneRot.eulerAngles.x):F2} deg");
                EditorGUILayout.LabelField($"  Two-Handed -> Pos: ({twoPos.x:F4}, {twoPos.y:F4}, {twoPos.z:F4}) m | Pitch: {WrapAngle(twoRot.eulerAngles.x):F2} deg");

                Vector3 activePos = previewTwoHanded ? twoPos : onePos;
                Quaternion activeRot = previewTwoHanded ? twoRot : oneRot;
                EditorGUILayout.LabelField($"Active Preview Offset -> Z Kick: {activePos.z * 100f:F2} cm, Up Rise: {activePos.y * 100f:F2} cm, Pitch: {WrapAngle(activeRot.eulerAngles.x):F2} deg", EditorStyles.miniBoldLabel);
            }
        }

        private void DrawRecoilPlot(Rect rect)
        {
            if (Event.current.type != EventType.Repaint)
                return;

            const int samples = 64;
            Vector3[] oneHandPts = new Vector3[samples];
            Vector3[] twoHandPts = new Vector3[samples];

            float maxScale = Mathf.Max(0.01f, Mathf.Max(selectedDefinition.oneHandedRecoilMultiplier, selectedDefinition.twoHandedRecoilMultiplier));

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)(samples - 1);
                float c = selectedDefinition.recoilCurve != null ? selectedDefinition.recoilCurve.Evaluate(t) : (1f - t);
                float x = Mathf.Lerp(rect.xMin + 6f, rect.xMax - 6f, t);

                float y1Norm = Mathf.Clamp01((c * selectedDefinition.oneHandedRecoilMultiplier) / maxScale);
                float y2Norm = Mathf.Clamp01((c * selectedDefinition.twoHandedRecoilMultiplier) / maxScale);

                oneHandPts[i] = new Vector3(x, Mathf.Lerp(rect.yMax - 8f, rect.yMin + 8f, y1Norm), 0f);
                twoHandPts[i] = new Vector3(x, Mathf.Lerp(rect.yMax - 8f, rect.yMin + 8f, y2Norm), 0f);
            }

            Handles.BeginGUI();
            Handles.color = new Color(1f, 0.45f, 0.25f, 1f);
            Handles.DrawAAPolyLine(2.5f, oneHandPts);

            Handles.color = new Color(0.25f, 0.85f, 1f, 1f);
            Handles.DrawAAPolyLine(2.5f, twoHandPts);

            float cursorX = Mathf.Lerp(rect.xMin + 6f, rect.xMax - 6f, previewNormalizedTime);
            Handles.color = Color.yellow;
            Handles.DrawLine(new Vector3(cursorX, rect.yMin + 4f, 0f), new Vector3(cursorX, rect.yMax - 4f, 0f));
            Handles.EndGUI();
        }

        private static float WrapAngle(float angle)
        {
            return angle > 180f ? angle - 360f : angle;
        }
    }
}
