#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace UIProbe
{
    /// <summary>
    /// 扫描 Play Mode 中真实存在的 Button 射线区域，并校验项目推荐的 UIButtonScalePlus。
    /// 使用 SerializedObject 访问缩放组件，避免 UIProbe 对业务工程脚本产生硬编译依赖。
    /// </summary>
    internal sealed class ButtonRaycastScaleModule : UIProbeModuleBase
    {
        private const string ScaleComponentName = "UIButtonScalePlus";
        private const float DefaultPressedScale = 0.9f;
        private const float MinPressedScale = 0.5f;

        private sealed class ButtonResult
        {
            public Button Button;
            public MonoBehaviour ScaleComponent;
            public readonly List<RectTransform> RaycastRects = new List<RectTransform>();
            public RectTransform VisualRect;
            public float HitWidth;
            public float VisualWidth;
            public int WidthMultiple;
            public float CurrentScale;
            public float SuggestedScale;
            public float PendingScale;
            public string HierarchyPath;
            public string SceneName;
            public string PrefabPath;
            public string OuterPrefabPath;
            public string SourceObjectPath;

            public bool HasScaleComponent => ScaleComponent != null;
            public bool HasRaycastArea => RaycastRects.Count > 0 && HitWidth > 0.01f;
            public bool NeedsScaleAdjustment => HasScaleComponent && !Mathf.Approximately(CurrentScale, SuggestedScale);
            public bool IsNestedPrefab => !string.IsNullOrEmpty(PrefabPath) &&
                                          !string.IsNullOrEmpty(OuterPrefabPath) &&
                                          !string.Equals(PrefabPath, OuterPrefabPath, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class GameHotZoneVisual
        {
            public ButtonResult Result;
            public RectTransform SourceRect;
            public RectTransform OverlayRect;
            public Image[] BorderImages;
        }

        public override string Id => "buttonRaycastScale";
        public override string DisplayName => "按钮射线缩放";
        public override Tab Tab => Tab.ButtonRaycastScale;
        public override bool IsVisible(UIProbeConfig config)
            => config == null || config.modulesVisibility.showButtonRaycastScale;

        private readonly List<ButtonResult> results = new List<ButtonResult>();
        private Vector2 resultScrollPosition;
        private bool showGameOverlay = true;
        private bool showSceneOverlay = true;
        private bool showOverlayLabels = true;
        private string searchText = string.Empty;
        private string lastScanTime = string.Empty;
        private GameObject gameOverlayRoot;
        private readonly List<GameHotZoneVisual> gameHotZoneVisuals = new List<GameHotZoneVisual>();
        private double lastGameOverlayUpdateTime;

        public override void Apply()
        {
            SceneView.duringSceneGui -= DrawSceneOverlay;
            SceneView.duringSceneGui += DrawSceneOverlay;
        }

        public override void Collect()
        {
            SceneView.duringSceneGui -= DrawSceneOverlay;
            DestroyGameOverlay();
        }

        public override void OnDestroy()
        {
            SceneView.duringSceneGui -= DrawSceneOverlay;
            DestroyGameOverlay();
        }

        public override void OnEditorUpdate()
        {
            if (!EditorApplication.isPlaying || !showGameOverlay || results.Count == 0)
            {
                DestroyGameOverlay();
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            if (now - lastGameOverlayUpdateTime < 0.05d) return;
            lastGameOverlayUpdateTime = now;

            if (gameOverlayRoot == null)
            {
                BuildGameOverlay();
            }
            UpdateGameOverlay();
        }

        public override void OnWindowUpdate()
        {
            if (results.RemoveAll(r => r.Button == null) > 0)
            {
                if (showGameOverlay && EditorApplication.isPlaying && results.Count > 0)
                    BuildGameOverlay();
                else
                    DestroyGameOverlay();
                Window.Repaint();
                SceneView.RepaintAll();
            }
        }

        public override void Draw()
        {
            GUILayout.Space(8);
            EditorGUILayout.LabelField("按钮射线检测与按压缩放", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "进入 Play Mode 并打开目标界面后点击检测。Game 视图会覆盖显示当前屏幕热区；绿色/黄色表示已有缩放，红色表示缺少 UIButtonScalePlus。" +
                "建议值默认 0.9；当点击区域宽度达到视觉区域的 N 个整数倍时，按 0.1 × N 缩小（最低 0.5）。",
                MessageType.Info);

            DrawControls();
            DrawSummary();
            DrawResults();
        }

        private void DrawControls()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal();

            GUI.backgroundColor = new Color(0.35f, 0.75f, 1f);
            if (GUILayout.Button("检测当前运行界面", GUILayout.Height(32)))
            {
                ScanRuntimeButtons();
            }
            GUI.backgroundColor = Color.white;

            EditorGUI.BeginDisabledGroup(results.Count == 0);
            if (GUILayout.Button("查看修改信息", GUILayout.Height(32), GUILayout.Width(145)))
            {
                List<ButtonResult> actionable = results
                    .Where(r => !r.HasScaleComponent || !r.HasRaycastArea || r.NeedsScaleAdjustment)
                    .ToList();
                ShowModificationInfo(actionable.Count > 0 ? actionable : results);
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            bool newGameOverlay = EditorGUILayout.ToggleLeft("Game 视图显示当前屏幕热区", showGameOverlay, GUILayout.Width(210));
            bool newOverlay = EditorGUILayout.ToggleLeft("Scene 视图显示热区", showSceneOverlay, GUILayout.Width(150));
            bool newLabels = EditorGUILayout.ToggleLeft("Scene 标签", showOverlayLabels, GUILayout.Width(90));
            if (newGameOverlay != showGameOverlay || newOverlay != showSceneOverlay || newLabels != showOverlayLabels)
            {
                showGameOverlay = newGameOverlay;
                showSceneOverlay = newOverlay;
                showOverlayLabels = newLabels;
                if (!showGameOverlay)
                    DestroyGameOverlay();
                else if (EditorApplication.isPlaying && results.Count > 0)
                    BuildGameOverlay();
                SceneView.RepaintAll();
            }

            GUILayout.FlexibleSpace();
            EditorGUI.BeginDisabledGroup(!results.Any(r => r.NeedsScaleAdjustment));
            if (GUILayout.Button("应用全部建议值（仅本次运行）", GUILayout.Width(210)))
            {
                ApplyAllSuggestedScales();
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void DrawSummary()
        {
            if (results.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    EditorApplication.isPlaying
                        ? "尚未检测。请先让目标界面处于显示状态。"
                        : "当前未运行。该功能检测的是 Play Mode 中实际显示且启用的按钮。",
                    MessageType.None);
                return;
            }

            int missingScale = results.Count(r => !r.HasScaleComponent);
            int missingRaycast = results.Count(r => !r.HasRaycastArea);
            int needsAdjustment = results.Count(r => r.NeedsScaleAdjustment);

            MessageType type = missingScale > 0 || missingRaycast > 0 ? MessageType.Warning : MessageType.Info;
            EditorGUILayout.HelpBox(
                $"检测时间 {lastScanTime} ｜ 按钮 {results.Count} ｜ 缺少缩放 {missingScale} ｜ 无有效射线区域 {missingRaycast} ｜ 建议调整 {needsAdjustment}",
                type);

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("筛选", GUILayout.Width(32));
            searchText = GUILayout.TextField(searchText, EditorStyles.toolbarSearchField);
            if (GUILayout.Button("清空", EditorStyles.toolbarButton, GUILayout.Width(45)))
            {
                searchText = string.Empty;
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawResults()
        {
            if (results.Count == 0) return;

            IEnumerable<ButtonResult> filtered = results;
            if (!string.IsNullOrWhiteSpace(searchText))
            {
                filtered = filtered.Where(r =>
                    r.HierarchyPath.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    r.SceneName.IndexOf(searchText, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            resultScrollPosition = EditorGUILayout.BeginScrollView(resultScrollPosition, GUILayout.MinHeight(220));
            foreach (ButtonResult result in filtered)
            {
                DrawResult(result);
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawResult(ButtonResult result)
        {
            Color originalColor = GUI.backgroundColor;
            if (!result.HasScaleComponent || !result.HasRaycastArea)
                GUI.backgroundColor = new Color(1f, 0.55f, 0.45f);
            else if (result.NeedsScaleAdjustment)
                GUI.backgroundColor = new Color(1f, 0.82f, 0.35f);
            else
                GUI.backgroundColor = new Color(0.45f, 0.85f, 0.55f);

            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUI.backgroundColor = originalColor;

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(result.Button.name, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("定位", EditorStyles.miniButton, GUILayout.Width(48)))
            {
                Selection.activeGameObject = result.Button.gameObject;
                EditorGUIUtility.PingObject(result.Button.gameObject);
                SceneView.lastActiveSceneView?.FrameSelected();
            }
            if (GUILayout.Button("查看", EditorStyles.miniButton, GUILayout.Width(48)))
            {
                ShowModificationInfo(new[] { result });
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField($"场景: {result.SceneName}", EditorStyles.miniLabel);
            if (!string.IsNullOrEmpty(result.PrefabPath))
            {
                EditorGUILayout.LabelField($"目标 Prefab: {result.PrefabPath}", EditorStyles.miniLabel);
                if (result.IsNestedPrefab)
                {
                    EditorGUILayout.LabelField($"嵌套于: {result.OuterPrefabPath}（不要修改外层）", EditorStyles.miniLabel);
                }
            }
            EditorGUILayout.SelectableLabel(result.HierarchyPath, EditorStyles.miniLabel, GUILayout.Height(18));

            if (!result.HasRaycastArea)
            {
                EditorGUILayout.HelpBox("未找到启用 Raycast Target 的 Graphic，按钮当前可能无法被射线命中。", MessageType.Warning);
            }

            if (!result.HasScaleComponent)
            {
                EditorGUILayout.HelpBox($"缺少 {ScaleComponentName}，请复制信息交给 AI 添加。", MessageType.Error);
                EditorGUILayout.EndVertical();
                return;
            }

            EditorGUILayout.LabelField(
                $"点击宽 {result.HitWidth:F1}px ｜ 视觉宽 {result.VisualWidth:F1}px ｜ 整数倍 {result.WidthMultiple}x ｜ 当前 {result.CurrentScale:F2} ｜ 建议 {result.SuggestedScale:F2}",
                EditorStyles.miniLabel);

            EditorGUILayout.BeginHorizontal();
            result.PendingScale = EditorGUILayout.Slider("试调缩放比", result.PendingScale, MinPressedScale, 1f);
            if (GUILayout.Button("恢复建议", GUILayout.Width(72)))
            {
                result.PendingScale = result.SuggestedScale;
            }
            if (GUILayout.Button("应用", GUILayout.Width(52)))
            {
                ApplyScale(result, result.PendingScale);
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();
        }

        private void ScanRuntimeButtons()
        {
            if (!EditorApplication.isPlaying)
            {
                EditorUtility.DisplayDialog("需要运行游戏", "请先进入 Play Mode，并让待检测界面处于显示状态。", "确定");
                return;
            }

            DestroyGameOverlay();
            results.Clear();
            Button[] buttons = Resources.FindObjectsOfTypeAll<Button>();
            foreach (Button button in buttons)
            {
                if (button == null || !button.enabled || !button.gameObject.activeInHierarchy) continue;
                if (!button.gameObject.scene.IsValid() || !button.gameObject.scene.isLoaded) continue;

                ButtonResult result = BuildResult(button);
                results.Add(result);
            }

            results.Sort((a, b) => string.Compare(a.HierarchyPath, b.HierarchyPath, StringComparison.Ordinal));
            lastScanTime = DateTime.Now.ToString("HH:mm:ss");
            resultScrollPosition = Vector2.zero;

            int missingCount = results.Count(r => !r.HasScaleComponent);
            int invalidRaycastCount = results.Count(r => !r.HasRaycastArea);
            List<ButtonResult> actionable = results
                .Where(r => !r.HasScaleComponent || !r.HasRaycastArea || r.NeedsScaleAdjustment)
                .ToList();
            if (missingCount > 0 || invalidRaycastCount > 0)
            {
                string warning = $"检测到 {missingCount} 个按钮缺少 {ScaleComponentName}，{invalidRaycastCount} 个按钮没有有效射线区域。";
                Debug.LogWarning("[UIProbe] " + warning);
                EditorUtility.DisplayDialog("按钮射线检测报警", warning + "\n\n将打开修改信息窗口，请确认目标 Prefab 后再复制修复清单。", "确定");
            }
            if (actionable.Count > 0)
            {
                ShowModificationInfo(actionable);
            }

            Window.Repaint();
            SceneView.RepaintAll();
            if (showGameOverlay && results.Count > 0)
            {
                BuildGameOverlay();
                UpdateGameOverlay();
            }
        }

        private static ButtonResult BuildResult(Button button)
        {
            var result = new ButtonResult
            {
                Button = button,
                SceneName = button.gameObject.scene.name,
                HierarchyPath = GetHierarchyPath(button.transform),
                ScaleComponent = FindScaleComponent(button.gameObject)
            };
            ResolvePrefabInfo(result);

            Graphic[] graphics = button.GetComponentsInChildren<Graphic>(false);
            foreach (Graphic graphic in graphics)
            {
                if (graphic == null || !graphic.enabled || !graphic.raycastTarget || !graphic.gameObject.activeInHierarchy) continue;
                Button owner = graphic.GetComponentInParent<Button>();
                if (owner == button && graphic.rectTransform != null)
                {
                    result.RaycastRects.Add(graphic.rectTransform);
                }
            }

            result.HitWidth = GetScreenUnionWidth(result.RaycastRects, button);
            result.VisualRect = ResolveVisualRect(button, result.ScaleComponent);
            result.VisualWidth = GetScreenWidth(result.VisualRect, button);
            if (result.VisualWidth <= 0.01f)
            {
                result.VisualWidth = result.HitWidth;
            }

            float ratio = result.VisualWidth > 0.01f ? result.HitWidth / result.VisualWidth : 1f;
            result.WidthMultiple = Mathf.Max(1, Mathf.FloorToInt(ratio + 0.001f));
            result.SuggestedScale = Mathf.Clamp(1f - 0.1f * result.WidthMultiple, MinPressedScale, DefaultPressedScale);
            result.CurrentScale = ReadPressedScale(result.ScaleComponent, DefaultPressedScale);
            result.PendingScale = result.HasScaleComponent ? result.CurrentScale : result.SuggestedScale;
            return result;
        }

        private static MonoBehaviour FindScaleComponent(GameObject gameObject)
        {
            return gameObject.GetComponents<MonoBehaviour>()
                .FirstOrDefault(component => component != null && component.GetType().Name == ScaleComponentName);
        }

        private static RectTransform ResolveVisualRect(Button button, MonoBehaviour scaleComponent)
        {
            if (scaleComponent != null)
            {
                var serialized = new SerializedObject(scaleComponent);
                SerializedProperty target = serialized.FindProperty("scaleTarget");
                if (target != null && target.objectReferenceValue is RectTransform scaleRect)
                {
                    return scaleRect;
                }
            }

            if (button.targetGraphic != null) return button.targetGraphic.rectTransform;
            return button.transform as RectTransform;
        }

        private static float ReadPressedScale(MonoBehaviour scaleComponent, float fallback)
        {
            if (scaleComponent == null) return fallback;
            var serialized = new SerializedObject(scaleComponent);
            SerializedProperty property = serialized.FindProperty("pressedScale");
            return property != null ? property.floatValue : fallback;
        }

        private static float GetScreenUnionWidth(IEnumerable<RectTransform> rects, Button button)
        {
            bool hasPoint = false;
            float minX = float.MaxValue;
            float maxX = float.MinValue;
            foreach (RectTransform rect in rects)
            {
                if (rect == null) continue;
                Vector3[] corners = new Vector3[4];
                rect.GetWorldCorners(corners);
                Camera camera = ResolveCanvasCamera(rect, button);
                foreach (Vector3 corner in corners)
                {
                    float x = RectTransformUtility.WorldToScreenPoint(camera, corner).x;
                    minX = Mathf.Min(minX, x);
                    maxX = Mathf.Max(maxX, x);
                    hasPoint = true;
                }
            }
            return hasPoint ? Mathf.Abs(maxX - minX) : 0f;
        }

        private static float GetScreenWidth(RectTransform rect, Button button)
        {
            if (rect == null) return 0f;
            Vector3[] corners = new Vector3[4];
            rect.GetWorldCorners(corners);
            Camera camera = ResolveCanvasCamera(rect, button);
            Vector2 left = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            Vector2 right = RectTransformUtility.WorldToScreenPoint(camera, corners[3]);
            return Vector2.Distance(left, right);
        }

        private static Camera ResolveCanvasCamera(RectTransform rect, Button button)
        {
            Canvas canvas = rect.GetComponentInParent<Canvas>();
            if (canvas == null) canvas = button.GetComponentInParent<Canvas>();
            if (canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay) return null;
            return canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
        }

        private void ApplyAllSuggestedScales()
        {
            int count = 0;
            foreach (ButtonResult result in results.Where(r => r.NeedsScaleAdjustment))
            {
                if (ApplyScale(result, result.SuggestedScale)) count++;
            }
            Debug.Log($"[UIProbe] 已在本次运行中应用 {count} 个按钮缩放建议值。退出 Play Mode 后这些试调值会还原。");
        }

        private bool ApplyScale(ButtonResult result, float value)
        {
            if (result.ScaleComponent == null) return false;

            var serialized = new SerializedObject(result.ScaleComponent);
            SerializedProperty property = serialized.FindProperty("pressedScale");
            if (property == null)
            {
                EditorUtility.DisplayDialog("无法调整", $"{ScaleComponentName} 中未找到 pressedScale 字段。", "确定");
                return false;
            }

            float clamped = Mathf.Clamp(value, MinPressedScale, 1f);
            Undo.RecordObject(result.ScaleComponent, "调整按钮按压缩放比");
            property.floatValue = clamped;
            serialized.ApplyModifiedProperties();
            result.CurrentScale = clamped;
            result.PendingScale = clamped;
            Window.Repaint();
            return true;
        }

        private static void ResolvePrefabInfo(ButtonResult result)
        {
            GameObject sourceObject = PrefabUtility.GetCorrespondingObjectFromSource(result.Button.gameObject);
            GameObject outermostRoot = PrefabUtility.GetOutermostPrefabInstanceRoot(result.Button.gameObject);
            GameObject outermostSource = outermostRoot == null
                ? null
                : PrefabUtility.GetCorrespondingObjectFromSource(outermostRoot);
            result.OuterPrefabPath = outermostSource == null
                ? string.Empty
                : AssetDatabase.GetAssetPath(outermostSource);

            if (sourceObject != null)
            {
                result.PrefabPath = AssetDatabase.GetAssetPath(sourceObject);
                result.SourceObjectPath = GetHierarchyPath(sourceObject.transform);
            }

            if (string.IsNullOrEmpty(result.PrefabPath))
            {
                result.PrefabPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(result.Button.gameObject);
            }
            if (string.IsNullOrEmpty(result.OuterPrefabPath))
            {
                result.OuterPrefabPath = result.PrefabPath;
            }
            if (string.IsNullOrEmpty(result.SourceObjectPath))
            {
                result.SourceObjectPath = result.HierarchyPath;
            }
        }

        private static void ShowModificationInfo(IEnumerable<ButtonResult> source)
        {
            List<ButtonResult> items = source.Where(r => r != null && r.Button != null).ToList();
            List<IGrouping<string, ButtonResult>> uniqueSourceGroups = items
                .GroupBy(GetSourceModificationKey)
                .ToList();

            var builder = new StringBuilder();
            builder.AppendLine("请根据以下 UIProbe 运行时检测结果修改源 Prefab/界面代码，不要修改 Play Mode 克隆对象：");
            builder.AppendLine();
            builder.AppendLine("规则：按钮应在 Button 同节点挂载 UIButtonScalePlus；默认 pressedScale=0.9。点击区域宽 / scaleTarget 视觉宽每达到 N 个整数倍，建议 pressedScale = max(0.5, 1.0 - 0.1 * N)。请正确设置 rayCasterGraphic、interactArea 与 scaleTarget，并保留现有点击事件和 Prefab 嵌套关系。");
            builder.AppendLine("Prefab 修改边界：每组只修改“目标 Prefab”这一份。若它嵌套在外层 Prefab 中，不要修改外层 Prefab，也不要逐个修改运行时实例；修改目标 Prefab 一次后让所有实例继承。若目标节点存在实例 Override，请先确认该 Override 是否应该保留。");
            builder.AppendLine();

            foreach (IGrouping<string, ButtonResult> sourceGroup in uniqueSourceGroups)
            {
                ButtonResult item = sourceGroup.First();
                builder.AppendLine($"- 场景：{item.SceneName}");
                builder.AppendLine($"  目标 Prefab（只修改这一份）：{(string.IsNullOrEmpty(item.PrefabPath) ? "未取得（可能由代码动态创建，请追查创建逻辑）" : item.PrefabPath)}");
                if (item.IsNestedPrefab)
                {
                    builder.AppendLine($"  外层 Prefab（不要修改）：{item.OuterPrefabPath}");
                }
                builder.AppendLine($"  源按钮路径：{item.SourceObjectPath}");
                builder.AppendLine($"  运行时实例：{sourceGroup.Count()} 个（只需修改源 Prefab 一次）");
                builder.AppendLine($"  运行时示例层级：{item.HierarchyPath}");
                builder.AppendLine($"  射线区域：{item.RaycastRects.Count} 个，合并宽度 {item.HitWidth:F1}px");
                if (item.RaycastRects.Count > 0)
                {
                    builder.AppendLine($"  Raycast Graphic：{string.Join("；", item.RaycastRects.Where(r => r != null).Select(r => GetHierarchyPath(r)))}");
                }
                builder.AppendLine($"  scaleTarget/视觉节点：{(item.VisualRect == null ? "未取得" : GetHierarchyPath(item.VisualRect))}");
                builder.AppendLine($"  视觉宽度：{item.VisualWidth:F1}px，宽比整数倍：{item.WidthMultiple}x");
                builder.AppendLine($"  缩放组件：{(item.HasScaleComponent ? "已有" : "缺少（需要新增）")}");
                if (item.HasScaleComponent)
                {
                    builder.AppendLine($"  pressedScale：当前 {item.CurrentScale:F2}，建议 {item.SuggestedScale:F2}");
                }
                if (!item.HasRaycastArea)
                {
                    builder.AppendLine("  报警：没有启用 Raycast Target 的 Graphic，请同时检查按钮是否可点击。");
                }
            }

            builder.AppendLine();
            builder.AppendLine("修改后请重新进入 Play Mode，打开同一界面并用 UIProbe 的“按钮射线缩放”页签复检。若运行时对象来自动态代码，请修改创建/初始化逻辑而非场景实例。");

            List<ButtonRaycastModificationWindow.PrefabSummary> summaries = uniqueSourceGroups
                .GroupBy(group => string.IsNullOrEmpty(group.First().PrefabPath) ? "<动态创建/未取得 Prefab>" : group.First().PrefabPath)
                .Select(group => new ButtonRaycastModificationWindow.PrefabSummary
                {
                    TargetPrefabPath = group.Key,
                    OuterPrefabPaths = group
                        .Select(sourceGroup => sourceGroup.First())
                        .Where(item => item.IsNestedPrefab)
                        .Select(item => item.OuterPrefabPath)
                        .Distinct()
                        .ToArray(),
                    SourceButtonCount = group.Count(),
                    RuntimeInstanceCount = group.Sum(sourceGroup => sourceGroup.Count())
                })
                .OrderBy(summary => summary.TargetPrefabPath)
                .ToList();

            ButtonRaycastModificationWindow.ShowReport(builder.ToString(), summaries);
        }

        private static string GetSourceModificationKey(ButtonResult result)
        {
            if (!string.IsNullOrEmpty(result.PrefabPath))
            {
                return result.PrefabPath + "|" + result.SourceObjectPath;
            }
            return result.SceneName + "|" + result.HierarchyPath;
        }

        private void BuildGameOverlay()
        {
            DestroyGameOverlay();
            if (!EditorApplication.isPlaying || !showGameOverlay || results.Count == 0) return;

            gameOverlayRoot = new GameObject(
                "[UIProbe] Current Screen Hot Zones (Temporary)",
                typeof(RectTransform),
                typeof(Canvas));
            gameOverlayRoot.hideFlags = HideFlags.HideAndDontSave;
            int uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0) gameOverlayRoot.layer = uiLayer;

            Canvas canvas = gameOverlayRoot.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.overrideSorting = true;
            canvas.sortingOrder = short.MaxValue;

            foreach (ButtonResult result in results)
            {
                foreach (RectTransform sourceRect in result.RaycastRects)
                {
                    if (sourceRect == null) continue;

                    var overlayObject = new GameObject(
                        "HotZone - " + result.Button.name,
                        typeof(RectTransform));
                    overlayObject.hideFlags = HideFlags.HideAndDontSave;
                    if (uiLayer >= 0) overlayObject.layer = uiLayer;
                    overlayObject.transform.SetParent(gameOverlayRoot.transform, false);

                    RectTransform overlayRect = overlayObject.GetComponent<RectTransform>();
                    overlayRect.anchorMin = Vector2.zero;
                    overlayRect.anchorMax = Vector2.zero;
                    overlayRect.pivot = new Vector2(0.5f, 0.5f);

                    gameHotZoneVisuals.Add(new GameHotZoneVisual
                    {
                        Result = result,
                        SourceRect = sourceRect,
                        OverlayRect = overlayRect,
                        BorderImages = CreateHotZoneBorder(overlayRect, uiLayer)
                    });
                }
            }
        }

        private static Image[] CreateHotZoneBorder(RectTransform parent, int uiLayer)
        {
            const float lineWidth = 3f;
            return new[]
            {
                CreateBorderLine(parent, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, lineWidth), uiLayer),
                CreateBorderLine(parent, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, lineWidth), uiLayer),
                CreateBorderLine(parent, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(lineWidth, 0f), uiLayer),
                CreateBorderLine(parent, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(lineWidth, 0f), uiLayer)
            };
        }

        private static Image CreateBorderLine(
            RectTransform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 sizeDelta,
            int uiLayer)
        {
            var lineObject = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            lineObject.hideFlags = HideFlags.HideAndDontSave;
            if (uiLayer >= 0) lineObject.layer = uiLayer;
            lineObject.transform.SetParent(parent, false);

            RectTransform lineRect = lineObject.GetComponent<RectTransform>();
            lineRect.anchorMin = anchorMin;
            lineRect.anchorMax = anchorMax;
            lineRect.pivot = new Vector2(0.5f, 0.5f);
            lineRect.anchoredPosition = Vector2.zero;
            lineRect.sizeDelta = sizeDelta;

            Image image = lineObject.GetComponent<Image>();
            image.raycastTarget = false;
            return image;
        }

        private void UpdateGameOverlay()
        {
            if (gameOverlayRoot == null) return;

            var corners = new Vector3[4];
            foreach (GameHotZoneVisual visual in gameHotZoneVisuals)
            {
                if (visual.SourceRect == null || visual.Result.Button == null || visual.OverlayRect == null)
                {
                    if (visual.OverlayRect != null) visual.OverlayRect.gameObject.SetActive(false);
                    continue;
                }

                visual.SourceRect.GetWorldCorners(corners);
                Camera camera = ResolveCanvasCamera(visual.SourceRect, visual.Result.Button);
                Vector2 bottomLeft = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
                Vector2 topLeft = RectTransformUtility.WorldToScreenPoint(camera, corners[1]);
                Vector2 topRight = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
                Vector2 bottomRight = RectTransformUtility.WorldToScreenPoint(camera, corners[3]);

                float minX = Mathf.Min(bottomLeft.x, topLeft.x, topRight.x, bottomRight.x);
                float maxX = Mathf.Max(bottomLeft.x, topLeft.x, topRight.x, bottomRight.x);
                float minY = Mathf.Min(bottomLeft.y, topLeft.y, topRight.y, bottomRight.y);
                float maxY = Mathf.Max(bottomLeft.y, topLeft.y, topRight.y, bottomRight.y);
                bool visibleOnScreen = maxX >= 0f && minX <= Screen.width && maxY >= 0f && minY <= Screen.height;
                float width = Vector2.Distance(bottomLeft, bottomRight);
                float height = Vector2.Distance(bottomLeft, topLeft);
                bool hasSize = width > 0.5f && height > 0.5f;
                visual.OverlayRect.gameObject.SetActive(visibleOnScreen && hasSize);
                if (!visibleOnScreen || !hasSize) continue;

                Vector2 center = (bottomLeft + topLeft + topRight + bottomRight) * 0.25f;
                Vector2 rightDirection = bottomRight - bottomLeft;
                float angle = Mathf.Atan2(rightDirection.y, rightDirection.x) * Mathf.Rad2Deg;
                visual.OverlayRect.anchoredPosition = center;
                visual.OverlayRect.sizeDelta = new Vector2(width, height);
                visual.OverlayRect.localEulerAngles = new Vector3(0f, 0f, angle);

                Color outlineColor = GetHotZoneColor(visual.Result);
                foreach (Image borderImage in visual.BorderImages)
                {
                    if (borderImage != null) borderImage.color = outlineColor;
                }
            }
        }

        private static Color GetHotZoneColor(ButtonResult result)
        {
            if (!result.HasScaleComponent || !result.HasRaycastArea)
                return new Color(1f, 0.15f, 0.1f, 0.95f);
            if (result.NeedsScaleAdjustment)
                return new Color(1f, 0.7f, 0.05f, 0.95f);
            return new Color(0.15f, 1f, 0.3f, 0.95f);
        }

        private void DestroyGameOverlay()
        {
            gameHotZoneVisuals.Clear();
            if (gameOverlayRoot == null) return;
            UnityEngine.Object.DestroyImmediate(gameOverlayRoot);
            gameOverlayRoot = null;
        }

        private void DrawSceneOverlay(SceneView sceneView)
        {
            if (!showSceneOverlay || results.Count == 0) return;

            CompareFunction previousZTest = Handles.zTest;
            try
            {
                Handles.zTest = CompareFunction.Always;
                var corners = new Vector3[4];
                foreach (ButtonResult result in results)
                {
                    if (result.Button == null) continue;
                    Color color = !result.HasScaleComponent
                        ? new Color(1f, 0.2f, 0.15f, 0.95f)
                        : result.NeedsScaleAdjustment
                            ? new Color(1f, 0.75f, 0.1f, 0.95f)
                            : new Color(0.2f, 1f, 0.35f, 0.95f);

                    foreach (RectTransform rect in result.RaycastRects)
                    {
                        if (rect == null) continue;
                        rect.GetWorldCorners(corners);
                        Handles.color = color;
                        Handles.DrawAAPolyLine(4f, corners[0], corners[1], corners[2], corners[3], corners[0]);
                    }

                    if (showOverlayLabels && result.RaycastRects.Count > 0 && result.RaycastRects[0] != null)
                    {
                        result.RaycastRects[0].GetWorldCorners(corners);
                        Handles.Label(corners[1], result.Button.name, EditorStyles.whiteMiniLabel);
                    }
                }
            }
            finally
            {
                Handles.zTest = previousZTest;
            }
        }

        private static string GetHierarchyPath(Transform transform)
        {
            var names = new Stack<string>();
            Transform current = transform;
            while (current != null)
            {
                names.Push(current.name);
                current = current.parent;
            }
            return string.Join("/", names.ToArray());
        }
    }
}
#endif
