#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UIProbe;

// Compile alongside the plug-in only in an empty disposable batch project.
// Use a fresh project named IndexLab with an explicit Temp/allow-index-fixtures marker.
// Run via upipe eval-file: return IndexLabChecks.Run("setup"); then run each step separately:
// baseline, edit, edited, move, moved, remove, removed, add, added, interrupted, removed, add,
// added, locked, cache. Wait for the 450 ms import debounce after edit/move/remove/add/interrupted.
// The locked case uses Windows file sharing. Keep this fixture outside the distributed UIProbe folder.
public static class IndexLabChecks
{
    const string Root = "Assets/IndexLabRegression";
    const string Child = Root + "/Child.prefab";
    const string Parent = Root + "/Parent.prefab";
    const string Other = Root + "/Other.prefab";
    const string Moved = Root + "/Moved.prefab";
    static PrefabIndexService index;
    static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label + " / " + index?.Status + " " + index?.Message);
    }

    static void Save(string path, bool nested = false)
    {
        var go = new GameObject(Path.GetFileNameWithoutExtension(path));
        try
        {
            if (nested) PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(Child), go.transform);
            PrefabUtility.SaveAsPrefabAsset(go, path, out var ok);
            Check(ok, "save " + path);
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
        var loaded = PrefabUtility.LoadPrefabContents(path);
        try
        {
            Check(loaded.transform.childCount == (nested ? 1 : 0), "roundtrip");
            Check(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(loaded) == 0, "missing script");
        }
        finally { PrefabUtility.UnloadPrefabContents(loaded); }
    }

    static void Finish(int expected)
    {
        for (int step = 0; step < 50 && !index.IsCurrent; ++step) index.Tick(0);
        Check(index.IsCurrent && index.AllPrefabs.Count == expected, "publish");
        Check(index.FolderTree["Assets"].TotalPrefabCount == expected, "tree count");
        Check(index.FolderTree["Assets"].SubFolders.Single().Prefabs.All(index.AllPrefabs.Contains), "shared items");
    }

    static void AssertConsumerViews()
    {
        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var refs = new AssetReferencesModule(index);
        var type = refs.GetType();
        type.GetField("selectedAssetType", Flags).SetValue(refs, AssetReferenceType.Prefab);
        type.GetField("assetSearchQuery", Flags).SetValue(refs, "Moved");
        refs.OnPrefabIndexChangedForAssetReferences();
        Check(((System.Collections.IList)type.GetField("assetSearchResults", Flags).GetValue(refs)).Count == 1, "asset search");
        var nesting = new NestingOverviewModule(index);
        type = nesting.GetType();
        type.GetMethod("BuildForwardNestingData", Flags).Invoke(nesting, null);
        type.GetMethod("BuildReverseNestingData", Flags).Invoke(nesting, null);
        var parents = (System.Collections.IDictionary)type.GetField("reverseNestingIndex", Flags).GetValue(nesting);
        Check(parents.Contains(Moved) && !parents.Contains(Child), "reverse references");
    }

    public static string Run(string step)
    {
        Check(Application.isBatchMode && Path.GetFileName(Directory.GetCurrentDirectory()) == "IndexLab" &&
            File.Exists("Temp/allow-index-fixtures") && !Application.isPlaying, "sandbox");
        switch (step)
        {
            case "setup":
                Check(!AssetDatabase.IsValidFolder(Root), "fresh fixture");
                AssetDatabase.CreateFolder("Assets", "IndexLabRegression");
                Save(Child);
                Save(Parent, true);
                Save(Other);
                break;
            case "baseline":
                index = new PrefabIndexService();
                Check(index.ChangeRoot(Root) && !index.ChangeRoot("Assets/../Packages"), "root");
                index.StartRefresh();
                Finish(3);
                Check(index.LastCollected == 3, "initial");
                Check(index.AllPrefabs.Single(p => p.Path == Parent).AssetReferences.Any(r =>
                    r.Type == AssetReferenceType.Prefab && r.AssetPath == Child), "nested reference");
                var old = index.AllPrefabs;
                var json = File.ReadAllText(index.GetIndexCachePath());
                index.StartRefresh(true);
                index.Tick(0);
                Check(index.IsScanning && !index.IsCurrent, "budget");
                index.Cancel();
                Check(!index.IsScanning && !index.IsCurrent && index.AllPrefabs == old && json == File.ReadAllText(index.GetIndexCachePath()), "cancel");
                index.StartRefresh();
                Finish(3);
                Check(index.LastCollected == 0, "reuse");
                var cachedPath = index.GetIndexCachePath();
                Check(index.ChangeRoot("Assets") && !index.IsIndexBuilt && index.GetIndexCachePath() != cachedPath, "switch root");
                Check(index.ChangeRoot(Root) && index.IsIndexBuilt && !index.IsCurrent, "reload unverified");
                index.StartRefresh();
                Finish(3);
                Check(index.LastCollected == 0, "cache reuse");
                break;
            case "edit":
                var obj = PrefabUtility.LoadPrefabContents(Other);
                try
                {
                    new GameObject("Extra").transform.SetParent(obj.transform);
                    PrefabUtility.SaveAsPrefabAsset(obj, Other, out var ok);
                    Check(ok, "save edited");
                }
                finally { PrefabUtility.UnloadPrefabContents(obj); }
                obj = PrefabUtility.LoadPrefabContents(Other);
                try { Check(obj.transform.childCount == 1 && GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(obj) == 0, "verify edit"); }
                finally { PrefabUtility.UnloadPrefabContents(obj); }
                break;
            case "edited":
                Check(!index.IsCurrent, "edit invalidated");
                Finish(3);
                Check(index.LastCollected == 1, "only changed item");
                break;
            case "move":
                Check(string.IsNullOrEmpty(AssetDatabase.MoveAsset(Child, Moved)), "move");
                break;
            case "moved":
                Check(!index.IsCurrent, "move invalidated");
                Finish(3);
                Check(index.AllPrefabs.All(p => p.Path != Child) &&
                    index.AllPrefabs.Single(p => p.Path == Parent).AssetReferences.Any(r => r.AssetPath == Moved), "move parent");
                Check(index.LastCollected == 2, "child and parent only");
                AssertConsumerViews();
                break;
            case "remove":
                Check(AssetDatabase.DeleteAsset(Other), "delete");
                break;
            case "removed":
                Check(!index.IsCurrent, "delete invalidated");
                Finish(2);
                Check(index.LastCollected == 0 && index.AllPrefabs.All(p => p.Path != Other), "delete result");
                break;
            case "add":
                Save(Other);
                break;
            case "added":
                Check(!index.IsCurrent, "add invalidated");
                Finish(3);
                Check(index.LastCollected == 1, "add only");
                break;
            case "interrupted":
                var stable = index.AllPrefabs;
                index.StartRefresh(true);
                index.Tick(0);
                Check(index.IsScanning, "started full refresh");
                Check(AssetDatabase.DeleteAsset(Other), "remove mid-scan");
                Check(!index.IsScanning && !index.IsCurrent && index.AllPrefabs == stable, "old snapshot retained");
                break;
            case "locked":
                var cacheFile = index.GetIndexCachePath();
                var before = File.ReadAllText(cacheFile);
                var published = index.AllPrefabs;
                var version = index.PrefabIndexVersion;
                using (File.Open(cacheFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    index.StartRefresh(true);
                    for (int i = 0; i < 10 && index.IsScanning; i++) index.Tick();
                    Check(!index.IsScanning && !index.IsCurrent && index.AllPrefabs == published &&
                        version == index.PrefabIndexVersion && index.Message.Contains("刷新失败"), "failed atomic write");
                }
                Check(before == File.ReadAllText(cacheFile), "prior cache");
                index.StartRefresh(true);
                Finish(3);
                Check(index.LastCollected == 3, "retry full scan");
                break;
            case "cache":
                var path = index.GetIndexCachePath();
                var saved = File.ReadAllText(path);
                index.Dispose();
                using (var reader = new PrefabIndexService())
                {
                    try
                    {
                        File.WriteAllText(path, saved.Replace("/IndexLab\"", "/OtherLab\""));
                        Check(!reader.LoadIndexCache() && !reader.IsIndexBuilt, "foreign project");
                        File.WriteAllText(path, saved.Replace("\"Version\":" + PrefabIndexService.Schema, "\"Version\":0"));
                        Check(!reader.LoadIndexCache(), "old schema");
                        File.WriteAllText(path, "{");
                        Check(!reader.LoadIndexCache() && File.Exists(path), "corrupt");
                    }
                    finally { File.WriteAllText(path, saved); }
                    Check(reader.LoadIndexCache() && reader.AllPrefabs.Count == 3, "restore");
                }
                break;
            default: throw new ArgumentException(step);
        }
        return "PASS " + step + " " + index?.Message;
    }
}
#endif
