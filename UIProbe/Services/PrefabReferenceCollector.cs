#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace UIProbe
{
    internal static class PrefabReferenceCollector
    {
        internal static void Collect(PrefabIndexItem item)
        {
            // 加载预制体
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(item.Path);
            if (prefab == null) throw new InvalidDataException("无法加载预制体 " + item.Path);

            item.AssetReferences.Clear();

            // 收集各类资源引用
            CollectImageReferences(item, prefab);
            CollectPrefabReferences(item, prefab);
            CollectMaterialReferences(item, prefab); // 启用材质球引用收集
            // 可选：CollectFontReferences(item, prefab);
        }

        /// <summary>
        /// 收集预制体中的图片引用
        /// </summary>
        private static void CollectImageReferences(PrefabIndexItem item, GameObject prefab)
        {
            // 扫描所有 Image 组件
            var images = prefab.GetComponentsInChildren<UnityEngine.UI.Image>(true);
            foreach (var image in images)
            {
                if (image.sprite != null)
                {
                    string spritePath = AssetDatabase.GetAssetPath(image.sprite);
                    if (!string.IsNullOrEmpty(spritePath))
                    {
                        string nodePath = GetNodePath(prefab.transform, image.transform);
                        // 使用 Sprite 的实际名称，而不是文件名
                        // 这样可以搜索图集中的 sprite
                        string spriteName = image.sprite.name;
                        string fileName = Path.GetFileName(spritePath);

                        item.AssetReferences.Add(new AssetReference
                        {
                            AssetPath = spritePath,
                            NodePath = nodePath,
                            NodeIndices = PrefabNodeLocator.Indices(prefab.transform, image.transform),
                            Type = AssetReferenceType.Image,
                            AssetName = spriteName, // 改为sprite名称，而不是文件名
                            ExtraInfo = spriteName != fileName ? $"Image ({fileName})" : "Image"
                        });
                    }
                }
            }

            // 扫描所有 RawImage 组件
            var rawImages = prefab.GetComponentsInChildren<UnityEngine.UI.RawImage>(true);
            foreach (var rawImage in rawImages)
            {
                if (rawImage.texture != null)
                {
                    string texturePath = AssetDatabase.GetAssetPath(rawImage.texture);
                    if (!string.IsNullOrEmpty(texturePath))
                    {
                        string nodePath = GetNodePath(prefab.transform, rawImage.transform);
                        item.AssetReferences.Add(new AssetReference
                        {
                            AssetPath = texturePath,
                            NodePath = nodePath,
                            NodeIndices = PrefabNodeLocator.Indices(prefab.transform, rawImage.transform),
                            Type = AssetReferenceType.RawImage,
                            AssetName = Path.GetFileName(texturePath),
                            ExtraInfo = "RawImage"
                        });
                    }
                }
            }
        }

        /// <summary>
        /// 收集预制体中嵌套的预制体引用
        /// </summary>
        private static void CollectPrefabReferences(PrefabIndexItem item, GameObject prefab)
        {
            // 遍历所有 Transform，找到嵌套的预制体实例
            Transform[] allTransforms = prefab.GetComponentsInChildren<Transform>(true);

            HashSet<GameObject> processedPrefabs = new HashSet<GameObject>();

            foreach (Transform t in allTransforms)
            {
                // 跳过根节点
                if (t == prefab.transform) continue;

                // 检查是否是预制体实例根节点
                GameObject prefabRoot = PrefabUtility.GetNearestPrefabInstanceRoot(t.gameObject);

                // 如果这个节点是预制体根，且未处理过
                if (prefabRoot != null && prefabRoot == t.gameObject && !processedPrefabs.Contains(prefabRoot))
                {
                    processedPrefabs.Add(prefabRoot);

                    // 获取预制体源资源
                    GameObject prefabSource = PrefabUtility.GetCorrespondingObjectFromSource(prefabRoot);
                    if (prefabSource != null)
                    {
                        string prefabPath = AssetDatabase.GetAssetPath(prefabSource);
                        if (!string.IsNullOrEmpty(prefabPath))
                        {
                            string nodePath = GetNodePath(prefab.transform, t);
                            string prefabGuid = AssetDatabase.AssetPathToGUID(prefabPath);

                            item.AssetReferences.Add(new AssetReference
                            {
                                AssetPath = prefabPath,
                                NodePath = nodePath,
                                NodeIndices = PrefabNodeLocator.Indices(prefab.transform, t),
                                Indirect = HasNestedParent(prefab.transform, t),
                                Type = AssetReferenceType.Prefab,
                                AssetName = Path.GetFileName(prefabPath),
                                ExtraInfo = prefabSource.name
                            });
                        }
                    }
                }
            }
        }

        private static bool HasNestedParent(Transform root, Transform node)
        {
            for (var p = node.parent; p != null && p != root; p = p.parent)
                if (PrefabUtility.IsAnyPrefabInstanceRoot(p.gameObject)) return true;
            return false;
        }

        /// <summary>
        /// 收集预制体中材质球的纹理引用
        /// </summary>
        private static void CollectMaterialReferences(PrefabIndexItem item, GameObject prefab)
        {
            // 扫描所有 Renderer 组件（包括 MeshRenderer, SpriteRenderer, UI 组件等）
            var renderers = prefab.GetComponentsInChildren<Renderer>(true);

            foreach (var renderer in renderers)
            {
                if (renderer.sharedMaterials == null) continue;

                HashSet<Material> processedMaterialsOnRenderer = new HashSet<Material>();

                foreach (var mat in renderer.sharedMaterials)
                {
                    if (mat == null || processedMaterialsOnRenderer.Contains(mat)) continue;
                    processedMaterialsOnRenderer.Add(mat);

                    // 获取材质路径
                    string materialPath = AssetDatabase.GetAssetPath(mat);
                    if (string.IsNullOrEmpty(materialPath)) continue;

                    string nodePath = GetNodePath(prefab.transform, renderer.transform);

                    // 遍历材质的所有纹理属性
                    var shader = mat.shader;
                    if (shader != null)
                    {
                        int propertyCount = ShaderUtil.GetPropertyCount(shader);
                        for (int i = 0; i < propertyCount; i++)
                        {
                            if (ShaderUtil.GetPropertyType(shader, i) == ShaderUtil.ShaderPropertyType.TexEnv)
                            {
                                string propertyName = ShaderUtil.GetPropertyName(shader, i);
                                Texture texture = mat.GetTexture(propertyName);

                                if (texture != null)
                                {
                                    string texturePath = AssetDatabase.GetAssetPath(texture);
                                    if (!string.IsNullOrEmpty(texturePath))
                                    {
                                        // 添加纹理引用
                                        item.AssetReferences.Add(new AssetReference
                                        {
                                            AssetPath = texturePath,
                                            NodePath = nodePath,
                                            NodeIndices = PrefabNodeLocator.Indices(prefab.transform, renderer.transform),
                                            Type = AssetReferenceType.Material,
                                            AssetName = texture.name, // 纹理名称
                                            ExtraInfo = $"Material: {mat.name} ({propertyName})"
                                        });
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 获取节点的层级路径
        /// </summary>
        private static string GetNodePath(Transform root, Transform target)
        {
            if (target == root) return root.name;

            List<string> path = new List<string>();
            Transform current = target;

            while (current != null)
            {
                path.Insert(0, current.name);
                if (current == root)
                    break;

                current = current.parent;
            }

            return string.Join("/", path);
        }
    }
}
#endif
