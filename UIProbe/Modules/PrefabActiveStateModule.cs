#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace UIProbe
{
    /// <summary>
    /// 记录并恢复 Prefab 节点的 activeSelf。恢复时仅处理稳定标识仍能匹配的节点，
    /// 新增节点和所有非 activeSelf 数据均保持不变。
    /// </summary>
    internal sealed class PrefabActiveStateModule : UIProbeModuleBase
    {
        [Serializable]
        private sealed class PrefabActiveStateSnapshot
        {
            public int version = 1;
            public string prefabGuid;
            public string prefabPath;
            public string prefabName;
            public string recordedAt;
            public List<NodeActiveState> nodes = new List<NodeActiveState>();
        }

        [Serializable]
        private sealed class NodeActiveState
        {
            public string globalObjectId;
            public string hierarchyPath;
            public bool activeSelf;
        }

        private const string LastPrefabGuidEditorPrefsKey = "UIProbe.PrefabActiveState.LastPrefabGuid";
        private const string SnapshotFolderName = "PrefabActiveState";

        private GameObject targetPrefab;
        private string targetPrefabPath = string.Empty;
        private string targetPrefabGuid = string.Empty;
        private PrefabActiveStateSnapshot snapshot;
        private bool initialized;
        private string statusMessage = string.Empty;
        private MessageType statusType = MessageType.None;

        public override string Id => "prefabActiveState";
        public override string DisplayName => "Prefab显隐恢复";
        public override Tab Tab => Tab.PrefabActiveState;
        public override bool IsVisible(UIProbeConfig config)
            => config == null || config.modulesVisibility.showPrefabActiveState;

        public override void Draw()
        {
            EnsureInitialized();

            GUILayout.Space(8);
            EditorGUILayout.LabelField("Prefab 节点显隐状态记录与恢复", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "先记录 Prefab 内所有节点的显示/隐藏（activeSelf）状态。修改并保存 Prefab 后再恢复。" +
                "恢复只改已记录且仍能稳定匹配的节点；新增节点、组件、层级、命名和其他属性都不会改变。",
                MessageType.Info);

            DrawTargetSelector();
            DrawSnapshotSummary();
            DrawActions();

            if (!string.IsNullOrEmpty(statusMessage))
            {
                EditorGUILayout.HelpBox(statusMessage, statusType);
            }
        }

        private void DrawTargetSelector()
        {
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("目标 Prefab", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            GameObject selectedPrefab = (GameObject)EditorGUILayout.ObjectField(
                "Prefab 资源",
                targetPrefab,
                typeof(GameObject),
                false);
            if (EditorGUI.EndChangeCheck())
            {
                SetTargetPrefab(selectedPrefab);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("使用当前选择", GUILayout.Height(24)))
            {
                SetTargetFromSelection();
            }

            EditorGUI.BeginDisabledGroup(targetPrefab == null);
            if (GUILayout.Button("在 Project 中定位", GUILayout.Height(24)))
            {
                Selection.activeObject = targetPrefab;
                EditorGUIUtility.PingObject(targetPrefab);
            }
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            if (!string.IsNullOrEmpty(targetPrefabPath))
            {
                EditorGUILayout.LabelField(targetPrefabPath, EditorStyles.miniLabel);
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawSnapshotSummary()
        {
            if (targetPrefab == null)
            {
                EditorGUILayout.HelpBox("请从 Project 窗口拖入 Prefab，或先选中 Prefab 后点击“使用当前选择”。", MessageType.None);
                return;
            }

            if (snapshot == null)
            {
                EditorGUILayout.HelpBox("当前 Prefab 尚无显隐状态记录。", MessageType.None);
                return;
            }

            int activeCount = 0;
            for (int i = 0; i < snapshot.nodes.Count; i++)
            {
                if (snapshot.nodes[i].activeSelf) activeCount++;
            }

            int hiddenCount = snapshot.nodes.Count - activeCount;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("已有记录", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"记录时间：{snapshot.recordedAt}");
            EditorGUILayout.LabelField($"节点：{snapshot.nodes.Count}（显示 {activeCount} / 隐藏 {hiddenCount}）");
            EditorGUILayout.EndVertical();
        }

        private void DrawActions()
        {
            bool canUseTarget = targetPrefab != null && !EditorApplication.isPlayingOrWillChangePlaymode;

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginDisabledGroup(!canUseTarget);
            GUI.backgroundColor = new Color(0.45f, 0.75f, 1f);
            if (GUILayout.Button(snapshot == null ? "记录当前显隐状态" : "覆盖显隐状态记录", GUILayout.Height(34)))
            {
                RecordCurrentState();
            }
            GUI.backgroundColor = Color.white;

            EditorGUI.BeginDisabledGroup(snapshot == null);
            GUI.backgroundColor = new Color(0.45f, 0.85f, 0.55f);
            if (GUILayout.Button("恢复已记录状态", GUILayout.Height(34)))
            {
                RestoreRecordedState();
            }
            GUI.backgroundColor = Color.white;
            EditorGUI.EndDisabledGroup();
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("打开记录目录", EditorStyles.miniButton, GUILayout.Width(100)))
            {
                string folder = GetSnapshotFolderPath();
                Directory.CreateDirectory(folder);
                EditorUtility.RevealInFinder(folder);
            }
            EditorGUILayout.EndHorizontal();

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("Play Mode 中不可记录或恢复 Prefab。", MessageType.Warning);
            }
        }

        private void EnsureInitialized()
        {
            if (initialized) return;
            initialized = true;

            string guid = EditorPrefs.GetString(LastPrefabGuidEditorPrefsKey, string.Empty);
            if (string.IsNullOrEmpty(guid)) return;

            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (IsPrefabPath(path))
            {
                SetTargetFromPath(path);
            }
        }

        private void SetTargetFromSelection()
        {
            UnityEngine.Object selected = Selection.activeObject;
            string path = AssetDatabase.GetAssetPath(selected);

            if (!IsPrefabPath(path) && Selection.activeGameObject != null)
            {
                path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(Selection.activeGameObject);
            }

            if (!IsPrefabPath(path))
            {
                SetStatus("当前选择不是 Prefab 资源或 Prefab 实例。", MessageType.Warning);
                return;
            }

            SetTargetFromPath(path);
        }

        private void SetTargetPrefab(GameObject prefab)
        {
            if (prefab == null)
            {
                targetPrefab = null;
                targetPrefabPath = string.Empty;
                targetPrefabGuid = string.Empty;
                snapshot = null;
                EditorPrefs.DeleteKey(LastPrefabGuidEditorPrefsKey);
                return;
            }

            string path = AssetDatabase.GetAssetPath(prefab);
            if (!IsPrefabPath(path))
            {
                SetStatus("只能选择 Project 中的 Prefab 资源。", MessageType.Warning);
                return;
            }

            SetTargetFromPath(path);
        }

        private void SetTargetFromPath(string path)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null)
            {
                SetStatus($"无法加载 Prefab：{path}", MessageType.Error);
                return;
            }

            targetPrefab = prefab;
            targetPrefabPath = path.Replace('\\', '/');
            targetPrefabGuid = AssetDatabase.AssetPathToGUID(targetPrefabPath);
            EditorPrefs.SetString(LastPrefabGuidEditorPrefsKey, targetPrefabGuid);
            statusMessage = string.Empty;
            LoadSnapshot();
        }

        private void LoadSnapshot()
        {
            snapshot = null;
            if (string.IsNullOrEmpty(targetPrefabGuid)) return;

            string path = GetSnapshotFilePath(targetPrefabGuid);
            if (!File.Exists(path)) return;

            try
            {
                PrefabActiveStateSnapshot loaded = JsonUtility.FromJson<PrefabActiveStateSnapshot>(File.ReadAllText(path));
                if (loaded == null || loaded.nodes == null || loaded.prefabGuid != targetPrefabGuid)
                {
                    SetStatus("显隐状态记录无效或与当前 Prefab 不匹配。", MessageType.Warning);
                    return;
                }

                snapshot = loaded;
            }
            catch (Exception exception)
            {
                SetStatus($"读取显隐状态记录失败：{exception.Message}", MessageType.Error);
            }
        }

        private void RecordCurrentState()
        {
            if (!ValidateTarget()) return;

            if (snapshot != null && !EditorUtility.DisplayDialog(
                    "覆盖显隐状态记录",
                    $"{targetPrefab.name} 已有一份记录。是否用当前 Prefab 的显隐状态覆盖？",
                    "覆盖记录",
                    "取消"))
            {
                return;
            }

            GameObject prefabContents = null;
            try
            {
                prefabContents = PrefabUtility.LoadPrefabContents(targetPrefabPath);
                Transform[] transforms = prefabContents.GetComponentsInChildren<Transform>(true);
                var newSnapshot = new PrefabActiveStateSnapshot
                {
                    prefabGuid = targetPrefabGuid,
                    prefabPath = targetPrefabPath,
                    prefabName = targetPrefab.name,
                    recordedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };

                int skippedCount = 0;
                foreach (Transform transform in transforms)
                {
                    string stableId;
                    if (!TryGetStableId(transform.gameObject, out stableId))
                    {
                        skippedCount++;
                        continue;
                    }

                    newSnapshot.nodes.Add(new NodeActiveState
                    {
                        globalObjectId = stableId,
                        hierarchyPath = GetHierarchyPath(transform, prefabContents.transform),
                        activeSelf = transform.gameObject.activeSelf
                    });
                }

                if (newSnapshot.nodes.Count == 0)
                {
                    SetStatus("没有取得可稳定识别的 Prefab 节点，未生成记录。", MessageType.Error);
                    return;
                }

                string snapshotPath = GetSnapshotFilePath(targetPrefabGuid);
                Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath));
                File.WriteAllText(snapshotPath, JsonUtility.ToJson(newSnapshot, true), new UTF8Encoding(false));
                snapshot = newSnapshot;

                string skippedText = skippedCount > 0 ? $"；跳过无法稳定识别的节点 {skippedCount} 个" : string.Empty;
                SetStatus($"已记录 {newSnapshot.nodes.Count} 个节点的显隐状态{skippedText}。", MessageType.Info);
            }
            catch (Exception exception)
            {
                SetStatus($"记录显隐状态失败：{exception.Message}", MessageType.Error);
                Debug.LogException(exception);
            }
            finally
            {
                if (prefabContents != null)
                {
                    PrefabUtility.UnloadPrefabContents(prefabContents);
                }
            }
        }

        private void RestoreRecordedState()
        {
            if (!ValidateTarget() || snapshot == null) return;

            if (!EditorUtility.DisplayDialog(
                    "恢复 Prefab 显隐状态",
                    $"将恢复 {targetPrefab.name} 中已记录且仍能匹配节点的 activeSelf。\n\n" +
                    "新增节点及所有其他修改保持不变。请确认已先保存当前 Prefab 修改。",
                    "恢复",
                    "取消"))
            {
                return;
            }

            GameObject prefabContents = null;
            try
            {
                prefabContents = PrefabUtility.LoadPrefabContents(targetPrefabPath);
                var recordedStates = new Dictionary<string, NodeActiveState>(StringComparer.Ordinal);
                foreach (NodeActiveState node in snapshot.nodes)
                {
                    if (!string.IsNullOrEmpty(node.globalObjectId) && !recordedStates.ContainsKey(node.globalObjectId))
                    {
                        recordedStates.Add(node.globalObjectId, node);
                    }
                }

                var matchedRecordedIds = new HashSet<string>(StringComparer.Ordinal);
                int changedCount = 0;
                int unchangedCount = 0;
                int incrementalNodeCount = 0;
                int unidentifiedNodeCount = 0;

                Transform[] transforms = prefabContents.GetComponentsInChildren<Transform>(true);
                foreach (Transform transform in transforms)
                {
                    string stableId;
                    if (!TryGetStableId(transform.gameObject, out stableId))
                    {
                        unidentifiedNodeCount++;
                        continue;
                    }

                    NodeActiveState recorded;
                    if (!recordedStates.TryGetValue(stableId, out recorded))
                    {
                        incrementalNodeCount++;
                        continue;
                    }

                    matchedRecordedIds.Add(stableId);
                    if (transform.gameObject.activeSelf == recorded.activeSelf)
                    {
                        unchangedCount++;
                        continue;
                    }

                    transform.gameObject.SetActive(recorded.activeSelf);
                    changedCount++;
                }

                int missingRecordedNodeCount = recordedStates.Count - matchedRecordedIds.Count;

                if (changedCount > 0)
                {
                    if (!AssetDatabase.MakeEditable(new[] { targetPrefabPath }))
                    {
                        SetStatus("Prefab 不可编辑或签出失败，未保存任何显隐状态修改。", MessageType.Error);
                        return;
                    }

                    bool saveSucceeded;
                    PrefabUtility.SaveAsPrefabAsset(prefabContents, targetPrefabPath, out saveSucceeded);
                    if (!saveSucceeded)
                    {
                        SetStatus("Unity 保存 Prefab 失败，显隐状态未写入资源。", MessageType.Error);
                        return;
                    }

                    AssetDatabase.ImportAsset(targetPrefabPath, ImportAssetOptions.ForceUpdate);
                }

                string unidentifiedText = unidentifiedNodeCount > 0
                    ? $"；无法稳定识别并保持不变 {unidentifiedNodeCount} 个"
                    : string.Empty;
                SetStatus(
                    $"恢复完成：修改 {changedCount} 个，原本一致 {unchangedCount} 个；" +
                    $"增量节点保持不变 {incrementalNodeCount} 个；记录中已不存在 {missingRecordedNodeCount} 个{unidentifiedText}。",
                    MessageType.Info);
            }
            catch (Exception exception)
            {
                SetStatus($"恢复显隐状态失败：{exception.Message}", MessageType.Error);
                Debug.LogException(exception);
            }
            finally
            {
                if (prefabContents != null)
                {
                    PrefabUtility.UnloadPrefabContents(prefabContents);
                }
            }
        }

        private bool ValidateTarget()
        {
            if (targetPrefab == null || !IsPrefabPath(targetPrefabPath))
            {
                SetStatus("请先选择有效的 Prefab 资源。", MessageType.Warning);
                return false;
            }

            string currentGuid = AssetDatabase.AssetPathToGUID(targetPrefabPath);
            if (string.IsNullOrEmpty(currentGuid) || currentGuid != targetPrefabGuid)
            {
                SetStatus("目标 Prefab 已移动、删除或发生变化，请重新选择。", MessageType.Warning);
                return false;
            }

            if (snapshot != null && snapshot.prefabGuid != targetPrefabGuid)
            {
                SetStatus("显隐状态记录与当前 Prefab 不匹配。", MessageType.Error);
                return false;
            }

            return true;
        }

        private static bool TryGetStableId(GameObject gameObject, out string stableId)
        {
            GlobalObjectId globalObjectId = GlobalObjectId.GetGlobalObjectIdSlow(gameObject);
            if (globalObjectId.identifierType == 0)
            {
                stableId = string.Empty;
                return false;
            }

            stableId = globalObjectId.ToString();
            return !string.IsNullOrEmpty(stableId);
        }

        private static string GetHierarchyPath(Transform transform, Transform root)
        {
            var segments = new Stack<string>();
            Transform current = transform;
            while (current != null)
            {
                segments.Push(current.name);
                if (current == root) break;
                current = current.parent;
            }

            return string.Join("/", segments.ToArray());
        }

        private static bool IsPrefabPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetSnapshotFolderPath()
        {
            return Path.Combine(UIProbeStorage.GetMainFolderPath(), SnapshotFolderName);
        }

        private static string GetSnapshotFilePath(string prefabGuid)
        {
            return Path.Combine(GetSnapshotFolderPath(), prefabGuid + ".json");
        }

        private void SetStatus(string message, MessageType type)
        {
            statusMessage = message;
            statusType = type;
            Window?.Repaint();
        }
    }
}
#endif
