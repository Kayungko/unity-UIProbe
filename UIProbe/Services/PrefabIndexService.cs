#if UNITY_EDITOR
using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor;

namespace UIProbe
{
    /// <summary>
    /// 预制体索引项的资源引用（运行时态）。原为 UIProbeWindow 私有嵌套类型，
    /// 提升为程序集内 internal 顶层类型，供 Indexer/AssetReferences/NestingOverview 共享。
    /// </summary>
    [Serializable]
    internal class AssetReference
    {
        public string AssetPath;             // 资源路径
        public int[] NodeIndices;
        public bool Indirect;
        public string NodePath;              // 使用该资源的节点路径
        public AssetReferenceType Type;      // 引用类型
        public string AssetName;             // 资源文件名（用于快速显示）
        public string ExtraInfo;             // 额外信息（如组件类型、预制体GUID等）
    }

    /// <summary>预制体索引项（运行时态）。</summary>
    [Serializable]
    internal class PrefabIndexItem
    {
        public string Name;
        public string Path;
        public string Guid;
        public string DependencyHash;
        public string[] Dependencies;
        public string FolderPath;
        public List<AssetReference> AssetReferences = new List<AssetReference>();

        public IEnumerable<AssetReference> DirectChildren =>
            AssetReferences.Where(r => r.Type == AssetReferenceType.Prefab && !r.Indirect);

        // 便捷属性：获取特定类型的引用
        public List<AssetReference> GetReferencesByType(AssetReferenceType type)
        {
            return AssetReferences.FindAll(r => r.Type == type);
        }

        // 便捷属性：获取引用数量统计
        public Dictionary<AssetReferenceType, int> GetReferenceCounts()
        {
            var counts = new Dictionary<AssetReferenceType, int>();
            foreach (var reference in AssetReferences)
            {
                if (!counts.ContainsKey(reference.Type))
                    counts[reference.Type] = 0;
                counts[reference.Type]++;
            }
            return counts;
        }
    }

    /// <summary>索引文件夹树节点。</summary>
    internal class FolderNode
    {
        public string Name;
        public string FullPath;
        public bool IsExpanded = false;
        public FolderNode Parent;  // 添加父节点引用
        public List<FolderNode> SubFolders = new List<FolderNode>();
        public List<PrefabIndexItem> Prefabs = new List<PrefabIndexItem>();
        public int TotalPrefabCount = 0;
    }

    // A completed snapshot is read-only during a scan. Unity objects never leave the main thread.
    internal sealed class PrefabIndexService : IDisposable
    {
        internal const int Schema = 4;
        private readonly string project = Path.GetFullPath(Path.Combine(Application.dataPath, "..")).Replace('\\', '/');
        private readonly string directory = Path.Combine(Application.dataPath, "../Library/UIProbe");
        private readonly HashSet<string> dirty = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private double refreshAt;
        private Scan scan;
        private bool needsValidation;
        private bool paused;

        [Serializable]
        private sealed class Snapshot
        {
            public int Version;
            public string Project, Root, Updated;
            public int Count;
            public List<PrefabIndexItem> Items;
        }

        private sealed class Scan
        {
            public string[] Guids;
            public int Cursor, Collected;
            public bool Incremental;
            public readonly Dictionary<string, bool> Exists = new Dictionary<string, bool>();
            public readonly Dictionary<string, PrefabIndexItem> Reusable = new Dictionary<string, PrefabIndexItem>();
            public readonly List<PrefabIndexItem> Items = new List<PrefabIndexItem>();
            public readonly Dictionary<string, FolderNode> Tree = new Dictionary<string, FolderNode>();
            public readonly Dictionary<string, FolderNode> Folders = new Dictionary<string, FolderNode>();
            public readonly HashSet<string> Expanded = new HashSet<string>();
        }

        public List<PrefabIndexItem> AllPrefabs { get; private set; } = new List<PrefabIndexItem>();
        public Dictionary<string, FolderNode> FolderTree { get; private set; } = new Dictionary<string, FolderNode>();
        public bool IsIndexBuilt { get; private set; }
        public string IndexRootPath { get; private set; }
        public string LastIndexUpdateTime { get; private set; } = "";
        public int PrefabIndexVersion { get; private set; }
        public bool IsScanning => scan != null;
        public bool IsCurrent => IsIndexBuilt && !IsScanning && !needsValidation && dirty.Count == 0;
        public int LastCollected { get; private set; }
        public string Message { get; private set; } = "";
        public string Status => Path.GetFileName(project) + "  ·  " + IndexRootPath + "  ·  " +
            (IsIndexBuilt ? AllPrefabs.Count + " 个预制体  ·  " + LastIndexUpdateTime : "尚未建立索引") +
            (IsScanning ? $"  ·  正在校验 {scan.Cursor}/{scan.Guids.Length}" :
             (IsCurrent ? "" : $"  ·  待刷新{(dirty.Count > 0 ? " " + dirty.Count + " 项变更" : "")}"));

        public PrefabIndexService()
        {
            // Only migrate the legacy folder preference. A shared cache has no trustworthy project identity.
            var settings = Path.Combine(directory, "root.txt");
            IndexRootPath = "Assets";
            try
            {
                if (File.Exists(settings))
                    IndexRootPath = NormalizeRoot(File.ReadAllText(settings)) ?? "Assets";
                else
                {
                    var legacy = NormalizeRoot(EditorPrefs.GetString("UIProbe_IndexRootPath", ""));
                    if (legacy != null && AssetDatabase.IsValidFolder(legacy)) IndexRootPath = legacy;
                }
            }
            catch (Exception e) { Message = "无法读取工程索引设置。" + e.Message; }
            IndexChangeListener.Changed += OnChanged;
        }

        public void Dispose()
        {
            IndexChangeListener.Changed -= OnChanged;
            scan = null;
        }

        private static string NormalizeRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "Assets";
            path = path.Replace('\\','/').TrimEnd('/');
            var assets = Application.dataPath.TrimEnd('/');
            if (path == assets || path.StartsWith(assets + "/", StringComparison.Ordinal))
                path = "Assets" + path.Substring(assets.Length);
            return (path == "Assets" || path.StartsWith("Assets/", StringComparison.Ordinal)) &&
                !path.Split('/').Any(p => p == "" || p == "." || p == "..") ? path : null;
        }

        public bool ChangeRoot(string value)
        {
            var root = NormalizeRoot(value);
            if (root == null || !AssetDatabase.IsValidFolder(root)) return false;
            try { WriteAtomic(Path.Combine(directory, "root.txt"), root); }
            catch (Exception e) { Message = "无法保存工程索引设置。" + e.Message; return false; }
            if (root == IndexRootPath) return true;
            scan = null;
            dirty.Clear();
            owners.Clear();
            byPath.Clear();
            IndexRootPath = root;
            IsIndexBuilt = needsValidation = paused = false;
            AllPrefabs = new List<PrefabIndexItem>();
            FolderTree = new Dictionary<string, FolderNode>();
            LastIndexUpdateTime = Message = "";
            PrefabIndexVersion++;
            LoadIndexCache();
            return true;
        }

        public string GetIndexCachePath()
        {
            var key = Hash128.Compute(project + "\n" + IndexRootPath + "\n" + Schema);
            return Path.GetFullPath(Path.Combine(directory, "index-" + key + ".json"));
        }

        private static void WriteAtomic(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, text);
                if (File.Exists(file)) File.Replace(tmp, file, null);
                else File.Move(tmp, file);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }

        public bool LoadIndexCache()
        {
            try
            {
                var file = GetIndexCachePath();
                if (!File.Exists(file)) return false;
                var data = JsonUtility.FromJson<Snapshot>(File.ReadAllText(file));
                if (data == null || data.Version != Schema || data.Project != project || data.Root != IndexRootPath ||
                    data.Items == null || data.Items.Count != data.Count || string.IsNullOrEmpty(data.Updated))
                    throw new InvalidDataException("缓存版本或工程不匹配");
                var staged = new Scan();
                foreach (var item in data.Items)
                {
                    if (item == null || string.IsNullOrEmpty(item.Guid) || item.Path == null ||
                        !item.Path.StartsWith(IndexRootPath + "/", StringComparison.Ordinal) ||
                        item.FolderPath != FolderOf(item.Path) || item.AssetReferences == null || item.Dependencies == null || item.Dependencies.Any(string.IsNullOrEmpty) ||
                        item.AssetReferences.Any(r => r == null || string.IsNullOrEmpty(r.AssetPath) || r.NodeIndices == null || string.IsNullOrEmpty(r.NodePath)) ||
                        string.IsNullOrEmpty(item.DependencyHash) || staged.Reusable.ContainsKey(item.Guid))
                        throw new InvalidDataException("缓存条目损坏");
                    staged.Reusable.Add(item.Guid, item);
                    Append(staged, item);
                }
                Publish(staged, data.Updated);
                needsValidation = true;
                refreshAt = EditorApplication.timeSinceStartup + 0.5;
                return true;
            }
            catch (Exception e)
            {
                Message = "无法读取索引，请重新构建。" + e.Message;
                return false;
            }
        }

        private static string FolderOf(string path) => Path.GetDirectoryName(path).Replace('\\','/');

        private static void Append(Scan target, PrefabIndexItem item)
        {
            target.Items.Add(item);
            FolderNode parent = null;
            var path = "";
            foreach (var name in item.FolderPath.Split('/'))
            {
                path = parent == null ? name : path + "/" + name;
                if (!target.Folders.TryGetValue(path, out var node))
                {
                    node = new FolderNode { Name = name, FullPath = path, Parent = parent, IsExpanded = target.Expanded.Contains(path) };
                    target.Folders.Add(path, node);
                    if (parent == null) target.Tree.Add(name, node);
                    else parent.SubFolders.Add(node);
                }
                node.TotalPrefabCount++;
                parent = node;
            }
            parent.Prefabs.Add(item);
        }

        private void Publish(Scan complete, string time)
        {
            owners.Clear();
            byPath.Clear();
            foreach (var entry in complete.Items)
            {
                byPath[entry.Path] = entry;
                foreach (var path in entry.Dependencies)
                {
                    if (!owners.TryGetValue(path, out var list)) owners.Add(path, list = new List<string>());
                    list.Add(entry.Path);
                }
            }
            AllPrefabs = complete.Items;
            FolderTree = complete.Tree;
            LastIndexUpdateTime = time;
            LastCollected = complete.Collected;
            IsIndexBuilt = true;
            PrefabIndexVersion++;
        }

        private readonly Dictionary<string, PrefabIndexItem> byPath =
            new Dictionary<string, PrefabIndexItem>(StringComparer.OrdinalIgnoreCase);

        internal PrefabIndexItem Find(string path) =>
            path != null && byPath.TryGetValue(path, out var item) ? item : null;

        // Only look at potential owners. A dependency (e.g. a script) is not necessarily a displayed use.
        internal IEnumerable<PrefabIndexItem> OwnersOf(string path)
        {
            if (owners.TryGetValue(path, out var paths))
                foreach (var owner in paths) yield return byPath[owner];
        }

        // Include references not exposed as search results, e.g. a material driving a texture.
        private readonly Dictionary<string, List<string>> owners =
            new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        private bool UnderRoot(string path) =>
            path.StartsWith(IndexRootPath + "/", StringComparison.OrdinalIgnoreCase);

        private void OnChanged(string[] paths)
        {
            if ((!IsIndexBuilt && !IsScanning) || paths.Length == 0) return;
            bool relevant = false;
            foreach (var path in paths)
            {
                bool root = path == IndexRootPath || IndexRootPath.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase);
                bool prefab = path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
                if (!root && !(UnderRoot(path) && prefab) && !owners.ContainsKey(path) &&
                    !(IsScanning && path.StartsWith("Assets/", StringComparison.Ordinal))) continue;
                relevant = true;
                if (root || (IsScanning && !owners.ContainsKey(path) && !prefab)) needsValidation = true;
                dirty.Add(path);
            }
            if (!relevant) return;
            // Never publish a scan spanning two revisions of the project.
            if (IsScanning && !scan.Incremental) needsValidation = true;
            scan = null;
            paused = false;
            Message = "";
            refreshAt = EditorApplication.timeSinceStartup + 0.45;
        }

        private HashSet<string> Affected()
        {
            var affected = new HashSet<string>(dirty, StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>(dirty);
            while (queue.Count > 0)
            {
                if (!owners.TryGetValue(queue.Dequeue(), out var parents)) continue;
                foreach (var parent in parents)
                    if (affected.Add(parent)) queue.Enqueue(parent);
            }
            return affected;
        }

        public void Cancel()
        {
            if (!IsScanning) return;
            scan = null;
            paused = true;
            needsValidation = true;
            Message = IsIndexBuilt ? "已取消，保留上一次完整索引。" : "已取消构建。";
        }

        private void Fail(Exception error)
        {
            scan = null;
            paused = needsValidation = true;
            Message = "刷新失败，请重试。" + error.Message;
        }

        private static IEnumerable<string> Expanded(IEnumerable<FolderNode> folders)
        {
            foreach (var node in folders)
            {
                if (node.IsExpanded) yield return node.FullPath;
                foreach (var path in Expanded(node.SubFolders)) yield return path;
            }
        }

        public void StartRefresh(bool rebuild = false) => Begin(rebuild, false);

        private void Begin(bool rebuild, bool incremental)
        {
            if (IsScanning || EditorApplication.isPlayingOrWillChangePlaymode) return;
            try
            {
                if (!AssetDatabase.IsValidFolder(IndexRootPath))
                    throw new DirectoryNotFoundException("请在设置中重新选择索引目录。");
                var settings = Path.Combine(directory, "root.txt");
                if (!File.Exists(settings)) WriteAtomic(settings, IndexRootPath);
                var next = new Scan { Incremental = incremental };
                var affected = Affected();
                if (incremental)
                {
                    // No AssetDatabase-wide search for ordinary saves, moves or deletions.
                    var guids = new HashSet<string>(AllPrefabs.Where(i => !dirty.Contains(i.Path)).Select(i => i.Guid));
                    foreach (var path in dirty)
                    {
                        if (!UnderRoot(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                        var guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                        if (!string.IsNullOrEmpty(guid)) guids.Add(guid);
                    }
                    next.Guids = guids.ToArray();
                }
                else next.Guids = AssetDatabase.FindAssets("t:Prefab", new[] { IndexRootPath });
                next.Expanded.UnionWith(Expanded(FolderTree.Values));
                if (!rebuild)
                {
                    foreach (var item in AllPrefabs)
                        if (!affected.Contains(item.Path))
                            next.Reusable.Add(item.Guid, item);
                }
                paused = false;
                Message = "";
                scan = next;
            }
            catch (Exception error) { Fail(error); }
        }

        private static bool Missing(Scan scan, string path)
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal)) return false;
            if (!scan.Exists.TryGetValue(path, out var exists)) scan.Exists[path] = exists = File.Exists(path);
            return !exists;
        }

        public bool Tick(double budgetMs = 5)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode) return false;
            if (!IsScanning)
            {
                if (paused || (!needsValidation && dirty.Count == 0) || EditorApplication.timeSinceStartup < refreshAt) return false;
                Begin(false, IsIndexBuilt && !needsValidation);
                return true;
            }
            var active = scan;
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (active.Cursor < active.Guids.Length)
                {
                    var guid = active.Guids[active.Cursor++];
                    if (active.Incremental && active.Reusable.TryGetValue(guid, out var reused))
                    {
                        Append(active, reused);
                        if (timer.Elapsed.TotalMilliseconds >= budgetMs) return true;
                        continue;
                    }
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!path.StartsWith(IndexRootPath + "/", StringComparison.Ordinal))
                        throw new InvalidDataException("扫描期间资源已移动，请重新刷新。");
                    var hash = AssetDatabase.GetAssetDependencyHash(path).ToString();
                    if (!active.Reusable.TryGetValue(guid, out var item) || item.Path != path ||
                        item.DependencyHash != hash || item.AssetReferences.Any(r => Missing(active, r.AssetPath)))
                    {
                        item = new PrefabIndexItem { Guid = guid, Path = path, Name = Path.GetFileNameWithoutExtension(path),
                            FolderPath = FolderOf(path), DependencyHash = hash };
                        PrefabReferenceCollector.Collect(item);
                        item.Dependencies = AssetDatabase.GetDependencies(path, false)
                            .Concat(item.AssetReferences.Select(r => r.AssetPath))
                            .Where(p => !string.IsNullOrEmpty(p) && p != path).Distinct().ToArray();
                        active.Collected++;
                    }
                    if (active != scan) return true;
                    Append(active, item);
                    if (timer.Elapsed.TotalMilliseconds >= budgetMs) return true;
                }
                var data = new Snapshot { Version = Schema, Project = project, Root = IndexRootPath,
                    Updated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Items = active.Items, Count = active.Items.Count };
                WriteAtomic(GetIndexCachePath(), JsonUtility.ToJson(data));
                Publish(active, data.Updated);
                scan = null;
                dirty.Clear();
                needsValidation = false;
                Message = $"已校验 {data.Count} 个预制体，重新采集 {active.Collected} 个。";
            }
            catch (Exception error) { Fail(error); }
            return true;
        }
    }

    internal sealed class IndexChangeListener : AssetPostprocessor
    {
        internal static event Action<string[]> Changed;
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from)
        {
            var handler = Changed;
            if (handler == null) return;
            handler(imported);
            handler(deleted);
            handler(moved);
            handler(from);
        }
    }
}
#endif
