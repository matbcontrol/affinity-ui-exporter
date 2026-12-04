using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>Texts that are turned in the design ("rotation" in the file): the demo screen with some of its texts turned.</summary>
    public class RotatedTextTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterRotatedTextTests";
        private const float Tolerance = 0.05f;

        private string _affuiPath;
        private Dictionary<string, object> _json;

        [SetUp]
        public void ImportSample()
        {
            string last = AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot);
            _affuiPath = Path.Combine(Path.GetDirectoryName(last), "DemoScreen.affui").Replace('\\', '/');
            _json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(_affuiPath));
        }

        [TearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(TestRoot);

        private Dictionary<string, object> Element(string name) => ReimportTests.Find(J.Arr(_json, "root"), name);

        private GameObject Import()
        {
            File.WriteAllText(_affuiPath, ReimportTests.Json(_json));
            AssetDatabase.ImportAsset(_affuiPath, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath));
        }

        private static TextMeshProUGUI Text(GameObject root, string name) => root.GetComponentsInChildren<TextMeshProUGUI>(true).Single(t => t.name == name);

        private static Dictionary<string, object> Anchor(string x, string y) => new Dictionary<string, object> { { "x", x }, { "y", y } };

        /// <summary>The corners of an element on a canvas of the design's size, in pixels of the design with Y down: bottom left,
        /// top left, top right, bottom right of the text.</summary>
        private Vector2[] Corners(GameObject prefab, string name)
        {
            var screen = J.Obj(_json, "screen");
            var canvas = new GameObject("Parent", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            try
            {
                canvas.renderMode = RenderMode.WorldSpace;
                var parent = (RectTransform)canvas.transform;
                parent.sizeDelta = new Vector2(J.Num(screen, "width"), J.Num(screen, "height"));
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
                var corners = new Vector3[4];
                Text(instance, name).rectTransform.GetWorldCorners(corners);
                return corners.Select(c => (Vector2)parent.InverseTransformPoint(c)).Select(p => new Vector2(p.x - parent.rect.xMin, parent.rect.yMax - p.y)).ToArray();
            }
            finally
            {
                Object.DestroyImmediate(canvas.gameObject);
            }
        }

        private static void AssertPoint(Vector2 actual, Vector2 expected, string label) =>
            Assert.That(Vector2.Distance(actual, expected), Is.LessThan(Tolerance), $"{label}: {actual}, expected {expected}");

        [TestCase("left", "top")]
        [TestCase("right", "bottom")]
        [TestCase("center", "middle")]
        [TestCase("stretch", "middle")]
        public void Text_IsTurnedAroundItsMiddle_WhateverTheAnchor(string x, string y)
        {
            var title = Element("Title");
            title["rotation"] = 90f;
            title["anchor"] = Anchor(x, y);
            var r = J.Obj(title, "rect");
            var middle = new Vector2(J.Num(r, "x") + J.Num(r, "w") / 2f, J.Num(r, "y") + J.Num(r, "h") / 2f);
            float w = J.Num(r, "w"), h = J.Num(r, "h");

            var corners = Corners(Import(), "Title");
            // a quarter clockwise: the text reads downwards, its upper side is on the right
            AssertPoint(corners[1], middle + new Vector2(h / 2f, -w / 2f), "start of the text, upper side");
            AssertPoint(corners[2], middle + new Vector2(h / 2f, w / 2f), "end of the text, upper side");
            AssertPoint(corners[0], middle + new Vector2(-h / 2f, -w / 2f), "start of the text, lower side");
        }

        [Test]
        public void Shadow_FallsInTheDirectionOfTheDesign()
        {
            // the same effect on a straight and on two turned texts
            var effects = J.Arr(Element("Title"), "effects");
            foreach (string name in new[] { "Subtitle", "Body" }) Element(name)["effects"] = effects;
            foreach (string name in new[] { "Title", "Subtitle", "Body" }) // effects grow with the letters
                foreach (var run in J.Arr(Element(name), "runs")) ((Dictionary<string, object>)run)["size"] = 60f;
            Element("Subtitle").Remove("gradient");
            Element("Subtitle")["rotation"] = 90f;
            Element("Body")["rotation"] = -30f;

            var prefab = Import();
            Vector2 InTheDesign(string name)
            {
                var text = Text(prefab, name);
                var m = text.fontSharedMaterial;
                var offset = new Vector3(m.GetFloat(ShaderUtilities.ID_UnderlayOffsetX), m.GetFloat(ShaderUtilities.ID_UnderlayOffsetY));
                Assert.That(offset.magnitude, Is.GreaterThan(0.01f), name + " has no shadow");
                return text.rectTransform.localRotation * offset;
            }
            var straight = InTheDesign("Title");
            Assert.That(straight.y, Is.LessThan(-0.01f), "the shadow of the design falls down");
            Assert.That(Vector2.Distance(InTheDesign("Subtitle"), straight), Is.LessThan(0.001f), "a quarter turn");
            Assert.That(Vector2.Distance(InTheDesign("Body"), straight), Is.LessThan(0.001f), "a small turn");
        }

        [Test]
        public void ShadowsOfOtherDirections_HaveTheirOwnMaterials()
        {
            var shadow = (Dictionary<string, object>)J.Arr(Element("Title"), "effects")[0];
            Element("Subtitle")["effects"] = new List<object> { new Dictionary<string, object>(shadow) { ["angle"] = 0f } };
            Element("Subtitle").Remove("gradient");
            foreach (string name in new[] { "Title", "Subtitle" }) ((Dictionary<string, object>)J.Arr(Element(name), "runs")[0])["size"] = 60f;

            var prefab = Import();
            Assert.That(Text(prefab, "Title").fontSharedMaterial.GetFloat(ShaderUtilities.ID_UnderlayOffsetX), Is.EqualTo(0f).Within(0.001f));
            Assert.That(Text(prefab, "Subtitle").fontSharedMaterial.GetFloat(ShaderUtilities.ID_UnderlayOffsetX), Is.GreaterThan(0.01f));
        }

        [Test]
        public void NewExports_TurnTheTextOfAVariant_AndBack()
        {
            var straight = Corners(Import(), "Title");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath)));
            Text(instance, "Title").color = Color.green;
            string variantPath = TestRoot + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variantPath);
            Object.DestroyImmediate(instance);

            Element("Title")["rotation"] = -15f;
            Import();
            var variant = AssetDatabase.LoadAssetAtPath<GameObject>(variantPath);
            Assert.That(Mathf.DeltaAngle(Text(variant, "Title").rectTransform.localEulerAngles.z, 15f), Is.EqualTo(0f).Within(0.01f), "counterclockwise is positive in Unity");
            Assert.That(Text(variant, "Title").color, Is.EqualTo(Color.green));

            Element("Title").Remove("rotation");
            Import();
            var back = Corners(AssetDatabase.LoadAssetAtPath<GameObject>(variantPath), "Title");
            for (int i = 0; i < 4; i++) AssertPoint(back[i], straight[i], "corner " + i);
        }
    }
}
