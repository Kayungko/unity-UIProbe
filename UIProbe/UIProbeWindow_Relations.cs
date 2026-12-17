#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;
using View = UIProbe.PrefabTrail.View;

namespace UIProbe
{
    public partial class UIProbeWindow
    {
        private PrefabTrail trail;
        private Tab trailSource;
        private const int PageSize = 30;
        private static readonly string[] RelationTabs = { "使用资源", "嵌套子项", "被谁引用", "重名检查" };

        internal void DrawIndexContext()
        {
            GUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(indexService.Status, EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(!indexService.IsCurrent))
            {
                if (GUILayout.Button(new GUIContent("查看所选", "从 Project 选择资源，或从层级中选择一个预制体节点"),
                    EditorStyles.miniButton, GUILayout.Width(70)))
                {
                    var path = PrefabNodeLocator.SelectionPath();
                    if (string.IsNullOrEmpty(path))
                        ShowNotification(new GUIContent("请先选择一个预制体、节点或资源文件。"));
                    else
                    {
                        var view = currentTab == Tab.NestingOverview ? View.Children : View.Resources;
                        Follow(path, indexService.Find(path) == null ? View.Owners : view);
                    }
                }
            }
            GUILayout.EndHorizontal();
        }

        internal void RelationButton(string path, View view = View.Resources, string label = "关联")
        {
            using (new EditorGUI.DisabledScope(!indexService.IsCurrent))
                if (GUILayout.Button(new GUIContent(label, path), EditorStyles.miniButton,
                    GUILayout.Width(label.Length > 2 ? 60 : 42))) Follow(path, view);
        }

        private void Follow(string path, View view)
        {
            if (!trail.Open(path, view))
            {
                ShowNotification(new GUIContent("资源不可用，请刷新索引后重试。"));
                return;
            }
            trailSource = currentTab;
            ExitAfterNavigation();
        }

        private void ExitAfterNavigation()
        {
            GUI.FocusControl(null);
            Repaint();
            GUIUtility.ExitGUI();
        }

        private bool DrawRelations(IUIProbeModule source)
        {
            if (trail == null || trail.Current == null) return false;
            if (source.Tab != trailSource) { trail.Clear(); return false; }
            trail.Sync();
            var page = trail.Current;
            if (page == null) return false;
            GUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (GUILayout.Button(trail.CanGoBack ? "‹ 返回" : "‹ " + source.DisplayName,
                EditorStyles.toolbarButton, GUILayout.ExpandWidth(false)))
            {
                trail.Back();
                ExitAfterNavigation();
            }
            GUILayout.FlexibleSpace();
            if (trail.CanGoBack && GUILayout.Button("回到" + source.DisplayName, EditorStyles.toolbarButton))
            {
                trail.Clear();
                ExitAfterNavigation();
            }
            GUILayout.EndHorizontal();
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField(indexService.Status, EditorStyles.wordWrappedMiniLabel);
            if (!string.IsNullOrEmpty(trail.Notice))
            {
                EditorGUILayout.HelpBox(trail.Notice, MessageType.Info);
                return true;
            }

            GUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(Path.GetFileName(trail.Path), EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(!indexService.IsCurrent))
            {
                if (trail.Item != null && GUILayout.Button("打开", EditorStyles.miniButton, GUILayout.Width(42)))
                    PrefabNodeLocator.Select(this, indexService, trail.Path, null);
                if (GUILayout.Button("定位文件", EditorStyles.miniButton, GUILayout.Width(64)))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(trail.Path));
            }
            GUILayout.EndHorizontal();
            EditorGUILayout.LabelField(trail.Path, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(6);
            if (trail.Item != null)
            {
                int mode = GUILayout.Toolbar((int)page.Mode, RelationTabs);
                if ((int)page.Mode != mode)
                {
                    trail.ChangeView((View)mode);
                    ExitAfterNavigation();
                }
            }
            else EditorGUILayout.LabelField("引用此文件的预制体", EditorStyles.boldLabel);

            if (page.Mode == View.Duplicates)
            {
                using (new EditorGUI.DisabledScope(!indexService.IsCurrent))
                    if (GUILayout.Button(trail.Checked ? "重新检查" : "按当前设置检查重名"))
                    {
                        var error = trail.CheckNames(DuplicateSettings);
                        if (error != null) ShowNotification(new GUIContent(error));
                        ExitAfterNavigation();
                    }
                if (!trail.Checked) return true;
            }

            GUILayout.BeginHorizontal();
            var query = EditorGUILayout.TextField(page.Filter, EditorStyles.toolbarSearchField);
            if (query != page.Filter) trail.Filter(query);
            if (page.Filter.Length > 0 && GUILayout.Button("清空", EditorStyles.miniButton, GUILayout.Width(40)))
                trail.Filter("");
            EditorGUILayout.LabelField($"{trail.Rows.Count} / {trail.Total} 处", EditorStyles.miniLabel, GUILayout.Width(100));
            GUILayout.EndHorizontal();
            if (trail.Rows.Count == 0)
            {
                var empty = page.Filter.Length > 0 ? "没有匹配的结果。" :
                    page.Mode == View.Duplicates ? "当前规则下未发现重名节点。" :
                    page.Mode == View.Owners ? "当前索引范围内没有直接引用。" :
                    page.Mode == View.Children ? "没有直接嵌套的预制体。" : "没有已收录的资源引用。";
                EditorGUILayout.HelpBox(empty, MessageType.Info);
                return true;
            }

            if (trail.Rows.Count > PageSize)
            {
                GUILayout.BeginHorizontal();
                using (new EditorGUI.DisabledScope(page.Offset == 0))
                    if (GUILayout.Button("上一页")) { page.Offset -= PageSize; page.Scroll = Vector2.zero; }
                EditorGUILayout.LabelField($"{page.Offset / PageSize + 1} / {(trail.Rows.Count + PageSize - 1) / PageSize}",
                    EditorStyles.centeredGreyMiniLabel, GUILayout.Width(80));
                using (new EditorGUI.DisabledScope(page.Offset + PageSize >= trail.Rows.Count))
                    if (GUILayout.Button("下一页")) { page.Offset += PageSize; page.Scroll = Vector2.zero; }
                GUILayout.EndHorizontal();
            }
            page.Scroll = EditorGUILayout.BeginScrollView(page.Scroll);
            int end = Mathf.Min(page.Offset + PageSize, trail.Rows.Count);
            using (new EditorGUI.DisabledScope(!indexService.IsCurrent))
                for (int i = page.Offset; i < end; i++) DrawRelationRow(trail.Rows[i], page.Mode);
            EditorGUILayout.EndScrollView();
            return true;
        }

        private void DrawRelationRow(PrefabTrail.Row row, View mode)
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(row.Label, EditorStyles.boldLabel);
            if (row.Target != null)
            {
                if (mode == View.Resources) RelationButton(row.Target, View.Owners, "查引用");
                else RelationButton(row.Target,
                    mode == View.Owners && trail.Item != null ? View.Children : View.Resources, "查看详情");
            }
            if (GUILayout.Button("定位节点", EditorStyles.miniButton, GUILayout.Width(64)))
                PrefabNodeLocator.Select(this, indexService, row.Owner, row.Reference);
            GUILayout.EndHorizontal();
            if (row.Target != null) EditorGUILayout.LabelField(row.Target, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField(row.Reference.NodePath, EditorStyles.wordWrappedLabel);
            EditorGUILayout.EndVertical();
        }
    }
}
#endif
