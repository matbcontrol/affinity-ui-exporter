using System;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

// Batchmode harness: imports an Affinity bundle and renders the generated prefab to PNG.
// Unity.exe -batchmode -projectPath <p> -executeMethod AffuiTestHarness.Run -affuiBundle <folder> -affuiOut <dir> [-affuiFonts Assets/Fonts] [-affuiLinear] [-affuiUrp off|gamma [-affuiStack]] -logFile <log>
// Without -affuiUrp the built-in pipeline is used; "off" = URP without the gamma UI feature, "gamma" = with it.
// -affuiStack: base camera with post-processing + overlay UI camera (URP only). In batchmode Unity does not hand
//   canvases to an overlay camera, so the prefab itself stays invisible there; add -affuiProbeQuad to draw a 50% red
//   quad with the Affinity UI shader through the overlay camera (gamma blend ~ 0.5*red + 0.5*background in sRGB).
// -affuiSizes 1440x1080,2340x1080: also render the UI on screens of these sizes (CanvasScaler "Expand") to
//   <Screen>_ui_only_<size>.png, to check anchors.
// -affuiStates: also render the screen with all buttons in each of their states, to <Screen>_<state>.png.
// -affuiCameraRender: render the stack with Camera.Render() instead of a StandardRequest.
public static class AffuiTestHarness
{
    // Imports "TMP Essential Resources" (async in batchmode) and exits when they are in place.
    public static void Setup()
    {
        const string marker = "Assets/TextMesh Pro/Resources";
        if (Directory.Exists(marker)) { EditorApplication.Exit(0); return; }
        AssetDatabase.ImportPackage(Path.GetFullPath("Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage"), false);
        int frames = 0;
        EditorApplication.update += () =>
        {
            frames++;
            if (Directory.Exists(marker) || frames > 5000)
            {
                AssetDatabase.Refresh();
                Debug.Log("[harness] TMP essentials: " + Directory.Exists(marker));
                EditorApplication.Exit(Directory.Exists(marker) ? 0 : 1);
            }
        };
    }

    public static void Run()
    {
        int code = 0;
        try
        {
            string bundle = Arg("-affuiBundle");
            string outDir = Arg("-affuiOut");
            Directory.CreateDirectory(outDir);
            var wantSpace = Environment.GetCommandLineArgs().Contains("-affuiLinear") ? ColorSpace.Linear : ColorSpace.Gamma;
            if (PlayerSettings.colorSpace != wantSpace)
            {
                PlayerSettings.colorSpace = wantSpace;
                AssetDatabase.Refresh();
            }
            Debug.Log("[harness] color space " + PlayerSettings.colorSpace);

            string urp = OptArg("-affuiUrp");
            if (urp != null) AffuiUrpHarness.Configure(urp == "gamma");
            else AffuiUrpHarness.Disable();

            string fonts = OptArg("-affuiFonts");
            if (fonts != null) Debug.Log("[harness] fonts registered: " + AffinityUIExporter.Editor.AffuiFontTools.CreateFontAssetsIn(fonts));

            string affui = AffinityUIExporter.Editor.AffuiMenu.CopyBundle(bundle, "Assets/AffinityUI");
            Debug.Log("[harness] imported " + affui);
            // a bundle holds one .affui per screen (artboard): render each
            foreach (string path in Directory.GetFiles(Path.GetDirectoryName(affui), "*.affui"))
            {
                string assetPath = path.Replace(Path.DirectorySeparatorChar, '/');
                string screen = Path.GetFileNameWithoutExtension(assetPath);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AffinityUIExporter.Editor.AffuiPrefabSync.PrefabPathFor(assetPath));
                if (prefab == null) throw new Exception("Import produced no prefab for " + assetPath);
                File.WriteAllText(Path.Combine(outDir, screen + "_hierarchy.txt"), Dump(prefab.transform, 0), Encoding.UTF8);
                foreach (var t in prefab.GetComponentsInChildren<Image>(true).Where(i => i.sprite != null).Select(i => i.sprite.texture).Distinct())
                    Debug.Log($"[harness] {screen} {t.name}: {t.width}x{t.height} {t.format} {UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(t) / 1024} KB, {prefab.GetComponentsInChildren<Image>(true).Count(i => i.sprite != null && i.sprite.texture == t)} images");
                var design = AssetDatabase.LoadAssetAtPath<AffinityUIExporter.Editor.AffuiScreen>(assetPath).size;
                Render(prefab, design, design, Path.Combine(outDir, screen + "_with_mock.png"), true);
                Render(prefab, design, design, Path.Combine(outDir, screen + "_ui_only.png"), false);
                if (Environment.GetCommandLineArgs().Contains("-affuiStates"))
                    foreach (string state in new[] { "hover", "pressed", "selected", "disabled" }) RenderState(prefab, design, outDir, screen, state);
                foreach (string s in (OptArg("-affuiSizes") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var wh = s.Split('x');
                    Render(prefab, design, new Vector2(int.Parse(wh[0]), int.Parse(wh[1])), Path.Combine(outDir, screen + "_ui_only_" + s + ".png"), false);
                }
            }
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        EditorApplication.Exit(code);
    }

    // every button of the screen in this state
    private static void RenderState(GameObject prefab, Vector2 design, string outDir, string screen, string state)
    {
        string path = "Assets/__state.prefab";
        var copy = UnityEngine.Object.Instantiate(prefab);
        foreach (var button in copy.GetComponentsInChildren<Button>(true))
        {
            var s = button.spriteState;
            var sprite = state == "hover" ? s.highlightedSprite : state == "pressed" ? s.pressedSprite : state == "selected" ? s.selectedSprite : s.disabledSprite;
            if (button.transition == Selectable.Transition.SpriteSwap && sprite != null) ((Image)button.targetGraphic).sprite = sprite;
        }
        var saved = PrefabUtility.SaveAsPrefabAsset(copy, path);
        UnityEngine.Object.DestroyImmediate(copy);
        Render(saved, design, design, Path.Combine(outDir, $"{screen}_{state}.png"), false);
        AssetDatabase.DeleteAsset(path);
    }

    private static string OptArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string Arg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, name);
        if (i < 0 || i + 1 >= args.Length) throw new ArgumentException("Missing " + name);
        return args[i + 1];
    }

    private static string Dump(Transform t, int depth)
    {
        var sb = new StringBuilder();
        var rt = t as RectTransform;
        sb.Append(new string(' ', depth * 2)).Append(t.name);
        if (rt != null) sb.Append($"  anchors={rt.anchorMin}-{rt.anchorMax} pos={rt.anchoredPosition} size={rt.sizeDelta}");
        foreach (var c in t.GetComponents<Component>())
            if (!(c is Transform)) sb.Append(' ').Append(c.GetType().Name);
        var image = t.GetComponent<Image>();
        if (image != null && image.sprite != null) sb.Append($" sprite={image.sprite.rect.width}x{image.sprite.rect.height} {image.type} border={image.sprite.border} on {image.sprite.texture.name}");
        var tmp = t.GetComponent<TMP_Text>();
        if (tmp != null) sb.Append($" font={(tmp.font ? tmp.font.name : "null")} size={tmp.fontSize} align={tmp.alignment} mat={(tmp.fontSharedMaterial ? tmp.fontSharedMaterial.name : "null")}");
        sb.AppendLine();
        foreach (Transform c in t) sb.Append(Dump(c, depth + 1));
        return sb.ToString();
    }

    private static void Render(GameObject prefab, Vector2 design, Vector2 size, string outPng, bool showMock)
    {
        int w = Mathf.RoundToInt(size.x), h = Mathf.RoundToInt(size.y);

        var camGo = new GameObject("RenderCamera");
        var cam = camGo.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0, 0, 0, 0);
        cam.orthographic = true;
        var rtex = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        cam.targetTexture = rtex;

        var canvasGo = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler)) { layer = 5 };
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceCamera;
        var created = new System.Collections.Generic.List<UnityEngine.Object>();
        bool stack = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null && Environment.GetCommandLineArgs().Contains("-affuiStack");
        canvas.worldCamera = stack ? AffuiUrpHarness.SetUpStack(cam, created) : cam;
        canvas.planeDistance = 10;
        if (stack)
        {
            // In batchmode (no player loop) Unity does not hand a Screen Space - Camera canvas to an overlay camera of a
            // stack, while the overlay camera itself renders fine. A World Space canvas filling the UI camera's view goes
            // through the same path of the gamma UI feature: UI-layer renderers drawn by the overlay camera.
            var uiCam = canvas.worldCamera;
            canvas.renderMode = RenderMode.WorldSpace;
            var crt = (RectTransform)canvasGo.transform;
            crt.sizeDelta = new Vector2(w, h);
            crt.position = uiCam.transform.position + uiCam.transform.forward * 10f;
            crt.rotation = uiCam.transform.rotation;
            crt.localScale = Vector3.one * (2f * uiCam.orthographicSize / h);
        }
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = design;
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        var inst = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
        inst.transform.SetParent(canvasGo.transform, false);
        var mock = inst.transform.Find("_Mockup (editor only)");
        if (mock != null) mock.gameObject.SetActive(showMock);

        Canvas.ForceUpdateCanvases();
        foreach (var t in inst.GetComponentsInChildren<TMP_Text>(true)) t.ForceMeshUpdate(true, true);
        Canvas.ForceUpdateCanvases();
        if (stack)
        {
            var crt = (RectTransform)canvasGo.transform;
            Debug.Log($"[harness] canvas camera={(canvas.worldCamera ? canvas.worldCamera.name : "null")} pos={crt.position} scale={crt.lossyScale.x:F6} size={crt.sizeDelta} pixelRect={canvas.pixelRect} cameraPixelRect={canvas.worldCamera?.pixelRect} renderers={inst.GetComponentsInChildren<CanvasRenderer>(true).Length} enabled={canvas.isActiveAndEnabled}");
        }
        if (stack) AffuiUrpHarness.RenderStack(cam, rtex);
        else if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null) AffuiUrpHarness.Render(cam, rtex);
        else cam.Render();

        RenderTexture.active = rtex;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
        tex.Apply();
        RenderTexture.active = null;
        File.WriteAllBytes(outPng, tex.EncodeToPNG());
        Debug.Log("[harness] rendered " + outPng);

        UnityEngine.Object.DestroyImmediate(canvasGo);
        UnityEngine.Object.DestroyImmediate(camGo);
        foreach (var o in created) UnityEngine.Object.DestroyImmediate(o);
        rtex.Release();
    }
}
