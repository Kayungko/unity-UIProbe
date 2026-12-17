#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace UIProbe
{
    internal sealed class IndexerModule : UIProbeModuleBase
    {
        public override string Id => "indexer";
        public override string DisplayName => "预制体索引";
        public override Tab Tab => Tab.Indexer;
        public override bool IsVisible(UIProbeConfig config) => config == null || config.modulesVisibility.showIndexer;

        private readonly ConfigService _configService;
        private readonly PrefabIndexService _indexService;
        private UIProbeConfig config => _configService?.Config;

        // 共享索引数据经 PrefabIndexService 持有，模块内以同名 shim 属性引用，
        // 使迁移的方法体保持不变；其他索引消费者仍通过壳层 shim 读取同一实例。
        private List<PrefabIndexItem> allPrefabs => _indexService.AllPrefabs;
        private Dictionary<string, FolderNode> folderTree => _indexService.FolderTree;
        private bool isIndexBuilt => _indexService.IsIndexBuilt;

        // Indexer UI State
        private string searchString = "";
        private Vector2 indexerScrollPosition;

        // Batch Operation State
        private bool isIndexerBatchMode = false;
        private HashSet<string> selectedPrefabPaths = new HashSet<string>();

        // Batch Duplicate Detection State
        private BatchDuplicateResult batchDuplicateResult = null;

        // Aux State
        private List<string> bookmarks = new List<string>();
        private List<string> searchHistory = new List<string>();
        private bool showBookmarks = false;
        private Dictionary<string, bool> prefabDetailsExpanded = new Dictionary<string, bool>();  // 追踪预制体详情展开状态

        public IndexerModule(ConfigService configService, PrefabIndexService indexService)
        {
            _configService = configService;
            _indexService = indexService;
        }

        // 过渡期对壳层暴露：Settings 清理收藏/历史、AssetReferences 复用类型图标，
        // 待二者迁移后移除。
        internal List<string> SearchHistory => searchHistory;
        internal List<string> Bookmarks => bookmarks;
        internal string GetAssetTypeIconPublic(AssetReferenceType type) => GetAssetTypeIcon(type);

        public override void Apply()
        {
            if (config == null || config.indexer == null) return;

            if (config.indexer.bookmarks != null)
                bookmarks = new List<string>(config.indexer.bookmarks);
            else
                bookmarks = new List<string>();

            if (config.indexer.searchHistory != null)
                searchHistory = new List<string>(config.indexer.searchHistory);
            else
                searchHistory = new List<string>();
        }

        public override void Collect()
        {
            if (config == null) return;

            if (config.indexer == null) config.indexer = new IndexerConfig();

            config.indexer.bookmarks = bookmarks.ToArray();
            config.indexer.searchHistory = searchHistory.ToArray();
        }

        public override void Draw()
        {
            EditorGUILayout.LabelField("预制体索引 (Prefab Indexer)", EditorStyles.boldLabel);

            // Search bar
            GUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            searchString = EditorGUILayout.TextField("", searchString, EditorStyles.toolbarSearchField);
            if (EditorGUI.EndChangeCheck())
            {
                if (!string.IsNullOrEmpty(searchString))
                {
                    ExpandMatchingFolders();
                }
            }
            if (GUILayout.Button("搜索", EditorStyles.toolbarButton, GUILayout.Width(50)))
            {
                AddToHistory(searchString);
                ExpandMatchingFolders();
            }

            // Clear search button
            if (!string.IsNullOrEmpty(searchString))
            {
                if (GUILayout.Button("✕", EditorStyles.toolbarButton, GUILayout.Width(25)))
                {
                    searchString = "";
                    CollapseAllFolders();
                    GUI.FocusControl(null);
                }
            }

            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (_indexService.IsScanning)
                {
                    if (GUILayout.Button("取消扫描", EditorStyles.toolbarButton, GUILayout.Width(70)))
                        _indexService.Cancel();
                }
                else
                {
                    if (GUILayout.Button("刷新", EditorStyles.toolbarButton, GUILayout.Width(50)))
                        _indexService.StartRefresh();
                    if (isIndexBuilt && GUILayout.Button("全量重建", EditorStyles.toolbarButton, GUILayout.Width(70)))
                        _indexService.StartRefresh(true);
                }
            }

            if (GUILayout.Button("全部折叠", EditorStyles.toolbarButton, GUILayout.Width(60)))
            {
                CollapseAllFolders();
            }

            GUILayout.Space(10);

            // Batch Mode Toggle
            bool newBatchMode = GUILayout.Toggle(isIndexerBatchMode, "批量操作", EditorStyles.toolbarButton, GUILayout.Width(60));
            if (newBatchMode != isIndexerBatchMode)
            {
                isIndexerBatchMode = newBatchMode;
                selectedPrefabPaths.Clear();
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            Window.DrawIndexContext();
            if (!string.IsNullOrEmpty(_indexService.Message))
                EditorGUILayout.HelpBox(_indexService.Message, _indexService.IsCurrent ? MessageType.Info : MessageType.Warning);

            // Batch Operation Toolbar
            if (isIndexerBatchMode)
            {
                GUILayout.BeginHorizontal(EditorStyles.helpBox);
                EditorGUILayout.LabelField($"已选中: {selectedPrefabPaths.Count}", GUILayout.Width(80));

                if (GUILayout.Button("全选", EditorStyles.miniButton, GUILayout.Width(40)))
                {
                    SelectAllPrefabs();
                }

                if (GUILayout.Button("全不选", EditorStyles.miniButton, GUILayout.Width(50)))
                {
                    selectedPrefabPaths.Clear();
                }

                GUILayout.FlexibleSpace();

                GUI.enabled = selectedPrefabPaths.Count > 0 && _indexService.IsCurrent;
                if (GUILayout.Button("在 Project 中选中", EditorStyles.miniButton))
                {
                    BatchSelectInProject();
                }

                if (GUILayout.Button("批量检测重名", EditorStyles.miniButton, GUILayout.Width(100)))
                {
                    batchDuplicateResult = Window.RunBatchDetectDuplicates_Bridge(selectedPrefabPaths);
                }
                GUI.enabled = true;

                GUILayout.EndHorizontal();

                // Batch detection results
                if (_indexService.IsCurrent && batchDuplicateResult != null && batchDuplicateResult.TotalPrefabs > 0)
                {
                    EditorGUILayout.Space(5);
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);

                    EditorGUILayout.LabelField("批量检测结果", EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(batchDuplicateResult.GetSummary(), EditorStyles.wordWrappedLabel);

                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button("导出CSV(简化)", GUILayout.Width(100)))
                    {
                        CSVExporter.ExportBatchDuplicateResults(batchDuplicateResult, false);
                    }

                    if (GUILayout.Button("导出CSV(详细)", GUILayout.Width(100)))
                    {
                        CSVExporter.ExportBatchDuplicateResults(batchDuplicateResult, true);
                    }

                    if (GUILayout.Button("清除结果", GUILayout.Width(80)))
                    {
                        batchDuplicateResult = null;
                    }
                    GUILayout.EndHorizontal();

                    EditorGUILayout.LabelField("简化: 预制体+汇总 | 详细: 每个重复路径单独一行", EditorStyles.miniLabel);

                    EditorGUILayout.EndVertical();
                }
            }

            // History
            if (!isIndexerBatchMode && searchHistory.Count > 0)
            {
                // ...
                GUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("历史:", GUILayout.Width(35));

                string historyToRemove = null;

                for (int i = 0; i < Mathf.Min(5, searchHistory.Count); i++)
                {
                    var hist = searchHistory[i];

                    // 搜索历史按钮
                    if (GUILayout.Button(hist, EditorStyles.miniButton, GUILayout.MaxWidth(80)))
                    {
                        searchString = hist;
                        AddToHistory(hist);
                        ExpandMatchingFolders();
                        GUI.FocusControl(null);
                    }

                    // 删除按钮
                    if (GUILayout.Button("✕", EditorStyles.miniButton, GUILayout.Width(18)))
                    {
                        historyToRemove = hist;
                    }
                }

                // 执行删除操作
                if (historyToRemove != null)
                {
                    searchHistory.Remove(historyToRemove);
                }

                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            // Bookmarks
            showBookmarks = EditorGUILayout.Foldout(showBookmarks, $"★ 收藏夹 ({bookmarks.Count})", true);
            if (showBookmarks)
            {
                DrawBookmarks();
            }

            if (!isIndexBuilt)
            {
                using (new EditorGUI.DisabledScope(_indexService.IsScanning || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button("立即构建索引")) _indexService.StartRefresh();
                return;
            }

            // Folder tree
            indexerScrollPosition = EditorGUILayout.BeginScrollView(indexerScrollPosition);

            foreach (var folder in folderTree.Values.OrderBy(f => f.Name))
            {
                DrawFolderNode(folder, 0);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawFolderNode(FolderNode folder, int indent)
        {
            // Filter check
            bool hasMatchingContent = FolderHasMatchingContent(folder, searchString);
            if (!string.IsNullOrEmpty(searchString) && !hasMatchingContent)
                return;

            GUILayout.BeginHorizontal();
            GUILayout.Space(indent * 15);

            // Folder icon and name
            string icon = folder.IsExpanded ? "📂" : "📁";
            string label = $"{icon} {folder.Name} ({folder.TotalPrefabCount})";

            bool hasContent = folder.SubFolders.Count > 0 || folder.Prefabs.Count > 0;
            if (hasContent)
            {
                folder.IsExpanded = EditorGUILayout.Foldout(folder.IsExpanded, label, true);
            }
            else
            {
                EditorGUILayout.LabelField(label);
            }

            GUILayout.EndHorizontal();

            if (folder.IsExpanded)
            {
                // Draw subfolders
                foreach (var subFolder in folder.SubFolders.OrderBy(f => f.Name))
                {
                    DrawFolderNode(subFolder, indent + 1);
                }

                // Draw prefabs in this folder
                foreach (var prefab in folder.Prefabs)
                {
                    if (!string.IsNullOrEmpty(searchString) &&
                        !prefab.Name.ToLower().Contains(searchString.ToLower()))
                        continue;

                    DrawPrefabItem(prefab, indent + 1);
                }
            }
        }

        private void DrawPrefabItem(PrefabIndexItem item, int indent)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Space(indent * 15);

            if (isIndexerBatchMode)
            {
                bool isSelected = selectedPrefabPaths.Contains(item.Path);
                bool newSelected = GUILayout.Toggle(isSelected, "", GUILayout.Width(20));
                if (newSelected != isSelected)
                {
                    if (newSelected) selectedPrefabPaths.Add(item.Path);
                    else selectedPrefabPaths.Remove(item.Path);
                }
            }

            // 展开/折叠按钮
            bool isExpanded = prefabDetailsExpanded.ContainsKey(item.Path) && prefabDetailsExpanded[item.Path];
            string expandIcon = isExpanded ? "▼" : "▶";
            if (GUILayout.Button(expandIcon, GUILayout.Width(20)))
            {
                prefabDetailsExpanded[item.Path] = !isExpanded;
            }

            EditorGUILayout.LabelField($"📦 {item.Name}", GUILayout.Width(200));

            // 资源引用统计
            if (item.AssetReferences.Count > 0)
            {
                var counts = item.GetReferenceCounts();
                string statsText = "";

                if (counts.ContainsKey(AssetReferenceType.Image) || counts.ContainsKey(AssetReferenceType.RawImage))
                {
                    int imageCount = (counts.ContainsKey(AssetReferenceType.Image) ? counts[AssetReferenceType.Image] : 0) +
                                    (counts.ContainsKey(AssetReferenceType.RawImage) ? counts[AssetReferenceType.RawImage] : 0);
                    statsText += $"🖼 {imageCount} ";
                }

                if (counts.ContainsKey(AssetReferenceType.Prefab))
                {
                    statsText += $"📦 {counts[AssetReferenceType.Prefab]} ";
                }

                if (counts.ContainsKey(AssetReferenceType.Material))
                {
                    statsText += $"🎨 {counts[AssetReferenceType.Material]} ";
                }

                if (counts.ContainsKey(AssetReferenceType.Font))
                {
                    statsText += $"🔤 {counts[AssetReferenceType.Font]} ";
                }

                EditorGUILayout.LabelField(statsText.TrimEnd(), EditorStyles.miniLabel, GUILayout.Width(80));
            }

            Window.RelationButton(item.Path);

            // Bookmark star
            bool isBookmarked = bookmarks.Contains(item.Path);
            if (GUILayout.Button(isBookmarked ? "★" : "☆", GUILayout.Width(25)))
            {
                ToggleBookmark(item.Path);
            }

            if (GUILayout.Button("打开", GUILayout.Width(40)))
            {
                PrefabNodeLocator.Select(Window, _indexService, item.Path, null);
            }
            if (GUILayout.Button("定位", GUILayout.Width(40)))
            {
                var obj = AssetDatabase.LoadAssetAtPath<GameObject>(item.Path);
                if (obj != null) EditorGUIUtility.PingObject(obj);
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            // 详情面板（展开时显示）
            if (isExpanded && item.AssetReferences.Count > 0)
            {
                DrawPrefabAssetDetails(item, indent);
            }
        }

        /// <summary>
        /// 绘制预制体资源详情（按类型分组）
        /// </summary>
        private void DrawPrefabAssetDetails(PrefabIndexItem item, int indent)
        {
            GUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Space(3);

            EditorGUILayout.LabelField($"📋 使用的资源 ({item.AssetReferences.Count})", EditorStyles.boldLabel);

            // 按类型分组显示
            var groupedReferences = item.AssetReferences
                .GroupBy(r => r.Type)
                .OrderBy(g => g.Key);

            foreach (var group in groupedReferences)
            {
                AssetReferenceType type = group.Key;
                var references = group.ToList();

                // 类型标题
                GUILayout.Space(5);
                string typeIcon = GetAssetTypeIcon(type);
                string typeName = GetAssetTypeName(type);
                EditorGUILayout.LabelField($"{typeIcon} {typeName} ({references.Count})", EditorStyles.boldLabel);

                // 显示每个引用
                foreach (var assetRef in references)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Space(10);

                    // 资源图标
                    EditorGUILayout.LabelField(typeIcon, GUILayout.Width(20));

                    // 资源名称（可点击定位）
                    string displayName = assetRef.AssetName;
                    if (GUILayout.Button(displayName, EditorStyles.linkLabel, GUILayout.Width(150)))
                    {
                        var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetRef.AssetPath);
                        if (asset != null)
                        {
                            EditorGUIUtility.PingObject(asset);
                            // 如果是预制体，还可以打开它
                            if (type == AssetReferenceType.Prefab)
                            {
                                Selection.activeObject = asset;
                            }
                        }
                    }

                    Window.RelationButton(assetRef.AssetPath, PrefabTrail.View.Owners, "查引用");
                    // 额外信息（如果有）
                    if (!string.IsNullOrEmpty(assetRef.ExtraInfo))
                    {
                        EditorGUILayout.LabelField($"({assetRef.ExtraInfo})", EditorStyles.miniLabel, GUILayout.Width(80));
                    }

                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();

                    // 节点路径
                    GUILayout.BeginHorizontal();
                    GUILayout.Space(30);
                    if (GUILayout.Button(new GUIContent(assetRef.NodePath, "在预制体中定位节点"), EditorStyles.linkLabel))
                        PrefabNodeLocator.Select(Window, _indexService, item.Path, assetRef);
                    GUILayout.EndHorizontal();

                    GUILayout.Space(3);
                }
            }

            GUILayout.EndVertical();
        }

        /// <summary>
        /// 获取资源类型图标
        /// </summary>
        private string GetAssetTypeIcon(AssetReferenceType type)
        {
            switch (type)
            {
                case AssetReferenceType.Image:
                case AssetReferenceType.RawImage:
                    return "🖼";
                case AssetReferenceType.Prefab:
                    return "📦";
                case AssetReferenceType.Material:
                    return "🎨";
                case AssetReferenceType.Font:
                    return "🔤";
                default:
                    return "📄";
            }
        }

        /// <summary>
        /// 获取资源类型名称
        /// </summary>
        private string GetAssetTypeName(AssetReferenceType type)
        {
            switch (type)
            {
                case AssetReferenceType.Image:
                    return "图片 (Image)";
                case AssetReferenceType.RawImage:
                    return "纹理 (RawImage)";
                case AssetReferenceType.Prefab:
                    return "预制体 (Prefab)";
                case AssetReferenceType.Material:
                    return "材质 (Material)";
                case AssetReferenceType.Font:
                    return "字体 (Font)";
                default:
                    return "未知资源";
            }
        }

        private void DrawBookmarks()
        {
            if (bookmarks.Count == 0)
            {
                EditorGUILayout.LabelField("  暂无收藏");
                return;
            }

            foreach (var bm in bookmarks.ToList())
            {
                EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
                string name = Path.GetFileNameWithoutExtension(bm);
                EditorGUILayout.LabelField($"📦 {name}", GUILayout.Width(180));
                if (GUILayout.Button("打开", EditorStyles.miniButton, GUILayout.Width(35)))
                {
                    var obj = AssetDatabase.LoadAssetAtPath<GameObject>(bm);
                    if (obj != null) AssetDatabase.OpenAsset(obj);
                }
                if (GUILayout.Button("定位", EditorStyles.miniButton, GUILayout.Width(35)))
                {
                    var obj = AssetDatabase.LoadAssetAtPath<GameObject>(bm);
                    if (obj != null) EditorGUIUtility.PingObject(obj);
                }
                if (GUILayout.Button("✕", EditorStyles.miniButton, GUILayout.Width(20)))
                {
                    ToggleBookmark(bm);
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.Space();
        }

        private int observedVersion;
        public override void OnEditorUpdate()
        {
            bool updated = _indexService.Tick();
            if (observedVersion != _indexService.PrefabIndexVersion)
            {
                observedVersion = _indexService.PrefabIndexVersion;
                selectedPrefabPaths.IntersectWith(allPrefabs.Select(p => p.Path));
                batchDuplicateResult = null;
                Window.OnPrefabIndexChangedForAssetReferences_Bridge();
                ExpandMatchingFolders();
                updated = true;
            }
            if (updated) Window.Repaint();
        }

        private bool FolderHasMatchingContent(FolderNode folder, string search)
        {
            if (string.IsNullOrEmpty(search)) return true;

            string lowerSearch = search.ToLower();

            // Check folder name
            if (folder.Name.ToLower().Contains(lowerSearch)) return true;

            // Check prefabs in this folder
            if (folder.Prefabs.Any(p => p.Name.ToLower().Contains(lowerSearch))) return true;

            // Check subfolders
            return folder.SubFolders.Any(f => FolderHasMatchingContent(f, search));
        }

        private void ExpandMatchingFolders()
        {
            if (string.IsNullOrEmpty(searchString)) return;

            foreach (var root in folderTree.Values)
            {
                ExpandIfMatching(root, searchString.ToLower());
            }
        }

        private bool ExpandIfMatching(FolderNode folder, string search)
        {
            bool hasMatch = folder.Prefabs.Any(p => p.Name.ToLower().Contains(search));

            foreach (var sub in folder.SubFolders)
            {
                if (ExpandIfMatching(sub, search))
                {
                    hasMatch = true;
                }
            }

            if (hasMatch)
            {
                folder.IsExpanded = true;
            }

            return hasMatch;
        }

        private void CollapseAllFolders()
        {
            foreach (var root in folderTree.Values)
            {
                CollapseFolder(root);
            }
        }

        private void CollapseFolder(FolderNode folder)
        {
            folder.IsExpanded = false;
            foreach (var sub in folder.SubFolders)
            {
                CollapseFolder(sub);
            }
        }

        private void AddToHistory(string query)
        {
            if (string.IsNullOrEmpty(query)) return;
            if (searchHistory.Contains(query)) searchHistory.Remove(query);
            searchHistory.Insert(0, query);
            if (searchHistory.Count > 10) searchHistory.RemoveAt(searchHistory.Count - 1);
        }

        private void ToggleBookmark(string path)
        {
            if (bookmarks.Contains(path)) bookmarks.Remove(path);
            else bookmarks.Add(path);
        }

        private void SelectAllPrefabs()
        {
            selectedPrefabPaths.Clear();
            foreach (var prefab in allPrefabs)
            {
                selectedPrefabPaths.Add(prefab.Path);
            }
        }

        private void BatchSelectInProject()
        {
            var objects = new List<UnityEngine.Object>();
            foreach (var path in selectedPrefabPaths)
            {
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                if (obj != null) objects.Add(obj);
            }

            if (objects.Count > 0)
            {
                Selection.objects = objects.ToArray();
                EditorGUIUtility.PingObject(objects[0]);
            }
        }
    }
}
#endif
