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
        public void Root_HasScreenSize()
        {
            foreach (var s in _screens)
            {
                var screen = J.Obj(s.json, "screen");
                var size = ((RectTransform)s.prefab.transform).sizeDelta;
                Assert.That(size.x, Is.EqualTo(J.Num(screen, "width")).Within(0.01f), s.name);
                Assert.That(size.y, Is.EqualTo(J.Num(screen, "height")).Within(0.01f), s.name);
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
            Assert.That(Regex.IsMatch(text, "<font-weight=700>(<[^>]+>)*<noparse>on"), text);
            Assert.That(Regex.IsMatch(text, "<i>(<[^>]+>)*<noparse>after a restart"), text);
            Assert.That(Regex.IsMatch(text, "<font-weight=[0-9]+>(<[^>]+>)*<noparse>Sound effects"), Is.False, "regular runs need no weight tag");
        }

        [Test]
        public void TextElements_FollowTheDocumentLayout()
        {
            foreach (var s in _screens)
                foreach (var e in ElementsOfKind(s, "text"))
                {
                    var rt = (RectTransform)s.nodesById[J.Str(e, "id")].transform;
                    var parent = rt.parent.GetComponent<AffinityNode>();
                    Vector2 origin = Vector2.zero;
                    if (parent != null && parent.kind == "group")
                    {
                        var gr = J.Obj(Elements(s).First(g => J.Str(g, "id") == parent.id), "rect");
                        origin = new Vector2(J.Num(gr, "x"), J.Num(gr, "y"));
                    }
                    var r = J.Obj(e, "rect");
                    string label = $"{s.name}/{J.Str(e, "name")}";
                    Assert.That(rt.anchoredPosition.x, Is.EqualTo(J.Num(r, "x") - origin.x).Within(0.01f), label);
                    Assert.That(rt.anchoredPosition.y, Is.EqualTo(-(J.Num(r, "y") - origin.y)).Within(0.01f), label);
                    Assert.That(rt.sizeDelta.x, Is.EqualTo(J.Num(r, "w")).Within(0.01f), label);
                    Assert.That(rt.sizeDelta.y, Is.EqualTo(J.Num(r, "h")).Within(0.01f), label);
                }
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
