#if UNITY_EDITOR
using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace UIProbe
{
    // One short-lived job. Never substitute Camera.main for a missing UI camera.
    internal sealed class UiOnlyCapture
    {
        Camera camera;
        RenderTexture target, previous;
        CameraClearFlags flags;
        Color background;
        int mask, captureMask;
        FieldInfo overlayClear;
        bool restoreOverlayClear;
        Component urp;
        PropertyInfo renderType;
        object originalType;
        bool transparent, pair, armed;
        double deadline;
        Color32[] black;
        bool rendered;
        int renderedFrame;

        internal Camera Source => camera;

        internal static UiOnlyCapture Prepare()
        {
            var job = new UiOnlyCapture();
            job.CheckCamera();
            return job;
        }

        internal void Begin(int width, int height, bool srgb, bool transparent, bool composite)
        {
            try { Start(width, height, srgb, transparent, composite); }
            catch { Restore(); throw; }
        }

        static Camera FindCamera(int ui)
        {
            Camera tagged = null, fallback = null;
            int count = 0;
            foreach (var cam in Camera.allCameras)
            {
                if (!cam || cam.cameraType != CameraType.Game || cam.targetTexture != null) continue;
                if (cam.tag == "UICamera")
                {
                    if (tagged) throw new InvalidOperationException("存在多个 UICamera，无法唯一选择。");
                    tagged = cam;
                }
                if ((cam.cullingMask & ui) != 0 && (cam.cullingMask & ~ui) == 0 && cam.tag != "MainCamera")
                {
                    fallback = cam;
                    count++;
                }
            }
            if (tagged) return tagged;
            if (count == 1) return fallback;
            throw new InvalidOperationException("需要独立 UI 相机。请检查 UICamera 标签、UI 层或 Overlay 画布。");
        }

        void CheckCamera()
        {
            if (EditorApplication.isPaused) throw new InvalidOperationException("请先恢复运行，UI 截图需要相机出帧。");
            int ui = LayerMask.GetMask("UI", "UI-Top");
            if (ui == 0) throw new InvalidOperationException("未找到 UI 层。");
            camera = FindCamera(ui);
            mask = camera.cullingMask;
            captureMask = mask & ui;
            if (captureMask == 0) throw new InvalidOperationException("UI 相机不渲染 UI 层。");
            previous = camera.targetTexture;
            flags = camera.clearFlags;
            background = camera.backgroundColor;
            urp = camera.GetComponent("UniversalAdditionalCameraData");
            renderType = urp?.GetType().GetProperty("renderType");
            originalType = renderType?.GetValue(urp);
            if (originalType?.ToString() == "Base" &&
                urp.GetType().GetProperty("cameraStack")?.GetValue(urp) is System.Collections.ICollection stack && stack.Count > 0)
                throw new InvalidOperationException("UI 相机带有叠加相机，无法保证只截 UI。");
        }

        void Start(int width, int height, bool srgb, bool alpha, bool composite)
        {
            transparent = alpha;
            pair = alpha && composite;
            target = ProbeCapture.Allocate(width,height,srgb);
            ProbeCapture.Describe(target);
            armed = true;
            if (originalType?.ToString() == "Overlay")
                renderType.SetValue(urp, Enum.Parse(renderType.PropertyType,"Base"));
            // A standalone UI camera can preserve the world color buffer.
            // A fresh target must actually clear to black/white on both passes.
            overlayClear = urp?.GetType().GetField("useOverlayClearFlagsWhenBase");
            restoreOverlayClear = overlayClear?.GetValue(urp) is bool overlay && overlay;
            if (restoreOverlayClear) overlayClear.SetValue(urp, false);
            camera.cullingMask = captureMask;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.targetTexture = target;
            camera.backgroundColor = FirstBackground(transparent, pair);
            deadline = EditorApplication.timeSinceStartup + 10;
            EditorApplication.update += Poll;
            EditorApplication.playModeStateChanged += PlayChanged;
            AssemblyReloadEvents.beforeAssemblyReload += Cancel;
            EditorApplication.quitting += Cancel;
            if (GraphicsSettings.currentRenderPipeline)
                RenderPipelineManager.endCameraRendering += EndCamera;
            else Camera.onPostRender += FinishPass;
        }

        internal static Color FirstBackground(bool alpha, bool pair)
            => !alpha ? Color.gray : pair ? Color.black : Color.clear;

        void EndCamera(ScriptableRenderContext context, Camera cam) => FinishPass(cam);
        void FinishPass(Camera cam)
        {
            // Wait for the camera render and any pipeline final blit to finish before reading.
            if (!armed || cam != camera) return;
            rendered = true;
            renderedFrame = Time.frameCount;
        }

        void ReadPass()
        {
            rendered = false;
            try
            {
                if (camera.targetTexture != target || !target || !target.IsCreated() ||
                    camera.clearFlags != CameraClearFlags.SolidColor || camera.cullingMask != captureMask ||
                    (restoreOverlayClear && (bool)overlayClear.GetValue(urp)) ||
                    camera.backgroundColor != (black == null ? FirstBackground(transparent, pair) : Color.white))
                    throw new InvalidOperationException("相机目标已变化，截图已取消。");
                var pixels = ProbeCapture.ReadCamera(target);
                if (pair && black == null)
                {
                    black = pixels;
                    camera.backgroundColor = Color.white;
                    return;
                }
                bool srgb = target.sRGB;
                Restore();
                Resolve(pixels, black, transparent, srgb);
                ProbeCapture.Save(pixels, renderedFrame);
            }
            catch (Exception ex) { Abort(ex.Message); }
        }

        void Poll()
        {
            if (!camera || !camera.isActiveAndEnabled || !Application.isPlaying || EditorApplication.isPaused)
                Cancel();
            else if (EditorApplication.timeSinceStartup > deadline)
                Abort("等待 UI 相机出帧超时。");
            else if (rendered) ReadPass();
        }

        void PlayChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode) Cancel();
        }

        void Cancel() => Abort("UI 截图已中止。");
        void Abort(string error)
        {
            try { Restore(); }
            finally { ProbeCapture.Fail(error); }
        }

        void Restore()
        {
            if (!armed) return;
            armed = false;
            EditorApplication.update -= Poll;
            EditorApplication.playModeStateChanged -= PlayChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= Cancel;
            EditorApplication.quitting -= Cancel;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            Camera.onPostRender -= FinishPass;
            try
            {
                if (camera)
                {
                    if (camera.targetTexture == target) camera.targetTexture = previous;
                    camera.clearFlags = flags;
                    camera.backgroundColor = background;
                    camera.cullingMask = mask;
                }
                if (urp && restoreOverlayClear) overlayClear.SetValue(urp, true);
                if (urp && originalType?.ToString() == "Overlay") renderType.SetValue(urp, originalType);
            }
            finally
            {
                if (target)
                {
                    if (Application.isPlaying) Object.Destroy(target);
                    else Object.DestroyImmediate(target);
                }
            }
        }

        static readonly float[] Lin = BuildTable();
        static float[] BuildTable()
        {
            var lut = new float[256];
            for (int i=0;i<256;i++) lut[i] = Mathf.GammaToLinearSpace(i/255f);
            return lut;
        }
        static float Decode(byte value, bool srgb) => srgb ? Lin[value] : value/255f;
        static byte Encode(float value, bool srgb)
        {
            value = Mathf.Clamp01(value);
            return (byte)Mathf.RoundToInt(255f * (srgb ? Mathf.LinearToGammaSpace(value) : value));
        }

        // Solve in the space where blending took place. Alpha is always linear coverage.
        internal static void Resolve(Color32[] pixels, Color32[] black, bool transparent, bool srgb)
        {
            int bad = 0, visible = 0, opaque = 0;
            for (int i=0;i<pixels.Length;i++)
            {
                var w = pixels[i];
                if (!transparent) { pixels[i].a = 255; continue; }
                var b = black == null ? w : black[i];
                float a = b.a/255f;
                if (black != null)
                {
                    float dr = Decode(w.r,srgb)-Decode(b.r,srgb);
                    float dg = Decode(w.g,srgb)-Decode(b.g,srgb);
                    float db = Decode(w.b,srgb)-Decode(b.b,srgb);
                    if (Mathf.Min(dr,Mathf.Min(dg,db)) < -0.025f ||
                        Mathf.Max(Mathf.Abs(dr-dg),Mathf.Abs(dr-db)) > 0.035f) bad++;
                    a = Mathf.Clamp01(1f-(dr+dg+db)/3f);
                }
                byte alpha = Encode(a,false);
                if (alpha == 0) { pixels[i] = default; continue; }
                visible++;
                if (alpha == 255) { pixels[i]=new Color32(b.r,b.g,b.b,255); opaque++; continue; }
                pixels[i] = new Color32(Encode(Decode(b.r,srgb)/a,srgb),Encode(Decode(b.g,srgb)/a,srgb),
                    Encode(Decode(b.b,srgb)/a,srgb),alpha);
            }
            if (!transparent) return;
            if (visible == 0) throw new InvalidOperationException("没有可见 UI，请检查相机、Canvas 和图层。");
            if (opaque == pixels.Length && ProbeCapture.Last != null)
                ProbeCapture.Last.warning = "整张图完全不透明。请检查全屏底图，或用双背景合成复核。";
            if (bad > 0 && ProbeCapture.Last != null)
                ProbeCapture.Last.warning = $"有 {bad} 个像素不符合双背景混合，可能有动画或加法特效，请核对边缘。";
        }
    }
}
#endif
