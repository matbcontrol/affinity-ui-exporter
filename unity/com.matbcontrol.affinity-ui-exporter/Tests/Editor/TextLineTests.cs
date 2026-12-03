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
    /// <summary>Where the lines of a text frame lie. The rules were measured in Affinity: the first baseline is the height of a "d"
    /// below the top of the frame, and the distance to every other line only depends on that line's own size.</summary>
    public class TextLineTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterTextLineTests";
        private const float Tolerance = 0.1f;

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
            _body["paragraphSpacing"] = Spacing(0f);
        }

        [TearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(TestRoot);

        private static Dictionary<string, object> Spacing(float between, float top = 0f) =>
            new Dictionary<string, object> { { "before", 0f }, { "after", between }, { "between", between }, { "top", top } };

        private void SetRuns(params (string text, float size)[] runs)
        {
            var first = (Dictionary<string, object>)J.Arr(_body, "runs")[0];
            _body["text"] = string.Concat(runs.Select(r => r.text));
            _body["runs"] = runs.Select(r => (object)new Dictionary<string, object>(first) { ["text"] = r.text, ["size"] = r.size }).ToList();
        }

        /// <summary>Imports the screen and calls the check with the laid out text, the distance of its first baseline from the top of
        /// the frame, and the distances between its baselines.</summary>
        private void Check(Action<TextMeshProUGUI, float, float[]> check)
        {
            File.WriteAllText(_affuiPath, ReimportTests.Json(_json));
            AssetDatabase.ImportAsset(_affuiPath, ImportAssetOptions.ForceUpdate);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath));
            var canvas = new GameObject("Parent", typeof(RectTransform), typeof(Canvas)).GetComponent<Canvas>();
            try
            {
                canvas.renderMode = RenderMode.WorldSpace;
                var screen = J.Obj(_json, "screen");
                ((RectTransform)canvas.transform).sizeDelta = new Vector2(J.Num(screen, "width"), J.Num(screen, "height"));
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, canvas.transform);
                var tmp = instance.GetComponentsInChildren<TextMeshProUGUI>(true).Single(t => t.name == "Body");
                tmp.ForceMeshUpdate(true, true);
                var baselines = tmp.textInfo.lineInfo.Take(tmp.textInfo.lineCount).Select(l => l.baseline).ToArray();
                check(tmp, tmp.rectTransform.rect.yMax - baselines[0], baselines.Skip(1).Select((b, i) => baselines[i] - b).ToArray());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas.gameObject);
            }
        }

        // in em
        private static float HeightOfD(TextMeshProUGUI tmp)
        {
            var d = tmp.textInfo.characterInfo.First(c => c.character == 'd');
            return d.textElement.glyph.metrics.horizontalBearingY / tmp.font.faceInfo.pointSize;
        }

        private static float LineHeight(TextMeshProUGUI tmp) => tmp.font.faceInfo.lineHeight / tmp.font.faceInfo.pointSize;

        [Test]
        public void FirstBaseline_IsTheHeightOfADBelowTheTop()
        {
            SetRuns(("Hidden", 40f));
            Check((tmp, first, _) => Assert.That(first, Is.EqualTo(HeightOfD(tmp) * 40f).Within(0.5f)));
        }

        [TestCase(2f)]
        [TestCase(0.5f)]
        public void FirstBaseline_DoesNotDependOnTheLeading(float relative)
        {
            SetRuns(("Hidden\ndeed", 40f));
            J.Obj(_body, "leading")["relative"] = relative;
            Check((tmp, first, distances) =>
            {
                Assert.That(first, Is.EqualTo(HeightOfD(tmp) * 40f).Within(0.5f));
                Assert.That(distances[0], Is.EqualTo(relative * LineHeight(tmp) * 40f).Within(Tolerance));
            });
        }

        [Test]
        public void FirstBaseline_FollowsTheLargestLettersOfTheFirstLine()
        {
            SetRuns(("dad ", 24f), ("DAD", 60f), ("\ndad", 24f));
            Check((tmp, first, _) => Assert.That(first, Is.EqualTo(HeightOfD(tmp) * 60f).Within(0.5f)));
            SetRuns(("dad\n", 24f), ("DAD", 60f)); // on the second line
            Check((tmp, first, _) => Assert.That(first, Is.EqualTo(HeightOfD(tmp) * 24f).Within(0.5f)));
            SetRuns(("dad " + string.Concat(Enumerable.Repeat("dad ", 40)), 24f), ("DAD", 60f)); // the frame is not that wide
            Check((tmp, first, _) =>
            {
                Assert.That(tmp.textInfo.lineCount, Is.GreaterThan(1));
                Assert.That(first, Is.EqualTo(HeightOfD(tmp) * 24f).Within(0.5f));
            });
        }

        // the last baseline lies on the lower edge of the frame, the middle is half way
        [TestCase("Top", 0f)]
        [TestCase("Middle", 0.5f)]
        [TestCase("Bottom", 1f)]
        public void VerticalAlignment_CountsFromTheHeightOfADToTheLastBaseline(string align, float share)
        {
            _body["valign"] = align;
            foreach (var runs in new[] { new[] { ("Hidden", 40f) }, new[] { ("Headed\n", 48f), ("dad and dad", 26f) }, new[] { ("dad\n", 26f), ("Headed", 48f) } })
            {
                SetRuns(runs);
                Check((tmp, first, distances) =>
                {
                    float top = HeightOfD(tmp) * runs[0].Item2, free = tmp.rectTransform.rect.height - top - distances.Sum();
                    Assert.That(free, Is.GreaterThan(50f), "the test needs a frame with free space");
                    Assert.That(first, Is.EqualTo(top + share * free).Within(0.5f), runs[0].Item1);
                });
            }
        }

        [Test]
        public void VerticalAlignment_StaysWhenCodeReplacesTheText()
        {
            _body["valign"] = "Bottom";
            SetRuns(("Hidden", 40f));
            Check((tmp, _, __) =>
            {
                tmp.text = "dad\ndad\ndad";
                tmp.ForceMeshUpdate(true, true);
                Assert.That(tmp.textInfo.lineInfo[2].baseline, Is.EqualTo(tmp.rectTransform.rect.yMin).Within(0.5f));
            });
        }

        [Test]
        public void SpaceAboveTheFirstParagraph_MovesTheText()
        {
            SetRuns(("Hidden", 40f));
            _body["paragraphSpacing"] = Spacing(0f, 30f);
            Check((tmp, first, _) => Assert.That(first, Is.EqualTo(30f + HeightOfD(tmp) * 40f).Within(0.5f)));
        }

        [Test]
        public void SpaceBetweenParagraphs_IsNotAddedAtALineBreak()
        {
            SetRuns(("Hidden\ndeed\u2028dad", 40f));
            _body["paragraphSpacing"] = Spacing(15f);
            Check((tmp, _, distances) =>
            {
                Assert.That(distances.Length, Is.EqualTo(2));
                Assert.That(distances[0], Is.EqualTo(LineHeight(tmp) * 40f + 15f).Within(Tolerance), "new paragraph");
                Assert.That(distances[1], Is.EqualTo(LineHeight(tmp) * 40f).Within(Tolerance), "line break in a paragraph");
            });
        }

        [Test]
        public void FilesWithoutTheSpaceBetweenParagraphs_UseTheLargerOne()
        {
            SetRuns(("Hidden\ndeed", 40f));
            _body["paragraphSpacing"] = new Dictionary<string, object> { { "before", 20f }, { "after", 12f } };
            Check((tmp, _, distances) => Assert.That(distances[0], Is.EqualTo(LineHeight(tmp) * 40f + 20f).Within(Tolerance)));
        }

        [TestCase("RelativeToIdeal", 1f, 0f)]
        [TestCase("RelativeToIdeal", 1.5f, 0f)]
        [TestCase("ExactlyAbsolute", 1f, 50f)]
        public void LinesOfOtherSizes_HaveTheirOwnDistance(string type, float relative, float absolute)
        {
            var leading = J.Obj(_body, "leading");
            leading["type"] = type;
            leading["relative"] = relative;
            leading["absolute"] = absolute;
            _body["paragraphSpacing"] = Spacing(12f);
            SetRuns(("Headed\n", 48f), ("dad and dad\n", 26f), ("Headed", 48f));
            Check((tmp, _, distances) =>
            {
                float Expected(float size) => (type == "ExactlyAbsolute" ? absolute : relative * LineHeight(tmp) * size) + 12f;
                Assert.That(distances.Length, Is.EqualTo(2));
                Assert.That(distances[0], Is.EqualTo(Expected(26f)).Within(Tolerance), "small below large");
                Assert.That(distances[1], Is.EqualTo(Expected(48f)).Within(Tolerance), "large below small");
            });
        }

        [Test]
        public void TextOfOneSize_HasNoLineHeightTags()
        {
            SetRuns(("Headed\n", 40f), ("dad and dad", 40f));
            Check((tmp, _, __) => Assert.That(tmp.text, Does.Not.Contain("line-height")));
        }

        [Test]
        public void TextThatLooksLikeATag_StaysText_OnLinesOfOtherSizes()
        {
            SetRuns(("a <b> d\n", 48f), ("<size=90>\u2028end", 26f));
            Check((tmp, _, distances) =>
            {
                Assert.That(tmp.GetParsedText().Replace('\v', '\n').TrimEnd('\n'), Is.EqualTo("a <b> d\n<size=90>\nend"));
                Assert.That(distances[0], Is.EqualTo(LineHeight(tmp) * 26f).Within(Tolerance));
                Assert.That(distances[1], Is.EqualTo(LineHeight(tmp) * 26f).Within(Tolerance));
            });
        }
    }
}
