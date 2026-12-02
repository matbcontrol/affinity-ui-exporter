using System.Collections.Generic;
using System.IO;
using System.Linq;
using AffinityUIExporter.URP.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

// URP part of the batchmode harness (the test project has com.unity.render-pipelines.universal).
public static class AffuiUrpHarness
{
    private const string RendererPath = "Assets/Settings/AffuiRenderer.asset";
    private const string PipelinePath = "Assets/Settings/AffuiURP.asset";

    /// <summary>Activates a URP asset with a fresh Universal Renderer; with gammaUI the renderer is set up
    /// through AffinityGammaUISetup, exactly like the menu command does it in a user project.</summary>
    public static void Configure(bool gammaUI)
    {
        Directory.CreateDirectory("Assets/Settings");
        var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererPath);
        if (renderer == null)
        {
            renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(renderer, RendererPath);
        }
        foreach (var feature in renderer.rendererFeatures.Where(f => f != null).ToList())
            AssetDatabase.RemoveObjectFromAsset(feature);
        renderer.rendererFeatures.Clear();
        renderer.transparentLayerMask = ~0;
        // a renderer created from code has no post-processing resources; without them URP skips bloom/tonemapping
        if (renderer.postProcessData == null)
            renderer.postProcessData = AssetDatabase.LoadAssetAtPath<PostProcessData>("Packages/com.unity.render-pipelines.universal/Runtime/Data/PostProcessData.asset");
        renderer.SetDirty();
        EditorUtility.SetDirty(renderer);
        AssetDatabase.SaveAssets();
        if (gammaUI) AffinityGammaUISetup.SetUp(renderer);

        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
        if (pipeline == null)
        {
            pipeline = UniversalRenderPipelineAsset.Create(renderer);
            AssetDatabase.CreateAsset(pipeline, PipelinePath);
        }
        GraphicsSettings.defaultRenderPipeline = pipeline;
        QualitySettings.renderPipeline = pipeline;
        AssetDatabase.SaveAssets();
        Debug.Log($"[harness] URP active, gamma UI feature: {renderer.rendererFeatures.Any(f => f != null)}, transparent mask: {renderer.transparentLayerMask.value}, post-processing data: {renderer.postProcessData != null}");
    }

    public static void Disable()
    {
        GraphicsSettings.defaultRenderPipeline = null;
        QualitySettings.renderPipeline = null;
    }

    /// <summary>Typical game setup: the given camera becomes the base camera (world on every layer but UI,
    /// strong bloom + ACES tonemapping so any leak into the UI is visible) and a new Overlay camera in its stack
    /// renders only the UI layer. Returns the UI camera for Canvas.worldCamera.</summary>
    public static Camera SetUpStack(Camera baseCamera, List<Object> created)
    {
        const int uiLayer = 5;
        var baseData = baseCamera.GetUniversalAdditionalCameraData();
        baseData.renderType = CameraRenderType.Base;
        baseData.renderPostProcessing = true;
        baseCamera.cullingMask = ~(1 << uiLayer);
        baseCamera.backgroundColor = new Color(0.15f, 0.35f, 0.45f, 1f);

        var uiGo = new GameObject("UICamera");
        var uiCamera = uiGo.AddComponent<Camera>();
        uiCamera.orthographic = true;
        uiCamera.cullingMask = 1 << uiLayer;
        // in a game both cameras draw to the screen; here the base draws to a RenderTexture, and the Canvas takes its
        // size from its own camera, so give the UI camera the same target
        uiCamera.targetTexture = baseCamera.targetTexture;
        var uiData = uiCamera.GetUniversalAdditionalCameraData();
        uiData.renderType = CameraRenderType.Overlay;
        uiData.renderPostProcessing = false;
        baseData.cameraStack.Add(uiCamera);

        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        var bloom = profile.Add<Bloom>(true);
        bloom.intensity.Override(3f);
        bloom.threshold.Override(0.3f);
        profile.Add<Tonemapping>(true).mode.Override(TonemappingMode.ACES);
        var volumeGo = new GameObject("PostVolume");
        var volume = volumeGo.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.sharedProfile = profile;

        if (System.Environment.GetCommandLineArgs().Contains("-affuiProbeQuad"))
        {
            // 50% red quad on the UI layer with the Affinity UI shader, drawn by the overlay camera: its colour over the
            // background shows whether blending happened in gamma (~147,45,58) or linear (~188,63,82) space
            var mesh = new Mesh
            {
                vertices = new[] { new Vector3(-1, -1, 0), new Vector3(-1, 1, 0), new Vector3(1, 1, 0), new Vector3(1, -1, 0) },
                uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) },
                colors = new[] { Color.white, Color.white, Color.white, Color.white },
                triangles = new[] { 0, 1, 2, 0, 2, 3 },
            };
            var quad = new GameObject("ProbeQuad", typeof(MeshFilter), typeof(MeshRenderer)) { layer = uiLayer };
            quad.transform.position = new Vector3(-4f, 2f, 20f);
            quad.GetComponent<MeshFilter>().sharedMesh = mesh;
            var mat = new Material(Shader.Find("Affinity UI Exporter/Blend"));
            mat.SetColor("_Color", new Color(1f, 0f, 0f, 0.5f));
            quad.GetComponent<MeshRenderer>().sharedMaterial = mat;
            created.Add(quad);
            created.Add(mat);
            created.Add(mesh);
        }
        created.Add(uiGo);
        created.Add(volumeGo);
        created.Add(profile);
        Debug.Log("[harness] camera stack: base (bloom + ACES) + overlay UI camera");
        return uiCamera;
    }

    public static void RenderStack(Camera baseCamera, RenderTexture target)
    {
        void Log(ScriptableRenderContext _, Camera c) =>
            Debug.Log($"[harness] URP renders camera '{c.name}' ({c.GetUniversalAdditionalCameraData().renderType}), stack: {c.GetUniversalAdditionalCameraData().cameraStack?.Count}, mask {c.cullingMask}");
        RenderPipelineManager.beginCameraRendering += Log;
        if (System.Environment.GetCommandLineArgs().Contains("-affuiCameraRender"))
        {
            baseCamera.targetTexture = target;
            baseCamera.Render();
        }
        else
        {
            var request = new RenderPipeline.StandardRequest { destination = target };
            if (RenderPipeline.SupportsRenderRequest(baseCamera, request)) RenderPipeline.SubmitRenderRequest(baseCamera, request);
            else baseCamera.Render();
        }
        RenderPipelineManager.beginCameraRendering -= Log;
    }

    public static void Render(Camera camera, RenderTexture target)
    {
        var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
        if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
        else camera.Render();
    }
}
