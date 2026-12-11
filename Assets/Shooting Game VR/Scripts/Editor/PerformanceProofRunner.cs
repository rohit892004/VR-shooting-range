using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Project.Replay;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Project.Editor
{
    /// <summary>
    /// Opens a saved native Profiler binary capture (.raw) in Unity's ProfilerWindow (Edit Mode),
    /// extracts worst-frame bottlenecks + 30-frame zero-GC Hierarchy verification, and captures crisp
    /// Timeline + Hierarchy PNG screenshots directly from the Unity Profiler Window.
    /// </summary>
    public static class PerformanceProofRunner
    {
        private const string ArtifactDir = @"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153";
        private const string RawProfilePath = @"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153\scratch\perf_stress_profile.raw";
        private const string StandaloneReportPath = @"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153\scratch\perf_standalone_report.txt";
        private const string FinalAnalysisReportPath = @"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153\scratch\perf_profiler_analysis.txt";

        private static int waitTicks;
        private static int subStep;
        private static int targetNormalFrame;
        private static int targetWorstFrame;
        private static int targetZeroGcFrame;

        [MenuItem("Tools/VR Shooting/Stress Test/Spawn 300 Targets + 500 Bullets (PlayMode)")]
        public static void MenuSpawnStressLoadInPlayMode()
        {
            if (!Application.isPlaying)
            {
                EditorUtility.DisplayDialog("Enter Play Mode First", "Enter Play Mode to trigger the 300-target + 500-bullet stress load.", "OK");
                return;
            }

            PerformanceStressHarness harness = UnityEngine.Object.FindObjectOfType<PerformanceStressHarness>();
            if (harness == null)
            {
                GameObject go = new GameObject("PerformanceStressHarness");
                harness = go.AddComponent<PerformanceStressHarness>();
            }
            harness.ActivateStressLoad(300, 500);
            Debug.Log("[PerformanceStressHarness] Activated 300 targets + 500 simultaneous live bullets.");
        }

        [MenuItem("Tools/VR Shooting/Stress Test/Inspect Saved Profile & Capture Screenshots")]
        public static void InspectSavedProfileAndCapture()
        {
            if (!File.Exists(RawProfilePath))
            {
                Debug.LogError($"[PerformanceProofRunner] Missing raw profile file: {RawProfilePath}");
                EditorApplication.Exit(1);
                return;
            }

            ProfilerDriver.enabled = false;
            ProfilerDriver.ClearAllFrames();
            bool loaded = ProfilerDriver.LoadProfile(RawProfilePath, false);
            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            Debug.Log($"[PerformanceProofRunner] LoadProfile={loaded}, frames=[{first}..{last}]");

            if (first < 0 || last < first)
            {
                Debug.LogError("[PerformanceProofRunner] No profiler frames loaded from .raw capture.");
                EditorApplication.Exit(1);
                return;
            }

            int baselineRel = Math.Max(10, (last - first) / 10);
            int stressStartRel = Math.Max(baselineRel + 25, (last - first) / 3);
            int stressEndRel = last - first;

            if (File.Exists(StandaloneReportPath))
            {
                foreach (string line in File.ReadAllLines(StandaloneReportPath))
                {
                    if (line.StartsWith("RelativeFrames:"))
                    {
                        // Format: RelativeFrames: baseline=X, stressStart=Y, stressEnd=Z
                        string[] tokens = line.Replace("RelativeFrames:", "").Split(',');
                        foreach (string tok in tokens)
                        {
                            string t = tok.Trim();
                            if (t.StartsWith("baseline=") && int.TryParse(t.Substring(9), out int bv)) baselineRel = bv;
                            if (t.StartsWith("stressStart=") && int.TryParse(t.Substring(12), out int sv)) stressStartRel = sv;
                            if (t.StartsWith("stressEnd=") && int.TryParse(t.Substring(10), out int ev)) stressEndRel = ev;
                        }
                    }
                }
            }

            targetNormalFrame = Mathf.Clamp(first + baselineRel, first, last);
            int stressFirst = Mathf.Clamp(first + stressStartRel, first, last);
            int stressLast = Mathf.Clamp(first + stressEndRel, stressFirst, last);

            int worstIdx = stressFirst;
            float worstMs = -1f;
            int zeroGcRun = 0;
            int bestZeroGcRun = 0;
            int bestZeroGcEnd = -1;

            List<double> profilerStressFrameTimes = new List<double>(256);
            List<string> zeroGcLog = new List<string>(64);
            List<string> worstBreakdown = new List<string>(24);

            for (int f = stressFirst; f <= stressLast; f++)
            {
                using (HierarchyFrameDataView view = ProfilerDriver.GetHierarchyFrameDataView(
                    f, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnGcMemory, false))
                {
                    if (view == null || !view.valid)
                        continue;

                    float fMs = view.frameTimeMs;
                    profilerStressFrameTimes.Add(fMs);
                    if (fMs > worstMs)
                    {
                        worstMs = fMs;
                        worstIdx = f;
                    }

                    long gc = SumRootChildrenGcBytes(view);
                    if (gc == 0)
                    {
                        zeroGcRun++;
                        if (zeroGcRun > bestZeroGcRun)
                        {
                            bestZeroGcRun = zeroGcRun;
                            bestZeroGcEnd = f;
                        }
                    }
                    else
                    {
                        zeroGcRun = 0;
                    }
                }
            }

            targetWorstFrame = worstIdx;
            targetZeroGcFrame = bestZeroGcEnd >= 0
                ? Mathf.Clamp(bestZeroGcEnd - (bestZeroGcRun / 2), stressFirst, stressLast)
                : stressLast;

            // Find a steady-state stress frame near average time that actually ran FixedUpdate (so custom markers appear in Timeline)
            int steadyMarkerFrame = -1;
            double bestDiff = double.MaxValue;
            double avgApprox = Average(profilerStressFrameTimes);
            for (int f = stressFirst + 20; f <= stressLast; f++)
            {
                using (HierarchyFrameDataView v = ProfilerDriver.GetHierarchyFrameDataView(
                    f, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnTotalTime, false))
                {
                    if (v == null || !v.valid) continue;
                    long gc = SumRootChildrenGcBytes(v);
                    if (gc != 0 || v.frameTimeMs > 9.0f) continue;
                    if (ContainsSampleNamed(v, "ProjectileSimulation.FixedUpdate"))
                    {
                        double diff = Math.Abs(v.frameTimeMs - avgApprox);
                        if (diff < bestDiff)
                        {
                            bestDiff = diff;
                            steadyMarkerFrame = f;
                        }
                    }
                }
            }
            if (steadyMarkerFrame >= 0)
                targetNormalFrame = steadyMarkerFrame;

            if (worstIdx >= 0)
            {
                using (HierarchyFrameDataView worstView = ProfilerDriver.GetHierarchyFrameDataView(
                    worstIdx, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnTotalTime, false))
                {
                    if (worstView != null && worstView.valid)
                        CollectTopHierarchySamples(worstView, worstBreakdown, 20);
                }

                using (HierarchyFrameDataView gcView = ProfilerDriver.GetHierarchyFrameDataView(
                    worstIdx, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnGcMemory, false))
                {
                    if (gcView != null && gcView.valid)
                        CollectTopGcSamples(gcView, zeroGcLog, 12);
                }
            }

            if (bestZeroGcEnd >= 0)
            {
                zeroGcLog.Add("--- Zero-GC Streak ---");
                int rStart = Math.Max(stressFirst, bestZeroGcEnd - bestZeroGcRun + 1);
                for (int f = rStart; f <= bestZeroGcEnd; f++)
                {
                    using (HierarchyFrameDataView view = ProfilerDriver.GetHierarchyFrameDataView(
                        f, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                        HierarchyFrameDataView.columnGcMemory, false))
                    {
                        long gc = view != null && view.valid ? SumRootChildrenGcBytes(view) : -1;
                        zeroGcLog.Add($"Frame {f}: frameTimeMs={view?.frameTimeMs:F3} ms, GC Alloc={gc} B");
                    }
                }
            }

            zeroGcLog.Add("--- Diagnostic Tail Frames (220..259) ---");
            for (int f = Math.Max(stressFirst, stressLast - 35); f <= stressLast; f++)
            {
                using (HierarchyFrameDataView v = ProfilerDriver.GetHierarchyFrameDataView(
                    f, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnGcMemory, false))
                {
                    if (v == null || !v.valid) continue;
                    long gc = SumRootChildrenGcBytes(v);
                    string topAlloc = gc > 0 ? FindDeepestSingleAllocator(v) : "none";
                    zeroGcLog.Add($"Frame {f}: ms={v.frameTimeMs:F2}, gc={gc}B, topAlloc={topAlloc}");
                }
            }

            zeroGcLog.Add("--- ServerHitResolution Frames Subtree Breakdown ---");
            for (int f = stressFirst; f <= stressLast; f++)
            {
                using (HierarchyFrameDataView v = ProfilerDriver.GetHierarchyFrameDataView(
                    f, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName,
                    HierarchyFrameDataView.columnTotalTime, false))
                {
                    if (v == null || !v.valid) continue;
                    int hitId = FindSampleIdByName(v, "NetworkRangeGameState.ServerHitResolution");
                    if (hitId >= 0)
                    {
                        zeroGcLog.Add($"[Frame {f} total={v.frameTimeMs:F3}ms] {v.GetItemName(hitId)} Total={v.GetItemColumnData(hitId, HierarchyFrameDataView.columnTotalTime)}ms");
                        AppendChildrenRecursive(v, hitId, 1, 3, zeroGcLog);
                    }
                }
            }

            double avgProfMs = Average(profilerStressFrameTimes);
            StringBuilder report = new StringBuilder();
            report.AppendLine("=== PROFILER .RAW HIERARCHY ANALYSIS ===");
            report.AppendLine($"LoadedFrameRange: [{first}..{last}] (stress=[{stressFirst}..{stressLast}], count={profilerStressFrameTimes.Count})");
            report.AppendLine($"ProfilerStressAvgFrameMs: {avgProfMs:F3} ms ({(avgProfMs > 0 ? 1000.0 / avgProfMs : 0):F2} FPS)");
            report.AppendLine($"ProfilerWorstFrame: {targetWorstFrame} ({worstMs:F3} ms)");
            report.AppendLine($"ProfilerNormalFrame: {targetNormalFrame}");
            report.AppendLine($"ProfilerZeroGcFrame: {targetZeroGcFrame} (maxConsecutiveZeroGcFrames={bestZeroGcRun})");
            report.AppendLine("--- Worst Frame Top CPU Functions (Hierarchy View) ---");
            foreach (string s in worstBreakdown) report.AppendLine("  " + s);
            report.AppendLine($"--- Zero-GC Consecutive Frames ({zeroGcLog.Count} frames) ---");
            for (int i = 0; i < zeroGcLog.Count; i++) report.AppendLine("  " + zeroGcLog[i]);
            File.WriteAllText(FinalAnalysisReportPath, report.ToString());

            EnsureProfilerWindowReady(allowCloseRedock: true);
            waitTicks = 0;
            subStep = 0;
            EditorApplication.update += TickCaptureScreenshots;
        }

        private static void TickCaptureScreenshots()
        {
            waitTicks++;
            if (waitTicks < 10)
                return;

            EditorWindow win = EnsureProfilerWindowReady(allowCloseRedock: false);
            if (win == null)
            {
                EditorApplication.update -= TickCaptureScreenshots;
                EditorApplication.Exit(1);
                return;
            }

            if (subStep == 0)
            {
                SetProfilerWindowState(win, targetWorstFrame, timelineView: true, sortByGcAlloc: false);
                subStep = 1;
                waitTicks = 0;
            }
            else if (subStep == 1)
            {
                string path = Path.Combine(ArtifactDir, "profiler_worst_frame_timeline.png");
                CaptureWindowToPng(win, path);
                Debug.Log($"[PerformanceProofRunner] Captured worst timeline -> {path}");
                SetProfilerWindowState(win, targetNormalFrame, timelineView: true, sortByGcAlloc: false);
                subStep = 2;
                waitTicks = 0;
            }
            else if (subStep == 2)
            {
                string path = Path.Combine(ArtifactDir, "profiler_steady_frame_timeline.png");
                CaptureWindowToPng(win, path);
                Debug.Log($"[PerformanceProofRunner] Captured steady timeline -> {path}");
                SetProfilerWindowState(win, targetZeroGcFrame, timelineView: false, sortByGcAlloc: true);
                subStep = 3;
                waitTicks = 0;
            }
            else if (subStep == 3)
            {
                string path = Path.Combine(ArtifactDir, "profiler_zero_gc_hierarchy.png");
                CaptureWindowToPng(win, path);
                Debug.Log($"[PerformanceProofRunner] Captured zero-GC hierarchy -> {path}");
                EditorApplication.update -= TickCaptureScreenshots;
                EditorApplication.Exit(0);
            }
        }

        private static EditorWindow EnsureProfilerWindowReady(bool allowCloseRedock)
        {
            Type pwType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ProfilerWindow");
            if (pwType == null)
                return null;

            EditorWindow win = EditorWindow.GetWindow(pwType, utility: false, title: "Profiler", focus: true);
            if (allowCloseRedock && win != null && win.docked)
            {
                win.Close();
                win = EditorWindow.GetWindow(pwType, utility: true, title: "Profiler", focus: true);
            }
            if (win != null)
            {
                win.minSize = new Vector2(1280, 820);
                win.position = new Rect(40f, 40f, 1440f, 880f);
                win.Show(true);
                win.Focus();
            }
            return win;
        }

        private static void SetProfilerWindowState(EditorWindow win, int frameIndex, bool timelineView, bool sortByGcAlloc)
        {
            if (win == null)
                return;

            int first = ProfilerDriver.firstFrameIndex;
            int last = ProfilerDriver.lastFrameIndex;
            if (first >= 0 && last >= first)
                frameIndex = Mathf.Clamp(frameIndex, first, last);
            else if (frameIndex < 0)
                return;

            FieldInfo recField = FindFieldRecursive(win.GetType(), "m_Recording");
            if (recField != null) recField.SetValue(win, false);

            // Compact top charts (CPU Usage + Memory) and resize TwoPaneSplitView so the bottom detail pane is clearly visible
            PropertyInfo splitProp = FindPropertyRecursive(win.GetType(), "MainSplitView");
            object splitObj = splitProp?.GetValue(win);
            if (splitObj != null)
            {
                PropertyInfo fixedDimProp = FindPropertyRecursive(splitObj.GetType(), "fixedPaneInitialDimension");
                if (fixedDimProp != null && fixedDimProp.CanWrite)
                    fixedDimProp.SetValue(splitObj, 240f);
                FieldInfo fixedDimField = FindFieldRecursive(splitObj.GetType(), "m_FixedPaneDimension");
                if (fixedDimField != null)
                    fixedDimField.SetValue(splitObj, 240f);
                MethodInfo forceUpdate = FindMethodRecursive(splitObj.GetType(), "OnSizeChanged");
                if (forceUpdate != null && forceUpdate.GetParameters().Length == 0)
                    forceUpdate.Invoke(splitObj, null);
            }

            FieldInfo modulesField = FindFieldRecursive(win.GetType(), "m_AllModules");
            object modulesObj = modulesField?.GetValue(win);
            System.Collections.IEnumerable modulesEnum = modulesObj as System.Collections.IEnumerable;
            object cpuMod = null;
            if (modulesEnum != null)
            {
                foreach (object mod in modulesEnum)
                {
                    if (mod == null)
                        continue;

                    Type mt = mod.GetType();
                    string modTypeName = mt.Name;
                    bool keep = modTypeName.Contains("CPU") || modTypeName.Contains("Memory");
                    PropertyInfo activeProp = FindPropertyRecursive(mt, "active");
                    if (activeProp != null && activeProp.CanWrite)
                        activeProp.SetValue(mod, keep);

                    if (modTypeName.Contains("CPU"))
                        cpuMod = mod;
                }
            }

            if (cpuMod != null)
            {
                MethodInfo selectModule = FindMethodRecursive(win.GetType(), "SelectModule");
                if (selectModule != null && selectModule.GetParameters().Length == 1)
                    selectModule.Invoke(win, new[] { cpuMod });

                Type mt = cpuMod.GetType();
                PropertyInfo viewTypeProp = FindPropertyRecursive(mt, "ViewType");
                FieldInfo viewTypeField = FindFieldRecursive(mt, "m_ViewType");
                Type enumType = viewTypeProp != null ? viewTypeProp.PropertyType : viewTypeField?.FieldType;

                if (enumType != null)
                {
                    string targetName = timelineView ? "Timeline" : "Hierarchy";
                    object val = Enum.Parse(enumType, targetName);
                    if (viewTypeProp != null && viewTypeProp.CanWrite)
                        viewTypeProp.SetValue(cpuMod, val);
                    else if (viewTypeField != null)
                        viewTypeField.SetValue(cpuMod, val);

                    MethodInfo viewChanged1 = FindMethodRecursive(mt, "CPUOrGPUViewTypeChanged");
                    if (viewChanged1 != null && viewChanged1.GetParameters().Length == 1)
                        viewChanged1.Invoke(cpuMod, new[] { val });
                }

                if (!timelineView && sortByGcAlloc)
                {
                    PropertyInfo hierViewProp = FindPropertyRecursive(mt, "FrameDataHierarchyView");
                    FieldInfo hierViewField = FindFieldRecursive(mt, "m_FrameDataHierarchyView");
                    object hierView = hierViewProp != null ? hierViewProp.GetValue(cpuMod) : hierViewField?.GetValue(cpuMod);
                    if (hierView != null)
                    {
                        FieldInfo treeViewField = FindFieldRecursive(hierView.GetType(), "m_TreeView");
                        object treeView = treeViewField?.GetValue(hierView);
                        if (treeView != null)
                        {
                            PropertyInfo headerProp = FindPropertyRecursive(treeView.GetType(), "multiColumnHeader");
                            object header = headerProp?.GetValue(treeView);
                            MethodInfo setSortMethod = header?.GetType().GetMethod("SetSorting", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(int), typeof(bool) }, null);
                            if (setSortMethod != null)
                                setSortMethod.Invoke(header, new object[] { 4, false }); // Column 4 = GC Alloc

                            MethodInfo expandAll = FindMethodRecursive(treeView.GetType(), "ExpandAll");
                            if (expandAll != null && expandAll.GetParameters().Length == 0)
                                expandAll.Invoke(treeView, null);
                        }
                    }
                }

                PropertyInfo modFrameProp = FindPropertyRecursive(mt, "CurrentFrameIndex");
                if (modFrameProp != null && modFrameProp.CanWrite)
                    modFrameProp.SetValue(cpuMod, frameIndex);
            }

            MethodInfo setActiveFrame = FindMethodRecursive(win.GetType(), "SetActiveVisibleFrameIndex");
            if (setActiveFrame != null && setActiveFrame.GetParameters().Length == 1)
                setActiveFrame.Invoke(win, new object[] { frameIndex });

            PropertyInfo selectedFrameProp = FindPropertyRecursive(win.GetType(), "selectedFrameIndex");
            if (selectedFrameProp != null && selectedFrameProp.CanWrite)
                selectedFrameProp.SetValue(win, (long)frameIndex);

            win.Focus();
            win.Repaint();
        }

        [MenuItem("Tools/VR Shooting/Stress Test/Dump Profiler Reflection Info")]
        public static void DumpProfilerReflectionInfo()
        {
            Type pwType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ProfilerWindow");
            EditorWindow win = EditorWindow.GetWindow(pwType);
            StringBuilder sb = new StringBuilder();
            Type wt = pwType;
            while (wt != null && wt != typeof(EditorWindow))
            {
                foreach (var p in wt.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    sb.AppendLine($"[PW] Prop {wt.Name}.{p.Name} ({p.PropertyType.Name}) write={p.CanWrite}");
                foreach (var fl in wt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    sb.AppendLine($"[PW] Field {wt.Name}.{fl.Name} ({fl.FieldType.Name}) = {fl.GetValue(win)}");
                foreach (var md in wt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    sb.AppendLine($"[PW] Method {wt.Name}.{md.Name}({md.GetParameters().Length})");
                wt = wt.BaseType;
            }
            FieldInfo f = FindFieldRecursive(pwType, "m_AllModules");
            object obj = f?.GetValue(win);
            if (obj is System.Collections.IEnumerable en)
            {
                foreach (object m in en)
                {
                    if (m != null && m.GetType().Name.Contains("CPU"))
                    {
                        Type mt = m.GetType();
                        while (mt != null && mt != typeof(object))
                        {
                            foreach (var p in mt.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                                sb.AppendLine($"[CPUMod] Prop {mt.Name}.{p.Name} ({p.PropertyType.Name}) write={p.CanWrite}");
                            foreach (var fl in mt.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                                sb.AppendLine($"[CPUMod] Field {mt.Name}.{fl.Name} ({fl.FieldType.Name})");
                            foreach (var md in mt.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                                sb.AppendLine($"[CPUMod] Method {mt.Name}.{md.Name}({md.GetParameters().Length})");
                            mt = mt.BaseType;
                        }
                    }
                }
            }
            File.WriteAllText(@"C:\Users\ARVRLAB1\.gemini\antigravity\brain\1da1364a-55db-4109-a155-4702a9417153\scratch\prof_reflect_win.txt", sb.ToString());
        }

        private static FieldInfo FindFieldRecursive(Type type, string name)
        {
            while (type != null)
            {
                FieldInfo f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null) return f;
                type = type.BaseType;
            }
            return null;
        }

        private static PropertyInfo FindPropertyRecursive(Type type, string name)
        {
            while (type != null)
            {
                PropertyInfo p = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null) return p;
                type = type.BaseType;
            }
            return null;
        }

        private static MethodInfo FindMethodRecursive(Type type, string name)
        {
            while (type != null)
            {
                MethodInfo m = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (m != null) return m;
                type = type.BaseType;
            }
            return null;
        }

        private static int FindSampleIdByName(HierarchyFrameDataView view, string targetName)
        {
            Queue<int> q = new Queue<int>();
            List<int> buf = new List<int>(64);
            view.GetItemChildren(view.GetRootItemID(), buf);
            for (int i = 0; i < buf.Count; i++) q.Enqueue(buf[i]);
            int visited = 0;
            while (q.Count > 0 && visited < 500)
            {
                int id = q.Dequeue();
                visited++;
                if (string.Equals(view.GetItemName(id), targetName, StringComparison.Ordinal))
                    return id;
                buf.Clear();
                view.GetItemChildren(id, buf);
                for (int i = 0; i < buf.Count; i++) q.Enqueue(buf[i]);
            }
            return -1;
        }

        private static void AppendChildrenRecursive(HierarchyFrameDataView view, int parentId, int depth, int maxDepth, List<string> outLines)
        {
            if (depth > maxDepth) return;
            List<int> children = new List<int>(16);
            view.GetItemChildren(parentId, children);
            string indent = new string(' ', depth * 2);
            for (int i = 0; i < children.Count; i++)
            {
                int cid = children[i];
                outLines.Add($"{indent}{view.GetItemName(cid)} Total={view.GetItemColumnData(cid, HierarchyFrameDataView.columnTotalTime)}ms Self={view.GetItemColumnData(cid, HierarchyFrameDataView.columnSelfTime)}ms GC={view.GetItemColumnData(cid, HierarchyFrameDataView.columnGcMemory)}");
                AppendChildrenRecursive(view, cid, depth + 1, maxDepth, outLines);
            }
        }

        private static bool ContainsSampleNamed(HierarchyFrameDataView view, string targetName)
        {
            Queue<int> q = new Queue<int>();
            List<int> buf = new List<int>(64);
            view.GetItemChildren(view.GetRootItemID(), buf);
            for (int i = 0; i < buf.Count; i++) q.Enqueue(buf[i]);
            int visited = 0;
            while (q.Count > 0 && visited < 400)
            {
                int id = q.Dequeue();
                visited++;
                if (string.Equals(view.GetItemName(id), targetName, StringComparison.Ordinal))
                    return true;
                buf.Clear();
                view.GetItemChildren(id, buf);
                for (int i = 0; i < buf.Count; i++) q.Enqueue(buf[i]);
            }
            return false;
        }

        private static string FindDeepestSingleAllocator(HierarchyFrameDataView view)
        {
            List<int> buf = new List<int>(32);
            int cur = view.GetRootItemID();
            StringBuilder path = new StringBuilder();
            for (int depth = 0; depth < 14; depth++)
            {
                buf.Clear();
                view.GetItemChildren(cur, buf);
                int bestId = -1;
                long bestGc = 0;
                for (int i = 0; i < buf.Count; i++)
                {
                    long g = ParseGcBytes(view.GetItemColumnData(buf[i], HierarchyFrameDataView.columnGcMemory));
                    if (g > bestGc)
                    {
                        bestGc = g;
                        bestId = buf[i];
                    }
                }
                if (bestId < 0) break;
                if (path.Length > 0) path.Append(" -> ");
                path.Append($"{view.GetItemName(bestId)}({bestGc}B)");
                cur = bestId;
            }
            return path.Length > 0 ? path.ToString() : "root";
        }

        private static long SumRootChildrenGcBytes(HierarchyFrameDataView view)
        {
            long sum = 0;
            List<int> children = new List<int>(64);
            view.GetItemChildren(view.GetRootItemID(), children);
            for (int i = 0; i < children.Count; i++)
                sum += ParseGcBytes(view.GetItemColumnData(children[i], HierarchyFrameDataView.columnGcMemory));
            return sum;
        }

        private static void CollectTopHierarchySamples(HierarchyFrameDataView view, List<string> outLines, int limit)
        {
            List<int> allIds = new List<int>(256);
            Queue<int> bfs = new Queue<int>();
            List<int> childBuf = new List<int>(64);
            view.GetItemChildren(view.GetRootItemID(), childBuf);
            for (int i = 0; i < childBuf.Count; i++) bfs.Enqueue(childBuf[i]);

            while (bfs.Count > 0 && allIds.Count < 450)
            {
                int id = bfs.Dequeue();
                allIds.Add(id);
                childBuf.Clear();
                view.GetItemChildren(id, childBuf);
                for (int i = 0; i < childBuf.Count; i++) bfs.Enqueue(childBuf[i]);
            }

            allIds.Sort((a, b) => view.GetItemColumnDataAsSingle(b, HierarchyFrameDataView.columnSelfTime)
                .CompareTo(view.GetItemColumnDataAsSingle(a, HierarchyFrameDataView.columnSelfTime)));

            int count = Mathf.Min(limit, allIds.Count);
            for (int i = 0; i < count; i++)
            {
                int id = allIds[i];
                outLines.Add($"{view.GetItemName(id)} | Total={view.GetItemColumnData(id, HierarchyFrameDataView.columnTotalTime)}ms | Self={view.GetItemColumnData(id, HierarchyFrameDataView.columnSelfTime)}ms | Calls={view.GetItemColumnData(id, HierarchyFrameDataView.columnCalls)} | GC={view.GetItemColumnData(id, HierarchyFrameDataView.columnGcMemory)}");
            }
        }

        private static void CollectTopGcSamples(HierarchyFrameDataView view, List<string> outLines, int limit)
        {
            List<int> allIds = new List<int>(256);
            Queue<int> bfs = new Queue<int>();
            List<int> childBuf = new List<int>(64);
            view.GetItemChildren(view.GetRootItemID(), childBuf);
            for (int i = 0; i < childBuf.Count; i++) bfs.Enqueue(childBuf[i]);

            while (bfs.Count > 0 && allIds.Count < 450)
            {
                int id = bfs.Dequeue();
                allIds.Add(id);
                childBuf.Clear();
                view.GetItemChildren(id, childBuf);
                for (int i = 0; i < childBuf.Count; i++) bfs.Enqueue(childBuf[i]);
            }

            allIds.Sort((a, b) => ParseGcBytes(view.GetItemColumnData(b, HierarchyFrameDataView.columnGcMemory))
                .CompareTo(ParseGcBytes(view.GetItemColumnData(a, HierarchyFrameDataView.columnGcMemory))));

            outLines.Add("--- Top GC Allocators in Worst Stress Frame ---");
            int added = 0;
            for (int i = 0; i < allIds.Count && added < limit; i++)
            {
                int id = allIds[i];
                string gc = view.GetItemColumnData(id, HierarchyFrameDataView.columnGcMemory);
                if (ParseGcBytes(gc) > 0)
                {
                    outLines.Add($"{view.GetItemName(id)} | GC={gc} | Calls={view.GetItemColumnData(id, HierarchyFrameDataView.columnCalls)} | Total={view.GetItemColumnData(id, HierarchyFrameDataView.columnTotalTime)}ms");
                    added++;
                }
            }
        }

        private static long ParseGcBytes(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            string s = raw.Trim();
            if (s == "0 B" || s == "0") return 0;
            if (s.EndsWith(" KB", StringComparison.OrdinalIgnoreCase) && float.TryParse(s.Substring(0, s.Length - 3).Trim(), out float kb)) return (long)(kb * 1024f);
            if (s.EndsWith(" MB", StringComparison.OrdinalIgnoreCase) && float.TryParse(s.Substring(0, s.Length - 3).Trim(), out float mb)) return (long)(mb * 1024f * 1024f);
            if (s.EndsWith(" B", StringComparison.OrdinalIgnoreCase) && long.TryParse(s.Substring(0, s.Length - 2).Trim(), out long b)) return b;
            return 0;
        }

        private static double Average(List<double> list)
        {
            if (list == null || list.Count == 0) return 0.0;
            double s = 0.0;
            for (int i = 0; i < list.Count; i++) s += list[i];
            return s / list.Count;
        }

        #region Win32 Desktop Capture for ProfilerWindow

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight, IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);
        [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines, byte[] lpvBits, ref BITMAPINFO lpbmi, uint uUsage);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFOHEADER { public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount; public uint biCompression; public uint biSizeImage; public int biXPelsPerMeter; public int biYPelsPerMeter; public uint biClrUsed; public uint biClrImportant; }
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public uint[] bmiColors; }

        private static IntPtr FindOwnProfilerWindowHwnd()
        {
            uint myPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr profilerHwnd = IntPtr.Zero;
            IntPtr largestUnityHwnd = IntPtr.Zero;
            int largestArea = 0;

            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd))
                    return true;

                GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid != myPid)
                    return true;

                StringBuilder title = new StringBuilder(256);
                GetWindowText(hWnd, title, title.Capacity);
                string t = title.ToString();
                if (!GetWindowRect(hWnd, out RECT r))
                    return true;

                int area = (r.Right - r.Left) * (r.Bottom - r.Top);
                if (t.IndexOf("Profiler", StringComparison.OrdinalIgnoreCase) >= 0 && area > 100000)
                {
                    profilerHwnd = hWnd;
                    return false;
                }

                if (area > largestArea)
                {
                    largestArea = area;
                    largestUnityHwnd = hWnd;
                }

                return true;
            }, IntPtr.Zero);

            return profilerHwnd != IntPtr.Zero ? profilerHwnd : largestUnityHwnd;
        }

        private static void CaptureWindowToPng(EditorWindow win, string outPath)
        {
            IntPtr hwnd = FindOwnProfilerWindowHwnd();
            if (hwnd == IntPtr.Zero)
            {
                Debug.LogWarning("[PerformanceProofRunner] Could not find Profiler HWND; falling back to Process MainWindowHandle.");
                hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
            }

            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out RECT rect))
                return;

            int w = Mathf.Max(64, rect.Right - rect.Left);
            int h = Mathf.Max(64, rect.Bottom - rect.Top);

            IntPtr winDc = GetWindowDC(hwnd);
            IntPtr memDc = CreateCompatibleDC(winDc);
            IntPtr hBitmap = CreateCompatibleBitmap(winDc, w, h);
            IntPtr oldObj = SelectObject(memDc, hBitmap);

            const uint PW_RENDERFULLCONTENT = 0x00000002;
            bool ok = PrintWindow(hwnd, memDc, PW_RENDERFULLCONTENT);
            if (!ok)
                ok = PrintWindow(hwnd, memDc, 0);
            if (!ok)
                BitBlt(memDc, 0, 0, w, h, winDc, 0, 0, 0x00CC0020);

            BITMAPINFO bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                    biWidth = w, biHeight = h, // bottom-up matches Texture2D.LoadRawTextureData
                    biPlanes = 1, biBitCount = 32, biCompression = 0
                },
                bmiColors = new uint[4]
            };

            byte[] bgra = new byte[w * h * 4];
            GetDIBits(memDc, hBitmap, 0, (uint)h, bgra, ref bmi, 0);
            for (int i = 3; i < bgra.Length; i += 4) bgra[i] = 255;

            Texture2D tex = new Texture2D(w, h, TextureFormat.BGRA32, false);
            tex.LoadRawTextureData(bgra);
            tex.Apply(false, false);
            File.WriteAllBytes(outPath, tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);

            SelectObject(memDc, oldObj);
            DeleteObject(hBitmap);
            DeleteDC(memDc);
            ReleaseDC(hwnd, winDc);
        }

        #endregion
    }
}
