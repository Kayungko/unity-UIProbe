#if UNITY_EDITOR
using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace UIProbe
{
    /// <summary>Editor entry point shared by the window, F12 and Pipeline eval.</summary>
    public static class ProbeCapture
    {
        [Serializable]
        public sealed class Receipt
        {
            public string id, mode, state, file, error, warning, format;
            public int width, height, frame, transparent, partial;
            public bool srgb;
            [NonSerialized] internal string directory;
        }

        internal static Receipt Last { get; private set; }
        public static bool Busy => Last?.state == "pending";
        public static string Status(string id)
        {
            if (Last == null || Last.id != id) throw new ArgumentException("找不到该请求，请核对 ID 和编辑器实例。");
            return JsonUtility.ToJson(Last);
        }

        // Coordinates are relative to the top-left pixel of the saved PNG.
        public static Color32 Sample(string id, int x, int y)
        {
            var r = Last;
            if (r == null || r.id != id || r.state != "saved")
                throw new InvalidOperationException("请先取得本次截图的保存回执。");
            if (x < 0 || y < 0 || x >= r.width || y >= r.height)
                throw new ArgumentOutOfRangeException("坐标超出截图范围。");
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                if (!image.LoadImage(File.ReadAllBytes(r.file)) || image.width != r.width || image.height != r.height)
                    throw new InvalidDataException("截图文件已变化。");
                return image.GetPixel(x, image.height - y - 1);
            }
            finally { Object.DestroyImmediate(image); }
        }

        // Output is always a fresh file in the configured screenshot folder.
        public static string Capture(string mode, int width = 0, int height = 0,
            bool transparent = true, bool composite = true, int scale = 1, bool autoFrame = false)
            => CaptureCore(GameTarget, null, mode, width, height, transparent, composite, scale, autoFrame);

        internal static string CaptureCore(Func<RenderTexture> getGame, string directory, string mode,
            int width, int height, bool transparent, bool composite, int scale, bool autoFrame)
        {
            if (Busy) throw new InvalidOperationException("已有截图正在处理。");
            if (mode != "game" && mode != "ui" && mode != "scene") throw new ArgumentException("mode: game / ui / scene");
            Last = new Receipt { id = Guid.NewGuid().ToString("N"), mode = mode, state = "pending", directory = directory };
            try
            {
                var plan = Prepare(mode, width, height, scale, getGame);
                Last.width = plan.width;
                Last.height = plan.height;
                if (plan.game)
                {
                    Describe(plan.game);
                    Save(ReadGame(plan.game));
                }
                else if (plan.ui != null)
                    plan.ui.Begin(plan.width, plan.height, plan.srgb, transparent, composite);
                else
                    ScreenshotModule.RenderScene(plan.view, plan.width, plan.height, plan.srgb, transparent, autoFrame);
            }
            catch (Exception ex) { Fail(ex.Message); }
            return Status(Last.id);
        }

        internal struct CapturePlan
        {
            internal RenderTexture game;
            internal SceneView view;
            internal UiOnlyCapture ui;
            internal int width, height;
            internal bool srgb;
        }

        // Shared read-only preflight. Never retain camera references between an IMGUI
        // check and a request. Only a full frame requires access to the Game window.
        internal static CapturePlan Prepare(string mode, int width, int height, int scale, Func<RenderTexture> getGame)
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("请等待编辑器就绪。");
            if (mode != "scene" && !Application.isPlaying)
                throw new InvalidOperationException("请先运行游戏。");

            var plan = new CapturePlan();
            switch (mode)
            {
                case "game":
                    if (width != 0 || height != 0 || scale != 1)
                        throw new ArgumentException("完整画面按 Game 原帧尺寸保存。");
                    plan.game = getGame();
                    width = plan.game.width;
                    height = plan.game.height;
                    plan.srgb = plan.game.sRGB;
                    break;
                case "ui":
                    plan.ui = UiOnlyCapture.Prepare();
                    if (width == 0 && height == 0)
                    {
                        width = plan.ui.Source.pixelWidth;
                        height = plan.ui.Source.pixelHeight;
                    }
                    plan.srgb = OffscreenSRGB();
                    break;
                case "scene":
                    plan.view = SceneView.lastActiveSceneView;
                    if (!plan.view || !plan.view.camera)
                        throw new InvalidOperationException("请打开场景或预制体视图。");
                    if (width == 0 && height == 0)
                    {
                        width = plan.view.camera.pixelWidth;
                        height = plan.view.camera.pixelHeight;
                    }
                    plan.srgb = OffscreenSRGB();
                    break;
                default:
                    throw new ArgumentException("mode: game / ui / scene");
            }
            ValidateSize(width, height, scale);
            plan.width = width * scale;
            plan.height = height * scale;
            return plan;
        }

        internal static void ValidateSize(int w, int h, int scale)
        {
            int limit = Math.Min(SystemInfo.maxTextureSize, 8192);
            if (scale < 1 || scale > 4 || w < 1 || h < 1 || w > limit / scale || h > limit / scale ||
                (long)w * h * scale * scale > 16777216)
                throw new ArgumentOutOfRangeException("size", "请降低尺寸或倍率，最长边 8192，总像素上限 1677 万。");
        }

        internal static void Fail(string reason)
        {
            Last.error = reason;
            Last.state = "failed";
        }

        internal static void Describe(RenderTexture rt)
        {
            Last.srgb = rt.sRGB;
            Last.format = rt.graphicsFormat.ToString();
        }

        internal static void Save(Color32[] pixels, int? frame = null)
        {
            var r = Last;
            if (pixels.Length != r.width * r.height) throw new InvalidDataException("截图尺寸不一致。");
            foreach (var p in pixels)
            {
                if (p.a == 0) r.transparent++;
                else if (p.a < 255) r.partial++;
            }
            byte[] png = ImageConversion.EncodeArrayToPNG(pixels, GraphicsFormat.R8G8B8A8_UNorm,
                (uint)r.width, (uint)r.height);
            if (png == null || png.Length == 0) throw new IOException("PNG 编码失败。");
            string path = Path.Combine(r.directory ?? UIProbeStorage.GetScreenshotsPath(),
                $"Screenshot_{r.mode}_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{r.id.Substring(0,8)}.png");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                stream.Write(png, 0, png.Length);
            r.file = path;
            r.frame = frame ?? Time.frameCount;
            r.state = "saved";
            Debug.Log("[UIProbe] 已保存 " + path);
        }

        internal static RenderTexture GameTarget()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            var editor = typeof(EditorWindow).Assembly;
            var type = editor.GetType("UnityEditor.GameView", true);
            var windows = Resources.FindObjectsOfTypeAll(type);
            if (windows.Length != 1) throw new InvalidOperationException("请只保留一个 Game 视图。");
            var view = windows[0];
            var host = typeof(EditorWindow).GetField("m_Parent", flags)?.GetValue(view);
            if (host?.GetType().GetProperty("actualView", flags)?.GetValue(host) != (object)view)
                throw new InvalidOperationException("请让 Game 视图保持可见。");
            var rt = editor.GetType("UnityEditor.PlayModeView", true).GetField("m_TargetTexture", flags)?.GetValue(view) as RenderTexture;
            if (!rt || !rt.IsCreated())
                throw new InvalidOperationException("Game 尚未生成原帧，请等待游戏出帧。");
            if (rt.dimension != TextureDimension.Tex2D || rt.antiAliasing != 1)
                throw new NotSupportedException("完整画面需要单采样的二维 Game 缓冲。");
            // Screen.width / height may describe the tool window inside OnGUI.
            // Use the Game view's own target, including its resolution scaling.
            var size = type.GetProperty("targetRenderSize", flags)?.GetValue(view);
            if (size is Vector2 expected && (rt.width != Mathf.RoundToInt(expected.x) ||
                rt.height != Mathf.RoundToInt(expected.y)))
                throw new InvalidOperationException("Game 分辨率正在变化，请等待新帧。");
            switch (rt.graphicsFormat)
            {
                case GraphicsFormat.R8G8B8A8_UNorm: case GraphicsFormat.R8G8B8A8_SRGB:
                case GraphicsFormat.B8G8R8A8_UNorm: case GraphicsFormat.B8G8R8A8_SRGB: return rt;
                default: throw new NotSupportedException("暂不支持 Game 格式 " + rt.graphicsFormat);
            }
        }

        static bool OffscreenSRGB()
        {
            if (QualitySettings.activeColorSpace == ColorSpace.Gamma) return false;
            var api = typeof(EditorGUIUtility).GetMethod("IsNonSRGBBackbufferRequested",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return api == null || !(bool)api.Invoke(null, null);
        }

        internal static RenderTexture Allocate(int w, int h, bool srgb)
        {
            var format = srgb ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;
            var rt = new RenderTexture(w, h, 24, format);
            if (rt.Create() && rt.sRGB == srgb) return rt;
            Object.DestroyImmediate(rt);
            throw new InvalidOperationException("无法匹配输出颜色格式。");
        }

        // A displayed Game target is already encoded. Never run it through another sRGB blit.
        internal static Color32[] ReadGame(RenderTexture rt)
        {
            if (!SystemInfo.supportsAsyncGPUReadback) throw new NotSupportedException("设备不支持原帧读取。");
            var req = AsyncGPUReadback.Request(rt, 0);
            req.WaitForCompletion();
            if (!req.done || req.hasError) throw new InvalidOperationException("Game 原帧读取失败。");
            var pixels = req.GetData<Color32>().ToArray();
            int w = rt.width, h = rt.height;
            if (pixels.Length != w * h) throw new InvalidDataException("Game 行跨度不匹配。");
            bool bgra = rt.graphicsFormat == GraphicsFormat.B8G8R8A8_UNorm || rt.graphicsFormat == GraphicsFormat.B8G8R8A8_SRGB;
            for (int i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                pixels[i] = bgra ? new Color32(p.b,p.g,p.r,255) : new Color32(p.r,p.g,p.b,255);
            }
            // On D3D the GameView backbuffer starts at the top, unlike an offscreen
            // camera RT. PNG encoding and Texture2D.SetPixels32 consume bottom-up rows.
            if (SystemInfo.graphicsUVStartsAtTop)
            {
                var row = new Color32[w];
                for (int y = 0; y < h / 2; ++y)
                {
                    int top = y * w, bottom = (h - 1 - y) * w;
                    Array.Copy(pixels, top, row, 0, w);
                    Array.Copy(pixels, bottom, pixels, top, w);
                    Array.Copy(row, 0, pixels, bottom, w);
                }
            }
            return pixels;
        }

        internal static Color32[] ReadCamera(RenderTexture rt)
        {
            var original = RenderTexture.active;
            Texture2D image = null;
            try
            {
                RenderTexture.active = rt;
                image = new Texture2D(rt.width,rt.height,TextureFormat.RGBA32,false,!rt.sRGB);
                image.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0,false);
                return image.GetPixels32();
            }
            finally
            {
                RenderTexture.active = original;
                if (image) Object.DestroyImmediate(image);
            }
        }
    }
}
#endif
