#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UIProbe;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using View = UIProbe.PrefabTrail.View;

// Same disposable IndexLab project and opt-in marker as IndexLabChecks. Run using upipe eval-file.
// Invoke Run("setup"), then Run("inspect"), Run("stage"), Run("move"), Run("moved"), Run("remove"), Run("removed").
// Wait at least 450 ms after moving or deleting an asset for the import debounce.
public static class RelationLabChecks
{
    const string Root = "Assets/RelationViews";
    const string First = Root + "/Leaf.prefab";
    const string Second = Root + "/Twin/Leaf.prefab";
    const string Parent = Root + "/Parent.prefab";
    const string Grand = Root + "/Grand.prefab";
    const string Image = Root + "/Icon.asset";
    const string Renamed = Root + "/Renamed.prefab";
    static PrefabIndexService index;
    static PrefabTrail trail;

    static void Assert(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label + " / " + index?.Status + " / " + index?.Message);
    }

    static void Save(string path, params string[] children)
    {
        var go = new GameObject(Path.GetFileNameWithoutExtension(path));
        try
        {
            foreach (var child in children)
                PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(child), go.transform);
            if (path == Parent)
            {
                var image = new GameObject("Picture", typeof(RectTransform), typeof(RawImage));
                image.transform.SetParent(go.transform, false);
                image.GetComponent<RawImage>().texture = AssetDatabase.LoadAssetAtPath<Texture2D>(Image);
            }
            PrefabUtility.SaveAsPrefabAsset(go, path, out var saved);
            Assert(saved, "save " + path);
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
        var prefab = PrefabUtility.LoadPrefabContents(path);
        try
        {
            Assert(prefab.transform.childCount == children.Length + (path == Parent ? 1 : 0), "roundtrip");
            foreach (var t in prefab.GetComponentsInChildren<Transform>(true))
                Assert(GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) == 0, "missing script");
        }
        finally { PrefabUtility.UnloadPrefabContents(prefab); }
    }

    static void Finish()
    {
        for (int n=0; n<60 && !index.IsCurrent; ++n) index.Tick(0);
        Assert(index.IsCurrent, "publish");
        trail.Sync();
    }

    static void Inspect()
    {
        Assert(index.Find(Grand).DirectChildren.Single().AssetPath == Parent, "direct nesting only");
        Assert(trail.Open(Parent, View.Children) && trail.Rows.Count == 2, "two same-name children");
        trail.Filter("Twin/");
        Assert(trail.Rows.Single().Target == Second, "search by path");
        Assert(trail.Open(Second, View.Owners) && trail.Rows.Single().Target == Parent, "no grandparent / same-name matches");
        trail.Back();
        Assert(trail.Current.Filter == "Twin/" && trail.Rows.Single().Target == Second, "restore filter");
        trail.ChangeView(View.Resources);
        Assert(trail.Rows.Single().Target == Image, "outbound texture");
        Assert(trail.Open(Image, View.Owners) && trail.Rows.Any(r => r.Owner == Parent), "inbound texture");
        trail.Back();
        trail.ChangeView(View.Duplicates);
        Assert(trail.CheckNames(new DuplicateDetectionSettings()) == null && trail.Rows.Count == 2, "duplicate check");
        var prefab = PrefabUtility.LoadPrefabContents(Parent);
        try
        {
            var nodes = trail.Rows.Select(r => PrefabNodeLocator.Resolve(prefab.transform, r.Reference.NodePath, r.Reference.NodeIndices)).ToArray();
            Assert(nodes[0] == prefab.transform.GetChild(0) && nodes[1] == prefab.transform.GetChild(1), "sibling disambiguation");
            Assert(!PrefabNodeLocator.Resolve(prefab.transform, "Parent/Old", new[]{0}), "stale name");
            Assert(!PrefabNodeLocator.Resolve(prefab.transform, "Parent/Leaf", new[]{99}), "stale index");
            Assert(PrefabNodeLocator.Resolve(prefab.transform, "Parent", new int[0]) == prefab.transform, "root");
        }
        finally { PrefabUtility.UnloadPrefabContents(prefab); }
        var custom = new DuplicateDetectionSettings { EnablePrefixFilter = true, RequiredPrefixes = new System.Collections.Generic.List<string>{"Only_"} };
        Assert(trail.CheckNames(custom) == null && trail.Rows.Count == 0, "configured name rule");
        Assert(trail.Open(First, View.Owners) && trail.Rows.Single().Owner == Parent, "selection");
    }

    public static string Run(string step)
    {
        Assert(Application.isBatchMode && Path.GetFileName(Directory.GetCurrentDirectory()) == "IndexLab" &&
            File.Exists("Temp/allow-index-fixtures") && !Application.isPlaying, "sandbox");
        switch (step)
        {
            case "setup":
                Assert(!AssetDatabase.IsValidFolder(Root), "fresh root");
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(Root));
                AssetDatabase.CreateFolder(Root, "Twin");
                AssetDatabase.CreateAsset(new Texture2D(4,4), Image);
                Save(First);
                Save(Second);
                Save(Parent, First, Second);
                Save(Grand, Parent);
                break;
            case "inspect":
                index?.Dispose();
                index = new PrefabIndexService();
                Assert(index.ChangeRoot(Root), "scope");
                trail = new PrefabTrail(index);
                index.StartRefresh();
                Finish();
                Inspect();
                break;
            case "stage":
                Assert(UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage() == null, "empty lab stage");
                Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(Image);
                Assert(PrefabNodeLocator.SelectionPath() == Image, "asset selection");
                var stage = UnityEditor.SceneManagement.PrefabStageUtility.OpenPrefab(Parent);
                Assert(stage != null && !stage.scene.isDirty, "open parent");
                var refs = index.Find(Parent).DirectChildren.OrderBy(r => r.NodeIndices[0]).ToArray();
                for (int n = 0; n < 2; n++)
                {
                    PrefabNodeLocator.Select(null, index, Parent, refs[n]);
                    Assert(Selection.activeGameObject == stage.prefabContentsRoot.transform.GetChild(n).gameObject,
                        "stage sibling " + n);
                    Assert(PrefabNodeLocator.SelectionPath() == Parent, "stage selection");
                }
                Assert(!stage.scene.isDirty, "unchanged stage");
                UnityEditor.SceneManagement.StageUtility.GoToMainStage();
                break;
            case "move":
                Assert(string.IsNullOrEmpty(AssetDatabase.MoveAsset(First, Renamed)), "rename");
                Assert(!index.IsCurrent && !trail.Open(Parent, View.Resources), "pending guard");
                break;
            case "moved":
                Finish();
                Assert(trail.Path == Renamed && trail.Rows.Single().Owner == Parent, "GUID after rename");
                trail.Clear();
                Assert(trail.Open(Grand, View.Children), "grandparent");
                break;
            case "remove":
                Assert(AssetDatabase.DeleteAsset(Grand), "remove");
                break;
            case "removed":
                Finish();
                Assert(trail.Item == null && trail.Rows.Count == 0 && trail.Notice != null, "no dangling selection");
                Assert(trail.Open(Parent, View.Children), "return");
                Assert(index.ChangeRoot(Root + "/Twin"), "switch scope");
                trail.Sync();
                Assert(trail.Current == null, "clear history");
                index.Dispose();
                break;
            default: throw new ArgumentException(step);
        }
        return "PASS " + step;
    }
}
#endif
