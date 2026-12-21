#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Experimental.Rendering;
using UIProbe;
using Object = UnityEngine.Object;

// Run in an isolated Unity project with -batchmode -executeMethod CaptureLabChecks.Run (no -quit).
public static class CaptureLabChecks
{
    const string Key = "UIProbe.CaptureLab";
    static string Output => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Temp");
    static Camera camera;
    static RenderTexture game;
    static double deadline;
    static int stage;
    static int start;

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }

    static void Pixel(Color32 p, int r, int g, int b, int a, string label, int tol = 0)
    {
        Check(Math.Abs(p.r-r)<=tol && Math.Abs(p.g-g)<=tol && Math.Abs(p.b-b)<=tol && Math.Abs(p.a-a)<=tol, label+" "+p);
    }

    public static void Run()
    {
        if (!Application.isBatchMode || Application.isPlaying || !Directory.Exists(Output))
            throw new InvalidOperationException("Use an isolated batch editor.");
        foreach (string mode in new[]{"ui","game"})
        {
            ProbeCapture.Capture(mode);
            Check(ProbeCapture.Last.state=="failed" && ProbeCapture.Last.file==null, "edit mode rejection");
        }
        try { ProbeCapture.ValidateSize(8192,8192,4); throw new Exception("size"); }
        catch (ArgumentOutOfRangeException) { }
        try { ProbeCapture.Status("old"); throw new Exception("old receipt"); }
        catch (ArgumentException) { }
        var white = new[]{new Color32(255,255,255,255),new Color32(0,0,0,255),new Color32(191,159,143,255)};
        var black = new[]{new Color32(),new Color32(),new Color32(64,32,16,0)};
        UiOnlyCapture.Resolve(white,black,true,false);
        Pixel(white[0],0,0,0,0,"clear");
        Pixel(white[1],0,0,0,255,"black");
        Pixel(white[2],128,64,32,128,"edge",1);
        var s = new[]{new Color32(255,255,255,255),new Color32(225,225,225,255)};
        UiOnlyCapture.Resolve(s,new[]{new Color32(),new Color32(137,137,137,255)},true,true);
        Pixel(s[1],188,188,188,128,"linear blend",2);
        try { UiOnlyCapture.Resolve(new Color32[2],null,true,false); throw new Exception("empty"); }
        catch (InvalidOperationException) { }
        Debug.Log("PROBE_CHECK math passed");
        SessionState.SetBool(Key,true);
        Watch();
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    static void Setup()
    {
        if (Application.isBatchMode && SessionState.GetBool(Key,false)) Watch();
    }

    static void Watch()
    {
        deadline=EditorApplication.timeSinceStartup+30;
        EditorApplication.update-=Step;
        EditorApplication.update+=Step;
    }

    static void Capture(string mode, bool alpha=true, bool pair=true)
    {
        if (mode == "ui")
            ProbeCapture.CaptureCore(NoGameView,Output,mode,128,64,alpha,pair,1,false);
        else
            ProbeCapture.CaptureCore(()=>game,Output,mode,0,0,alpha,pair,1,false);
    }

    static RenderTexture NoGameView()
        => throw new Exception("UI capture requested a Game frame");

    static void Step()
    {
        try
        {
            if (EditorApplication.timeSinceStartup>deadline) throw new TimeoutException("stage "+stage);
            if (!Application.isPlaying || Time.frameCount<2 || ProbeCapture.Busy) return;
            var last=ProbeCapture.Last;
            if (stage==0)
            {
                TestColorFormats();
                game=ProbeCapture.Allocate(128,64,false);
                var t=new Texture2D(128,64,TextureFormat.RGBA32,false,true);
                var data=new Color32[128*64];
                var grays=new byte[]{32,64,128,192};
                for(int i=0;i<data.Length;i++)
                {
                    byte gray=grays[(i%128)/32];
                    data[i]=i<4096 ? new Color32(gray,gray,gray,255) : new Color32(60,79,154,128);
                }
                t.SetPixels32(data);
                t.Apply();
                Graphics.Blit(t,game);
                Object.Destroy(t);
                Pixel(ProbeCapture.ReadCamera(game)[4096],60,79,154,128,"camera orientation");
                // Model the GameView backbuffer orientation, independently of the camera test above.
                if (SystemInfo.graphicsUVStartsAtTop)
                {
                    System.Array.Copy(data, 0, data, 4096, 4096);
                    for (int i=0;i<4096;i++) data[i]=new Color32(60,79,154,128);
                    var screen = new Texture2D(128,64,TextureFormat.RGBA32,false,true);
                    screen.SetPixels32(data);
                    screen.Apply();
                    Graphics.Blit(screen,game);
                    Object.Destroy(screen);
                }
                var raw = ProbeCapture.ReadGame(game);
                Pixel(raw[0],32,32,32,255,"bottom row");
                Pixel(raw[4096],60,79,154,255,"top row");
                Capture("game");
                last=ProbeCapture.Last;
                Check(last.state=="saved","game "+last.error);
                Pixel(ProbeCapture.Sample(last.id,1,1),60,79,154,255,"Game top");
                int col=0;
                foreach(int g in new[]{32,64,128,192})
                    Pixel(ProbeCapture.Sample(last.id,32*col++,48),g,g,g,255,"gray");
                Debug.Log("PROBE_CHECK GPU + PNG passed "+last.format);
                var main=new GameObject("World").AddComponent<Camera>();
                main.tag="MainCamera";
                main.cullingMask=LayerMask.GetMask("Default");
                main.clearFlags=CameraClearFlags.SolidColor;
                main.backgroundColor=Color.magenta;
                Capture("ui");
                Check(main.targetTexture==null && main.backgroundColor==Color.magenta,"main camera untouched");
                Check(ProbeCapture.Last.state=="failed" && ProbeCapture.Last.error.Contains("独立 UI"),"missing camera");
                camera=new GameObject("Lab UI").AddComponent<Camera>();
                camera.cullingMask=LayerMask.GetMask("UI");
                camera.clearFlags=CameraClearFlags.Depth;
                camera.backgroundColor=Color.red;
                var canvas=new GameObject("Lab canvas",typeof(Canvas)).GetComponent<Canvas>();
                canvas.gameObject.layer=LayerMask.NameToLayer("UI");
                canvas.renderMode=RenderMode.ScreenSpaceCamera;
                canvas.worldCamera=camera;
                canvas.planeDistance=2;
                Panel(canvas,24,Color.black);
                Panel(canvas,-24,new Color(0.5f,0.25f,0.125f,0.5f));
                start=Time.frameCount;
                stage=1;
            }
            else if(stage==1 && Time.frameCount>start+2)
            {
                var custom=ProbeCapture.Prepare("ui",2400,1080,1,NoGameView);
                Check(custom.width==2400 && custom.height==1080 && !custom.game, "custom UI independent of Game");
                var follow=ProbeCapture.Prepare("ui",0,0,1,NoGameView);
                Check(follow.width==camera.pixelWidth && follow.height==camera.pixelHeight,"follow UI camera");
                Check(camera.targetTexture==null && camera.backgroundColor==Color.red, "preflight read-only");
                Debug.Log("PROBE_CHECK UI preflight no Game target passed");
                Capture("ui");
                Check(ProbeCapture.Busy,"request "+ProbeCapture.Last.error);
                try { Capture("game"); throw new Exception("duplicate"); } catch (InvalidOperationException) { }
                stage=2;
            }
            else if(stage>=2)
            {
                if(stage==5)
                {
                    Check(last.state=="failed" && last.file==null && camera.targetTexture==null &&
                        camera.clearFlags==CameraClearFlags.Depth && camera.backgroundColor==Color.red,"cancel cleanup");
                    Debug.Log("PROBE_CHECK PASS");
                    Exit(0);
                    return;
                }
                Check(last.state=="saved","UI pass "+stage+" "+last.error);
                Check(camera.targetTexture==null && camera.clearFlags==CameraClearFlags.Depth &&
                    camera.backgroundColor==Color.red && camera.cullingMask==LayerMask.GetMask("UI"),"restore");
                Check(last.width==128 && last.height==64 && last.transparent==(stage==3 ? 0 : 7040) &&
                    last.partial==(stage==3 ? 0 : 576), "alpha pixel counts");
                var edge=ProbeCapture.Sample(last.id,40,32);
                var blank=ProbeCapture.Sample(last.id,1,1);
                Debug.Log("PROBE_CHECK UI "+stage+" "+edge+" "+blank+" clear="+last.transparent+" partial="+last.partial);
                Pixel(ProbeCapture.Sample(last.id,88,32),0,0,0,255,"opaque black");
                if(stage==2)
                {
                    Pixel(blank,0,0,0,0,"clear background");
                    Pixel(edge,128,64,32,128,"UI alpha",3);
                    Capture("ui",false);
                    stage++;
                }
                else if(stage==3)
                {
                    Pixel(blank,128,128,128,255,"gray background",1);
                    Capture("ui",true,false);
                    stage++;
                }
                else
                {
                    Pixel(blank,0,0,0,0,"single background");
                    Pixel(edge,128,64,32,128,"single edge",3);
                    Capture("ui");
                    Check(ProbeCapture.Busy,"pending before cancel");
                    camera.enabled=false;
                    stage++;
                }
            }
        }
        catch(Exception ex) { Debug.LogError("PROBE_CHECK fail "+ex); Exit(1); }
    }

    static void TestColorFormats()
    {
        foreach(bool srgb in new[]{false,true})
        {
            var rt=ProbeCapture.Allocate(8,8,srgb);
            var source=new Texture2D(8,8,TextureFormat.RGBA32,false,!srgb);
            var bytes=new Color32[64];
            for(int i=0;i<bytes.Length;i++) bytes[i]=new Color32(32,128,192,64);
            source.SetPixels32(bytes);
            source.Apply();
            Graphics.CopyTexture(source,rt);
            Pixel(ProbeCapture.ReadCamera(rt)[0],32,128,192,64,"read "+rt.graphicsFormat);
            Pixel(ProbeCapture.ReadGame(rt)[0],32,128,192,255,"raw "+rt.graphicsFormat);
            Debug.Log("PROBE_CHECK read passed "+rt.graphicsFormat);
            Object.Destroy(source);
            Object.Destroy(rt);
        }
        var bgra=new RenderTexture(8,8,0,GraphicsFormat.B8G8R8A8_UNorm);
        bgra.Create();
        var prev=RenderTexture.active;
        RenderTexture.active=bgra;
        GL.Clear(true,true,new Color(0.25f,0.5f,0.75f,1));
        RenderTexture.active=prev;
        Pixel(ProbeCapture.ReadGame(bgra)[0],64,128,191,255,"BGRA channels",1);
        Debug.Log("PROBE_CHECK read passed "+bgra.graphicsFormat);
        Object.Destroy(bgra);
    }

    static void Panel(Canvas canvas,int x,Color color)
    {
        var image=new GameObject("panel",typeof(RectTransform),typeof(Image)).GetComponent<Image>();
        image.gameObject.layer=LayerMask.NameToLayer("UI");
        image.rectTransform.SetParent(canvas.transform,false);
        image.rectTransform.sizeDelta=new Vector2(24,24);
        image.rectTransform.anchoredPosition=new Vector2(x,0);
        image.color=color;
    }

    static void Exit(int code)
    {
        EditorApplication.update-=Step;
        SessionState.EraseBool(Key);
        if (game) Object.Destroy(game);
        EditorApplication.Exit(code);
    }
}
#endif
