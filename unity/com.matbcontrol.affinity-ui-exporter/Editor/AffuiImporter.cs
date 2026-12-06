using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using Unity.Collections;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;

namespace AffinityUIExporter.Editor
{
    /// <summary>
    /// Imports a .affui bundle (written by affinity/exporter/export-to-unity.js): baked sprites (read from the sibling
    /// "&lt;name&gt;_assets~" folder, packed into compressed atlases), materials and a generated uGUI hierarchy ("template") become sub-assets, and
    /// <see cref="AffuiPrefabSync"/> then creates or updates "&lt;name&gt;.prefab" next to the file from that template.
    /// Layout is in Affinity document pixels (Y down). Full screens stretch to their parent, popups keep their size;
    /// elements are anchored as the file says ("anchor"), or to the top-left corner of their parent. Use a CanvasScaler
    /// whose reference resolution equals the Affinity document size.
    /// </summary>
    [ScriptedImporter(23, "affui")]
    public sealed class AffuiImporter : ScriptedImporter
    {
        private const string BlendShaderPath = "Packages/com.matbcontrol.affinity-ui-exporter/Runtime/Shaders/UIBlend.shader";
        private const string TextShaderPath = "Packages/com.matbcontrol.affinity-ui-exporter/Runtime/Shaders/TMP_SDF_Affinity.shader";
        private const int UILayer = 5; // built-in "UI" layer, drawn by AffinityGammaUIFeature in Linear URP projects

        [Tooltip("Crop fully transparent borders of baked sprites and move the element accordingly.")]
        public bool trimTransparentBorders = true;

        [Tooltip("Cut the uniform middle out of panels, buttons and lines and draw them as sliced images: smaller textures, and the corners keep their shape when the element is resized. Borders given in Affinity ([9slice:24]) are applied either way.")]
        public bool sliceUniformSprites = true;

        [Tooltip("Pack the sprites of the screen into atlases, so that the UI is drawn in fewer batches. Identical sprites are stored once.")]
        public bool packAtlas = true;

        [Tooltip("Largest side of an atlas in pixels. Sprites that are larger get a texture of their own.")]
        public int maxAtlasSize = 4096;

        [Tooltip("Texture compression for the platform: High Quality is BC7 on desktop and ASTC 4x4 on mobile (a quarter of the uncompressed size), Normal Quality is DXT5 and ASTC 6x6.")]
        public TextureImporterCompression compression = TextureImporterCompression.CompressedHQ;

        [Tooltip("Store glows, soft shadows and gradients at a half to an eighth of their size when that makes no visible difference.")]
        public bool reduceSmoothSprites = true;

        [Tooltip("Add the mock-up background from Affinity as a disabled child for alignment checks. It is only drawn in the editor, and its picture is not part of builds.")]
        public bool includeMockReference = true;

        [Tooltip("Font used when an Affinity font cannot be resolved. Empty = TMP default font.")]
        public TMP_FontAsset fallbackFont;

        private AssetImportContext _ctx;
        private string _assetsDir;
        private float _bakeScale = 1f;
        private readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        private readonly Dictionary<string, TMP_FontAsset> _fontCache = new Dictionary<string, TMP_FontAsset>();
        private readonly HashSet<string> _usedIdentifiers = new HashSet<string>();
        private readonly List<PendingSprite> _sprites = new List<PendingSprite>();
        private readonly Dictionary<string, (Graphic graphic, Rect rect)> _graphics = new Dictionary<string, (Graphic, Rect)>();
        private readonly Dictionary<string, SpriteState> _states = new Dictionary<string, SpriteState>();
        private readonly List<(GameObject element, object button)> _buttons = new List<(GameObject, object)>();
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
            _sprites.Clear();
            _graphics.Clear();
            _states.Clear();
            _buttons.Clear();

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
                        var picture = CreateMockup(mocks[i], mockRoot, screenRect);
                        if (picture != null) AddNode(picture.gameObject, MockupId + "/" + i, "mock");
                    }
                }
            }

            BuildChildren(J.Arr(data, "root"), rootRt, screenRect);
            BuildAtlases();
            CreateButtons();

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
                    case "bake": rt = CreateImage(e, parent, parentRect); break;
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
                if (J.Bool(e, "hidden")) rt.gameObject.SetActive(false);
                var component = J.Obj(e, "prefab");
                if (component != null)
                {
                    marker.component = J.Str(component, "name");
                    marker.definesComponent = J.Bool(component, "main");
                    marker.designSize = ReadRect(e).size;
                }
                if (J.Obj(e, "button") != null) _buttons.Add((rt.gameObject, J.Obj(e, "button")));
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

        private static Rect ReadRect(object e, string key = "rect")
        {
            var r = J.Obj(e, key);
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

        // a sprite whose texture is created once all sprites of the screen are known
        private sealed class PendingSprite
        {
            public Action<Sprite> assign;
            public PixelImage pixels;
            public Vector4 border;
            public float pixelsPerUnit;
            public string id, name;
        }

        private string ImagePath(object e, string key = "image")
        {
            string file = J.Str(e, key);
            string path = Path.Combine(_assetsDir, file ?? "");
            if (!string.IsNullOrEmpty(file) && File.Exists(path)) return path;
            _ctx.LogImportWarning($"Missing image '{path}'");
            return null;
        }

        private RectTransform CreateImage(object e, RectTransform parent, Rect parentRect)
        {
            string path = ImagePath(e);
            if (path == null) return null;
            var pixels = PixelImage.Load(path);
            var rect = ReadRect(e);
            var designRect = rect;
            float scale = J.Num(e, "scale", _bakeScale);
            PixelImage smooth = null;
            if (J.Has(e, "without"))
            {
                // a shadow or glow that blends with what is below: the difference between two pictures of its layer
                string withoutPath = ImagePath(e, "without");
                var layer = withoutPath != null ? PixelImage.Load(withoutPath) : null;
                if (layer == null || layer.width != pixels.width || layer.height != pixels.height) return null;
                smooth = pixels.EffectBehind(layer, true);
                pixels = pixels.EffectBehind(layer, false);
            }
            string background = J.Str(e, "background");
            if (!string.IsNullOrEmpty(background) && File.Exists(Path.Combine(_assetsDir, background)))
                pixels.CutBackground(PixelImage.Load(Path.Combine(_assetsDir, background)));

            var states = J.Obj(e, "states") as Dictionary<string, object>;
            var looks = new Dictionary<string, PixelImage>();
            if (states != null)
            {
                LoadStates(states, looks, ref pixels, ref rect);
            }
            else if (trimTransparentBorders)
            {
                // the crop is in pixels; layout is in document pixels. The image covers exactly the rect, which can have a
                // fractional size, so the scale is a little off the bake scale.
                float sx = rect.width / pixels.width, sy = rect.height / pixels.height;
                pixels = pixels.Trimmed(out var crop);
                smooth = smooth?.Trimmed(out _);
                rect = new Rect(rect.x + crop.x * sx, rect.y + crop.y * sy, crop.width * sx, crop.height * sy);
            }

            var fill = J.Obj(e, "fill");
            if (J.Str(fill, "from") == "radial") CentreOn(ReadRect(fill, "box").center, ref pixels, ref rect);

            var anchor = Anchor.Read(e);
            var border = fill != null ? Vector4.zero : Slice(ref pixels, e, designRect, rect, scale, anchor.cover);
            if (border == Vector4.zero && smooth != null) pixels = smooth;
            pixels.FillTransparentColours();
            int full = pixels.width;
            if (reduceSmoothSprites && border == Vector4.zero) pixels = pixels.Reduced();

            string name = Path.GetFileNameWithoutExtension(path);
            var rt = CreateRect(J.Str(e, "name", name), parent, rect, parentRect, anchor);
            var image = rt.gameObject.AddComponent<Image>();
            image.type = border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced;
            if (fill != null) SetUpFill(image, fill, rect);
            image.raycastTarget = false;
            image.color = new Color(1, 1, 1, J.Num(e, "opacity", 1f));
            var material = BlendMaterial(J.Str(e, "blend", "Normal"));
            if (material != null) image.material = material;
            string id = J.Str(e, "id") ?? name;
            _graphics[id] = (image, rect);
            _sprites.Add(new PendingSprite
            {
                assign = sprite => image.sprite = sprite, pixels = pixels, border = border, id = id, name = name,
                pixelsPerUnit = 100f * scale * pixels.width / full, // "Set Native Size" keeps the size of the design
            });
            foreach (var look in looks)
            {
                // a sliced image draws sprites without borders as they are, but not the other way round
                var picture = look.Value;
                var edges = border == Vector4.zero ? Vector4.zero : Slice(ref picture, e, designRect, rect, scale, false);
                picture.FillTransparentColours();
                int width = picture.width;
                if (reduceSmoothSprites && edges == Vector4.zero) picture = picture.Reduced();
                string state = look.Key;
                _sprites.Add(new PendingSprite
                {
                    assign = sprite => SetState(id, state, sprite), pixels = picture, border = edges, id = id + "-" + state, name = name + " " + state,
                    pixelsPerUnit = 100f * scale * picture.width / width,
                });
            }
            return rt;
        }

        // ------------------------------------------------------------------ buttons

        // The pictures of a button's states lie on the same pixels as its normal look, but cover different areas. They get a
        // common one, because a sprite that replaces another is drawn into the same rectangle.
        private void LoadStates(Dictionary<string, object> states, Dictionary<string, PixelImage> looks, ref PixelImage normal, ref Rect rect)
        {
            float scaleX = normal.width / rect.width, scaleY = normal.height / rect.height;
            var origin = rect.position;
            var all = new List<(string state, PixelImage pixels, RectInt area)>();
            void Add(string state, PixelImage pixels, Rect at)
            {
                var trimmed = pixels.Trimmed(out var crop);
                all.Add((state, trimmed, new RectInt(Mathf.RoundToInt((at.x - origin.x) * scaleX) + crop.x, Mathf.RoundToInt((at.y - origin.y) * scaleY) + crop.y, trimmed.width, trimmed.height)));
            }
            Add(null, normal, rect);
            foreach (var pair in states)
            {
                string path = ImagePath(pair.Value);
                if (path != null) Add(pair.Key, PixelImage.Load(path), ReadRect(pair.Value));
            }
            int left = all.Min(l => l.area.xMin), top = all.Min(l => l.area.yMin), right = all.Max(l => l.area.xMax), bottom = all.Max(l => l.area.yMax);
            foreach (var look in all)
            {
                var pixels = look.pixels.OnCanvas(look.area.x - left, look.area.y - top, right - left, bottom - top);
                if (look.state == null) normal = pixels;
                else looks[look.state] = pixels;
            }
            rect = new Rect(origin.x + left / scaleX, origin.y + top / scaleY, (right - left) / scaleX, (bottom - top) / scaleY);
        }

        private void SetState(string id, string state, Sprite sprite)
        {
            _states.TryGetValue(id, out var states);
            switch (state)
            {
                case "hover": states.highlightedSprite = sprite; break;
                case "pressed": states.pressedSprite = sprite; break;
                case "selected": states.selectedSprite = sprite; break;
                case "disabled": states.disabledSprite = sprite; break;
            }
            _states[id] = states;
        }

        private void CreateButtons()
        {
            foreach (var (element, settings) in _buttons)
            {
                string target = J.Str(settings, "target") ?? "";
                if (!_graphics.TryGetValue(target, out var found)) continue;
                var button = element.AddComponent<Button>();
                element.GetComponent<AffinityNode>().button = true;
                button.targetGraphic = found.graphic;
                found.graphic.raycastTarget = true;
                if (J.Obj(settings, "hit") != null)
                {
                    // shadows and glows do not react to the pointer
                    Rect hit = ReadRect(settings, "hit"), rect = found.rect;
                    found.graphic.raycastPadding = Vector4.Max(Vector4.zero, new Vector4(hit.xMin - rect.xMin, rect.yMax - hit.yMax, rect.xMax - hit.xMax, hit.yMin - rect.yMin));
                }
                if (!_states.TryGetValue(target, out var states)) continue; // Unity's colour tint
                button.transition = Selectable.Transition.SpriteSwap;
                button.spriteState = states;
            }
        }

        // ------------------------------------------------------------------ bars and timers

        // a radial fill turns around the middle of the sprite, which must be the middle of the shape
        private static void CentreOn(Vector2 centre, ref PixelImage pixels, ref Rect rect)
        {
            float scaleX = pixels.width / rect.width, scaleY = pixels.height / rect.height;
            (int from, int size) Around(float middle, int length)
            {
                int start = Mathf.FloorToInt(middle - Mathf.Max(middle, length - middle) + 0.01f);
                return (start, Mathf.RoundToInt(2f * (middle - start)));
            }
            var (left, width) = Around((centre.x - rect.x) * scaleX, pixels.width);
            var (top, height) = Around((centre.y - rect.y) * scaleY, pixels.height);
            pixels = pixels.OnCanvas(-left, -top, width, height);
            rect = new Rect(rect.x + left / scaleX, rect.y + top / scaleY, width / scaleX, height / scaleY);
        }

        private static void SetUpFill(Image image, object fill, Rect rect)
        {
            var box = ReadRect(fill, "box");
            image.type = Image.Type.Filled;
            float start = 0f, end = 1f;
            switch (J.Str(fill, "from"))
            {
                case "right":
                    (image.fillMethod, image.fillOrigin) = (Image.FillMethod.Horizontal, (int)Image.OriginHorizontal.Right);
                    (start, end) = ((rect.xMax - box.xMax) / rect.width, (rect.xMax - box.xMin) / rect.width);
                    break;
                case "top":
                    (image.fillMethod, image.fillOrigin) = (Image.FillMethod.Vertical, (int)Image.OriginVertical.Top);
                    (start, end) = ((box.yMin - rect.yMin) / rect.height, (box.yMax - rect.yMin) / rect.height);
                    break;
                case "bottom":
                    (image.fillMethod, image.fillOrigin) = (Image.FillMethod.Vertical, (int)Image.OriginVertical.Bottom);
                    (start, end) = ((rect.yMax - box.yMax) / rect.height, (rect.yMax - box.yMin) / rect.height);
                    break;
                case "radial":
                    (image.fillMethod, image.fillOrigin, image.fillClockwise) = (Image.FillMethod.Radial360, (int)Image.Origin360.Top, true);
                    break;
                default:
                    (image.fillMethod, image.fillOrigin) = (Image.FillMethod.Horizontal, (int)Image.OriginHorizontal.Left);
                    (start, end) = ((box.xMin - rect.xMin) / rect.width, (box.xMax - rect.xMin) / rect.width);
                    break;
            }
            image.gameObject.AddComponent<AffinityFill>().SetShape(Mathf.Clamp01(start), Mathf.Clamp01(end), J.Num(fill, "value", 1f));
        }

        // ------------------------------------------------------------------ atlases

        private void BuildAtlases()
        {
            // identical sprites share their pixels; every element still gets a Sprite asset of its own, so references to it
            // do not depend on the others
            var unique = new List<PixelImage>();
            var byHash = new Dictionary<int, List<int>>();
            var indices = new int[_sprites.Count];
            for (int s = 0; s < _sprites.Count; s++)
            {
                var pixels = _sprites[s].pixels;
                int hash = pixels.ContentHash();
                if (!byHash.TryGetValue(hash, out var candidates)) byHash[hash] = candidates = new List<int>();
                int same = candidates.FindIndex(i => unique[i].SameAs(pixels));
                if (same < 0)
                {
                    candidates.Add(unique.Count);
                    indices[s] = unique.Count;
                    unique.Add(pixels);
                }
                else
                {
                    indices[s] = candidates[same];
                }
            }

            // cells with padding; a sprite alone on its page needs none, as the texture clamps
            int padding = packAtlas && unique.Count > 1 ? AtlasPacker.Padding : 0;
            var cells = unique.Select(p => new Vector2Int(AtlasPacker.AlignUp(p.width + padding * 2), AtlasPacker.AlignUp(p.height + padding * 2))).ToList();
            var pages = AtlasPacker.Pack(cells, packAtlas ? Mathf.Clamp(maxAtlasSize, 256, 16384) : 0, out var places);

            var textures = new List<Texture2D>();
            for (int p = 0; p < pages.Count; p++)
            {
                var px = new Color32[pages[p].width * pages[p].height];
                for (int i = 0; i < unique.Count; i++)
                    if (places[i].page == p) AtlasPacker.Draw(px, pages[p].width, unique[i], new Vector2Int(places[i].x, places[i].y), cells[i], padding);
                textures.Add(AddTexture("atlas-" + p, "Atlas " + (p + 1), new PixelImage(pages[p].width, pages[p].height, px), compression));
            }

            for (int s = 0; s < _sprites.Count; s++)
            {
                var pending = _sprites[s];
                var place = places[indices[s]];
                var sprite = Sprite.Create(textures[place.page], new Rect(place.x + padding, place.y + padding, pending.pixels.width, pending.pixels.height), new Vector2(0.5f, 0.5f),
                    pending.pixelsPerUnit, 0, SpriteMeshType.FullRect, pending.border);
                sprite.name = pending.name;
                _ctx.AddObjectToAsset(Unique("bake-sprite-" + pending.id), sprite);
                pending.assign(sprite);
            }
            _sprites.Clear();
        }

        /// <summary>Adds a texture in the format of the build target, without a copy in main memory.</summary>
        private Texture2D AddTexture(string identifier, string name, PixelImage pixels, TextureImporterCompression textureCompression)
        {
            _ = _ctx.selectedBuildTarget; // import again when the platform changes
            var settings = new TextureGenerationSettings(TextureImporterType.Default)
            {
                assetPath = _ctx.assetPath,
                enablePostProcessor = false,
                sourceTextureInformation = new SourceTextureInformation { width = pixels.width, height = pixels.height, containsAlpha = true, hdr = false },
            };
            var s = settings.textureImporterSettings;
            s.mipmapEnabled = false;
            s.npotScale = TextureImporterNPOTScale.None;
            s.readable = false;
            s.sRGBTexture = true;
            s.alphaSource = TextureImporterAlphaSource.FromInput;
            s.alphaIsTransparency = false; // FillTransparentColours did that
            s.wrapMode = TextureWrapMode.Clamp;
            s.filterMode = FilterMode.Bilinear;
            settings.platformSettings.maxTextureSize = 16384;
            settings.platformSettings.format = TextureImporterFormat.Automatic;
            settings.platformSettings.textureCompression = textureCompression;
            settings.platformSettings.compressionQuality = (int)UnityEditor.TextureCompressionQuality.Best;

            Texture2D texture;
            using (var source = new NativeArray<Color32>(pixels.px, Allocator.Temp))
            {
                var output = TextureGenerator.GenerateTexture(settings, source);
                texture = output.texture;
                if (output.importWarnings != null)
                    foreach (string warning in output.importWarnings) _ctx.LogImportWarning(warning);
            }
            if (texture == null)
            {
                _ctx.LogImportWarning($"The texture \"{name}\" could not be compressed for this platform; it is stored uncompressed.");
                texture = new Texture2D(pixels.width, pixels.height, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                texture.SetPixels32(pixels.px);
                texture.Apply(false, true);
            }
            texture.name = name;
            _ctx.AddObjectToAsset(Unique(identifier), texture);
            return texture;
        }

        private RectTransform CreateMockup(object e, RectTransform parent, Rect parentRect)
        {
            string path = ImagePath(e);
            if (path == null) return null;
            string name = Path.GetFileNameWithoutExtension(path);
            AddTexture("mock-tex-" + name, name, PixelImage.Load(path), TextureImporterCompression.Uncompressed); // only for comparing, never in a build
            var rt = CreateRect(J.Str(e, "name", name), parent, ReadRect(e), parentRect, Anchor.Read(e));
            var picture = rt.gameObject.AddComponent<AffinityMockup>();
            picture.SetPicture(AssetDatabase.AssetPathToGUID(_ctx.assetPath), name);
            picture.raycastTarget = false;
            var material = BlendMaterial("Normal");
            if (material != null) picture.material = material;
            return rt;
        }

        // designRect: the sprite's rect in the file, which the borders refer to; rect: after trimming
        private Vector4 Slice(ref PixelImage pixels, object e, Rect designRect, Rect rect, float scale, bool cover)
        {
            if (J.Has(e, "slice") && J.Obj(e, "slice") == null && !J.Bool(e, "slice")) return Vector4.zero; // [9slice:off]
            var given = J.Obj(e, "slice");
            if (given != null)
            {
                return SpriteSlicer.AtBorders(ref pixels, new Vector4(
                    J.Num(given, "left") - (rect.xMin - designRect.xMin),
                    J.Num(given, "bottom") - (designRect.yMax - rect.yMax),
                    J.Num(given, "right") - (designRect.xMax - rect.xMax),
                    J.Num(given, "top") - (rect.yMin - designRect.yMin)) * scale);
            }
            bool requested = J.Bool(e, "slice");
            if (!requested && !sliceUniformSprites) return Vector4.zero;
            var border = SpriteSlicer.Auto(ref pixels, requested, cover);
            if (requested && border == Vector4.zero && !cover)
                _ctx.LogImportWarning($"[Affinity] {J.Str(e, "name")}: [9slice] found no uniform middle to stretch; give the borders, like [9slice:24]");
            return border;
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
            var anchor = Anchor.Read(e);
            // turned around its middle, as in the design; rect is the box before the turn
            float rotation = J.Num(e, "rotation");
            if (rotation != 0f) anchor.pivot = new Vector2(0.5f, 0.5f);
            var rt = CreateRect(J.Str(e, "name", "Text"), parent, rect, parentRect, anchor);
            if (rotation != 0f) rt.localEulerAngles = new Vector3(0f, 0f, -rotation);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) tmp.font = font;
            _graphics[J.Str(e, "id") ?? ""] = (tmp, rect);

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
            string align = J.Str(e, "align", "Left");
            // TextMeshPro has one alignment for justified text, with the last lines on the left
            var lastLines = isFrame && align == "JustifyCentre" ? LastLineTags(runs, tmp.font, rect.width, "center")
                : isFrame && align == "JustifyRight" ? LastLineTags(runs, tmp.font, rect.width, "right") : null;
            if (lastLines != null) align = "JustifyLeft";
            tmp.alignment = Alignment(align, isFrame);
            string valign = isFrame ? J.Str(e, "valign", "Top") : null;
            if (valign == "Middle") tmp.verticalAlignment = VerticalAlignmentOptions.Middle;
            if (valign == "Bottom") tmp.verticalAlignment = VerticalAlignmentOptions.Bottom;
            var gradient = J.Obj(e, "gradient");
            string baseColour = BaseColour(runs);
            tmp.color = gradient == null && ColorUtility.TryParseHtmlString(baseColour, out var colour) ? colour : Color.white; // a gradient has all colours in its ramp
            tmp.alpha *= J.Num(e, "opacity", 1f);

            List<string> lineHeights = null;
            if (tmp.font != null && tmp.font.faceInfo.pointSize > 0 && baseSize > 0f)
            {
                float ideal = tmp.font.faceInfo.lineHeight / tmp.font.faceInfo.pointSize;
                tmp.lineSpacing = LineSpacing(J.Obj(e, "leading"), baseSize, ideal);
                lineHeights = LineHeights(runs, J.Obj(e, "leading"), baseSize, ideal);
            }

            // px in the design; TMP paragraphSpacing is in em/100 between paragraphs. Files of 1.1 and older have no "between".
            var spacing = J.Obj(e, "paragraphSpacing");
            float paragraphGap = J.Num(spacing, "between", Mathf.Max(J.Num(spacing, "before"), J.Num(spacing, "after")));
            if (baseSize > 0f && paragraphGap > 0.01f) tmp.paragraphSpacing = paragraphGap / baseSize * 100f;

            // Frame text: TMP puts the first baseline one ascent below the top of the box, Affinity the height of a "d". At the
            // bottom Affinity puts the last baseline on the edge, TMP the descent. The middle lies between these two.
            if (isFrame && tmp.font != null && tmp.font.faceInfo.pointSize > 0)
            {
                var face = tmp.font.faceInfo;
                float d = TryGetGlyph(tmp.font, 'd', out var m) && m.horizontalBearingY > 0f ? m.horizontalBearingY : face.capLine / face.pointSize;
                float lift = d > 0f ? (face.ascentLine / face.pointSize - d) * LargestSizeInFirstLine(runs, tmp.font, rect.width) : 0f;
                float drop = valign == "Top" ? 0f : -face.descentLine / face.pointSize * SizeOfLastLine(runs);
                tmp.margin = new Vector4(0f, J.Num(spacing, "top") - lift, 0f, -drop);
            }
            // Art text: the rect is the box of the visible glyphs, TMP aligns lines with the space on both sides of them.
            if (!isFrame) tmp.margin = SideBearings(runs, tmp.font, J.Str(e, "align", "Left"));
            // a highlight is part of that box, and it is as high as a line
            if (!isFrame && runs.Any(r => J.Has(r, "highlight"))) tmp.verticalAlignment = VerticalAlignmentOptions.Middle;

            var families = runs.Select(r => J.Str(J.Obj(r, "font"), "family")).Where(x => x != null).Distinct().ToList();
            if (families.Count > 1)
                _ctx.LogImportWarning($"Text '{J.Str(e, "name")}' mixes font families ({string.Join(", ", families)}); TextMeshPro draws it with {family}.");
            tmp.text = BuildRichText(runs, baseSize, tracking, RunWeight(first), RunItalic(first), baseColour, lineHeights, lastLines);
            if (runs.Any(r => J.Has(r, "highlight"))) rt.gameObject.AddComponent<AffinityTextHighlight>();

            var effects = J.Arr(e, "effects");
            Material textMaterial = null;
            if (effects != null && effects.Count > 0 && tmp.font != null) textMaterial = EffectMaterial(tmp.font, EffectSize(runs, baseSize), effects, rotation);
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

        /// <summary>Align tags for the last line of every paragraph of a justified text: position in the text -> tag. Null if no
        /// paragraph is longer than a line, so that the text needs no justification. The lines are found with the widths of the
        /// glyphs; TextMeshPro squeezes a justified line by up to 5%.</summary>
        private Dictionary<int, string> LastLineTags(List<object> runs, TMP_FontAsset baseFont, float width, string align)
        {
            var tags = new Dictionary<int, string>();
            int position = 0, paragraph = 0, lineStart = 0, wordStart = 0;
            bool wrapped = false, inWord = false;
            float line = 0f, word = 0f;
            void EndParagraph()
            {
                if (lineStart > paragraph) wrapped = true;
                if (position > lineStart) tags[lineStart] = (tags.TryGetValue(lineStart, out string before) ? before : "") + "<align=" + align + ">";
            }
            foreach (var run in runs)
            {
                if (!_fontCache.TryGetValue(J.Str(J.Obj(run, "font"), "ps", ""), out var font) || font == null) font = baseFont;
                float size = J.Num(run, "size"), tracking = J.Num(run, "tracking");
                foreach (char c in TmpBreaks(J.Str(run, "text", "")))
                {
                    if (c == '\n' || c == '\v')
                    {
                        EndParagraph();
                        position++;
                        paragraph = lineStart = wordStart = position;
                        tags[position] = "<align=justified>";
                        line = word = 0f;
                        inWord = false;
                        continue;
                    }
                    float advance = TryGetGlyph(font, c, out var m) ? (m.horizontalAdvance + tracking) * size : 0f;
                    if (c == ' ')
                    {
                        line += word + advance;
                        word = 0f;
                        inWord = false;
                    }
                    else
                    {
                        if (!inWord) wordStart = position;
                        inWord = true;
                        word += advance;
                        if (wordStart > lineStart && line + word > width * 1.05f)
                        {
                            lineStart = wordStart;
                            line = 0f;
                        }
                    }
                    position++;
                }
            }
            EndParagraph();
            return wrapped ? tags : null;
        }

        /// <summary>Effects of a TextMeshPro material grow with the letters, those in the design do not. Texts with several font sizes
        /// get the effects right for the average letter.</summary>
        private static float EffectSize(List<object> runs, float baseSize)
        {
            float sum = 0f;
            int letters = 0;
            foreach (var run in runs)
            {
                int count = (J.Str(run, "text", "") ?? "").Count(c => !char.IsWhiteSpace(c));
                letters += count;
                sum += count * J.Num(run, "size", baseSize);
            }
            return letters > 0 && sum > 0f ? sum / letters : baseSize;
        }

        /// <summary>Font size that decides where the first line of a frame lies. The line ends at a line break, or before the
        /// word that does not fit into the width.</summary>
        private float LargestSizeInFirstLine(List<object> runs, TMP_FontAsset baseFont, float width)
        {
            float line = 0f, word = 0f, largest = 0f, largestInWord = 0f;
            foreach (var run in runs)
            {
                if (!_fontCache.TryGetValue(J.Str(J.Obj(run, "font"), "ps", ""), out var font) || font == null) font = baseFont;
                float size = J.Num(run, "size"), tracking = J.Num(run, "tracking");
                foreach (char c in J.Str(run, "text", "") ?? "")
                {
                    if (c == '\n' || c == '\r' || c == (char)0x2028 || c == (char)0x2029)
                    {
                        largest = Mathf.Max(largest, largestInWord);
                        return largest > 0f ? largest : size; // an empty line has the size of its line break
                    }
                    float advance = TryGetGlyph(font, c, out var m) ? (m.horizontalAdvance + tracking) * size : 0f;
                    if (c == ' ')
                    {
                        largest = Mathf.Max(largest, largestInWord);
                        line += word + advance;
                        word = largestInWord = 0f;
                        continue;
                    }
                    word += advance;
                    if (largest > 0f && line + word > width) return largest;
                    largestInWord = Mathf.Max(largestInWord, size);
                }
            }
            return Mathf.Max(largest, largestInWord);
        }

        // the largest font size after the last line break, or the size of that break
        private static float SizeOfLastLine(List<object> runs)
        {
            float largest = 0f, atBreak = 0f;
            foreach (var run in runs)
            {
                float size = J.Num(run, "size");
                string text = TmpBreaks(J.Str(run, "text", ""));
                int end = text.LastIndexOfAny(new[] { '\n', '\v' });
                if (end >= 0)
                {
                    largest = 0f;
                    atBreak = size;
                }
                if (end + 1 < text.Length) largest = Mathf.Max(largest, size);
            }
            return largest > 0f ? largest : atBreak;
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
                    bool marked = J.Has(run, "highlight"); // it includes the space on both sides
                    if (!started && !marked) left += m.horizontalBearingX * size;
                    started = true;
                    right = marked ? 0f : (m.horizontalAdvance - m.horizontalBearingX - m.width) * size;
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

        // also in the fonts that TextMeshPro falls back to
        private bool TryGetGlyph(TMP_FontAsset font, char c, out UnityEngine.TextCore.GlyphMetrics metrics)
        {
            if (TryGetOwnGlyph(font, c, out metrics)) return true;
            if (font == null) return false;
            IEnumerable<TMP_FontAsset> fallbacks = font.fallbackFontAssetTable ?? new List<TMP_FontAsset>();
            // a new project has no settings until the "TMP Essential Resources" are imported
            if (TMP_Settings.instance != null) fallbacks = fallbacks.Concat(TMP_Settings.fallbackFontAssets ?? new List<TMP_FontAsset>()).Append(TMP_Settings.defaultFontAsset);
            foreach (var other in fallbacks)
                if (other != null && other != font && TryGetOwnGlyph(other, c, out metrics)) return true;
            return false;
        }

        // metrics in em; read from the source font, so that the atlas of a dynamic font asset does not change on import
        private bool TryGetOwnGlyph(TMP_FontAsset font, char c, out UnityEngine.TextCore.GlyphMetrics metrics)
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
            float spacing = (LineDistance(leading, size, ideal) / size - ideal) * 100f;
            return Mathf.Abs(spacing) < 0.1f ? 0f : spacing;
        }

        /// <summary>Distance in px from the line above to a line of the given font size.</summary>
        private static float LineDistance(object leading, float size, float ideal)
        {
            if (leading == null) return ideal * size;
            float relative = J.Num(leading, "relative", 1f), absolute = J.Num(leading, "absolute"), distance = J.Num(leading, "override");
            if (distance <= 0f)
            {
                switch (J.Str(leading, "type"))
                {
                    case "RelativeToHeight": distance = relative * size; break;
                    case "ExactlyAbsolute": distance = absolute; break;
                    case "AtLeastAbsolute": distance = Mathf.Max(ideal * size, absolute); break;
                    default: distance = relative * ideal * size; break;
                }
            }
            return distance > 0f ? distance : ideal * size;
        }

        /// <summary>Values of line-height tags for the lines of a text with several font sizes, or null if it needs none. Affinity
        /// counts the distance to a line from that line's size alone, TextMeshPro from the sizes of both lines. The tag replaces
        /// the font's line height; TextMeshPro adds the spacing of the component to it.</summary>
        private static List<string> LineHeights(List<object> runs, object leading, float baseSize, float ideal)
        {
            if (runs.All(r => Mathf.Abs(J.Num(r, "size", baseSize) - baseSize) <= 0.05f)) return null;
            var sizes = new List<float> { 0f }; // the largest of every line, or the size of the break of an empty one
            foreach (var run in runs)
            {
                float size = J.Num(run, "size", baseSize);
                foreach (char c in TmpBreaks(J.Str(run, "text", "")))
                {
                    if (c != '\n' && c != '\v') sizes[sizes.Count - 1] = Mathf.Max(sizes[sizes.Count - 1], size);
                    else
                    {
                        if (sizes[sizes.Count - 1] <= 0f) sizes[sizes.Count - 1] = size;
                        sizes.Add(0f);
                    }
                }
            }
            float component = LineDistance(leading, baseSize, ideal) - ideal * baseSize;
            return sizes.Select(size => (LineDistance(leading, size > 0f ? size : baseSize, ideal) - component).ToString("0.##", CultureInfo.InvariantCulture)).ToList();
        }

        /// <summary>Paragraphs end with a line feed. A line break inside a paragraph (U+2028) is a vertical tab in TextMeshPro,
        /// which adds no space between paragraphs there.</summary>
        private static string TmpBreaks(string text) =>
            (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace((char)0x2029, '\n').Replace((char)0x2028, '\v');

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
        internal static string BuildRichText(List<object> runs, float baseSize, float baseTracking, int baseWeight = 400, bool baseItalic = false, string baseColour = null, List<string> lineHeights = null, Dictionary<int, string> tagsAt = null)
        {
            var sb = new StringBuilder();
            int line = 0, position = 0; // in the whole text
            string lineHeight = null;
            foreach (var run in runs)
            {
                string text = TmpBreaks(J.Str(run, "text", ""));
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
                string highlight = J.Str(run, "highlight");
                if (highlight != null) sb.Append("<mark=").Append(highlight).Append('>');
                int start = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    string tags = null;
                    if (lineHeights != null && (text[i] == '\n' || text[i] == '\v') && ++line < lineHeights.Count && lineHeights[line] != lineHeight)
                    {
                        lineHeight = lineHeights[line];
                        tags = "<line-height=" + lineHeight + ">"; // counts from the next break on
                    }
                    if (tagsAt != null && tagsAt.TryGetValue(position + i, out string other)) tags += other;
                    if (tags == null) continue;
                    AppendText(sb, text.Substring(start, i - start));
                    start = i;
                    sb.Append(tags);
                }
                AppendText(sb, text.Substring(start));
                position += text.Length;
                if (highlight != null) sb.Append("</mark>");
                if (spaceTag) sb.Append("</cspace>");
                if (sizeTag) sb.Append("</size>");
                if (italicTag) sb.Append("</i>");
                if (weightTag) sb.Append("</font-weight>");
                if (colour != null) sb.Append("</color>");
            }
            return sb.ToString();
        }

        // only text that could be read as a tag needs protection
        private static void AppendText(StringBuilder sb, string text)
        {
            if (text.IndexOf('<') >= 0) sb.Append("<noparse>").Append(text.Replace("</noparse>", "</ noparse>")).Append("</noparse>");
            else sb.Append(text);
        }

        private static TextAlignmentOptions Alignment(string align, bool frame)
        {
            switch (align)
            {
                case "Centre": case "JustifyCentre": return frame ? TextAlignmentOptions.Top : TextAlignmentOptions.Midline;
                case "Right": case "JustifyRight": return frame ? TextAlignmentOptions.TopRight : TextAlignmentOptions.MidlineRight;
                case "JustifyAll": return frame ? TextAlignmentOptions.TopFlush : TextAlignmentOptions.MidlineFlush; // the last lines, too
                case "JustifyLeft": return frame ? TextAlignmentOptions.TopJustified : TextAlignmentOptions.MidlineJustified;
                default: return frame ? TextAlignmentOptions.TopLeft : TextAlignmentOptions.MidlineLeft;
            }
        }

        /// <summary>TMP SDF effects are expressed in atlas units. One screen pixel at fontSize corresponds to
        /// samplingPointSize / fontSize atlas texels, and the SDF range is GradientScale texels.</summary>
        private Material EffectMaterial(TMP_FontAsset font, float fontSize, List<object> effects, float rotation)
        {
            var key = new StringBuilder(font.name).Append('|').Append(fontSize.ToString("0.#", CultureInfo.InvariantCulture));
            foreach (var fx in effects)
            {
                key.Append('|').Append(J.Str(fx, "type")).Append(J.Num(fx, "radius")).Append(J.Num(fx, "offset")).Append(J.Str(fx, "colour")).Append(J.Num(fx, "opacity")).Append('~').Append(J.Num(fx, "near"));
                key.Append(J.Str(fx, "alignment"));
                if (J.Num(fx, "offset") != 0f) key.Append('@').Append(ShadowAngle(fx, rotation).ToString("0.###", CultureInfo.InvariantCulture));
            }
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
                        float angle = ShadowAngle(fx, rotation), offset = J.Num(fx, "offset");
                        float dx = Mathf.Cos(angle) * offset, dyDown = Mathf.Sin(angle) * offset;
                        float softness = Mathf.Clamp01(radius * pxToUnits), dilate = type == "OuterGlow" ? Mathf.Clamp01(radius * pxToUnits * 0.5f) : 0f;
                        if (J.Has(fx, "near")) colour.a = Mathf.Clamp01(J.Num(fx, "near") / UnderlayNear(softness, dilate, GlowReach * fontSize * pxToUnits));
                        m.EnableKeyword(ShaderUtilities.Keyword_Underlay);
                        m.SetColor(ShaderUtilities.ID_UnderlayColor, colour);
                        m.SetFloat(ShaderUtilities.ID_UnderlayOffsetX, Mathf.Clamp(dx * pxToUnits, -1f, 1f));
                        m.SetFloat(ShaderUtilities.ID_UnderlayOffsetY, Mathf.Clamp(-dyDown * pxToUnits, -1f, 1f));
                        m.SetFloat(ShaderUtilities.ID_UnderlaySoftness, softness);
                        m.SetFloat(ShaderUtilities.ID_UnderlayDilate, dilate);
                        underlayUsed = used = true;
                        break;
                    }
                    case "Outline":
                    {
                        float width = Mathf.Clamp01(radius * 0.5f * pxToUnits); // of one side: TextMeshPro draws it on both sides of the edge
                        m.SetColor(ShaderUtilities.ID_OutlineColor, colour);
                        m.SetFloat(ShaderUtilities.ID_OutlineWidth, width);
                        string side = J.Str(fx, "alignment");
                        if (side == "Outside") m.SetFloat(ShaderUtilities.ID_FaceDilate, width);
                        if (side == "Inside") m.SetFloat(ShaderUtilities.ID_FaceDilate, -width);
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

        // A shadow falls in the same direction however the text is turned, but the material turns with the text.
        private static float ShadowAngle(object effect, float rotation) => J.Num(effect, "angle") - rotation * Mathf.Deg2Rad;

        private const float GlowReach = 0.1f; // of the font size, as in the exporter

        /// <summary>Average opacity of an opaque TextMeshPro underlay between the edge of the letters and a distance (1 = the
        /// whole range of the font atlas).</summary>
        private static float UnderlayNear(float softness, float dilate, float reach)
        {
            float ratio = 1f / Mathf.Max(1f, softness + dilate); // TextMeshPro scales effects that do not fit into the atlas
            const int Steps = 32;
            float sum = 0f;
            for (int i = 0; i < Steps; i++)
            {
                float distance = (i + 0.5f) / Steps * reach;
                sum += distance < 1f ? Mathf.Clamp01((dilate * ratio - distance) / (2f * Mathf.Max(0.01f, softness * ratio)) + 0.5f) : 0f;
            }
            return Mathf.Max(0.01f, sum / Steps);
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
