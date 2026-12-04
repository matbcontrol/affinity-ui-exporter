using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>Highlights behind letters, the width of outlines, and justified text: the demo screen with other texts.</summary>
    public class TextStyleTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterTextStyleTests";
        private const string Long = "Some text that is long enough to be broken into several lines of a frame that is not very wide";

        private string _affuiPath;
        private Dictionary<string, object> _json;
        private Dictionary<string, object> _body; // a frame, 880 x 240

        [SetUp]
        public void ImportSample()
        {
            string last = AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot);
            _affuiPath = Path.Combine(Path.GetDirectoryName(last), "DemoScreen.affui").Replace('\\', '/');
            _json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(_affuiPath));
            _body = ReimportTests.Find(J.Arr(_json, "root"), "Body");
        }

        [TearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(TestRoot);

        private void SetRuns(params (string text, string highlight)[] runs)
        {
            var first = (Dictionary<string, object>)J.Arr(_body, "runs")[0];
            _body["text"] = string.Concat(runs.Select(r => r.text));
            _body["runs"] = runs.Select(r =>
            {
                var run = new Dictionary<string, object>(first) { ["text"] = r.text, ["size"] = 40f };
                run.Remove("highlight"); // of an earlier text
                if (r.highlight != null) run["highlight"] = r.highlight;
                return (object)run;
            }).ToList();
        }

        private TextMeshProUGUI Import()
        {
            File.WriteAllText(_affuiPath, ReimportTests.Json(_json));
            AssetDatabase.ImportAsset(_affuiPath, ImportAssetOptions.ForceUpdate);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath));
            return prefab.GetComponentsInChildren<TextMeshProUGUI>(true).Single(t => t.name == "Body");
        }

        /// <summary>Calls the check with the text on a canvas.</summary>
        private void OnACanvas(Action<TextMeshProUGUI> check)
        {
            var prefab = Import().transform.root.gameObject;
            var canvas = new GameObject("Parent", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            try
            {
                canvas.renderMode = RenderMode.WorldSpace;
                var screen = J.Obj(_json, "screen");
                ((RectTransform)canvas.transform).sizeDelta = new Vector2(J.Num(screen, "width"), J.Num(screen, "height"));
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, canvas.transform);
                var text = instance.GetComponentsInChildren<TextMeshProUGUI>(true).Single(t => t.name == "Body");
                text.ForceMeshUpdate(true, true);
                check(text);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            }
        }

        // ------------------------------------------------------------------ highlights

        // vertices of the letters in the first mesh; those of highlights come after them
        private static int LetterVertices(TMP_Text text) =>
            text.textInfo.characterInfo.Take(text.textInfo.characterCount).Where(c => c.isVisible && c.materialReferenceIndex == 0).Max(c => c.vertexIndex) + 4;

        private static void AssertHighlightsAreBehind(TMP_Text text)
        {
            int letters = LetterVertices(text);
            var info = text.textInfo.meshInfo[0];
            var triangles = info.mesh.triangles;
            int highlight = Enumerable.Range(letters, info.vertices.Length - letters).First(v => info.vertices[v] != Vector3.zero && info.vertices[v] != info.vertices[letters]);
            Assert.That(Array.IndexOf(triangles, highlight), Is.LessThan(Array.IndexOf(triangles, 0)), "the highlight is drawn before the first letter");
            Assert.That(triangles.OrderBy(t => t), Is.EqualTo(info.triangles.OrderBy(t => t)), "nothing is drawn twice or left out");
            Assert.That(info.uvs0[highlight].w, Is.GreaterThan(0f), "without a scale the shader draws it half transparent");
        }

        [Test]
        public void Highlight_LiesBehindTheLetters()
        {
            SetRuns(("Get a ", null), ("bonus", "#3aff00ff"), (" now", null));
            OnACanvas(text =>
            {
                Assert.That(text.text, Is.EqualTo("Get a <mark=#3aff00ff>bonus</mark> now"));
                AssertHighlightsAreBehind(text);
            });
        }

        [Test]
        public void Highlight_WorksForTextFromCode()
        {
            SetRuns(("Get a ", null), ("bonus", "#3aff00ff"));
            OnACanvas(text =>
            {
                text.text = "<mark=#ff0000ff>Another text that is much longer than the one before</mark>, so the mesh grows, and <mark=#00ff00ff>two</mark> highlights";
                text.ForceMeshUpdate(true, true);
                AssertHighlightsAreBehind(text);
            });
        }

        [Test]
        public void Highlight_WithoutTheComponent_HasTheTrianglesOfTextMeshPro()
        {
            SetRuns(("bonus", "#3aff00ff"));
            OnACanvas(text =>
            {
                text.GetComponent<AffinityTextHighlight>().enabled = false;
                Assert.That(text.textInfo.meshInfo[0].mesh.triangles, Is.EqualTo(text.textInfo.meshInfo[0].triangles));
            });
        }

        [Test]
        public void RemovedHighlight_RemovesTheComponent()
        {
            SetRuns(("bonus", "#3aff00ff"));
            Assert.That(Import().GetComponent<AffinityTextHighlight>(), Is.Not.Null);
            SetRuns(("bonus", null));
            Assert.That(Import().GetComponent<AffinityTextHighlight>(), Is.Null);
        }

        [Test]
        public void TextWithHighlightAndGradient_CanBecomeASprite()
        {
            SetRuns(("bonus", "#3aff00ff"));
            _body["gradient"] = J.Obj(ReimportTests.Find(J.Arr(_json, "root"), "Subtitle"), "gradient");
            var text = Import().gameObject;
            Assert.That(text.GetComponent<AffinityTextHighlight>() != null && text.GetComponent<AffinityTextGradient>() != null, "the test needs both");

            var sprite = ReimportTests.Find(J.Arr(_json, "root"), "Panel shade");
            foreach (string key in new[] { "runs", "effects", "gradient", "textKind", "text" }) _body.Remove(key);
            foreach (var pair in new[] { "kind", "image", "scale", "blend" }) if (sprite.ContainsKey(pair)) _body[pair] = sprite[pair];
            File.WriteAllText(_affuiPath, ReimportTests.Json(_json));
            AssetDatabase.ImportAsset(_affuiPath, ImportAssetOptions.ForceUpdate);
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath)).GetComponentsInChildren<AffinityNode>(true).Single(n => n.id == J.Str(_body, "id"));
            Assert.That(body.GetComponent<UnityEngine.UI.Image>(), Is.Not.Null);
            Assert.That(body.GetComponent<TMP_Text>(), Is.Null);
            Assert.That(body.GetComponent<AffinityTextHighlight>(), Is.Null);
            Assert.That(body.GetComponent<AffinityTextGradient>(), Is.Null);
        }

        // ------------------------------------------------------------------ outlines

        [TestCase("Outside", 1f)]
        [TestCase("Centre", 0f)]
        [TestCase("Inside", -1f)]
        public void Outline_IsAsWideAsInTheDesign(string alignment, float dilate)
        {
            SetRuns(("Outline", null));
            const float Width = 4f;
            _body["effects"] = new List<object> { new Dictionary<string, object> { { "type", "Outline" }, { "opacity", 1f }, { "blend", "Normal" }, { "radius", Width }, { "colour", "#3aff00ff" }, { "alignment", alignment } } };
            var text = Import();
            var material = text.fontSharedMaterial;
            // TextMeshPro draws an outline on both sides of the edge, which it moves by the dilation; 1 is the padding of the atlas
            float half = Width / 2f * text.font.faceInfo.pointSize / (material.GetFloat(ShaderUtilities.ID_GradientScale) * 40f);
            Assert.That(material.GetFloat(ShaderUtilities.ID_OutlineWidth), Is.EqualTo(half).Within(0.001f));
            Assert.That(material.GetFloat(ShaderUtilities.ID_FaceDilate), Is.EqualTo(dilate * half).Within(0.001f));
        }

        // ------------------------------------------------------------------ justified text

        private static HorizontalAlignmentOptions[] Lines(TMP_Text text) => text.textInfo.lineInfo.Take(text.textInfo.lineCount).Select(l => l.alignment).ToArray();

        private void SetJustified(string align, string text)
        {
            SetRuns((text, null));
            _body["align"] = align;
            ((Dictionary<string, object>)J.Obj(_body, "rect"))["w"] = 500f;
        }

        [TestCase("JustifyLeft", HorizontalAlignmentOptions.Justified)] // TextMeshPro leaves the last line on the left itself
        [TestCase("JustifyCentre", HorizontalAlignmentOptions.Center)]
        [TestCase("JustifyRight", HorizontalAlignmentOptions.Right)]
        [TestCase("JustifyAll", HorizontalAlignmentOptions.Flush)]
        public void JustifiedText_HasItsOwnLastLine(string align, HorizontalAlignmentOptions last)
        {
            SetJustified(align, Long);
            OnACanvas(text =>
            {
                var lines = Lines(text);
                Assert.That(lines.Length, Is.GreaterThan(2));
                var others = align == "JustifyAll" ? HorizontalAlignmentOptions.Flush : HorizontalAlignmentOptions.Justified;
                Assert.That(lines.Take(lines.Length - 1), Is.All.EqualTo(others));
                Assert.That(lines.Last(), Is.EqualTo(last));
            });
        }

        [Test]
        public void JustifiedText_HasALastLineInEveryParagraph()
        {
            SetJustified("JustifyCentre", Long + "\nshort\n" + Long);
            OnACanvas(text =>
            {
                var lines = Lines(text);
                int paragraph = (lines.Length - 1) / 2; // both long ones are the same
                Assert.That(paragraph, Is.GreaterThan(2));
                for (int i = 0; i < lines.Length; i++)
                    Assert.That(lines[i], Is.EqualTo(i == paragraph - 1 || i == paragraph || i == lines.Length - 1 ? HorizontalAlignmentOptions.Center : HorizontalAlignmentOptions.Justified), "line " + i);
            });
        }

        [Test]
        public void JustifiedText_OfOneLine_NeedsNoTags()
        {
            SetJustified("JustifyCentre", "One line");
            var text = Import();
            Assert.That(text.text, Is.EqualTo("One line"));
            Assert.That(text.horizontalAlignment, Is.EqualTo(HorizontalAlignmentOptions.Center));
        }
    }
}
