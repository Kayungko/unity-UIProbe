#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace UIProbe
{
    // Name-only paths cannot identify siblings with the same name. Check both order and names.
    internal static class PrefabNodeLocator
    {
        internal static string SelectionPath()
        {
            var selected = Selection.activeObject;
            if (!selected) return null;
            var go = Selection.activeGameObject;
            if (go && !EditorUtility.IsPersistent(go))
            {
                var stage = PrefabStageUtility.GetPrefabStage(go);
                return stage != null ? stage.assetPath : PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(go);
            }
            var path = AssetDatabase.GetAssetPath(selected);
            return AssetDatabase.IsValidFolder(path) ? null : path;
        }

        internal static int[] Indices(Transform root, Transform target)
        {
            var result = new Stack<int>();
            for (var node = target; node != root; node = node.parent)
            {
                if (node == null) throw new System.ArgumentException("节点不属于当前预制体");
                result.Push(node.GetSiblingIndex());
            }
            return result.ToArray();
        }

        internal static Transform Resolve(Transform root, string path, int[] indices)
        {
            if (!root || indices == null) return null;
            var node = root;
            var actual = node.name;
            foreach (var i in indices)
            {
                if (i < 0 || i >= node.childCount) return null;
                node = node.GetChild(i);
                actual += "/" + node.name;
            }
            return actual == path ? node : null;
        }

        internal static string Validate(PrefabIndexService index, string path)
        {
            if (!index.IsCurrent) return "请先完成索引刷新。";
            var item = index.Find(path);
            if (item == null || AssetDatabase.GUIDToAssetPath(item.Guid) != path ||
                AssetDatabase.GetAssetDependencyHash(path).ToString() != item.DependencyHash)
                return "预制体已变化，请刷新索引后重试。";
            if (EditorApplication.isPlayingOrWillChangePlaymode) return "请退出运行模式后再定位节点。";
            var current = PrefabStageUtility.GetCurrentPrefabStage();
            if (current != null && current.scene.isDirty)
                return "当前预制体有未保存的修改，请先处理后再定位。";
            return null;
        }

        internal static void Select(UIProbeWindow window, PrefabIndexService index, string path, AssetReference reference)
        {
            var message = Validate(index, path);
            if (message != null) { window.ShowNotification(new GUIContent(message)); return; }
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage == null || stage.assetPath != path) stage = PrefabStageUtility.OpenPrefab(path);
            if (stage == null || stage.assetPath != path || !stage.prefabContentsRoot) return;
            var root = stage.prefabContentsRoot.transform;
            var target = reference == null ? root : Resolve(root, reference.NodePath, reference.NodeIndices);
            if (!target)
            {
                window.ShowNotification(new GUIContent("找不到原节点，请刷新索引后再试。"));
                return;
            }
            Selection.activeGameObject = target.gameObject;
            EditorGUIUtility.PingObject(target.gameObject);
            SceneView.lastActiveSceneView?.FrameSelected();
        }
    }
}
#endif
