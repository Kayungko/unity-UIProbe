#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UIProbe
{
    /// <summary>展示按钮射线检测的源 Prefab 修改边界和可复制 AI 信息。</summary>
    internal sealed class ButtonRaycastModificationWindow : EditorWindow
    {
        internal sealed class PrefabSummary
        {
            public string TargetPrefabPath;
            public string[] OuterPrefabPaths = Array.Empty<string>();
            public int SourceButtonCount;
            public int RuntimeInstanceCount;
        }

        private string reportText = string.Empty;
        private List<PrefabSummary> prefabSummaries = new List<PrefabSummary>();
        private Vector2 summaryScrollPosition;
        private Vector2 reportScrollPosition;

        internal static void ShowReport(string report, List<PrefabSummary> summaries)
        {
            var window = GetWindow<ButtonRaycastModificationWindow>(true, "按钮修改信息", true);
            window.minSize = new Vector2(720f, 520f);
            window.reportText = report ?? string.Empty;
            window.prefabSummaries = summaries ?? new List<PrefabSummary>();
            window.Repaint();
            window.Focus();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("按钮缩放修改信息", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "下面按最具体的源 Prefab 合并。嵌套按钮只修改“目标 Prefab”一次，不修改外层主界面 Prefab，也不逐个修改运行时实例。",
                MessageType.Warning);

            DrawPrefabSummaries();
            EditorGUILayout.Space(6);
            DrawReport();
            DrawActions();
        }

        private void DrawPrefabSummaries()
        {
            EditorGUILayout.LabelField($"需要处理的源 Prefab（{prefabSummaries.Count}）", EditorStyles.boldLabel);
            summaryScrollPosition = EditorGUILayout.BeginScrollView(summaryScrollPosition, GUILayout.Height(160));
            foreach (PrefabSummary summary in prefabSummaries)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField(summary.TargetPrefabPath, EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();

                bool hasAsset = !string.IsNullOrEmpty(summary.TargetPrefabPath) &&
                                !summary.TargetPrefabPath.StartsWith("<", StringComparison.Ordinal);
                EditorGUI.BeginDisabledGroup(!hasAsset);
                if (GUILayout.Button("定位 Prefab", GUILayout.Width(88)))
                {
                    UnityEngine.Object asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(summary.TargetPrefabPath);
                    Selection.activeObject = asset;
                    EditorGUIUtility.PingObject(asset);
                }
                EditorGUI.EndDisabledGroup();
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.LabelField(
                    $"源按钮 {summary.SourceButtonCount} 个 ｜ 运行时实例 {summary.RuntimeInstanceCount} 个 ｜ 每个源按钮只修改一次",
                    EditorStyles.miniLabel);

                foreach (string outerPath in summary.OuterPrefabPaths)
                {
                    EditorGUILayout.LabelField($"嵌套于外层（不要修改）：{outerPath}", EditorStyles.miniLabel);
                }
                EditorGUILayout.EndVertical();
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawReport()
        {
            EditorGUILayout.LabelField("交给 AI 的修改信息", EditorStyles.boldLabel);
            reportScrollPosition = EditorGUILayout.BeginScrollView(reportScrollPosition, GUILayout.ExpandHeight(true));
            reportText = EditorGUILayout.TextArea(reportText, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();
        }

        private void DrawActions()
        {
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("复制全部信息", GUILayout.Width(130), GUILayout.Height(30)))
            {
                EditorGUIUtility.systemCopyBuffer = reportText;
                ShowNotification(new GUIContent("已复制到剪贴板"));
                Debug.Log("[UIProbe] 按钮 Prefab 修改信息已复制到剪贴板。");
            }
            if (GUILayout.Button("关闭", GUILayout.Width(90), GUILayout.Height(30)))
            {
                Close();
            }
            EditorGUILayout.EndHorizontal();
        }
    }
}
#endif
