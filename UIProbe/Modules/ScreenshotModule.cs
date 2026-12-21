#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEditor.ShortcutManagement;
using Object = UnityEngine.Object;

namespace UIProbe
{
    public partial class UIProbeWindow
    {
        [Shortcut("UI Probe/按当前模式截图", KeyCode.F12)]
        static void CaptureShortcut()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<UIProbeWindow>())
            {
                if (window.currentTab != Tab.Screenshot || window.modules == null) continue;
                foreach (var entry in window.modules)
                    if (entry is ScreenshotModule module && module.IsVisible(window.config))
                    {
                        module.Take();
                        return;
                    }
            }
        }
    }

    internal sealed class ScreenshotModule : UIProbeModuleBase
    {
        public override string Id => "screenshot";
        public override string DisplayName => "游戏截屏";
        public override Tab Tab => Tab.Screenshot;
        public override bool IsVisible(UIProbeConfig config) => config == null || config.modulesVisibility.showScreenshot;

        static readonly string[] Modes = { "完整画面", "仅 UI", "场景 / 预制体" };
        static readonly string[] Backgrounds = { "透明", "灰底" };
        static readonly string[] Resolutions = { "跟随视图", "1920 × 1080", "2560 × 1440", "3840 × 2160", "自定义" };
        static readonly string[] Keys = { "game", "ui", "scene" };
        const string ModeKey = "UIProbe.Screenshot.Mode";
        int mode = Mathf.Clamp(SessionState.GetInt(ModeKey, 0), 0, 2);
        int resolution, width = 1920, height = 1080, scale = 1;
        double nextCheck;
        string outputInfo, checkError;
        bool uiAlpha = true, sceneAlpha, composite = true, autoFrame;
        string message;
        bool waiting, queued;
        bool Busy => queued || ProbeCapture.Busy;
        int RequestedWidth => mode == 0 || resolution == 0 ? 0 : width;
        int RequestedHeight => mode == 0 || resolution == 0 ? 0 : height;
        int RequestedScale => mode == 0 ? 1 : scale;

        public override void OnWindowUpdate()
        {
            if (Busy) return;
            if (!waiting && EditorApplication.timeSinceStartup < nextCheck) return;
            nextCheck = EditorApplication.timeSinceStartup + 0.5;
            string error = null, info = null;
            try
            {
                CheckCustomSize();
                var plan = ProbeCapture.Prepare(Keys[mode], RequestedWidth, RequestedHeight,
                    RequestedScale, ProbeCapture.GameTarget);
                info = $"{plan.width} × {plan.height}  ·  " + (plan.srgb ? "sRGB 缓冲" : "Gamma · UNorm");
            }
            catch (Exception ex) { error = ex.Message; }
            if (!waiting && checkError == error && outputInfo == info) return;
            waiting = false;
            checkError = error;
            outputInfo = info;
            Window.Repaint();
        }

        void CheckCustomSize()
        {
            // (0, 0) means follow source only in the API, never in a pair of input fields.
            if (mode != 0 && resolution == 4 && (width < 1 || height < 1))
                throw new ArgumentException("请填写大于 0 的宽度和高度。");
        }

        // Button and shortcut share this path. Snapshot the selection now and
        // revalidate outside the GUI event before reading or changing a camera.
        internal void Take()
        {
            if (Busy) return;
            message = null;
            try { CheckCustomSize(); }
            catch (ArgumentException ex) { message = ex.Message; Window.Repaint(); return; }
            string key = Keys[mode];
            int w = RequestedWidth, h = RequestedHeight, multiplier = RequestedScale;
            bool alpha = mode == 1 ? uiAlpha : sceneAlpha, pair = composite, frame = autoFrame;
            queued = true;
            EditorApplication.delayCall += () =>
            {
                queued = false;
                if (!Window) return;
                try
                {
                    ProbeCapture.Capture(key, w, h, alpha, pair, multiplier, frame);
                    waiting = ProbeCapture.Busy;
                }
                catch (Exception ex) { message = ex.Message; }
                nextCheck = 0;
                Window.Repaint();
            };
            Window.Repaint();
        }

        public override void Draw()
        {
            EditorGUILayout.LabelField("游戏截屏", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            int next = GUILayout.Toolbar(mode, Modes, GUILayout.Height(30));
            if (next != mode)
            {
                mode = next;
                SessionState.SetInt(ModeKey, mode);
            }
            EditorGUILayout.Space(8);
            bool scene = mode == 2;
            bool ready = scene || Application.isPlaying;
            float label = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 78;
            try
            {
                if (mode == 0)
                    EditorGUILayout.LabelField("输出尺寸","Game 原尺寸 · 1×");
                else
                {
                    if (scene)
                    {
                        sceneAlpha = Background(sceneAlpha);
                        autoFrame = EditorGUILayout.Toggle("自动对焦",autoFrame);
                    }
                    else
                    {
                        uiAlpha = Background(uiAlpha);
                        if (uiAlpha)
                        {
                            composite = EditorGUILayout.Popup("透明处理",composite ? 0 : 1,
                                new[] {"双背景合成","单帧透明"}) == 0;
                            EditorGUILayout.HelpBox(composite ? "黑白两帧还原透明度。运动画面可能重影。" :
                                "适合动态画面，需要着色器正确写入 Alpha。",MessageType.None);
                        }
                    }
                    resolution = EditorGUILayout.Popup("输出尺寸",resolution,Resolutions);
                    switch (resolution)
                    {
                        case 1: width=1920; height=1080; break;
                        case 2: width=2560; height=1440; break;
                        case 3: width=3840; height=2160; break;
                        case 4:
                            width=EditorGUILayout.IntField("宽度",width);
                            height=EditorGUILayout.IntField("高度",height);
                            break;
                    }
                    scale=EditorGUILayout.IntSlider("输出倍率",scale,1,4);
                }
                if (EditorGUI.EndChangeCheck())
                {
                    nextCheck = 0;
                    message = checkError = outputInfo = null;
                }
                if (ready)
                {
                    if (checkError != null) EditorGUILayout.HelpBox(checkError, MessageType.Info);
                    else EditorGUILayout.LabelField("自动输出", outputInfo ?? "正在检查…");
                    ready = outputInfo != null && checkError == null;
                }
            }
            finally { EditorGUIUtility.labelWidth=label; }
            EditorGUILayout.Space(6);
            if (!scene && !Application.isPlaying)
            {
                EditorGUILayout.HelpBox("运行后可截取 Game 或独立 UI 相机。", MessageType.Info);
                if (GUILayout.Button("进入 Play 模式",GUILayout.Height(28))) EditorApplication.isPlaying=true;
            }
            string title = scene ? "截取场景" : mode == 0 ? "保存完整画面" : uiAlpha ? "截取透明 UI" : "截取灰底 UI";
            using (new EditorGUI.DisabledScope(!ready || Busy))
                if (GUILayout.Button(Busy ? "正在截图…" : title+" PNG  ·  F12",GUILayout.Height(36))) Take();

            var result = ProbeCapture.Last;
            if (message != null) EditorGUILayout.HelpBox(message,MessageType.Error);
            else if (result?.state == "failed") EditorGUILayout.HelpBox(result.error,MessageType.Error);
            else if (result?.state == "saved")
            {
                if (!string.IsNullOrEmpty(result.warning)) EditorGUILayout.HelpBox(result.warning,MessageType.Warning);
                EditorGUILayout.LabelField($"已保存 {result.width} × {result.height}  ·  {result.format}",EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField(result.file,EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("打开图片")) Application.OpenURL(new Uri(result.file).AbsoluteUri);
                    if (GUILayout.Button("定位截图")) EditorUtility.RevealInFinder(result.file);
                }
            }
            if (GUILayout.Button("打开截图文件夹")) EditorUtility.RevealInFinder(UIProbeStorage.GetScreenshotsPath());
        }

        static bool Background(bool alpha)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel("背景");
            int index=GUILayout.Toolbar(alpha ? 0 : 1,Backgrounds,GUILayout.Height(24));
            EditorGUILayout.EndHorizontal();
            return index==0;
        }

        internal static void RenderScene(SceneView view,int width,int height,bool srgb,bool transparent,bool frame)
        {
            var go = EditorUtility.CreateGameObjectWithHideFlags("UIProbe capture", HideFlags.HideAndDontSave, typeof(Camera));
            RenderTexture rt=null;
            try
            {
                var cam = go.GetComponent<Camera>();
                cam.CopyFrom(view.camera);
                cam.enabled=false;
                cam.rect = new Rect(0, 0, 1, 1);
                cam.transform.SetPositionAndRotation(view.camera.transform.position,view.camera.transform.rotation);
                cam.aspect=(float)width/height;
                var target = frame ? GetScreenshotTarget() : null;
                if (target) AutoFrameCamera(cam,target);
                rt=ProbeCapture.Allocate(width,height,srgb);
                ProbeCapture.Describe(rt);
                cam.targetTexture=rt;
                cam.clearFlags=CameraClearFlags.SolidColor;
                cam.backgroundColor=UiOnlyCapture.FirstBackground(transparent,transparent);
                cam.Render();
                var pixels=ProbeCapture.ReadCamera(rt);
                Color32[] black=null;
                if (transparent)
                {
                    black=pixels;
                    cam.backgroundColor=Color.white;
                    cam.Render();
                    pixels=ProbeCapture.ReadCamera(rt);
                }
                UiOnlyCapture.Resolve(pixels,black,transparent,srgb);
                ProbeCapture.Save(pixels);
            }
            finally
            {
                Object.DestroyImmediate(go);
                if (rt) Object.DestroyImmediate(rt);
            }
        }

        private static GameObject GetScreenshotTarget()
        {
            // 优先使用当前 Prefab Stage
            var prefabStage = UnityEditor.SceneManagement.PrefabStageUtility.GetCurrentPrefabStage();
            if (prefabStage != null)
            {
                // 1. 尝试寻找 "Canvas (Environment)" (通常在 Prefab Mode 根节点)
                // 这代表了统一的设计分辨率/屏幕区域，比单纯对焦 Root 更准确
                var stageScene = prefabStage.scene;
                if (stageScene.IsValid())
                {
                    var roots = stageScene.GetRootGameObjects();
                    foreach (var r in roots)
                    {
                        if (r.name == "Canvas (Environment)") return r;
                    }
                }

                // 2. 回退到 Prefab 内容根节点
                return prefabStage.prefabContentsRoot;
            }

            // 其次使用选中物体
            if (Selection.activeGameObject != null) return Selection.activeGameObject;

            return null;
        }

        private static void AutoFrameCamera(Camera cam, GameObject target)
        {
            Bounds bounds = CalculateBounds(target);

            // 移动相机中心对齐 Bounds 中心 (保持 Z 不变，或者在 3D 模式下调整)
            if (cam.orthographic)
            {
                cam.transform.position = new Vector3(bounds.center.x, bounds.center.y, cam.transform.position.z);

                // 计算 Orthographic Size
                // Size 是垂直可视高度的一半
                float targetSizeY = bounds.extents.y;
                float targetSizeX = bounds.extents.x / cam.aspect;

                cam.orthographicSize = Mathf.Max(targetSizeY, targetSizeX);
                // 稍微加一点 Padding (2%)
                cam.orthographicSize *= 1.02f;
            }
            else
            {
                // 透视相机逻辑
                cam.transform.LookAt(bounds.center);
                float maxExtent = bounds.extents.magnitude;
                // 防止 divide by zero
                float fov = cam.fieldOfView;
                if (fov < 1) fov = 60;

                float dist = maxExtent / Mathf.Sin(Mathf.Deg2Rad * fov / 2.0f);
                cam.transform.position = bounds.center - cam.transform.forward * dist * 1.1f;
            }
        }

        private static Bounds CalculateBounds(GameObject target)
        {
            // 1. UI 预制体 (优先使用根节点 RectTransform)
            // 只计算根节点的四个角，忽略子物体，确保对焦区域严格匹配设计分辨率
            var rectTrans = target.GetComponent<RectTransform>();
            if (rectTrans != null)
            {
                Vector3[] corners = new Vector3[4];
                rectTrans.GetWorldCorners(corners);

                Bounds b = new Bounds(corners[0], Vector3.zero);
                for (int i = 1; i < 4; i++)
                    b.Encapsulate(corners[i]);
                return b;
            }

            // 2. 处理 Renderer (3D)
            var renderers = target.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                Bounds b = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                    b.Encapsulate(renderers[i].bounds);
                return b;
            }

            // 3. Fallback
            return new Bounds(target.transform.position, Vector3.one);
        }
    }
}
#endif
