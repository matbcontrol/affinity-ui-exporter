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
    /// <summary>Imports the "Demo Screen" sample (an export of affinity/samples/create-demo-screen.js) and checks the
    /// generated prefab against its .affui file.</summary>
    public class AffuiImporterTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/DemoScreen";
        private const string TestRoot = "Assets/__AffinityUIExporterTests";

        private GameObject _prefab;
        private Dictionary<string, object> _json;
        private Dictionary<string, AffinityNode> _nodesById;

        [OneTimeSetUp]
        public void ImportSample()
        {
            string source = Path.GetFullPath(SampleFolder);
            Assert.That(Directory.Exists(source), "sample folder not found: " + source);
            string affuiPath = AffuiMenu.CopyBundle(source, TestRoot);
            Assert.That(affuiPath, Is.Not.Null);

            _prefab = AssetDatabase.LoadAssetAtPath<GameObject>(affuiPath);
            Assert.That(_prefab, Is.Not.Null, "the importer produced no prefab");
            _json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(affuiPath));
            _nodesById = _prefab.GetComponentsInChildren<AffinityNode>(true)
                .Where(n => !string.IsNullOrEmpty(n.id))
                .ToDictionary(n => n.id);
        }

        [OneTimeTearDown]
        public void DeleteImportedSample()
        {
            AssetDatabase.DeleteAsset(TestRoot);
        }

        private IEnumerable<Dictionary<string, object>> Elements(List<object> list = null)
        {
            foreach (var o in list ?? J.Arr(_json, "root"))
            {
                var e = (Dictionary<string, object>)o;
                yield return e;
                var children = J.Arr(e, "children");
                if (children != null)
                    foreach (var c in Elements(children))
                        yield return c;
            }
        }

        private IEnumerable<Dictionary<string, object>> ElementsOfKind(string kind) => Elements().Where(e => J.Str(e, "kind") == kind);

        private static string NormalizeLineBreaks(string s) =>
            s.Replace("\r\n", "\n").Replace('\r', '\n').Replace((char)0x2029, '\n').Replace((char)0x2028, '\n').TrimEnd('\n');

        [Test]
        public void Root_HasScreenSize()
        {
            var screen = J.Obj(_json, "screen");
            var size = ((RectTransform)_prefab.transform).sizeDelta;
            Assert.That(size.x, Is.EqualTo(J.Num(screen, "width")).Within(0.01f));
            Assert.That(size.y, Is.EqualTo(J.Num(screen, "height")).Within(0.01f));
        }

        [Test]
        public void EveryElement_HasAnAffinityNodeWithItsId()
        {
            var ids = Elements().Select(e => J.Str(e, "id")).ToList();
            Assert.That(ids, Is.Not.Empty);
            Assert.That(ids, Is.Unique);
            foreach (var id in ids)
                Assert.That(_nodesById.ContainsKey(id), $"no AffinityNode with id {id}");
        }

        [Test]
        public void Sample_CoversEveryElementKind()
        {
            Assert.That(ElementsOfKind("text").Count(), Is.GreaterThanOrEqualTo(3));
            Assert.That(ElementsOfKind("bake").Count(), Is.GreaterThanOrEqualTo(5));
            Assert.That(ElementsOfKind("group").Count(), Is.GreaterThanOrEqualTo(1));
            var blends = ElementsOfKind("bake").Select(e => J.Str(e, "blend")).ToList();
            Assert.That(blends, Does.Contain("Add"));
            Assert.That(blends, Does.Contain("Multiply"));
        }

        [Test]
        public void TextElements_BecomeTextMeshPro_WithTheSameText()
        {
            foreach (var e in ElementsOfKind("text"))
            {
                var tmp = _nodesById[J.Str(e, "id")].GetComponent<TextMeshProUGUI>();
                Assert.That(tmp, Is.Not.Null, $"{J.Str(e, "name")}: no TextMeshProUGUI");
                string plain = Regex.Replace(tmp.text, "<[^>]+>", "");
                Assert.That(NormalizeLineBreaks(plain), Is.EqualTo(NormalizeLineBreaks(J.Str(e, "text"))), J.Str(e, "name"));
                var firstRun = J.Arr(e, "runs").First();
                Assert.That(tmp.fontSize, Is.EqualTo(J.Num(firstRun, "size")).Within(0.01f), J.Str(e, "name"));
            }
        }

        [Test]
        public void TextElements_FollowTheDocumentLayout()
        {
            foreach (var e in ElementsOfKind("text"))
            {
                var rt = (RectTransform)_nodesById[J.Str(e, "id")].transform;
                var parent = rt.parent.GetComponent<AffinityNode>();
                Vector2 origin = Vector2.zero;
                if (parent != null && parent.kind == "group")
                {
                    var group = Elements().First(g => J.Str(g, "id") == parent.id);
                    var gr = J.Obj(group, "rect");
                    origin = new Vector2(J.Num(gr, "x"), J.Num(gr, "y"));
                }
                var r = J.Obj(e, "rect");
                Assert.That(rt.anchoredPosition.x, Is.EqualTo(J.Num(r, "x") - origin.x).Within(0.01f), J.Str(e, "name"));
                Assert.That(rt.anchoredPosition.y, Is.EqualTo(-(J.Num(r, "y") - origin.y)).Within(0.01f), J.Str(e, "name"));
                Assert.That(rt.sizeDelta.x, Is.EqualTo(J.Num(r, "w")).Within(0.01f), J.Str(e, "name"));
                Assert.That(rt.sizeDelta.y, Is.EqualTo(J.Num(r, "h")).Within(0.01f), J.Str(e, "name"));
            }
        }

        [Test]
        public void BakedElements_BecomeImages_WithTheBlendMaterial()
        {
            foreach (var e in ElementsOfKind("bake"))
            {
                var image = _nodesById[J.Str(e, "id")].GetComponent<Image>();
                Assert.That(image, Is.Not.Null, $"{J.Str(e, "name")}: no Image");
                Assert.That(image.sprite, Is.Not.Null, $"{J.Str(e, "name")}: no sprite");
                Assert.That(image.material.shader.name, Is.EqualTo("Affinity UI Exporter/Blend"), J.Str(e, "name"));

                var m = image.material;
                switch (J.Str(e, "blend"))
                {
                    case "Add":
                        Assert.That((int)m.GetFloat("_DstBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.One));
                        break;
                    case "Multiply":
                        Assert.That((int)m.GetFloat("_SrcBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.DstColor));
                        break;
                    case "Normal":
                        Assert.That((int)m.GetFloat("_DstBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
                        break;
                }
            }
        }

        [Test]
        public void Groups_KeepTheirChildrenInOrder()
        {
            foreach (var e in ElementsOfKind("group"))
            {
                var t = _nodesById[J.Str(e, "id")].transform;
                var expected = J.Arr(e, "children").Select(c => J.Str(c, "id")).ToList();
                var actual = t.Cast<Transform>().Select(c => c.GetComponent<AffinityNode>()?.id).Where(id => id != null).ToList();
                Assert.That(actual, Is.EqualTo(expected), J.Str(e, "name"));
            }
        }

        [Test]
        public void AllObjects_AreOnTheUILayer()
        {
            foreach (var t in _prefab.GetComponentsInChildren<Transform>(true))
                Assert.That(t.gameObject.layer, Is.EqualTo(5), t.name);
        }

        [Test]
        public void MockUp_IsAnInactiveEditorOnlyChild()
        {
            Assert.That(J.Arr(_json, "mocks"), Is.Not.Empty);
            var mock = _prefab.transform.Find("_Mockup (editor only)");
            Assert.That(mock, Is.Not.Null);
            Assert.That(mock.gameObject.activeSelf, Is.False);
            Assert.That(mock.gameObject.CompareTag("EditorOnly"), Is.True);
        }
    }
}
