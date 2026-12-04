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
    ///
    /// Groups with a [prefab] tag are instances of "Components/&lt;Name&gt;.prefab". The group that defines it updates that prefab
    /// like a screen; the instances get overrides only for what differs between the two groups in the design. Everything else
    /// comes from the prefab, so what a programmer adds there reaches all of them.
    /// </summary>
    public sealed class AffuiPrefabSync : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            SyncAll(imported.Where(p => p.EndsWith(".affui", StringComparison.OrdinalIgnoreCase)).ToList());

            // Screens imported before the resources of TextMesh Pro have texts without a font. Their prefabs are updated here:
            // for assets imported by a postprocessor, Unity 6000.0 only calls it again for the last one.
            if (!imported.Any(p => p.EndsWith("/TMP Settings.asset", StringComparison.Ordinal))) return;
            var withoutFonts = AffuiFontTools.BundlePaths().Where(HasTextWithoutFont).ToList();
            foreach (string path in withoutFonts) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            SyncAll(withoutFonts);
        }

        private static bool HasTextWithoutFont(string affuiPath) => AssetDatabase.LoadAllAssetsAtPath(affuiPath).OfType<TMP_Text>().Any(t => t.font == null);

        public static string PrefabPathFor(string affuiPath) => Path.ChangeExtension(affuiPath, ".prefab").Replace('\\', '/');

        /// <summary>The prefab of the groups with this [prefab] name, shared by the screens of a folder.</summary>
        public static string ComponentPathFor(string affuiPath, string componentName) => FolderOf(affuiPath) + "/Components/" + componentName + ".prefab";

        private static string FolderOf(string path) => (Path.GetDirectoryName(path) ?? "").Replace('\\', '/');

        // the prefabs of the components first: the screens contain instances of them
        private static void SyncAll(List<string> bundles)
        {
            var changed = new HashSet<string>();
            foreach (string path in bundles) SyncComponents(path, changed);
            foreach (string path in bundles) Sync(path);
            if (changed.Count == 0) return;
            // the instances on other screens keep what their own design says
            foreach (string folder in bundles.Select(FolderOf).Distinct())
                foreach (string other in AffuiFontTools.BundlePaths().Where(p => FolderOf(p) == folder && !bundles.Contains(p)))
                {
                    var template = TemplateOf(other);
                    if (template != null && template.GetComponentsInChildren<AffinityNode>(true).Any(n => IsComponent(n) && changed.Contains(ComponentPathFor(other, n.component)))) Sync(other);
                }
        }

        private static GameObject TemplateOf(string affuiPath) =>
            AssetDatabase.LoadAllAssetsAtPath(affuiPath).OfType<GameObject>().FirstOrDefault(g => g.transform.parent == null);

        private static bool IsComponent(AffinityNode node) => !string.IsNullOrEmpty(node.component);

        /// <summary>Creates or updates the prefab of an imported .affui; returns its path, or null when the import
        /// produced no layout.</summary>
        public static string Sync(string affuiPath)
        {
            var template = TemplateOf(affuiPath);
            if (template == null) return null;
            string prefabPath = PrefabPathFor(affuiPath);
            Edit(prefabPath, template.name, root =>
            {
                root.name = template.name;
                root.layer = template.layer;
                CopyLayout(template.transform, root.transform);
                new Pass(affuiPath, root, null).Run(template.transform);
            });
            return prefabPath;
        }

        private static void Edit(string prefabPath, string name, Action<GameObject> change)
        {
            bool exists = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath) != null;
            var root = exists ? PrefabUtility.LoadPrefabContents(prefabPath) : new GameObject(name, typeof(RectTransform));
            try
            {
                change(root);
                PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            }
            finally
            {
                if (exists) PrefabUtility.UnloadPrefabContents(root);
                else Object.DestroyImmediate(root);
            }
        }

        // ------------------------------------------------------------------ components

        private static void SyncComponents(string affuiPath, HashSet<string> changed)
        {
            var template = TemplateOf(affuiPath);
            if (template == null) return;
            // inner ones first: the others contain instances of them
            var mains = template.GetComponentsInChildren<AffinityNode>(true).Where(n => IsComponent(n) && n.definesComponent).OrderByDescending(n => Depth(n.transform)).ToList();
            foreach (var main in mains)
            {
                string path = ComponentPathFor(affuiPath, main.component);
                if (!AssetDatabase.IsValidFolder(FolderOf(path))) AssetDatabase.CreateFolder(FolderOf(affuiPath), "Components");
                Edit(path, main.component, root =>
                {
                    AdoptIds(main, root);
                    root.name = main.component;
                    root.layer = main.gameObject.layer;
                    var rt = (RectTransform)root.transform;
                    rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                    rt.anchoredPosition = Vector2.zero;
                    rt.sizeDelta = main.designSize;
                    CopyElement(main, root);
                    var node = root.GetComponent<AffinityNode>();
                    node.definedIn = Path.GetFileNameWithoutExtension(affuiPath);
                    new Pass(affuiPath, root, main).Run(main.transform);
                });
                changed.Add(path);
            }
        }

        private static int Depth(Transform t)
        {
            int depth = 0;
            for (; t.parent != null; t = t.parent) depth++;
            return depth;
        }

        // Another group defines the component now, for example because the designer deleted the first one. When both look alike,
        // the objects of the prefab stay and only take the new ids.
        private static void AdoptIds(AffinityNode main, GameObject root)
        {
            if (!root.TryGetComponent<AffinityNode>(out var old) || old.id == main.id) return;
            void Adopt(AffinityNode design, AffinityNode target)
            {
                var a = Elements(design.transform);
                var b = Elements(target.transform);
                target.id = design.id;
                if (IsComponent(design) && design != main) return; // an instance: its overrides are written anew
                for (int i = 0; i < a.Count && i < b.Count; i++) Adopt(a[i], b[i]);
            }
            if (SameStructure(main, old, main)) Adopt(main, old);
        }

        private static List<AffinityNode> Elements(Transform parent)
        {
            var list = new List<AffinityNode>();
            foreach (Transform child in parent)
                if (child.TryGetComponent<AffinityNode>(out var node)) list.Add(node);
            return list;
        }

        private static readonly Type[] StructuralComponents = { typeof(Image), typeof(TextMeshProUGUI), typeof(AffinityFill), typeof(AffinityTextGradient), typeof(AffinityTextHighlight), typeof(AffinityCover) };

        // the same objects with the same components in the same order; names, pictures, texts and sizes can differ
        private static bool SameStructure(AffinityNode a, AffinityNode b, AffinityNode top)
        {
            if (a != top && a.component != b.component) return false;
            foreach (var type in StructuralComponents)
                if (a.TryGetComponent(type, out _) != b.TryGetComponent(type, out _)) return false;
            List<AffinityNode> x = Elements(a.transform), y = Elements(b.transform);
            return x.Count == y.Count && x.Zip(y, (p, q) => SameStructure(p, q, top)).All(same => same);
        }

        // ------------------------------------------------------------------ one prefab

        private sealed class Pass
        {
            private readonly string _affuiPath;
            private readonly GameObject _root;
            private readonly AffinityNode _component; // the group that defines this prefab, or null for a screen
            private readonly Dictionary<string, GameObject> _existing = new Dictionary<string, GameObject>(); // without the inside of instances
            private readonly HashSet<string> _wanted = new HashSet<string>();
            private readonly List<AffinityNode> _buttons = new List<AffinityNode>();

            public Pass(string affuiPath, GameObject root, AffinityNode component)
            {
                _affuiPath = affuiPath;
                _root = root;
                _component = component;
                foreach (var node in root.GetComponentsInChildren<AffinityNode>(true))
                {
                    var instance = PrefabUtility.GetOutermostPrefabInstanceRoot(node.gameObject);
                    if (instance != null && instance != node.gameObject) continue;
                    if (!string.IsNullOrEmpty(node.id) && !_existing.ContainsKey(node.id)) _existing[node.id] = node.gameObject;
                }
            }

            public void Run(Transform template)
            {
                if (_component != null)
                {
                    _wanted.Add(_component.id);
                    if (_component.button) _buttons.Add(_component);
                }
                Children(template, _root.transform);

                // the target of a button can lie inside an instance
                var all = _root.GetComponentsInChildren<AffinityNode>(true).GroupBy(n => n.id).ToDictionary(g => g.Key, g => g.First().gameObject);
                foreach (var node in _buttons)
                    if (node.TryGetComponent<Button>(out var button)) CopyButton(button, all[node.id], all);

                // elements removed from the design
                foreach (var pair in _existing.ToList())
                    if (!_wanted.Contains(pair.Key) && pair.Value != null)
                        Object.DestroyImmediate(pair.Value);
                Order(template, _root.transform);
            }

            private void Children(Transform template, Transform parent)
            {
                foreach (var src in Elements(template))
                {
                    _wanted.Add(src.id);
                    var part = IsComponent(src) ? FindComponent(src) : default;
                    if (_existing.TryGetValue(src.id, out var dst) && dst != null && !Fits(dst, part.asset)) dst = Replace(src.id, dst);
                    bool isNew = dst == null;
                    if (isNew)
                    {
                        dst = part.asset != null ? (GameObject)PrefabUtility.InstantiatePrefab(part.asset, parent) : new GameObject(src.name, typeof(RectTransform));
                        dst.SetActive(src.gameObject.activeSelf);
                        _existing[src.id] = dst;
                    }
                    if (dst.transform.parent != parent) dst.transform.SetParent(parent, false);
                    dst.name = src.name;
                    dst.layer = src.gameObject.layer;
                    dst.tag = src.gameObject.tag;
                    CopyLayout(src.transform, dst.transform);
                    if (part.asset != null)
                    {
                        PrefabUtility.RecordPrefabInstancePropertyModifications(dst);
                        PrefabUtility.RecordPrefabInstancePropertyModifications(dst.transform);
                        Override(part.design, src, dst.GetComponent<AffinityNode>(), true);
                        continue;
                    }
                    CopyElement(src, dst);
                    if (src.button) _buttons.Add(src);
                    if (_component != null) dst.SetActive(src.gameObject.activeSelf); // hidden layers of a component are inactive objects
                    Children(src.transform, dst.transform);
                }
            }

            // a plain object for plain elements, an instance of the right prefab for components
            private static bool Fits(GameObject go, GameObject asset)
            {
                bool isInstance = PrefabUtility.IsAnyPrefabInstanceRoot(go);
                return asset == null ? !isInstance : isInstance && PrefabUtility.GetCorrespondingObjectFromSource(go) == asset;
            }

            // Removes an object that has to become something else. Elements inside it can have another place in the design now.
            private GameObject Replace(string id, GameObject old)
            {
                _existing.Remove(id);
                if (!PrefabUtility.IsAnyPrefabInstanceRoot(old))
                    foreach (var node in old.GetComponentsInChildren<AffinityNode>(true))
                        if (_existing.TryGetValue(node.id, out var inside) && inside == node.gameObject) node.transform.SetParent(_root.transform, false);
                Object.DestroyImmediate(old);
                return null;
            }

            private void Order(Transform template, Transform parent)
            {
                int index = 0;
                foreach (var src in Elements(template))
                {
                    if (!_existing.TryGetValue(src.id, out var dst) || dst == null) continue;
                    dst.transform.SetSiblingIndex(index++);
                    if (!PrefabUtility.IsAnyPrefabInstanceRoot(dst)) Order(src.transform, dst.transform);
                }
            }

            // The prefab of a component and the group in the design that defines it. Nothing when this group cannot be an
            // instance: it becomes plain objects then.
            private (GameObject asset, AffinityNode design) FindComponent(AffinityNode src)
            {
                var asset = AssetDatabase.LoadAssetAtPath<GameObject>(ComponentPathFor(_affuiPath, src.component));
                if (asset == null || !asset.TryGetComponent<AffinityNode>(out var node)) return default;
                var template = TemplateOf(FolderOf(_affuiPath) + "/" + node.definedIn + ".affui");
                var design = template != null ? template.GetComponentsInChildren<AffinityNode>(true).FirstOrDefault(n => n.id == node.id) : null;
                string problem = design == null ? $"the screen \"{node.definedIn}\", which defines it, is missing"
                    : !SameStructure(design, src, design) ? $"it has other layers than \"{design.name}\" on \"{node.definedIn}\", which defines the prefab"
                    : !SameStructure(design, node, design) ? $"\"{src.component}.prefab\" has lost objects of the design"
                    : null;
                if (problem == null) return (asset, design);
                Debug.LogWarning($"[Affinity] {Path.GetFileNameWithoutExtension(_affuiPath)}: \"{src.name}\" is not an instance of the prefab \"{src.component}\", because {problem}.", asset);
                return default;
            }
        }

        private static void CopyElement(AffinityNode src, GameObject dst)
        {
            bool hadButton = dst.TryGetComponent<AffinityNode>(out var node) && node.button;
            CopyDesignComponents(src.gameObject, dst);
            if (hadButton && !src.button && dst.TryGetComponent<Button>(out var stale)) Object.DestroyImmediate(stale);
        }

        // ------------------------------------------------------------------ overrides of an instance

        private static readonly string[] LayoutProperties = { "m_AnchorMin", "m_AnchorMax", "m_AnchoredPosition", "m_SizeDelta", "m_Pivot", "m_LocalScale", "m_LocalRotation" };
        private static readonly string[] ObjectProperties = { "m_Name", "m_IsActive" };
        private static readonly string[] ButtonProperties = { "m_SpriteState", "m_Transition" };
        private static readonly string[] OverriddenComponents = { nameof(Image), nameof(TextMeshProUGUI), nameof(AffinityFill), nameof(AffinityTextGradient), nameof(AffinityTextHighlight), nameof(AffinityCover) };

        // design: the group that defines the prefab, src: the group this instance stands for, dst: the instance. All three have the
        // same structure. What is equal in both groups comes from the prefab, with the changes programmers made there.
        private static void Override(AffinityNode design, AffinityNode src, AffinityNode dst, bool isRoot)
        {
            if (!isRoot)
            {
                CopyDifferences(design.gameObject, src.gameObject, dst.gameObject, ObjectProperties);
                CopyDifferences(design.transform, src.transform, dst.transform, LayoutProperties);
            }
            foreach (var component in src.GetComponents<Component>())
            {
                var type = component.GetType();
                if (!design.TryGetComponent(type, out var original) || !dst.TryGetComponent(type, out var target)) continue;
                if (OverriddenComponents.Contains(type.Name)) CopyDifferences(original, component, target, null);
                else if (type == typeof(Button)) CopyDifferences(original, component, target, ButtonProperties);
            }
            // opacity: only groups below 100% have a CanvasGroup
            bool faded = src.TryGetComponent<CanvasGroup>(out var opacity), present = dst.TryGetComponent<CanvasGroup>(out var group);
            if (faded && !present) group = dst.gameObject.AddComponent<CanvasGroup>();
            if (faded || (present && design.TryGetComponent<CanvasGroup>(out _)))
            {
                group.alpha = faded ? opacity.alpha : 1f;
                PrefabUtility.RecordPrefabInstancePropertyModifications(group);
            }
            // the ids of this group, so that code finds its elements
            var node = new SerializedObject(dst);
            node.FindProperty(nameof(AffinityNode.id)).stringValue = src.id;
            node.FindProperty(nameof(AffinityNode.source)).stringValue = src.source;
            node.FindProperty(nameof(AffinityNode.definesComponent)).boolValue = src.definesComponent;
            node.ApplyModifiedPropertiesWithoutUndo();

            List<AffinityNode> a = Elements(design.transform), b = Elements(src.transform), c = Elements(dst.transform);
            for (int i = 0; i < b.Count; i++) Override(a[i], b[i], c[i], false);
        }

        private static void CopyDifferences(Object original, Object changed, Object target, string[] only)
        {
            SerializedObject a = new SerializedObject(original), b = new SerializedObject(changed), d = new SerializedObject(target);
            var equal = new List<string>();
            var p = b.GetIterator();
            for (bool more = p.Next(true); more; more = p.Next(false))
            {
                string path = p.propertyPath;
                if (only != null ? !only.Contains(path) : path == "m_Script" || path == "m_GameObject" || path == "m_ObjectHideFlags" || path.StartsWith("m_Prefab") || path.StartsWith("m_CorrespondingSource") || path.StartsWith("m_Editor")) continue;
                var here = d.FindProperty(path);
                var there = a.FindProperty(path);
                if (here == null || there == null || IsInside(p)) continue;
                if (Equal(there, p)) equal.Add(path);
                else d.CopyFromSerializedProperty(p);
            }
            d.ApplyModifiedPropertiesWithoutUndo();
            foreach (string path in equal)
            {
                var here = d.FindProperty(path);
                if (here.prefabOverride) PrefabUtility.RevertPropertyOverride(here, InteractionMode.AutomatedAction);
            }
        }

        // references between the objects of a template mean nothing in a prefab
        private static bool IsInside(SerializedProperty p) =>
            p.propertyType == SerializedPropertyType.ObjectReference && (p.objectReferenceValue is Component || p.objectReferenceValue is GameObject);

        private static bool Equal(SerializedProperty x, SerializedProperty y)
        {
            if (SerializedProperty.DataEquals(x, y)) return true;
            if (x.propertyType == SerializedPropertyType.ObjectReference) return SamePicture(x.objectReferenceValue as Sprite, y.objectReferenceValue as Sprite);
            if (x.propertyType != SerializedPropertyType.Generic || x.isArray) return false;
            // a struct with sprites, like the states of a button
            SerializedProperty a = x.Copy(), b = y.Copy(), end = x.GetEndProperty();
            for (bool more = a.Next(true) && b.Next(true); more && !SerializedProperty.EqualContents(a, end); more = a.Next(false) && b.Next(false))
                if (!Equal(a, b)) return false;
            return true;
        }

        // every element has a Sprite asset of its own, but equal pictures are stored once
        private static bool SamePicture(Sprite a, Sprite b) =>
            a != null && b != null && a.texture == b.texture && a.rect == b.rect && a.border == b.border && Mathf.Approximately(a.pixelsPerUnit, b.pixelsPerUnit);

        // ------------------------------------------------------------------ plain elements

        // design components: copied from the template; their state belongs to the designer
        private static readonly Type[] Graphics = { typeof(Image), typeof(TextMeshProUGUI), typeof(AffinityMockup) };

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
            // before the TextMeshPro component of a text that became a sprite: they need it, so Unity would not remove it
            if (!src.TryGetComponent<AffinityTextGradient>(out _) && dst.TryGetComponent<AffinityTextGradient>(out var staleGradient))
                Object.DestroyImmediate(staleGradient);
            if (!src.TryGetComponent<AffinityTextHighlight>(out _) && dst.TryGetComponent<AffinityTextHighlight>(out var staleHighlight))
                Object.DestroyImmediate(staleHighlight);
            foreach (var type in Graphics)
                if (!src.TryGetComponent(type, out _) && dst.TryGetComponent(type, out var stale))
                    Object.DestroyImmediate(stale);

            // a background that stopped covering the screen must not be resized any more
            if (!src.TryGetComponent<AffinityCover>(out _) && dst.TryGetComponent<AffinityCover>(out var staleCover))
            {
                Object.DestroyImmediate(staleCover);
                CopyLayout(src.transform, dst.transform);
            }

            foreach (var type in Graphics.Concat(new[] { typeof(CanvasGroup), typeof(AffinityCover), typeof(AffinityTextGradient), typeof(AffinityTextHighlight), typeof(AffinityFill), typeof(AffinityNode) }))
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
