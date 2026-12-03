using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>The promise of the workflow: programmers work in a Prefab Variant of the imported prefab, the designer
    /// exports again, and the programmer's changes stay on the same elements (matched by AffinityNode.id) while the
    /// designer's changes come through. The test makes a variant of the DemoScreen sample with typical programmer
    /// changes, then edits the .affui the way a new export would (rename, reorder, regroup, new text, removed layer) and
    /// reimports it.</summary>
    public class ReimportTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterReimportTests";

        private string _affuiPath;
        private string _variantPath;
        private readonly Dictionary<string, string> _ids = new Dictionary<string, string>(); // element name -> id
        private readonly HashSet<string> _hidden = new HashSet<string>(); // ids of layers that are hidden in the design

        private static readonly Color ProgrammerColour = new Color(0.1f, 0.9f, 0.3f, 1f);
        private const float ProgrammerFontSize = 51f;
        private const string ChangedBodyText = "New text from the designer.";

        [OneTimeSetUp]
        public void MakeVariantThenReexport()
        {
            string last = AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot);
            _affuiPath = Path.Combine(Path.GetDirectoryName(last), "DemoScreen.affui").Replace('\\', '/');
            var json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(_affuiPath));
            foreach (var e in Elements(J.Arr(json, "root")))
            {
                _ids[J.Str(e, "name")] = J.Str(e, "id");
                if (J.Bool(e, "hidden")) _hidden.Add(J.Str(e, "id"));
            }

            // ---- programmer: a variant with typical changes
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath));
            Assert.That(prefab, Is.Not.Null, "no prefab next to " + _affuiPath);
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            Node(instance, "Title").GetComponent<TextMeshProUGUI>().color = ProgrammerColour;   // layer the designer renames
            Node(instance, "Button").gameObject.AddComponent<LayoutElement>();                   // added component
            var child = new GameObject("Programmer child", typeof(RectTransform));             // added child object
            child.transform.SetParent(Node(instance, "Body").transform, false);
            Node(instance, "Panel shade").GetComponent<Image>().raycastTarget = true;           // layer the designer regroups
            Node(instance, "Button label").GetComponent<TextMeshProUGUI>().fontSize = ProgrammerFontSize; // unchanged layer
            Node(instance, "Title spark").gameObject.SetActive(false);                          // layer the designer moves
            _variantPath = TestRoot + "/DemoScreen Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, _variantPath);
            Object.DestroyImmediate(instance);

            // ---- designer: a new export with changes
            var root = J.Arr(json, "root");
            Find(root, "Title")["name"] = "Heading";                                             // renamed layer
            var body = Find(root, "Body");
            body["text"] = ChangedBodyText;                                                      // new text
            body["runs"] = new List<object> { J.Arr(body, "runs").First() };
            ((Dictionary<string, object>)J.Arr(body, "runs")[0])["text"] = ChangedBodyText;
            root.Remove(Find(root, "Subtitle"));                                                 // removed layer
            var spark = Find(root, "Title spark");                                               // reordered: spark below the title
            root.Remove(spark);
            root.Insert(root.IndexOf(Find(root, "Heading")), spark);
            var shade = Find(root, "Panel shade");                                               // regrouped: into the button group
            root.Remove(shade);
            J.Arr(Find(root, "Button"), "children").Insert(0, shade);
            ((Dictionary<string, object>)J.Arr(Find(root, "Button label"), "runs")[0])["tracking"] = 0.45; // new tracking
            Find(root, "Coins amount").Remove("gradient");                                       // plain colour now
            Find(root, "Panel shade")["slice"] = false;                                          // [9slice:off]
            Find(root, "Background").Remove("anchor");                                           // covers the screen no more
            Find(root, "Corner left")["anchor"] = new Dictionary<string, object> { { "x", "stretch" }, { "y", "stretch" }, { "cover", true } };
            File.WriteAllText(_affuiPath, Json(json));
            AssetDatabase.ImportAsset(_affuiPath, ImportAssetOptions.ForceUpdate);
        }

        [OneTimeTearDown]
        public void Cleanup()
        {
            AssetDatabase.DeleteAsset(TestRoot);
        }

        private GameObject Variant => AssetDatabase.LoadAssetAtPath<GameObject>(_variantPath);

        private AffinityNode Node(GameObject root, string elementName)
        {
            string id = _ids[elementName];
            var node = root.GetComponentsInChildren<AffinityNode>(true).FirstOrDefault(n => n.id == id);
            Assert.That(node, Is.Not.Null, $"no object with the id of \"{elementName}\" ({id})");
            return node;
        }

        // ------------------------------------------------------------------ programmer's changes survive

        [Test]
        public void PropertyOverride_OnARenamedLayer_Survives()
        {
            var title = Node(Variant, "Title");
            Assert.That(title.name, Is.EqualTo("Heading"), "the rename from the designer");
            Assert.That(title.GetComponent<TextMeshProUGUI>().color, Is.EqualTo(ProgrammerColour));
        }

        [Test]
        public void AddedComponent_Survives()
        {
            Assert.That(Node(Variant, "Button").GetComponent<LayoutElement>(), Is.Not.Null);
        }

        [Test]
        public void AddedChild_Survives_UnderTheSameElement()
        {
            Assert.That(Node(Variant, "Body").transform.Find("Programmer child"), Is.Not.Null);
        }

        [Test]
        public void PropertyOverride_OnARegroupedLayer_Survives()
        {
            var shade = Node(Variant, "Panel shade");
            Assert.That(shade.transform.parent.GetComponent<AffinityNode>()?.id, Is.EqualTo(_ids["Button"]), "the regrouping from the designer");
            Assert.That(shade.GetComponent<Image>().raycastTarget, Is.True);
        }

        [Test]
        public void PropertyOverride_OnAnUnchangedLayer_Survives()
        {
            Assert.That(Node(Variant, "Button label").GetComponent<TextMeshProUGUI>().fontSize, Is.EqualTo(ProgrammerFontSize));
        }

        [Test]
        public void ActiveStateOverride_OnAMovedLayer_Survives()
        {
            Assert.That(Node(Variant, "Title spark").gameObject.activeSelf, Is.False);
        }

        [Test]
        public void NoOverride_LandsOnAnotherElement()
        {
            var variant = Variant;
            var clickable = variant.GetComponentsInChildren<Button>(true).Select(b => b.targetGraphic).ToList();
            foreach (var node in variant.GetComponentsInChildren<AffinityNode>(true))
            {
                if (node.id == _ids["Title"] || node.id == _ids["Button"] || node.id == _ids["Title spark"]) continue;
                if (node.kind.StartsWith("mock")) continue; // the mock-up reference is inactive by design
                var tmp = node.GetComponent<TextMeshProUGUI>();
                if (tmp != null) Assert.That(tmp.color, Is.Not.EqualTo(ProgrammerColour), node.name);
                if (tmp != null && node.id != _ids["Button label"]) Assert.That(tmp.fontSize, Is.Not.EqualTo(ProgrammerFontSize), node.name);
                var image = node.GetComponent<Image>();
                if (image != null && node.id != _ids["Panel shade"]) Assert.That(image.raycastTarget, Is.EqualTo(clickable.Contains(image)), node.name);
                if (node.GetComponent<LayoutElement>() != null) Assert.Fail($"The added component moved to {node.name}");
                Assert.That(node.gameObject.activeSelf, Is.EqualTo(!_hidden.Contains(node.id)), node.name);
            }
        }

        // ------------------------------------------------------------------ designer's changes arrive

        [Test]
        public void DesignerChanges_ReachTheVariant()
        {
            var variant = Variant;
            Assert.That(Node(variant, "Body").GetComponent<TextMeshProUGUI>().text, Does.Contain(ChangedBodyText));
            Assert.That(variant.GetComponentsInChildren<AffinityNode>(true).Any(n => n.id == _ids["Subtitle"]), Is.False, "removed layer");
            var order = variant.transform.Cast<Transform>().Select(t => t.GetComponent<AffinityNode>()?.id).Where(id => id != null).ToList();
            Assert.That(order.IndexOf(_ids["Title spark"]), Is.LessThan(order.IndexOf(_ids["Title"])), "reordered layers");
        }

        [Test]
        public void RemovedGradient_LeavesPlainText()
        {
            var amount = Node(Variant, "Coins amount");
            Assert.That(amount.GetComponent<AffinityTextGradient>(), Is.Null);
            Assert.That(amount.GetComponent<TextMeshProUGUI>().fontSharedMaterial.IsKeywordEnabled("AFFINITY_GRADIENT"), Is.False);
        }

        [Test]
        public void Tracking_TurnsKerningOff()
        {
            // garbage flags in the kerning pairs of dynamic fonts make TMP ignore the character spacing between them
            var label = Node(Variant, "Button label").GetComponent<TextMeshProUGUI>();
            Assert.That(label.characterSpacing, Is.EqualTo(45f).Within(0.01f));
            Assert.That(label.fontFeatures, Is.Empty);
            Assert.That(Node(Variant, "Title").GetComponent<TextMeshProUGUI>().fontFeatures, Is.Not.Empty);
        }

        [Test]
        public void SlicingTurnedOff_ReachesTheVariant()
        {
            var image = Node(Variant, "Panel shade").GetComponent<Image>();
            Assert.That(image.type, Is.EqualTo(Image.Type.Simple));
            Assert.That(image.sprite.rect.width, Is.EqualTo(1040));
        }

        [Test]
        public void ChangedAnchors_ReachTheVariant()
        {
            var background = Node(Variant, "Background");
            Assert.That(background.GetComponent<AffinityCover>(), Is.Null);
            var rt = (RectTransform)background.transform;
            Assert.That(rt.anchorMin, Is.EqualTo(new Vector2(0, 1)));
            Assert.That(rt.anchorMax, Is.EqualTo(new Vector2(0, 1)));
            Assert.That(rt.sizeDelta, Is.EqualTo(new Vector2(1920, 1080)));
            Assert.That(Node(Variant, "Corner left").GetComponent<AffinityCover>(), Is.Not.Null);
        }

        // ------------------------------------------------------------------ helpers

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

        internal static Dictionary<string, object> Find(List<object> list, string name) =>
            Elements(list).First(e => J.Str(e, "name") == name);

        internal static string Json(object value)
        {
            var sb = new StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object value)
        {
            switch (value)
            {
                case null: sb.Append("null"); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); break;
                case string s:
                    sb.Append('"');
                    foreach (char c in s)
                    {
                        if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                        else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                    }
                    sb.Append('"');
                    break;
                case Dictionary<string, object> o:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in o)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Write(sb, kv.Key);
                        sb.Append(':');
                        Write(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
                case List<object> a:
                    sb.Append('[');
                    for (int i = 0; i < a.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Write(sb, a[i]);
                    }
                    sb.Append(']');
                    break;
                default: sb.Append(System.Convert.ToString(value, CultureInfo.InvariantCulture)); break;
            }
        }
    }
}
