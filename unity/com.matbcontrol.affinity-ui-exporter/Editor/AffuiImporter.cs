using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace AffinityUIExporter.Editor
{
    /// <summary>
    /// Imports a .affui bundle (written by affinity/exporter/export-to-unity.js): baked sprites (read from the sibling
    /// "&lt;name&gt;_assets~" folder), materials and a generated uGUI hierarchy ("template") become sub-assets, and
    /// <see cref="AffuiPrefabSync"/> then creates or updates "&lt;name&gt;.prefab" next to the file from that template.
    /// Layout is in Affinity document pixels (Y down). Full screens stretch to their parent, popups keep their size;
    /// elements are anchored as the file says ("anchor"), or to the top-left corner of their parent. Use a CanvasScaler
    /// whose reference resolution equals the Affinity document size.
    /// </summary>
    [ScriptedImporter(15, "affui")]
    public sealed class AffuiImporter : ScriptedImporter
    {
        private const string BlendShaderPath = "Packages/com.matbcontrol.affinity-ui-exporter/Runtime/Shaders/UIBlend.shader";
        private const string TextShaderPath = "Packages/com.matbcontrol.affinity-ui-exporter/Runtime/Shaders/TMP_SDF_Affinity.shader";
        private const int UILayer = 5; // built-in "UI" layer, drawn by AffinityGammaUIFeature in Linear URP projects

        [Tooltip("Crop fully transparent borders of baked sprites and move the element accordingly.")]
        public bool trimTransparentBorders = true;

        [Tooltip("Cut the uniform middle out of panels, buttons and lines and draw them as sliced images: smaller textures, and the corners keep their shape when the element is resized. Borders given in Affinity ([9slice:24]) are applied either way.")]
        public bool sliceUniformSprites = true;

        [Tooltip("Add the mock-up background from Affinity as a disabled, EditorOnly child for alignment checks.")]
        public bool includeMockReference = true;

        [Tooltip("Font used when an Affinity font cannot be resolved. Empty = TMP default font.")]
        public TMP_FontAsset fallbackFont;

        private AssetImportContext _ctx;
        private string _assetsDir;
        private float _bakeScale = 1f;
        private readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        private readonly Dictionary<string, TMP_FontAsset> _fontCache = new Dictionary<string, TMP_FontAsset>();
        private readonly HashSet<string> _usedIdentifiers = new HashSet<string>();
        private List<AffuiFontMap> _fontMaps;
        private Shader _blendShader;
        private Shader _textShader;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            _ctx = ctx;
            _materials.Clear();
            _fontCache.Clear();
            _glyphs.Clear();
            _usedIdentifiers.Clear();

            var data = MiniJson.Parse(File.ReadAllText(ctx.assetPath, Encoding.UTF8)) as Dictionary<string, object>;
            if (data == null || J.Str(data, "format") != "affui")
                throw new InvalidDataException("Not an .affui bundle");

            var screen = J.Obj(data, "screen");
            float width = J.Num(screen, "width"), height = J.Num(screen, "height");
            _bakeScale = Mathf.Max(0.01f, J.Num(screen, "bakeScale", 1f));
            _assetsDir = Path.Combine(Path.GetDirectoryName(ctx.assetPath) ?? "", J.Str(data, "assetsFolder", ""));

            ctx.DependsOnSourceAsset(BlendShaderPath);
            _blendShader = AssetDatabase.LoadAssetAtPath<Shader>(BlendShaderPath);
            ctx.DependsOnSourceAsset(TextShaderPath);
            _textShader = AssetDatabase.LoadAssetAtPath<Shader>(TextShaderPath);
            _fontMaps = AssetDatabase.FindAssets("t:" + nameof(AffuiFontMap))
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(p => { ctx.DependsOnSourceAsset(p); return AssetDatabase.LoadAssetAtPath<AffuiFontMap>(p); })
                .Where(m => m != null).ToList();

            var root = new GameObject(J.Str(screen, "name", Path.GetFileNameWithoutExtension(ctx.assetPath)), typeof(RectTransform)) { layer = UILayer };
            var rootRt = (RectTransform)root.transform;
            rootRt.pivot = new Vector2(0.5f, 0.5f);
            if (J.Bool(screen, "fill"))
            {
                rootRt.anchorMin = Vector2.zero;
                rootRt.anchorMax = Vector2.one;
                rootRt.sizeDelta = Vector2.zero;
            }
            else
            {
                rootRt.anchorMin = rootRt.anchorMax = new Vector2(0.5f, 0.5f);
                rootRt.sizeDelta = new Vector2(width, height);
            }
            var screenRect = new Rect(0, 0, width, height);

            if (includeMockReference)
            {
                var mocks = J.Arr(data, "mocks");
                if (mocks != null && mocks.Count > 0)
                {
                    var mockRoot = CreateRect("_Mockup (editor only)", rootRt, screenRect, screenRect, Anchor.Middle);
                    mockRoot.gameObject.tag = "EditorOnly";
                    mockRoot.gameObject.SetActive(false);
                    AddNode(mockRoot.gameObject, MockupId, "mockup");
                    for (int i = 0; i < mocks.Count; i++)
                    {
                        var image = CreateImage(mocks[i], mockRoot, screenRect, "mock", trim: false);
                        if (image != null) AddNode(image.gameObject, MockupId + "/" + i, "mock");
                    }
                }
            }

            BuildChildren(J.Arr(data, "root"), rootRt, screenRect);

            var report = J.Arr(data, "report");
            if (report != null)
                foreach (var r in report)
                {
                    string level = J.Str(r, "level", "info");
                    if (level == "info") continue;
                    string layer = J.Str(r, "layer");
                    ctx.LogImportWarning(string.IsNullOrEmpty(layer) ? $"[Affinity] {J.Str(r, "message")}" : $"[Affinity] {layer}: {J.Str(r, "message")}");
                }

            // The generated hierarchy is a template: AffuiPrefabSync copies it into "<Screen>.prefab" by element id, so
            // overrides in Prefab Variants survive renamed and regrouped layers (see there).
            root.name = J.Str(screen, "name", Path.GetFileNameWithoutExtension(ctx.assetPath));
            ctx.AddObjectToAsset("template", root);

            var main = ScriptableObject.CreateInstance<AffuiScreen>();
            main.name = root.name;
            main.screenName = root.name;
            main.size = new Vector2(width, height);
            main.prefabPath = AffuiPrefabSync.PrefabPathFor(ctx.assetPath);
            ctx.AddObjectToAsset("screen", main);
            ctx.SetMainObject(main);
        }

        public const string MockupId = "_mockup";

        private static void AddNode(GameObject go, string id, string kind)
        {
            var node = go.AddComponent<AffinityNode>();
            node.id = id;
            node.kind = kind;
        }

        // ------------------------------------------------------------------ hierarchy

        // parentRect: the parent's rect on the screen in the design
        private void BuildChildren(List<object> entries, RectTransform parent, Rect parentRect)
        {
            if (entries == null) return;
            var siblingNames = new Dictionary<string, int>();
            foreach (var e in entries)
            {
                string kind = J.Str(e, "kind");
                RectTransform rt;
                switch (kind)
                {
                    case "group": rt = CreateGroup(e, parent, parentRect); break;
                    case "bake": rt = CreateImage(e, parent, parentRect, "bake", trimTransparentBorders); break;
                    case "text": rt = CreateText(e, parent, parentRect); break;
                    default: _ctx.LogImportWarning($"Unknown element kind '{kind}'"); continue;
                }
                if (rt == null) continue;

                // unique sibling names keep the hierarchy readable
                string baseName = rt.name;
                siblingNames.TryGetValue(baseName, out int n);
                siblingNames[baseName] = n + 1;
                if (n > 0) rt.name = $"{baseName} ({n + 1})";

                var marker = rt.gameObject.AddComponent<AffinityNode>();
                marker.id = J.Str(e, "id");
                marker.kind = kind;
                var sources = J.Arr(e, "sources");
                marker.source = sources != null ? string.Join("\n", sources.Select(s => s as string)) : null;
            }
        }

        private struct Anchor
        {
            public Vector2 min, max, pivot;
            public bool cover;

            public static readonly Anchor Middle = new Anchor { min = new Vector2(0.5f, 0.5f), max = new Vector2(0.5f, 0.5f), pivot = new Vector2(0.5f, 0.5f) };

            public static Anchor Read(object e)
            {
                var a = J.Obj(e, "anchor");
                var result = new Anchor { cover = J.Bool(a, "cover") };
                switch (J.Str(a, "x", "left"))
                {
                    case "center": result.min.x = result.max.x = result.pivot.x = 0.5f; break;
                    case "right": result.min.x = result.max.x = result.pivot.x = 1f; break;
                    case "stretch": result.max.x = 1f; result.pivot.x = 0.5f; break;
                }
                switch (J.Str(a, "y", "top"))
                {
                    case "middle": result.min.y = result.max.y = result.pivot.y = 0.5f; break;
                    case "bottom": break;
                    case "stretch": result.max.y = 1f; result.pivot.y = 0.5f; break;
                    default: result.min.y = result.max.y = result.pivot.y = 1f; break;
                }
                return result;
            }
        }

        // r and parentRect are in document pixels with Y down; the element lies exactly at r while the parent has its
        // design size, whatever the anchor
        private static RectTransform CreateRect(string name, RectTransform parent, Rect r, Rect parentRect, Anchor anchor)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = UILayer };
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = anchor.min;
            rt.anchorMax = anchor.max;
            rt.pivot = anchor.pivot;
            // corners from the parent's bottom-left corner, Y up, minus the anchor points
            var min = new Vector2(r.xMin - parentRect.xMin, parentRect.yMax - r.yMax) - Vector2.Scale(anchor.min, parentRect.size);
            var max = new Vector2(r.xMax - parentRect.xMin, parentRect.yMax - r.yMin) - Vector2.Scale(anchor.max, parentRect.size);
            rt.sizeDelta = max - min;
            rt.anchoredPosition = min + Vector2.Scale(anchor.pivot, max - min);
            if (anchor.cover) go.AddComponent<AffinityCover>().SetDesign(parentRect.size, new Rect(r.position - parentRect.position, r.size));
            return rt;
        }

        private static Rect ReadRect(object e)
        {
            var r = J.Obj(e, "rect");
            return r == null ? new Rect() : new Rect(J.Num(r, "x"), J.Num(r, "y"), J.Num(r, "w"), J.Num(r, "h"));
        }

        private RectTransform CreateGroup(object e, RectTransform parent, Rect parentRect)
        {
            var r = ReadRect(e);
            var rt = CreateRect(J.Str(e, "name", "Group"), parent, r, parentRect, Anchor.Read(e));
            float opacity = J.Num(e, "opacity", 1f);
            if (opacity < 0.999f) rt.gameObject.AddComponent<CanvasGroup>().alpha = opacity;
            BuildChildren(J.Arr(e, "children"), rt, r);
            return rt;
        }

        // ------------------------------------------------------------------ baked images

        private RectTransform CreateImage(object e, RectTransform parent, Rect parentRect, string kind, bool trim)
        {
            string file = J.Str(e, "image");
            string path = Path.Combine(_assetsDir, file ?? "");
            if (string.IsNullOrEmpty(file) || !File.Exists(path))
            {
                _ctx.LogImportWarning($"Missing image '{path}'");
                return null;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            tex.LoadImage(File.ReadAllBytes(path), false);
            var rect = ReadRect(e);
            var designRect = rect;
            float scale = J.Num(e, "scale", _bakeScale);
            string background = J.Str(e, "background");
            if (!string.IsNullOrEmpty(background)) CutBackground(tex, Path.Combine(_assetsDir, background));

            if (trim && TryTrim(tex, out var cropped, out RectInt crop))
            {
                // crop is in texture pixels; layout is in document pixels with Y down. The texture covers exactly the rect,
                // which can have a fractional size, so the scale is a little off the bake scale.
                float sx = rect.width / tex.width, sy = rect.height / tex.height;
                DestroyImmediate(tex);
                tex = cropped;
                rect = new Rect(rect.x + crop.x * sx, rect.y + crop.yMaxFromTop * sy, crop.width * sx, crop.height * sy);
            }

            var anchor = Anchor.Read(e);
            var border = kind == "bake" ? Slice(ref tex, e, designRect, rect, scale, anchor.cover) : Vector4.zero;

            string id = J.Str(e, "id") ?? file;
            tex.name = Path.GetFileNameWithoutExtension(file);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f * scale, 0, SpriteMeshType.FullRect, border);
            sprite.name = tex.name;
            _ctx.AddObjectToAsset(Unique($"{kind}-tex-{id}"), tex);
            _ctx.AddObjectToAsset(Unique($"{kind}-sprite-{id}"), sprite);

            var rt = CreateRect(J.Str(e, "name", tex.name), parent, rect, parentRect, anchor);
            var image = rt.gameObject.AddComponent<Image>();
            image.sprite = sprite;
            image.type = border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced;
            image.raycastTarget = false;
            image.color = new Color(1, 1, 1, J.Num(e, "opacity", 1f));
            var material = BlendMaterial(J.Str(e, "blend", "Normal"));
            if (material != null) image.material = material;
            return rt;
        }

        // designRect: the sprite's rect in the file, which the borders refer to; rect: after trimming
        private Vector4 Slice(ref Texture2D tex, object e, Rect designRect, Rect rect, float scale, bool cover)
        {
            if (J.Has(e, "slice") && J.Obj(e, "slice") == null && !J.Bool(e, "slice")) return Vector4.zero; // [9slice:off]
            var given = J.Obj(e, "slice");
            if (given != null)
            {
                return SpriteSlicer.AtBorders(ref tex, new Vector4(
                    J.Num(given, "left") - (rect.xMin - designRect.xMin),
                    J.Num(given, "bottom") - (designRect.yMax - rect.yMax),
                    J.Num(given, "right") - (designRect.xMax - rect.xMax),
                    J.Num(given, "top") - (rect.yMin - designRect.yMin)) * scale);
            }
            bool requested = J.Bool(e, "slice");
            if (!requested && !sliceUniformSprites) return Vector4.zero;
            var border = SpriteSlicer.Auto(ref tex, requested, cover);
            if (requested && border == Vector4.zero && !cover)
                _ctx.LogImportWarning($"[Affinity] {J.Str(e, "name")}: [9slice] found no uniform middle to stretch; give the borders, like [9slice:24]");
            return border;
        }

        /// <summary>A sprite that had to be baked together with the screen's background (below an Overlay-like layer) lies
        /// on a sprite with that background alone. Where it shows nothing but the background it becomes transparent: the
        /// background can then cover a screen of other proportions without a visible border around this sprite, and the
        /// texture can be trimmed. Only areas connected to the image border are cut, so colours inside that happen to
        /// match the background stay. Soft transitions (glows, shadows) fade out; the result differs from the original
        /// by at most a quarter of <c>Fade</c>.</summary>
        private void CutBackground(Texture2D tex, string backgroundPath)
        {
            const int Fade = 8; // difference from the background, in 1/255, at which a pixel is fully kept
            if (!File.Exists(backgroundPath)) return;
            var bg = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            bg.LoadImage(File.ReadAllBytes(backgroundPath), false);
            if (bg.width == tex.width && bg.height == tex.height)
            {
                Color32[] a = tex.GetPixels32(), b = bg.GetPixels32();
                int w = tex.width, h = tex.height;
                var seen = new bool[a.Length];
                var queue = new Stack<int>();
                void Visit(int i)
                {
                    if (seen[i]) return;
                    seen[i] = true;
                    int d = Mathf.Max(Mathf.Abs(a[i].r - b[i].r), Mathf.Abs(a[i].g - b[i].g), Mathf.Abs(a[i].b - b[i].b));
                    if (d >= Fade || b[i].a < 255) return;
                    a[i].a = (byte)(255 * d / Fade);
                    queue.Push(i);
                }
                for (int x = 0; x < w; x++) { Visit(x); Visit((h - 1) * w + x); }
                for (int y = 0; y < h; y++) { Visit(y * w); Visit(y * w + w - 1); }
                while (queue.Count > 0)
                {
                    int i = queue.Pop(), x = i % w;
                    if (x > 0) Visit(i - 1);
                    if (x < w - 1) Visit(i + 1);
                    if (i >= w) Visit(i - w);
                    if (i < a.Length - w) Visit(i + w);
                }
                if (tex.format != TextureFormat.RGBA32) tex.Reinitialize(w, h, TextureFormat.RGBA32, false); // an opaque PNG loads as RGB24
                tex.SetPixels32(a);
                tex.Apply(false, false);
            }
            DestroyImmediate(bg);
        }

        private struct RectInt
        {
            public int x, y, width, height, yMaxFromTop;
        }

        private static bool TryTrim(Texture2D tex, out Texture2D cropped, out RectInt crop)
        {
            cropped = null;
            crop = default;
            var px = tex.GetPixels32();
            int w = tex.width, h = tex.height;
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    if (px[row + x].a == 0) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (maxX < 0) return false; // fully transparent: keep as is
            int cw = maxX - minX + 1, ch = maxY - minY + 1;
            if (cw == w && ch == h) return false;

            var outPx = new Color32[cw * ch];
            for (int y = 0; y < ch; y++) Array.Copy(px, (minY + y) * w + minX, outPx, y * cw, cw);
            cropped = new Texture2D(cw, ch, TextureFormat.RGBA32, false);
            cropped.SetPixels32(outPx);
            cropped.Apply(false, false);
            // texture rows go bottom-up; distance from the top edge is h - 1 - maxY
            crop = new RectInt { x = minX, y = minY, width = cw, height = ch, yMaxFromTop = h - 1 - maxY };
            return true;
        }

        // Every image gets an Affinity UI Exporter/Blend material (Normal included): the shader matches UI/Default and can
        // also draw into the gamma UI buffer of AffinityGammaUIFeature (Linear URP projects).
        private Material BlendMaterial(string blend)
        {
            if (string.IsNullOrEmpty(blend)) blend = "Normal";
            if (_materials.TryGetValue(blend, out var cached)) return cached;
            if (_blendShader == null)
            {
                _ctx.LogImportWarning($"Blend shader not found at {BlendShaderPath}; blend {blend} drawn as Normal");
                return null;
            }
            const UnityEngine.Rendering.BlendMode One = UnityEngine.Rendering.BlendMode.One, Zero = UnityEngine.Rendering.BlendMode.Zero;
            var src = One;
            var dst = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha;
            // light-type blends keep the destination alpha: over an empty part of the gamma UI buffer they add light
            // instead of covering the scene behind the UI
            UnityEngine.Rendering.BlendMode srcA = Zero, dstA = One;
            switch (blend)
            {
                case "Normal": srcA = One; dstA = UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha; break;
                case "Add": dst = One; break;
                case "Screen": dst = UnityEngine.Rendering.BlendMode.OneMinusSrcColor; break;
                case "Multiply": src = UnityEngine.Rendering.BlendMode.DstColor; break;
                default:
                    _ctx.LogImportWarning($"Blend {blend} is not supported; drawn as Normal");
                    return BlendMaterial("Normal");
            }
            var m = new Material(_blendShader) { name = "Affinity Blend " + blend };
            m.SetFloat("_SrcBlend", (float)src);
            m.SetFloat("_DstBlend", (float)dst);
            m.SetFloat("_SrcBlendA", (float)srcA);
            m.SetFloat("_DstBlendA", (float)dstA);
            _ctx.AddObjectToAsset(Unique("blend-" + blend), m);
            _materials[blend] = m;
            return m;
        }

        // ------------------------------------------------------------------ text

        private RectTransform CreateText(object e, RectTransform parent, Rect parentRect)
        {
            var runs = J.Arr(e, "runs") ?? new List<object>();
            var first = runs.FirstOrDefault();
            var fontInfo = J.Obj(first, "font");
            string ps = J.Str(fontInfo, "ps"), family = J.Str(fontInfo, "family");
            var font = ResolveFont(ps, family);

            var rect = ReadRect(e);
            bool isFrame = J.Str(e, "textKind") == "frame";
            var rt = CreateRect(J.Str(e, "name", "Text"), parent, rect, parentRect, Anchor.Read(e));
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;

            float baseSize = J.Num(first, "size", 36f);
            float tracking = J.Num(first, "tracking", 0f);
            tmp.fontSize = baseSize;
            tmp.richText = true;
            tmp.raycastTarget = false;
            tmp.textWrappingMode = isFrame ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.characterSpacing = tracking * 100f; // Affinity tracking is in em, TMP in em/100
            // Dynamic font assets can hold garbage flags in their kerning pairs, which make TMP drop the character spacing
            // between these letters ("DAY 2" comes out half as wide). The lost kerning is much smaller than that.
            if (runs.Any(r => Mathf.Abs(J.Num(r, "tracking")) > 0.01f)) tmp.fontFeatures = new List<UnityEngine.TextCore.OTL_FeatureTag>();
            tmp.alignment = Alignment(J.Str(e, "align", "Left"), isFrame);
            var gradient = J.Obj(e, "gradient");
            string baseColour = BaseColour(runs);
            tmp.color = gradient == null && ColorUtility.TryParseHtmlString(baseColour, out var colour) ? colour : Color.white; // a gradient has all colours in its ramp
            tmp.alpha *= J.Num(e, "opacity", 1f);

            if (tmp.font != null && tmp.font.faceInfo.pointSize > 0 && baseSize > 0f)
                tmp.lineSpacing = LineSpacing(J.Obj(e, "leading"), baseSize, tmp.font.faceInfo.lineHeight / tmp.font.faceInfo.pointSize);

            // Affinity space before/after a paragraph is in px; TMP paragraphSpacing is in em/100 between paragraphs
            var spacing = J.Obj(e, "paragraphSpacing");
            float paragraphGap = J.Num(spacing, "before", 0f) + J.Num(spacing, "after", 0f);
            if (baseSize > 0f && paragraphGap > 0.01f) tmp.paragraphSpacing = paragraphGap / baseSize * 100f;

            // Frame text: TMP puts the first baseline one ascent below the top of the box, Affinity one cap height below
            // (measured on a test document; the SDK does not expose the frame's "first baseline" setting).
            if (isFrame && tmp.font != null && tmp.font.faceInfo.pointSize > 0)
            {
                var face = tmp.font.faceInfo;
                float k = baseSize / face.pointSize;
                float lift = (face.ascentLine - face.capLine) * k;
                if (face.capLine > 0f && lift > 0f) tmp.margin = new Vector4(0f, -lift, 0f, 0f);
            }
            // Art text: the rect is the box of the visible glyphs, TMP aligns lines with the space on both sides of them.
            if (!isFrame) tmp.margin = SideBearings(runs, tmp.font, J.Str(e, "align", "Left"));

            var families = runs.Select(r => J.Str(J.Obj(r, "font"), "family")).Where(x => x != null).Distinct().ToList();
            if (families.Count > 1)
                _ctx.LogImportWarning($"Text '{J.Str(e, "name")}' mixes font families ({string.Join(", ", families)}); TextMeshPro draws it with {family}.");
            tmp.text = BuildRichText(runs, baseSize, tracking, RunWeight(first), RunItalic(first), baseColour);

            var effects = J.Arr(e, "effects");
            Material textMaterial = null;
            if (effects != null && effects.Count > 0 && tmp.font != null) textMaterial = EffectMaterial(tmp.font, baseSize, effects);
            if (textMaterial == null && tmp.font != null) textMaterial = PlainTextMaterial(tmp.font);
            if (textMaterial != null && gradient != null) textMaterial = GradientMaterial(textMaterial, J.Arr(gradient, "stops"));
            if (textMaterial != null) tmp.fontSharedMaterial = textMaterial;
            if (gradient != null)
            {
                var g = rt.gameObject.AddComponent<AffinityTextGradient>();
                object a = J.Obj(gradient, "from"), b = J.Obj(gradient, "to");
                g.from = new Vector2(J.Num(a, "x"), J.Num(a, "y")) - rect.position;
                g.to = new Vector2(J.Num(b, "x"), J.Num(b, "y")) - rect.position;
            }
            return rt;
        }

        // a copy of a text material with the colours of a gradient, see AffinityTextGradient
        private Material GradientMaterial(Material source, List<object> stops)
        {
            if (stops == null || stops.Count == 0 || _textShader == null) return source;
            string key = "gradient|" + source.GetInstanceID() + string.Concat(stops.Select(s => "|" + J.Num(s, "at").ToString("0.###", CultureInfo.InvariantCulture) + J.Str(s, "colour")));
            if (_materials.TryGetValue(key, out var cached)) return cached;

            const int Width = 64;
            var ramp = new Texture2D(Width, 1, TextureFormat.RGBA32, false) { name = "Gradient ramp", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color[Width];
            for (int i = 0; i < Width; i++)
            {
                float at = i / (Width - 1f);
                int next = stops.FindIndex(s => J.Num(s, "at") >= at);
                if (next < 0) next = stops.Count - 1;
                int previous = Mathf.Max(0, next - 1);
                float t = Mathf.InverseLerp(J.Num(stops[previous], "at"), J.Num(stops[next], "at"), at);
                px[i] = Color.Lerp(ParseColour(J.Str(stops[previous], "colour"), Color.white), ParseColour(J.Str(stops[next], "colour"), Color.white), t);
            }
            ramp.SetPixels(px);
            ramp.Apply(false, false);

            var m = new Material(source) { name = source.name + " Gradient" };
            m.SetTexture("_AffinityRamp", ramp);
            m.EnableKeyword("AFFINITY_GRADIENT");
            string id = Unique("gradient-" + _materials.Count);
            _ctx.AddObjectToAsset(id + "-ramp", ramp);
            _ctx.AddObjectToAsset(id, m);
            _materials[key] = m;
            return m;
        }

        /// <summary>Margins that widen a text's rect by the blank space before the first and after the last glyph of its
        /// lines, so that TMP, which aligns lines by the glyphs' advances, puts the visible glyphs on the rect.</summary>
        private Vector4 SideBearings(List<object> runs, TMP_FontAsset baseFont, string align)
        {
            // per line: space before the first visible glyph, after the last one, length
            var lines = new List<(float left, float right, int length)>();
            float left = 0f, right = 0f;
            int length = 0;
            bool started = false;
            void EndLine()
            {
                if (started) lines.Add((left, right, length));
                left = right = 0f;
                length = 0;
                started = false;
            }
            foreach (var run in runs)
            {
                // other weights of the family, when they are known already; the difference is small
                if (!_fontCache.TryGetValue(J.Str(J.Obj(run, "font"), "ps", ""), out var font) || font == null) font = baseFont;
                float size = J.Num(run, "size"), tracking = J.Num(run, "tracking");
                foreach (char c in (J.Str(run, "text", "") ?? "").Replace("\r\n", "\n"))
                {
                    if (c == '\n' || c == '\r' || c == (char)0x2028 || c == (char)0x2029) { EndLine(); continue; }
                    if (!TryGetGlyph(font, c, out var m)) continue;
                    length++;
                    if (m.width <= 0f) // a space
                    {
                        if (!started) left += (m.horizontalAdvance + tracking) * size;
                        continue;
                    }
                    if (!started) left += m.horizontalBearingX * size;
                    started = true;
                    right = (m.horizontalAdvance - m.horizontalBearingX - m.width) * size;
                }
            }
            EndLine();
            if (lines.Count == 0) return Vector4.zero;
            // the box starts where the line that reaches furthest does; centred lines are as wide as the longest one
            bool centred = align == "Centre" || align == "JustifyCentre";
            var longest = lines.OrderByDescending(l => l.length).First();
            return new Vector4(-(centred ? longest.left : lines.Min(l => l.left)), 0f, -(centred ? longest.right : lines.Min(l => l.right)), 0f);
        }

        private readonly Dictionary<(TMP_FontAsset, char), UnityEngine.TextCore.GlyphMetrics?> _glyphs = new Dictionary<(TMP_FontAsset, char), UnityEngine.TextCore.GlyphMetrics?>();

        // metrics in em; read from the source font, so that the atlas of a dynamic font asset does not change on import
        private bool TryGetGlyph(TMP_FontAsset font, char c, out UnityEngine.TextCore.GlyphMetrics metrics)
        {
            metrics = default;
            if (font == null || font.faceInfo.pointSize <= 0) return false;
            if (!_glyphs.TryGetValue((font, c), out var cached))
            {
                UnityEngine.TextCore.Glyph glyph = null;
                if (font.characterLookupTable != null && font.characterLookupTable.TryGetValue(c, out var character)) glyph = character.glyph;
                if (glyph == null && font.sourceFontFile != null)
                {
                    FontEngine.InitializeFontEngine();
                    if (FontEngine.LoadFontFace(font.sourceFontFile, (int)font.faceInfo.pointSize) == FontEngineError.Success)
                        FontEngine.TryGetGlyphWithUnicodeValue(c, GlyphLoadFlags.LOAD_NO_HINTING | GlyphLoadFlags.LOAD_NO_BITMAP, out glyph);
                }
                if (glyph != null)
                {
                    var m = glyph.metrics;
                    float em = 1f / font.faceInfo.pointSize;
                    cached = new UnityEngine.TextCore.GlyphMetrics(m.width * em, m.height * em, m.horizontalBearingX * em, m.horizontalBearingY * em, m.horizontalAdvance * em);
                }
                _glyphs[(font, c)] = cached;
            }
            metrics = cached ?? default;
            return cached.HasValue;
        }

        /// <summary>Distance between lines as TextMeshPro's lineSpacing: what Affinity's leading adds to the font's own line
        /// height, in em/100. <paramref name="ideal"/> is that line height in em.</summary>
        internal static float LineSpacing(object leading, float size, float ideal)
        {
            if (leading == null) return 0f;
            float relative = J.Num(leading, "relative", 1f), absolute = J.Num(leading, "absolute") / size, lines = J.Num(leading, "override") / size;
            if (lines <= 0f)
            {
                switch (J.Str(leading, "type"))
                {
                    case "RelativeToHeight": lines = relative; break;
                    case "ExactlyAbsolute": lines = absolute; break;
                    case "AtLeastAbsolute": lines = Mathf.Max(ideal, absolute); break;
                    default: lines = relative * ideal; break;
                }
            }
            float spacing = (lines - ideal) * 100f;
            return lines <= 0f || Mathf.Abs(spacing) < 0.1f ? 0f : spacing;
        }

        // The colour goes into the component, so it stays when code replaces the text; only runs of other colours use tags.
        // TMP limits the alpha of tags to the component's, so texts with different alphas keep white there and use tags.
        internal static string BaseColour(List<object> runs)
        {
            var colours = runs.Select(r => J.Str(r, "colour")).ToList();
            string first = colours.FirstOrDefault();
            string Alpha(string c) => c != null && c.Length == 9 ? c.Substring(7).ToLowerInvariant() : "ff";
            return first != null && colours.All(c => c == null || Alpha(c) == Alpha(first)) ? first : "#ffffffff";
        }

        /// <summary>Font weight of a run (100-900): exported by the exporter, or guessed from the PostScript name.</summary>
        internal static int RunWeight(object run)
        {
            var font = J.Obj(run, "font");
            int weight = Mathf.RoundToInt(J.Num(font, "weight", 0f));
            if (weight >= 100) return Mathf.Clamp(weight / 100 * 100, 100, 900);
            string ps = (J.Str(font, "ps") ?? "").ToLowerInvariant();
            if (ps.Contains("thin") || ps.Contains("hairline")) return 100;
            if (ps.Contains("extralight") || ps.Contains("ultralight")) return 200;
            if (ps.Contains("semibold") || ps.Contains("demibold")) return 600;
            if (ps.Contains("extrabold") || ps.Contains("ultrabold")) return 800;
            if (ps.Contains("black") || ps.Contains("heavy")) return 900;
            if (ps.Contains("light")) return 300;
            if (ps.Contains("medium")) return 500;
            if (ps.Contains("bold")) return 700;
            return 400;
        }

        internal static bool RunItalic(object run)
        {
            var font = J.Obj(run, "font");
            if (J.Has(font, "italic")) return J.Str(font, "italic") == "True";
            string ps = (J.Str(font, "ps") ?? "").ToLowerInvariant();
            return ps.Contains("italic") || ps.Contains("oblique");
        }

        // Runs become rich text. Weight / italic changes inside a text use <font-weight> / <i>: TextMeshPro takes the
        // matching typeface from the font asset's weight table (see AffuiFontTools.LinkFontFamilies) or synthesises it.
        internal static string BuildRichText(List<object> runs, float baseSize, float baseTracking, int baseWeight = 400, bool baseItalic = false, string baseColour = null)
        {
            var sb = new StringBuilder();
            foreach (var run in runs)
            {
                string text = (J.Str(run, "text", "") ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace((char)0x2029, '\n').Replace((char)0x2028, '\n');
                if (text.Length == 0) continue;
                string colour = J.Str(run, "colour");
                if (string.Equals(colour, baseColour, StringComparison.OrdinalIgnoreCase)) colour = null;
                float size = J.Num(run, "size", baseSize);
                float tracking = J.Num(run, "tracking", baseTracking);
                bool sizeTag = Mathf.Abs(size - baseSize) > 0.05f;
                bool spaceTag = Mathf.Abs(tracking - baseTracking) > 0.001f;
                int weight = RunWeight(run);
                bool weightTag = weight != baseWeight;
                bool italicTag = RunItalic(run) && !baseItalic;
                if (colour != null) sb.Append("<color=").Append(colour).Append('>');
                if (weightTag) sb.Append("<font-weight=").Append(weight).Append('>');
                if (italicTag) sb.Append("<i>");
                if (sizeTag) sb.Append("<size=").Append(size.ToString("0.##", CultureInfo.InvariantCulture)).Append('>');
                if (spaceTag) sb.Append("<cspace=").Append((tracking - baseTracking).ToString("0.###", CultureInfo.InvariantCulture)).Append("em>");
                // only text that could be read as a tag needs protection
                if (text.IndexOf('<') >= 0) sb.Append("<noparse>").Append(text.Replace("</noparse>", "</ noparse>")).Append("</noparse>");
                else sb.Append(text);
                if (spaceTag) sb.Append("</cspace>");
                if (sizeTag) sb.Append("</size>");
                if (italicTag) sb.Append("</i>");
                if (weightTag) sb.Append("</font-weight>");
                if (colour != null) sb.Append("</color>");
            }
            return sb.ToString();
        }

        private static TextAlignmentOptions Alignment(string align, bool frame)
        {
            switch (align)
            {
                case "Centre": case "JustifyCentre": return frame ? TextAlignmentOptions.Top : TextAlignmentOptions.Midline;
                case "Right": case "JustifyRight": return frame ? TextAlignmentOptions.TopRight : TextAlignmentOptions.MidlineRight;
                case "JustifyAll": case "JustifyLeft": return frame ? TextAlignmentOptions.TopJustified : TextAlignmentOptions.MidlineJustified;
                default: return frame ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
            }
        }

        /// <summary>TMP SDF effects are expressed in atlas units. One screen pixel at fontSize corresponds to
        /// samplingPointSize / fontSize atlas texels, and the SDF range is GradientScale texels.</summary>
        private Material EffectMaterial(TMP_FontAsset font, float fontSize, List<object> effects)
        {
            var key = new StringBuilder(font.name).Append('|').Append(fontSize.ToString("0.#", CultureInfo.InvariantCulture));
            foreach (var fx in effects) key.Append('|').Append(J.Str(fx, "type")).Append(J.Num(fx, "radius")).Append(J.Num(fx, "offset")).Append(J.Str(fx, "colour")).Append(J.Num(fx, "opacity"));
            if (_materials.TryGetValue(key.ToString(), out var cached)) return cached;

            var source = font.material;
            if (source == null) return null;
            var m = new Material(source) { name = font.name + " Affinity FX" };
            if (_textShader != null) m.shader = _textShader;
            float sampling = Mathf.Max(1f, font.faceInfo.pointSize);
            float gradientScale = m.HasProperty(ShaderUtilities.ID_GradientScale) ? m.GetFloat(ShaderUtilities.ID_GradientScale) : font.atlasPadding + 1;
            float pxToUnits = sampling / (gradientScale * Mathf.Max(1f, fontSize));
            bool used = false;
            bool underlayUsed = false;

            foreach (var fx in effects)
            {
                string type = J.Str(fx, "type");
                Color colour = ParseColour(J.Str(fx, "colour"), Color.black);
                colour.a *= J.Num(fx, "opacity", 1f);
                float radius = J.Num(fx, "radius");
                switch (type)
                {
                    case "OuterShadow" when !underlayUsed:
                    case "OuterGlow" when !underlayUsed:
                    {
                        float angle = J.Num(fx, "angle"), offset = J.Num(fx, "offset");
                        float dx = Mathf.Cos(angle) * offset, dyDown = Mathf.Sin(angle) * offset;
                        m.EnableKeyword(ShaderUtilities.Keyword_Underlay);
                        m.SetColor(ShaderUtilities.ID_UnderlayColor, colour);
                        m.SetFloat(ShaderUtilities.ID_UnderlayOffsetX, Mathf.Clamp(dx * pxToUnits, -1f, 1f));
                        m.SetFloat(ShaderUtilities.ID_UnderlayOffsetY, Mathf.Clamp(-dyDown * pxToUnits, -1f, 1f));
                        m.SetFloat(ShaderUtilities.ID_UnderlaySoftness, Mathf.Clamp01(radius * pxToUnits));
                        m.SetFloat(ShaderUtilities.ID_UnderlayDilate, type == "OuterGlow" ? Mathf.Clamp01(radius * pxToUnits * 0.5f) : 0f);
                        underlayUsed = used = true;
                        break;
                    }
                    case "Outline":
                    {
                        float width = Mathf.Clamp01(radius * pxToUnits);
                        m.SetColor(ShaderUtilities.ID_OutlineColor, colour);
                        m.SetFloat(ShaderUtilities.ID_OutlineWidth, width);
                        if (J.Str(fx, "alignment") == "Outside") m.SetFloat(ShaderUtilities.ID_FaceDilate, Mathf.Clamp01(width));
                        m.EnableKeyword(ShaderUtilities.Keyword_Outline);
                        used = true;
                        break;
                    }
                }
            }
            if (!used)
            {
                DestroyImmediate(m);
                return null;
            }
            _ctx.AddObjectToAsset(Unique("fx-" + _materials.Count), m);
            _materials[key.ToString()] = m;
            return m;
        }

        /// <summary>The font's material on the Affinity UI Exporter/TMP SDF shader (same look; can draw into the gamma UI buffer).</summary>
        private Material PlainTextMaterial(TMP_FontAsset font)
        {
            if (_textShader == null || font.material == null) return null;
            string key = "text|" + font.name;
            if (_materials.TryGetValue(key, out var cached)) return cached;
            var m = new Material(font.material) { name = font.name + " Affinity" };
            m.shader = _textShader;
            _ctx.AddObjectToAsset(Unique("text-" + font.name), m);
            _materials[key] = m;
            return m;
        }

        private static Color ParseColour(string hex, Color fallback) =>
            hex != null && ColorUtility.TryParseHtmlString(hex, out var c) ? c : fallback;

        private TMP_FontAsset ResolveFont(string ps, string family)
        {
            string key = ps ?? family ?? "";
            if (_fontCache.TryGetValue(key, out var cached)) return cached;

            TMP_FontAsset found = null;
            foreach (var map in _fontMaps)
            {
                var entry = map.entries.FirstOrDefault(x => x.font != null && string.Equals(x.postScriptName, ps, StringComparison.OrdinalIgnoreCase));
                if (entry != null) { found = entry.font; break; }
            }

            if (found == null)
            {
                // by asset name: PostScript name first, so "PTSans-Narrow SDF" does not win over "PTSans-NarrowBold SDF"
                string want = Normalize(ps), wantFamily = Normalize(family);
                var paths = AssetDatabase.FindAssets("t:TMP_FontAsset").Select(AssetDatabase.GUIDToAssetPath).ToList();
                string path = paths.FirstOrDefault(p => want.Length > 0 && Normalize(Path.GetFileNameWithoutExtension(p)).Contains(want))
                              ?? paths.FirstOrDefault(p => wantFamily.Length > 0 && Normalize(Path.GetFileNameWithoutExtension(p)).StartsWith(wantFamily));
                if (path != null)
                {
                    found = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(path);
                    if (found != null && want.Length > 0 && !Normalize(found.name).Contains(want))
                        _ctx.LogImportWarning($"Font '{ps}' has no exact TextMeshPro font asset; using '{found.name}' from the same family.");
                }
            }

            if (found == null)
            {
                found = fallbackFont ?? _fontMaps.Select(m => m.fallback).FirstOrDefault(f => f != null) ?? TmpDefaultFont() ?? AnyFontAsset();
                _ctx.LogImportWarning($"Font '{ps}' ({family}) has no TextMeshPro font asset; using '{(found != null ? found.name : "none")}'. Add it to an Affinity Font Map.");
            }

            if (found != null)
            {
                string p = AssetDatabase.GetAssetPath(found);
                if (!string.IsNullOrEmpty(p)) _ctx.DependsOnSourceAsset(p);
            }
            _fontCache[key] = found;
            return found;
        }

        private static TMP_FontAsset TmpDefaultFont()
        {
            // TMP_Settings.defaultFontAsset throws when "TMP Essential Resources" are not imported yet
            try { return TMP_Settings.instance != null ? TMP_Settings.defaultFontAsset : null; }
            catch (Exception) { return null; }
        }

        private static TMP_FontAsset AnyFontAsset() =>
            AssetDatabase.FindAssets("t:TMP_FontAsset").Select(AssetDatabase.GUIDToAssetPath)
                .Select(AssetDatabase.LoadAssetAtPath<TMP_FontAsset>).FirstOrDefault(f => f != null);

        private static string Normalize(string s) =>
            s == null ? "" : new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        private string Unique(string identifier)
        {
            string id = identifier;
            int n = 1;
            while (!_usedIdentifiers.Add(id)) id = identifier + "#" + (++n);
            return id;
        }
    }
}
