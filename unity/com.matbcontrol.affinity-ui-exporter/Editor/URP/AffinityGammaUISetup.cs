using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace AffinityUIExporter.URP.Editor
{
    /// <summary>Adds <see cref="AffinityGammaUIFeature"/> to URP renderers and takes the UI layers out of their
    /// Transparent Layer Mask, so the UI is drawn once, by the feature.</summary>
    public static class AffinityGammaUISetup
    {
        [MenuItem("Tools/Affinity UI Exporter/Set Up Gamma UI for URP")]
        private static void SetUpMenu()
        {
            int changed = SetUpProjectRenderers(out int total);
            string message = total == 0
                ? "No Universal Renderer found in the render pipeline assets of this project."
                : $"Universal Renderers: {total}, updated: {changed}.";
            if (PlayerSettings.colorSpace != ColorSpace.Linear) message += "\nThe project uses Gamma colour space: the feature stays inactive (UI already blends like Affinity).";
            Debug.Log("[Affinity UI] " + message);
            if (!Application.isBatchMode) EditorUtility.DisplayDialog("Affinity Gamma UI", message, "OK");
        }

        /// <summary>Sets up every Universal Renderer referenced by the default and per-quality pipeline assets.
        /// Returns how many renderers were changed.</summary>
        public static int SetUpProjectRenderers(out int total)
        {
            var assets = new HashSet<UniversalRenderPipelineAsset>();
            if (GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset main) assets.Add(main);
            for (int i = 0; i < QualitySettings.count; i++)
                if (QualitySettings.GetRenderPipelineAssetAt(i) is UniversalRenderPipelineAsset quality) assets.Add(quality);

            var renderers = new HashSet<UniversalRendererData>();
            foreach (var asset in assets)
                foreach (var data in asset.rendererDataList)
                    if (data is UniversalRendererData universal) renderers.Add(universal);

            total = renderers.Count;
            return renderers.Count(SetUp);
        }

        /// <summary>Adds the feature (if missing) and removes its layers from the transparent layer mask.</summary>
        public static bool SetUp(UniversalRendererData data)
        {
            bool changed = false;
            var feature = data.rendererFeatures.OfType<AffinityGammaUIFeature>().FirstOrDefault();
            if (feature == null)
            {
                feature = ScriptableObject.CreateInstance<AffinityGammaUIFeature>();
                feature.name = "Affinity Gamma UI";
                if (EditorUtility.IsPersistent(data)) AssetDatabase.AddObjectToAsset(feature, data);
                data.rendererFeatures.Add(feature);
                changed = true;
            }
            if (feature.CompositeShader == null)
            {
                feature.CompositeShader = Shader.Find(AffinityGammaUIFeature.CompositeShaderName);
                EditorUtility.SetDirty(feature);
                changed = true;
            }

            int layers = feature.settings.layers.value;
            if ((data.transparentLayerMask.value & layers) != 0)
            {
                data.transparentLayerMask = data.transparentLayerMask.value & ~layers;
                changed = true;
            }

            if (changed)
            {
                data.SetDirty();
                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssets();
            }
            return changed;
        }
    }
}
