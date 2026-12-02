using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace AffinityUIExporter.URP
{
    /// <summary>
    /// Makes UI in a Linear-colour-space URP project blend like in Affinity, which composites in sRGB.
    /// UI on <see cref="Settings.layers"/> is drawn into an 8-bit buffer that holds sRGB-encoded values
    /// (the Affinity UI shaders re-encode their inputs while the global <c>_AffinityUIGamma</c> is 1), so
    /// translucency, Add/Screen/Multiply and text shadows blend in gamma space. The buffer is then composited
    /// over the camera colour, also in gamma space.
    /// Works with Screen Space - Camera / World Space canvases; Screen Space - Overlay canvases are drawn
    /// by URP itself and are not affected. Remove the UI layers from the renderer's Transparent Layer Mask
    /// (Tools > Affinity UI > Set Up Gamma UI for URP does both steps).
    /// Does nothing in Gamma colour space projects: they already blend like Affinity.
    /// </summary>
    public sealed class AffinityGammaUIFeature : ScriptableRendererFeature
    {
        [System.Serializable]
        public sealed class Settings
        {
            [Tooltip("Layers drawn into the gamma UI buffer. Exclude them from the renderer's Transparent Layer Mask.")]
            public LayerMask layers = 1 << 5; // "UI"

            [Tooltip("After post-processing keeps bloom and tonemapping off the UI.")]
            public RenderPassEvent renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
        }

        public Settings settings = new Settings();

        [SerializeField] private Shader compositeShader;

        /// <summary>Serialized so the shader is included in player builds.</summary>
        public Shader CompositeShader { get => compositeShader; set => compositeShader = value; }

        private Material _composite;
        private GammaUIPass _pass;

        public const string CompositeShaderName = "Hidden/Affinity UI Exporter/Gamma Composite";

        public override void Create()
        {
            if (compositeShader == null) compositeShader = Shader.Find(CompositeShaderName);
            _pass = new GammaUIPass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (QualitySettings.activeColorSpace != ColorSpace.Linear) return;
            var cameraType = renderingData.cameraData.cameraType;
            if (cameraType != CameraType.Game && cameraType != CameraType.SceneView) return;
            // e.g. the base camera of a stack whose UI is drawn by an overlay camera
            if ((renderingData.cameraData.camera.cullingMask & settings.layers.value) == 0) return;
            if (_composite == null)
            {
                if (compositeShader == null) return;
                _composite = CoreUtils.CreateEngineMaterial(compositeShader);
            }
            _pass.Setup(settings, _composite);
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_composite);
            _composite = null;
        }

        private sealed class GammaUIPass : ScriptableRenderPass
        {
            private static readonly int GammaId = Shader.PropertyToID("_AffinityUIGamma");
            private static readonly int UiTextureId = Shader.PropertyToID("_AffinityGammaUITex");
            private static readonly List<ShaderTagId> ShaderTags = new List<ShaderTagId>
            {
                new ShaderTagId("SRPDefaultUnlit"), new ShaderTagId("UniversalForward"), new ShaderTagId("UniversalForwardOnly"),
            };

            private Settings _settings;
            private Material _material;

            public GammaUIPass()
            {
                profilingSampler = new ProfilingSampler("Affinity Gamma UI");
                requiresIntermediateTexture = true; // the composite reads the camera colour
            }

            public void Setup(Settings settings, Material material)
            {
                _settings = settings;
                _material = material;
                renderPassEvent = settings.renderPassEvent;
            }

            private sealed class DrawData
            {
                public RendererListHandle list;
            }

            private sealed class CompositeData
            {
                public TextureHandle scene;
                public TextureHandle ui;
                public Material material;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                var resources = frameData.Get<UniversalResourceData>();
                var cameraData = frameData.Get<UniversalCameraData>();
                var renderingData = frameData.Get<UniversalRenderingData>();
                var lightData = frameData.Get<UniversalLightData>();
                if (resources.isActiveTargetBackBuffer) return;

                TextureHandle scene = resources.activeColorTexture;
                var sceneDesc = renderGraph.GetTextureDesc(scene);

                var uiDesc = new TextureDesc(sceneDesc.width, sceneDesc.height)
                {
                    name = "_AffinityGammaUI",
                    format = GraphicsFormat.R8G8B8A8_UNorm, // stores sRGB-encoded values as they are: blending happens in gamma
                    clearBuffer = true,
                    clearColor = Color.clear,
                    msaaSamples = MSAASamples.None,
                };
                TextureHandle ui = renderGraph.CreateTexture(uiDesc);

                var depthDesc = new TextureDesc(sceneDesc.width, sceneDesc.height)
                {
                    name = "_AffinityGammaUIDepth",
                    depthBufferBits = DepthBits.Depth24, // stencil for uGUI masks
                    clearBuffer = true,
                    msaaSamples = MSAASamples.None,
                };
                TextureHandle depth = renderGraph.CreateTexture(depthDesc);

                using (var builder = renderGraph.AddRasterRenderPass<DrawData>("Affinity Gamma UI: draw", out var data, profilingSampler))
                {
                    var drawing = RenderingUtils.CreateDrawingSettings(ShaderTags, renderingData, cameraData, lightData, SortingCriteria.CommonTransparent);
                    var filtering = new FilteringSettings(RenderQueueRange.transparent, _settings.layers);
                    data.list = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawing, filtering));
                    builder.UseRendererList(data.list);
                    builder.SetRenderAttachment(ui, 0, AccessFlags.Write);
                    builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc((DrawData d, RasterGraphContext context) =>
                    {
                        context.cmd.SetGlobalFloat(GammaId, 1f);
                        context.cmd.DrawRendererList(d.list);
                        context.cmd.SetGlobalFloat(GammaId, 0f);
                    });
                }

                // copy the camera colour, then composite back into the same target (no texture swap: in a camera
                // stack the colour target is shared with the other cameras)
                var copyDesc = sceneDesc;
                copyDesc.name = "_AffinityGammaUISceneCopy";
                copyDesc.clearBuffer = false;
                copyDesc.msaaSamples = MSAASamples.None;
                TextureHandle copy = renderGraph.CreateTexture(copyDesc);
                renderGraph.AddBlitPass(scene, copy, Vector2.one, Vector2.zero, filterMode: RenderGraphUtils.BlitFilterMode.ClampNearest, passName: "Affinity Gamma UI: copy colour");

                using (var builder = renderGraph.AddRasterRenderPass<CompositeData>("Affinity Gamma UI: composite", out var data, profilingSampler))
                {
                    data.scene = copy;
                    data.ui = ui;
                    data.material = _material;
                    builder.UseTexture(copy, AccessFlags.Read);
                    builder.UseTexture(ui, AccessFlags.Read);
                    builder.SetRenderAttachment(scene, 0, AccessFlags.Write);
                    builder.SetRenderFunc((CompositeData d, RasterGraphContext context) =>
                    {
                        d.material.SetTexture(UiTextureId, d.ui);
                        Blitter.BlitTexture(context.cmd, d.scene, new Vector4(1f, 1f, 0f, 0f), d.material, 0);
                    });
                }
            }
        }
    }
}
