using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>Imports the "Demo Screens" sample (an export of affinity/samples/create-demo-screen.js: one .affui per
    /// artboard) and checks every generated prefab against its .affui file.</summary>
    public class AffuiImporterTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterTests";

        private sealed class Screen
        {
            public string name;
            public GameObject prefab;
            public Dictionary<string, object> json;
            public Dictionary<string, AffinityNode> nodesById;
        }

        private readonly List<Screen> _screens = new List<Screen>();

        [OneTimeSetUp]
        public void ImportSample()
        {
            string source = Path.GetFullPath(SampleFolder);
            Assert.That(Directory.Exists(source), "sample folder not found: " + source);
            string lastImported = AffuiMenu.CopyBundle(source, TestRoot);
            Assert.That(lastImported, Is.Not.Null);

            foreach (string path in Directory.GetFiles(Path.GetDirectoryName(lastImported), "*.affui").OrderBy(p => p))
            {
                string assetPath = path.Replace('\\', '/');
                // pixels are compared here; AtlasTests check the compressed textures of the default settings
                var importer = (AffuiImporter)AssetImporter.GetAtPath(assetPath);
                importer.compression = TextureImporterCompression.Uncompressed;
                importer.reduceSmoothSprites = false;
                EditorUtility.SetDirty(importer); // otherwise the settings are not written
                importer.SaveAndReimport();
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(assetPath));
                Assert.That(prefab, Is.Not.Null, "the importer produced no prefab for " + assetPath);
                _screens.Add(new Screen
                {
                    name = Path.GetFileNameWithoutExtension(assetPath),
                    prefab = prefab,
                    json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(assetPath)),
                    nodesById = prefab.GetComponentsInChildren<AffinityNode>(true).Where(n => !string.IsNullOrEmpty(n.id)).ToDictionary(n => n.id),
                });
            }
        }

        [OneTimeTearDown]
        public void DeleteImportedSample()
        {
            AssetDatabase.DeleteAsset(TestRoot);
        }

        private static IEnumerable<Dictionary<string, object>> Elements(List<object> list)
        {
            foreach (var o in list)
            {
                var e = (Dictionary<string, object>)o;
                yield return e;
                var children = J.Arr(e, "children");
                if (children != null)
                    foreach (var c in Elements(children))
                        yield return c;
            }
        }

        private static IEnumerable<Dictionary<string, object>> Elements(Screen s) => Elements(J.Arr(s.json, "root"));
        private static IEnumerable<Dictionary<string, object>> ElementsOfKind(Screen s, string kind) => Elements(s).Where(e => J.Str(e, "kind") == kind);
        private Screen ScreenNamed(string name) => _screens.Single(s => s.name == name);

        private static string NormalizeLineBreaks(string s) =>
            s.Replace("\r\n", "\n").Replace('\r', '\n').Replace((char)0x2029, '\n').Replace((char)0x2028, '\n').TrimEnd('\n');

        [Test]
        public void Sample_HasOneScreenPerArtboard()
        {
            Assert.That(_screens.Select(s => s.name), Is.EquivalentTo(new[] { "DemoPopup", "DemoScreen" }));
            foreach (var s in _screens)
                Assert.That(J.Str(J.Obj(s.json, "source"), "artboard"), Is.EqualTo(s.name));
        }

        [Test]
        public void Sample_CoversEveryElementKind()
        {
            var all = _screens.SelectMany(Elements).ToList();
            Assert.That(all.Count(e => J.Str(e, "kind") == "text"), Is.GreaterThanOrEqualTo(6));
            Assert.That(all.Count(e => J.Str(e, "kind") == "group"), Is.GreaterThanOrEqualTo(2));
            var blends = all.Where(e => J.Str(e, "kind") == "bake").Select(e => J.Str(e, "blend")).ToList();
            Assert.That(blends, Does.Contain("Add"));
            Assert.That(blends, Does.Contain("Multiply"));
        }

        [Test]
        public void FullScreens_StretchToTheirParent_PopupsKeepTheirSize()
        {
            foreach (var s in _screens)
            {
                var screen = J.Obj(s.json, "screen");
                var design = new Vector2(J.Num(screen, "width"), J.Num(screen, "height"));
                Assert.That(J.Bool(screen, "fill"), Is.EqualTo(s.name == "DemoScreen"), s.name);
                var expected = J.Bool(screen, "fill") ? new Vector2(2340, 1080) : design;
                using (var layout = new LaidOut(s, new Vector2(2340, 1080)))
                    AssertRect(layout.Root, new Rect((new Vector2(2340, 1080) - expected) * 0.5f, expected), s.name);
            }
        }

        [Test]
        public void Elements_LieInsideTheirScreen()
        {
            // artboard screens use coordinates relative to the artboard, not to the spread
            foreach (var s in _screens)
            {
                var screen = J.Obj(s.json, "screen");
                float w = J.Num(screen, "width"), h = J.Num(screen, "height");
                foreach (var e in Elements(s))
                {
                    var r = J.Obj(e, "rect");
                    Assert.That(J.Num(r, "x"), Is.InRange(-200f, w), $"{s.name}/{J.Str(e, "name")}");
                    Assert.That(J.Num(r, "y"), Is.InRange(-200f, h), $"{s.name}/{J.Str(e, "name")}");
                }
            }
        }

        [Test]
        public void EveryElement_HasAnAffinityNodeWithItsId()
        {
            var allIds = _screens.SelectMany(s => Elements(s).Select(e => J.Str(e, "id"))).ToList();
            Assert.That(allIds, Is.Not.Empty);
            Assert.That(allIds, Is.Unique, "ids must be unique across the screens of a document");
            foreach (var s in _screens)
                foreach (var e in Elements(s))
                    Assert.That(s.nodesById.ContainsKey(J.Str(e, "id")), $"{s.name}: no AffinityNode with id {J.Str(e, "id")}");
        }

        [Test]
        public void TextElements_BecomeTextMeshPro_WithTheSameText()
        {
            foreach (var s in _screens)
                foreach (var e in ElementsOfKind(s, "text"))
                {
                    var tmp = s.nodesById[J.Str(e, "id")].GetComponent<TextMeshProUGUI>();
                    Assert.That(tmp, Is.Not.Null, $"{s.name}/{J.Str(e, "name")}: no TextMeshProUGUI");
                    string plain = Regex.Replace(tmp.text, "<[^>]+>", "");
                    Assert.That(NormalizeLineBreaks(plain), Is.EqualTo(NormalizeLineBreaks(J.Str(e, "text"))), J.Str(e, "name"));
                    var firstRun = J.Arr(e, "runs").First();
                    Assert.That(tmp.fontSize, Is.EqualTo(J.Num(firstRun, "size")).Within(0.01f), J.Str(e, "name"));
                }
        }

        [Test]
        public void Runs_OfAnotherWeightOrStyle_UseRichTextTags()
        {
            var body = ScreenNamed("DemoPopup");
            var element = ElementsOfKind(body, "text").Single(e => J.Str(e, "name") == "Popup body");
            string text = body.nodesById[J.Str(element, "id")].GetComponent<TextMeshProUGUI>().text;
            // other tags (<size>, <cspace>) may sit between the style tag and the text
            Assert.That(Regex.IsMatch(text, "<font-weight=700>(<[^>]+>)*on"), text);
            Assert.That(Regex.IsMatch(text, "<i>(<[^>]+>)*after a restart"), text);
            Assert.That(Regex.IsMatch(text, "<font-weight=[0-9]+>(<[^>]+>)*Sound effects"), Is.False, "regular runs need no weight tag");
        }

        [Test]
        public void Elements_LieWhereTheyAreInTheDesign()
        {
            foreach (var s in _screens)
                using (var layout = new LaidOut(s, DesignSize(s)))
                    foreach (var e in Elements(s))
                    {
                        string label = $"{s.name}/{J.Str(e, "name")}";
                        var expected = DesignRect(e);
                        var actual = layout.RectOf(e);
                        if (J.Str(e, "kind") != "bake")
                        {
                            AssertRect(actual, expected, label);
                            continue;
                        }
                        if (J.Str(J.Obj(e, "fill"), "from") == "radial") continue; // centred on the shape (ControlTests)
                        // transparent borders are cut off, so a sprite can be smaller than its rect in the file
                        Assert.That(actual.xMin, Is.GreaterThanOrEqualTo(expected.xMin - 0.01f), label);
                        Assert.That(actual.yMin, Is.GreaterThanOrEqualTo(expected.yMin - 0.01f), label);
                        Assert.That(actual.xMax, Is.LessThanOrEqualTo(expected.xMax + 0.01f), label);
                        Assert.That(actual.yMax, Is.LessThanOrEqualTo(expected.yMax + 0.01f), label);
                    }
        }

        [TestCase(2340, 1080)] // a wide phone
        [TestCase(1920, 1440)] // 4:3
        public void Elements_FollowTheEdges_OnAScreenOfOtherProportions(int width, int height)
        {
            var s = ScreenNamed("DemoScreen");
            var design = DesignSize(s);
            var extra = new Vector2(width, height) - design;
            using (var before = new LaidOut(s, design))
            using (var after = new LaidOut(s, new Vector2(width, height)))
            {
                // 0 = stays at the left / top, 0.5 = in the middle, 1 = at the right / bottom
                foreach (var (name, x, y) in new[]
                {
                    ("Coins", 0f, 0f), ("Coins amount", 0f, 0f), ("Menu button", 1f, 0f), ("Corner left", 0f, 1f), ("Footer + Corner right", 1f, 1f),
                    ("Title", 0.5f, 0.5f), ("Body", 0.5f, 0.5f), ("Button", 0.5f, 0.5f), ("Button label", 0.5f, 0.5f), ("Panel shade", 0.5f, 0.5f), ("Badge", 0.5f, 0.5f),
                })
                {
                    var e = ElementNamed(s, name);
                    var expected = before.RectOf(e);
                    expected.position += new Vector2(extra.x * x, extra.y * y);
                    AssertRect(after.RectOf(e), expected, name);
                }

                // [stretch:x]: the margins to both sides stay
                var bar = before.RectOf(ElementNamed(s, "Bottom bar"));
                AssertRect(after.RectOf(ElementNamed(s, "Bottom bar")), new Rect(bar.x, bar.y + extra.y, bar.width + extra.x, bar.height), "Bottom bar");
            }
        }

        [TestCase(2340, 1080)]
        [TestCase(1920, 1440)]
        public void Background_CoversTheScreen_AndKeepsItsProportions(int width, int height)
        {
            var s = ScreenNamed("DemoScreen");
            using (var layout = new LaidOut(s, new Vector2(width, height)))
            {
                var r = layout.RectOf(ElementNamed(s, "Background"));
                float scale = Mathf.Max(width / 1920f, height / 1080f);
                var size = new Vector2(1920, 1080) * scale;
                AssertRect(r, new Rect((new Vector2(width, height) - size) * 0.5f, size), "Background");
            }
        }

        [Test]
        public void SpriteBakedWithTheBackground_ShowsOnlyWhatLiesOnIt()
        {
            var s = ScreenNamed("DemoScreen");
            var e = ElementsOfKind(s, "bake").Single(b => J.Str(b, "background") != null);
            Assert.That(DesignRect(e).size, Is.EqualTo(DesignSize(s)), "the file has a render of the whole screen");
            var tex = AtlasTests.Read(s.nodesById[J.Str(e, "id")].GetComponent<Image>().sprite);
            Assert.That(tex.width, Is.LessThan(1400), "trimmed to the panel, its shadow and the light");
            var pixels = tex.px;
            Assert.That(pixels[0].a, Is.LessThan(32), "the corner shows only the background");
            Assert.That(pixels[tex.height / 2 * tex.width + tex.width / 2].a, Is.EqualTo(255), "the panel is kept");
        }

        [Test]
        public void Panels_AreSliced_AndDrawTheOriginalPicture()
        {
            var sliced = new List<string>();
            foreach (var s in _screens)
                foreach (var e in ElementsOfKind(s, "bake"))
                {
                    var rt = (RectTransform)s.nodesById[J.Str(e, "id")].transform;
                    var image = rt.GetComponent<Image>();
                    var sprite = image.sprite;
                    if (J.Obj(e, "fill") != null) continue; // bars are never sliced (ControlTests)
                    Assert.That(image.type, Is.EqualTo(sprite.border == Vector4.zero ? Image.Type.Simple : Image.Type.Sliced), rt.name);
                    if (image.type != Image.Type.Sliced) continue;
                    sliced.Add(rt.name);

                    var original = new Texture2D(2, 2);
                    original.LoadImage(File.ReadAllBytes(Path.Combine(Path.GetFullPath(SampleFolder), s.name + "_assets~", J.Str(e, "image"))));
                    var full = DesignRect(e);
                    // the part of the PNG inside the trimmed transparent borders
                    using (var layout = new LaidOut(s, DesignSize(s)))
                    {
                        var r = layout.RectOf(e);
                        int w = Mathf.RoundToInt(r.width), h = Mathf.RoundToInt(r.height);
                        int x0 = Mathf.RoundToInt(r.x - full.x), y0 = Mathf.RoundToInt(full.yMax - r.yMax);
                        var expected = original.GetPixels32();
                        var actual = SpriteSlicerTests.Expand(AtlasTests.Read(sprite), sprite.border, w, h);
                        for (int y = 0; y < h; y++)
                            for (int x = 0; x < w; x++)
                            {
                                Color32 a = actual[y * w + x], b = expected[(y0 + y) * original.width + x0 + x];
                                if (Mathf.Abs(a.a - b.a) > 1 || Mathf.Abs(a.r * a.a - b.r * b.a) > 255 || Mathf.Abs(a.g * a.a - b.g * b.a) > 255 || Mathf.Abs(a.b * a.a - b.b * b.a) > 255)
                                    Assert.Fail($"{rt.name}: {a} instead of {b} at {x}, {y} of {w} x {h}");
                            }
                    }
                    Object.DestroyImmediate(original);
                }
            Assert.That(sliced.Distinct(), Is.EquivalentTo(new[] { "Reward background", "Panel shade", "Button background", "Coins background + Coin", "Bottom bar", "Slot 1", "Slot 2", "Slot 3", "Popup panel", "OK button background" }));
        }

        [Test]
        public void GivenSliceBorders_CountFromTheShape_NotFromItsShadow()
        {
            var s = ScreenNamed("DemoPopup");
            var e = ElementNamed(s, "Popup panel"); // [9slice:28], a shape of 800 x 460 at 80, 70
            var sprite = s.nodesById[J.Str(e, "id")].GetComponent<Image>().sprite;
            using (var layout = new LaidOut(s, DesignSize(s)))
            {
                var r = layout.RectOf(e);
                Assert.That(r.x + sprite.border.x, Is.EqualTo(80 + 28).Within(0.6f));
                Assert.That(r.yMax - sprite.border.y, Is.EqualTo(70 + 460 - 28).Within(0.6f));
                Assert.That(r.xMax - sprite.border.z, Is.EqualTo(80 + 800 - 28).Within(0.6f));
                Assert.That(r.y + sprite.border.w, Is.EqualTo(70 + 28).Within(0.6f));
            }
        }

        private Dictionary<string, object> ElementNamed(Screen s, string name) => Elements(s).Single(e => J.Str(e, "name") == name);
        private static Vector2 DesignSize(Screen s) => new Vector2(J.Num(J.Obj(s.json, "screen"), "width"), J.Num(J.Obj(s.json, "screen"), "height"));

        private static Rect DesignRect(object element)
        {
            var r = J.Obj(element, "rect");
            return new Rect(J.Num(r, "x"), J.Num(r, "y"), J.Num(r, "w"), J.Num(r, "h"));
        }

        private static void AssertRect(Rect actual, Rect expected, string label)
        {
            const float tolerance = 0.05f;
            Assert.That(actual.x, Is.EqualTo(expected.x).Within(tolerance), $"{label}: {actual}, expected {expected}");
            Assert.That(actual.y, Is.EqualTo(expected.y).Within(tolerance), $"{label}: {actual}, expected {expected}");
            Assert.That(actual.width, Is.EqualTo(expected.width).Within(tolerance), $"{label}: {actual}, expected {expected}");
            Assert.That(actual.height, Is.EqualTo(expected.height).Within(tolerance), $"{label}: {actual}, expected {expected}");
        }

        /// <summary>An instance of a screen's prefab in a parent of the given size; rects are in the parent, Y down.</summary>
        private sealed class LaidOut : System.IDisposable
        {
            private readonly RectTransform _parent;
            private readonly Dictionary<string, RectTransform> _byId;
            private readonly RectTransform _root;

            public LaidOut(Screen s, Vector2 size)
            {
                // world space: the canvas keeps the size it is given
                var canvas = new GameObject("Parent", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
                canvas.renderMode = RenderMode.WorldSpace;
                _parent = (RectTransform)canvas.transform;
                _parent.sizeDelta = size;
                _root = (RectTransform)((GameObject)PrefabUtility.InstantiatePrefab(s.prefab, _parent)).transform;
                _byId = _root.GetComponentsInChildren<AffinityNode>(true).ToDictionary(n => n.id, n => (RectTransform)n.transform);
            }

            public RectTransform Find(object element) => _byId[J.Str(element, "id")];
            public Rect Root => RectOf(_root);
            public Rect RectOf(object element) => RectOf(_byId[J.Str(element, "id")]);

            private Rect RectOf(RectTransform t)
            {
                var corners = new Vector3[4];
                t.GetWorldCorners(corners);
                Vector2 min = _parent.InverseTransformPoint(corners[0]), max = _parent.InverseTransformPoint(corners[2]);
                return new Rect(min.x - _parent.rect.xMin, _parent.rect.yMax - max.y, max.x - min.x, max.y - min.y);
            }

            public void Dispose() => Object.DestroyImmediate(_parent.gameObject);
        }

        [Test]
        public void TextOfOneStyle_NeedsNoTags_SoCodeCanReplaceIt()
        {
            var s = ScreenNamed("DemoScreen");
            var title = s.nodesById[J.Str(ElementNamed(s, "Title"), "id")].GetComponent<TextMeshProUGUI>();
            Assert.That(title.text, Is.EqualTo("DEMO SCREEN"));
            Assert.That((Color32)title.color, Is.EqualTo(new Color32(255, 244, 214, 255)));
        }

        [Test]
        public void GradientText_StaysLive_WithTheGradientOnItsRect()
        {
            var s = ScreenNamed("DemoScreen");
            var e = ElementNamed(s, "Subtitle");
            using (var layout = new LaidOut(s, DesignSize(s)))
            {
                var tmp = layout.Find(e).GetComponent<TextMeshProUGUI>();
                Assert.That(tmp.text, Is.EqualTo("exported from Affinity"));
                Assert.That((Color32)tmp.color, Is.EqualTo(new Color32(255, 255, 255, 255)), "the ramp has all colours");
                var material = tmp.fontSharedMaterial;
                Assert.That(material.IsKeywordEnabled("AFFINITY_GRADIENT"));

                // the ramp has the colours of the file
                var ramp = (Texture2D)material.GetTexture("_AffinityRamp");
                var stops = J.Arr(J.Obj(e, "gradient"), "stops");
                foreach (var (stop, texel) in new[] { (stops.First(), 0), (stops.Last(), ramp.width - 1) })
                {
                    ColorUtility.TryParseHtmlString(J.Str(stop, "colour"), out var expected);
                    Color32 a = ramp.GetPixels32()[texel], b = expected;
                    Assert.That(Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b), Is.LessThanOrEqualTo(3), $"{a}, expected {b}");
                }

                // code replaces the text: vertices still get their place on the rect's gradient
                var gradient = tmp.GetComponent<AffinityTextGradient>();
                foreach (string text in new[] { tmp.text, "7" })
                {
                    tmp.text = text;
                    tmp.ForceMeshUpdate(true, true);
                    var info = tmp.textInfo;
                    var first = info.characterInfo[0];
                    var rect = tmp.rectTransform.rect;
                    for (int v = first.vertexIndex; v < first.vertexIndex + 4; v++)
                    {
                        Vector2 p = info.meshInfo[0].vertices[v];
                        var fromTopLeft = new Vector2(p.x - rect.xMin, rect.yMax - p.y);
                        var axis = gradient.to - gradient.from;
                        float expected = Vector2.Dot(fromTopLeft - gradient.from, axis) / axis.sqrMagnitude;
                        Assert.That(tmp.mesh.uv2[v].x, Is.EqualTo(expected).Within(0.001f), $"\"{text}\", vertex {v}");
                    }
                    Assert.That(tmp.mesh.uv2[first.vertexIndex].x, Is.Not.EqualTo(tmp.mesh.uv2[first.vertexIndex + 1].x).Within(0.1f), "the gradient runs from top to bottom");
                }
            }
        }

        [Test]
        public void ArtText_PutsItsVisibleGlyphsOnTheRect()
        {
            // the rect from Affinity starts at the first visible pixel, TMP starts a line with the glyph's side bearing
            var s = ScreenNamed("DemoScreen");
            using (var layout = new LaidOut(s, DesignSize(s)))
            {
                var tmp = layout.Find(ElementNamed(s, "Coins amount")).GetComponent<TextMeshProUGUI>(); // left-aligned
                tmp.ForceMeshUpdate(true, true);
                var first = tmp.textInfo.characterInfo[0];
                float bearing = first.textElement.glyph.metrics.horizontalBearingX * first.scale;
                Assert.That(bearing, Is.GreaterThan(0.1f), "the test needs a glyph with blank space before it");
                Assert.That(first.origin + bearing, Is.EqualTo(tmp.rectTransform.rect.xMin).Within(0.3f));
            }
        }

        [TestCase("RelativeToIdeal", 1f, 0f, 0f, 0f)]
        [TestCase("RelativeToIdeal", 1.5f, 0f, 0f, 60f)] // half of the ideal 1.2 em more
        [TestCase("RelativeToHeight", 1f, 0f, 0f, -20f)]
        [TestCase("ExactlyAbsolute", 1f, 50f, 0f, 5f)] // lines of 50 px at a size of 40 px
        [TestCase("AtLeastAbsolute", 1f, 20f, 0f, 0f)]
        [TestCase("RelativeToIdeal", 1f, 0f, 40f, -20f)] // set on the characters
        public void Leading_BecomesLineSpacing(string type, float relative, float absolute, float lines, float expected)
        {
            var leading = new Dictionary<string, object> { { "type", type }, { "relative", (double)relative }, { "absolute", (double)absolute } };
            if (lines > 0f) leading["override"] = (double)lines;
            Assert.That(AffuiImporter.LineSpacing(leading, 40f, 1.2f), Is.EqualTo(expected).Within(0.01f));
        }

        [Test]
        public void SplitGroup_HasAnObjectPerLayer()
        {
            var s = ScreenNamed("DemoScreen");
            var slots = s.nodesById[J.Str(ElementNamed(s, "Slots"), "id")].transform;
            Assert.That(slots.Cast<Transform>().Select(t => t.name), Is.EqualTo(new[] { "Slot 1", "Slot 2", "Slot 3" }));
            Assert.That(slots.GetComponentsInChildren<Image>().Length, Is.EqualTo(3));
        }

        [Test]
        public void BakedElements_BecomeImages_WithTheBlendMaterial()
        {
            foreach (var s in _screens)
                foreach (var e in ElementsOfKind(s, "bake"))
                {
                    string label = $"{s.name}/{J.Str(e, "name")}";
                    var image = s.nodesById[J.Str(e, "id")].GetComponent<Image>();
                    Assert.That(image, Is.Not.Null, label + ": no Image");
                    Assert.That(image.sprite, Is.Not.Null, label + ": no sprite");
                    Assert.That(image.material.shader.name, Is.EqualTo("Affinity UI Exporter/Blend"), label);

                    var m = image.material;
                    switch (J.Str(e, "blend"))
                    {
                        case "Add":
                            Assert.That((int)m.GetFloat("_DstBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.One), label);
                            break;
                        case "Multiply":
                            Assert.That((int)m.GetFloat("_SrcBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.DstColor), label);
                            break;
                        case "Normal":
                            Assert.That((int)m.GetFloat("_DstBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha), label);
                            break;
                    }
                }
        }

        [Test]
        public void ArtboardFill_IsTheBottomLayer()
        {
            var popup = ScreenNamed("DemoPopup");
            var first = (Dictionary<string, object>)J.Arr(popup.json, "root").First();
            Assert.That(J.Str(first, "kind"), Is.EqualTo("bake"));
            Assert.That(J.Str(first, "name"), Does.EndWith("background"));
            var bottom = popup.prefab.transform.Cast<Transform>().First(t => t.GetComponent<AffinityNode>() != null);
            Assert.That(bottom.GetComponent<AffinityNode>().id, Is.EqualTo(J.Str(first, "id")));
        }

        [Test]
        public void Groups_KeepTheirChildrenInOrder()
        {
            foreach (var s in _screens)
                foreach (var e in ElementsOfKind(s, "group"))
                {
                    var t = s.nodesById[J.Str(e, "id")].transform;
                    var expected = J.Arr(e, "children").Select(c => J.Str(c, "id")).ToList();
                    var actual = t.Cast<Transform>().Select(c => c.GetComponent<AffinityNode>()?.id).Where(id => id != null).ToList();
                    Assert.That(actual, Is.EqualTo(expected), $"{s.name}/{J.Str(e, "name")}");
                }
        }

        [Test]
        public void AllObjects_AreOnTheUILayer()
        {
            foreach (var s in _screens)
                foreach (var t in s.prefab.GetComponentsInChildren<Transform>(true))
                    Assert.That(t.gameObject.layer, Is.EqualTo(5), $"{s.name}/{t.name}");
        }

        [Test]
        public void MockUp_IsAnInactiveEditorOnlyChild()
        {
            var screen = ScreenNamed("DemoScreen");
            Assert.That(J.Arr(screen.json, "mocks"), Is.Not.Empty);
            var mock = screen.prefab.transform.Find("_Mockup (editor only)");
            Assert.That(mock, Is.Not.Null);
            Assert.That(mock.gameObject.activeSelf, Is.False);
            Assert.That(mock.gameObject.CompareTag("EditorOnly"), Is.True);
        }
    }
}
