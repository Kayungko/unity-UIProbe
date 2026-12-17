#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace UIProbe
{
    // A trail belongs to one window. It never changes the search fields on the three source pages.
    internal sealed class PrefabTrail
    {
        internal enum View { Resources, Children, Owners, Duplicates }

        internal sealed class Page
        {
            public string Guid;
            public View Mode;
            public string Filter = "";
            public int Offset;
            public Vector2 Scroll;
        }

        internal sealed class Row
        {
            public string Owner, Target, Label;
            public AssetReference Reference;

            public bool Matches(string query) => string.IsNullOrEmpty(query) ||
                Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (Target != null && Target.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                Reference.NodePath.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private readonly PrefabIndexService index;
        private readonly List<Page> history = new List<Page>();
        private int version = -1;
        private string root;
        private readonly List<Row> rows = new List<Row>();
        private readonly List<Row> matching = new List<Row>();
        public Page Current => history.Count == 0 ? null : history[history.Count - 1];
        public bool CanGoBack => history.Count > 1;
        public string Path { get; private set; }
        public PrefabIndexItem Item { get; private set; }
        public string Notice { get; private set; }
        public bool Checked { get; private set; }
        public IReadOnlyList<Row> Rows => matching;
        public int Total => rows.Count;

        public PrefabTrail(PrefabIndexService index) { this.index = index; }

        public bool Open(string path, View mode)
        {
            if (!index.IsCurrent || string.IsNullOrEmpty(path)) return false;
            var guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(guid)) return false;
            if (Current != null && root != index.IndexRootPath) Clear();
            if (Current?.Guid == guid && Current.Mode == mode) return true;
            if (history.Count >= 32) history.RemoveAt(0);
            history.Add(new Page { Guid = guid, Mode = mode });
            Reload();
            return true;
        }

        public void Back()
        {
            if (Current == null) return;
            history.RemoveAt(history.Count - 1);
            if (Current == null) Clear();
            else Reload();
        }

        public void Clear()
        {
            history.Clear();
            Item = null;
            Path = Notice = null;
            rows.Clear();
            matching.Clear();
            Checked = false;
        }

        public void Sync()
        {
            if (Current == null) return;
            if (root != index.IndexRootPath) Clear();
            else if (version != index.PrefabIndexVersion) Reload();
        }

        public void ChangeView(View mode)
        {
            if (Current == null || Current.Mode == mode || Item == null) return;
            Current.Mode = mode;
            Current.Filter = "";
            Current.Offset = 0;
            Current.Scroll = Vector2.zero;
            Reload();
        }

        private void Reload()
        {
            root = index.IndexRootPath;
            version = index.PrefabIndexVersion;
            rows.Clear();
            matching.Clear();
            Checked = false;
            Notice = null;
            Path = AssetDatabase.GUIDToAssetPath(Current.Guid);
            Item = index.Find(Path);
            // Unity can still map a deleted GUID to its old path until the next Editor session.
            if (string.IsNullOrEmpty(Path) ||
                AssetDatabase.AssetPathToGUID(Path, AssetPathToGUIDOptions.OnlyExistingAssets) != Current.Guid ||
                (Item != null && Item.Guid != Current.Guid))
            {
                Item = null;
                Notice = "该资源已移除，请返回查看其他结果。";
                return;
            }
            if (Item == null) Current.Mode = View.Owners;
            switch (Current.Mode)
            {
                case View.Resources:
                    foreach (var use in Item.AssetReferences.Where(r => r.Type != AssetReferenceType.Prefab))
                        Add(Item, use, false);
                    break;
                case View.Children:
                    foreach (var use in Item.DirectChildren) Add(Item, use, false);
                    break;
                case View.Owners:
                    foreach (var owner in index.OwnersOf(Path))
                        foreach (var use in owner.AssetReferences)
                            if (use.AssetPath == Path && !use.Indirect) Add(owner, use, true);
                    break;
            }
            ApplyFilter();
        }

        private void Add(PrefabIndexItem owner, AssetReference use, bool reverse)
        {
            rows.Add(new Row {
                Owner = owner.Path, Reference = use,
                Target = reverse ? owner.Path : use.AssetPath,
                Label = reverse ? owner.Name : use.AssetName
            });
        }

        public void Filter(string text)
        {
            Current.Filter = text ?? "";
            Current.Scroll = Vector2.zero;
            Current.Offset = 0;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            matching.Clear();
            var query = Current.Filter.Trim();
            foreach (var row in rows)
                if (row.Matches(query)) matching.Add(row);
            if (Current.Offset >= matching.Count) Current.Offset = 0;
        }

        public string CheckNames(DuplicateDetectionSettings settings)
        {
            if (Current?.Mode != View.Duplicates || Item == null) return "请选择预制体。";
            var problem = PrefabNodeLocator.Validate(index, Path);
            if (problem != null) return problem;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Path);
            if (!prefab) return "无法加载预制体。";
            settings = settings ?? DuplicateDetectionSettings.GetDefault();
            var result = DuplicateNameRule.DetectDuplicates(prefab, settings.DetectionScope, settings);
            rows.Clear();
            foreach (var group in result.Groups)
                for (var i = 0; i < group.Count; i++)
                {
                    var reference = new AssetReference {
                        NodePath = group.Paths[i],
                        NodeIndices = PrefabNodeLocator.Indices(prefab.transform, group.Objects[i].transform)
                    };
                    rows.Add(new Row { Owner = Path, Reference = reference,
                        Label = group.NodeName + "  ·  " + (i + 1) + "/" + group.Count });
                }
            Checked = true;
            Filter("");
            return null;
        }
    }
}
#endif
