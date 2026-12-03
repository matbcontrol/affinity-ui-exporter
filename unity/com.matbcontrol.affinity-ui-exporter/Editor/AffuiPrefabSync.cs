using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace AffinityUIExporter.Editor
{
    /// <summary>
    /// Keeps "&lt;Screen&gt;.prefab" next to each imported .affui in sync with the design.
    ///
    /// Objects of a prefab produced directly by a ScriptedImporter get their file ids from their names and hierarchy
    /// path, so overrides in Prefab Variants break as soon as the designer renames or regroups a layer. A regular prefab
    /// stores its file ids, so this class updates one in place instead: objects are matched by their persistent id
    /// (AffinityNode.id = "unity.id" in Affinity), their layout and design components are copied from the generated
    /// template, new elements are added and removed ones deleted. Components and children that are not part of the
    /// design (added by programmers) are left alone.
    /// </summary>
    public sealed class AffuiPrefabSync : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            foreach (string path in imported)
                if (path.EndsWith(".affui", StringComparison.OrdinalIgnoreCase))
                    Sync(path);

            // Screens imported before the resources of TextMesh Pro have texts without a font. Their prefabs are updated here:
            // for assets imported by a postprocessor, Unity 6000.0 only calls it again for the last one.
            if (!imported.Any(p => p.EndsWith("/TMP Settings.asset", StringComparison.Ordinal))) return;
            foreach (string path in AffuiFontTools.BundlePaths().Where(HasTextWithoutFont).ToList())
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                Sync(path);
            }
        }

        private static bool HasTextWithoutFont(string affuiPath) => AssetDatabase.LoadAllAssetsAtPath(affuiPath).OfType<TMP_Text>().Any(t => t.font == null);

        public static string PrefabPathFor(string affuiPath) => Path.ChangeExtension(affuiPath, ".prefab").Replace('\\', '/');

        /// <summary>Creates or updates the prefab of an imported .affui; returns its path, or null when the import
        /// produced no layout.</summary>
        public static string Sync(string affuiPath)
        {
            var template = AssetDatabase.LoadAllAssetsAtPath(affuiPath).OfType<GameObject>().FirstOrDefault(g => g.transform.parent == null);
            if (template == null) return null;

            string prefabPath = PrefabPathFor(affuiPath);
            bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) != null;
            var root = exists ? PrefabUtility.LoadPrefabContents(prefabPath) : new GameObject(template.name, typeof(RectTransform));
            try
            {
                Apply(template, root);
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            }
            finally
            {
                if (exists) PrefabUtility.UnloadPrefabContents(root);
                else Object.DestroyImmediate(root);
            }
            return prefabPath;
        }

        // design components: copied from the template; their state belongs to the designer
        private static readonly Type[] Graphics = { typeof(Image), typeof(TextMeshProUGUI), typeof(AffinityMockup) };

        private static void Apply(GameObject template, GameObject root)
        {
            root.name = template.name;
            root.layer = template.layer;
            CopyLayout(template.transform, root.transform);

            var existing = new Dictionary<string, GameObject>();
            foreach (var node in root.GetComponentsInChildren<AffinityNode>(true))
                if (!string.IsNullOrEmpty(node.id) && !existing.ContainsKey(node.id))
                    existing[node.id] = node.gameObject;

            var sources = template.GetComponentsInChildren<AffinityNode>(true); // depth first: parents before children
            var wanted = new HashSet<string>(sources.Select(n => n.id));

            foreach (var src in sources)
            {
                var srcParent = src.transform.parent;
                var dstParent = srcParent == template.transform ? root.transform : existing[srcParent.GetComponent<AffinityNode>().id].transform;
                if (!existing.TryGetValue(src.id, out var dst))
                {
                    dst = new GameObject(src.name, typeof(RectTransform));
                    dst.SetActive(src.gameObject.activeSelf);
                    existing[src.id] = dst;
                }
                if (dst.transform.parent != dstParent) dst.transform.SetParent(dstParent, false);
                dst.name = src.name;
                dst.layer = src.gameObject.layer;
                dst.tag = src.gameObject.tag;
                CopyLayout(src.transform, dst.transform);
                bool hadButton = dst.TryGetComponent<AffinityNode>(out var node) && node.button;
                CopyDesignComponents(src.gameObject, dst);
                if (hadButton && !src.button && dst.TryGetComponent<Button>(out var stale)) Object.DestroyImmediate(stale);
            }
            foreach (var src in sources)
                if (src.button && src.TryGetComponent<Button>(out var button)) CopyButton(button, existing[src.id], existing);

            // elements removed from the design
            foreach (var pair in existing.ToList())
                if (!wanted.Contains(pair.Key) && pair.Value != null)
                    Object.DestroyImmediate(pair.Value);

            // order: design elements in the template's order, anything else after them
            foreach (var srcParent in new[] { template.transform }.Concat(sources.Select(n => n.transform)))
            {
                int index = 0;
                foreach (Transform child in srcParent)
                {
                    var id = child.GetComponent<AffinityNode>()?.id;
                    if (id != null && existing.TryGetValue(id, out var dst) && dst != null) dst.transform.SetSiblingIndex(index++);
                }
            }
        }

        // Only what the design knows. Listeners, colours, navigation and "interactable" belong to the programmer.
        private static void CopyButton(Button design, GameObject target, Dictionary<string, GameObject> elements)
        {
            if (!target.TryGetComponent<Selectable>(out var selectable)) selectable = target.AddComponent<Button>();
            string graphic = design.targetGraphic.GetComponent<AffinityNode>().id;
            selectable.targetGraphic = elements[graphic].GetComponent<Graphic>();
            // a colour tint can have been replaced by an animation; sprites of the design come back
            if (design.transition == Selectable.Transition.SpriteSwap || selectable.transition == Selectable.Transition.SpriteSwap) selectable.transition = design.transition;
            selectable.spriteState = design.spriteState;
        }

        private static void CopyDesignComponents(GameObject src, GameObject dst)
        {
            // TryGetComponent: in the editor GetComponent returns a "missing component" placeholder instead of null
            // a layer can change kind (text <-> baked image): only one Graphic fits on an object
            if (!src.TryGetComponent<AffinityFill>(out _) && dst.TryGetComponent<AffinityFill>(out var staleFill))
                Object.DestroyImmediate(staleFill); // before its Image
            foreach (var type in Graphics)
                if (!src.TryGetComponent(type, out _) && dst.TryGetComponent(type, out var stale))
                    Object.DestroyImmediate(stale);

            // a background that stopped covering the screen must not be resized any more
            if (!src.TryGetComponent<AffinityCover>(out _) && dst.TryGetComponent<AffinityCover>(out var staleCover))
            {
                Object.DestroyImmediate(staleCover);
                CopyLayout(src.transform, dst.transform);
            }
            if (!src.TryGetComponent<AffinityTextGradient>(out _) && dst.TryGetComponent<AffinityTextGradient>(out var staleGradient))
                Object.DestroyImmediate(staleGradient); // before a text that became a sprite loses its TMP component

            foreach (var type in Graphics.Concat(new[] { typeof(CanvasGroup), typeof(AffinityCover), typeof(AffinityTextGradient), typeof(AffinityFill), typeof(AffinityNode) }))
            {
                bool inDesign = src.TryGetComponent(type, out var s);
                bool present = dst.TryGetComponent(type, out var d);
                if (!inDesign)
                {
                    // opacity back to 100% in the design: keep a CanvasGroup someone may rely on, but reset it
                    if (present && d is CanvasGroup group) group.alpha = 1f;
                    continue;
                }
                if (!present) d = dst.AddComponent(type);
                EditorUtility.CopySerialized(s, d);
            }
        }

        private static void CopyLayout(Transform source, Transform target)
        {
            var a = (RectTransform)source;
            var b = (RectTransform)target;
            b.anchorMin = a.anchorMin;
            b.anchorMax = a.anchorMax;
            b.pivot = a.pivot;
            b.anchoredPosition = a.anchoredPosition;
            b.sizeDelta = a.sizeDelta;
            b.localScale = a.localScale;
            b.localRotation = a.localRotation;
        }
    }
}
