using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>Buttons and bars from the layer name tags [button], [hover], ..., [fill:...], and what happens to them when the
    /// design changes.</summary>
    public class ControlTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterControlTests";

        private string _affuiPath;
        private GameObject _screen;

        [OneTimeSetUp]
        public void ImportSample()
        {
            string last = AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot);
            _affuiPath = Path.Combine(Path.GetDirectoryName(last), "DemoScreen.affui").Replace('\\', '/');
            _screen = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath));
        }

        [OneTimeTearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(TestRoot);

        private static T Find<T>(GameObject root, string name) where T : Component => root.GetComponentsInChildren<T>(true).Single(c => c.name == name);

        // ------------------------------------------------------------------ buttons

        [Test]
        public void ButtonTag_MakesAButton_WithTheSpritesOfItsStates()
        {
            var button = Find<Button>(_screen, "Button");
            var background = Find<Image>(_screen, "Button background");
            Assert.That(button.targetGraphic, Is.SameAs(background));
            Assert.That(button.transition, Is.EqualTo(Selectable.Transition.SpriteSwap));
            Assert.That(button.spriteState.highlightedSprite, Is.Not.Null);
            Assert.That(button.spriteState.pressedSprite, Is.Not.Null);
            Assert.That(button.spriteState.disabledSprite, Is.Not.Null);
            Assert.That(button.spriteState.selectedSprite, Is.Null, "no layer for it");
            Assert.That(button.spriteState.pressedSprite.texture, Is.SameAs(background.sprite.texture), "in the same atlas");
            Assert.That(_screen.GetComponentsInChildren<Transform>(true).Any(t => t.name.Contains("[") || t.name.Contains("Light hover")), Is.False, "states are no objects");
        }

        [Test]
        public void ButtonWithoutStates_HasUnitysColourTint()
        {
            var button = Find<Button>(_screen, "Menu button");
            Assert.That(button.transition, Is.EqualTo(Selectable.Transition.ColorTint));
            Assert.That(button.targetGraphic, Is.Not.Null);
        }

        [Test]
        public void OnlyButtons_ReactToThePointer()
        {
            var targets = _screen.GetComponentsInChildren<Button>(true).Select(b => b.targetGraphic).ToList();
            Assert.That(targets.Count, Is.EqualTo(2));
            foreach (var graphic in _screen.GetComponentsInChildren<Graphic>(true))
                Assert.That(graphic.raycastTarget, Is.EqualTo(targets.Contains(graphic)), graphic.name);
        }

        [Test]
        public void Click_OnTheBackground_ReachesTheButton()
        {
            var instance = Object.Instantiate(_screen);
            try
            {
                int clicks = 0;
                Find<Button>(instance, "Button").onClick.AddListener(() => clicks++);
                var background = Find<Image>(instance, "Button background").gameObject;
                ExecuteEvents.ExecuteHierarchy(background, new PointerEventData(null) { button = PointerEventData.InputButton.Left }, ExecuteEvents.pointerClickHandler);
                Assert.That(clicks, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        [Test]
        public void Shadow_OfAButton_IsNotClickable()
        {
            var background = Find<Image>(_screen, "Button background");
            var area = background.rectTransform.rect;
            var padding = background.raycastPadding;
            // the shape of the design: 360 x 96
            Assert.That(area.width - padding.x - padding.z, Is.EqualTo(360f).Within(0.5f));
            Assert.That(area.height - padding.y - padding.w, Is.EqualTo(96f).Within(0.5f));
            Assert.That(padding.y, Is.GreaterThan(padding.w), "the shadow falls down");
        }

        // the pixels of a state as they lie on the screen
        private static Color32 At(Image image, Sprite sprite, int x, int y)
        {
            var rect = image.rectTransform.rect;
            int w = Mathf.RoundToInt(rect.width), h = Mathf.RoundToInt(rect.height);
            var pixels = AtlasTests.Read(sprite);
            if (sprite.border != Vector4.zero) pixels = new PixelImage(w, h, SpriteSlicerTests.Expand(pixels, sprite.border, w, h));
            else if (pixels.width != w || pixels.height != h) pixels = pixels.Resample(w, h);
            return pixels.px[(h - 1 - y) * w + x];
        }

        [Test]
        public void States_LieWhereTheDesignHasThem()
        {
            // the sprite is 380 x 116: the shape starts at 10, 6
            var image = Find<Image>(_screen, "Button background");
            var states = Find<Button>(_screen, "Button").spriteState;
            void Near(Sprite sprite, int x, int y, Color32 expected, string what)
            {
                var c = At(image, sprite, x, y);
                Assert.That(new Vector4(c.r, c.g, c.b, c.a) - new Vector4(expected.r, expected.g, expected.b, expected.a), Is.EqualTo(Vector4.zero).Using<Vector4>((a, b) => Mathf.Abs(a.x - b.x) < 8 && Mathf.Abs(a.y - b.y) < 8 && Mathf.Abs(a.z - b.z) < 8 && Mathf.Abs(a.w - b.w) < 8 ? 0 : 1), $"{what}: {c}");
            }
            var orange = new Color32(255, 150, 60, 255);
            Near(image.sprite, 190, 54, orange, "normal");
            Near(states.highlightedSprite, 190, 90, orange, "hover is drawn over the normal look, unchanged below the light");
            Near(states.highlightedSprite, 190, 30, new Color32(255, 195, 144, 255), "hover, in the light");
            Near(states.pressedSprite, 190, 54, new Color32(200, 100, 30, 255), "pressed replaces the normal look");
            Assert.That(At(image, states.pressedSprite, 190, 8).a, Is.LessThan(8), "pressed is four pixels lower");
            Assert.That(At(image, states.pressedSprite, 190, 12).a, Is.GreaterThan(240));
            Near(states.disabledSprite, 190, 54, new Color32(110, 112, 130, 255), "disabled");
        }

        // ------------------------------------------------------------------ bars

        [Test]
        public void FillTag_MakesABar_FromAHiddenLayer()
        {
            var image = Find<Image>(_screen, "XP bar");
            Assert.That(image.gameObject.activeSelf, Is.True);
            Assert.That(image.type, Is.EqualTo(Image.Type.Filled));
            Assert.That(image.fillMethod, Is.EqualTo(Image.FillMethod.Horizontal));
            Assert.That(image.fillOrigin, Is.EqualTo((int)Image.OriginHorizontal.Left));
            Assert.That(image.GetComponent<AffinityFill>().value, Is.EqualTo(0.65f).Within(1e-4f));
            Assert.That(image.fillAmount, Is.EqualTo(0.65f).Within(1e-3f));
            Assert.That(image.sprite.border, Is.EqualTo(Vector4.zero), "a filled image cannot be sliced");
        }

        [Test]
        public void RadialFill_TurnsAroundTheMiddleOfTheShape()
        {
            var image = Find<Image>(_screen, "Timer pie");
            Assert.That(image.fillMethod, Is.EqualTo(Image.FillMethod.Radial360));
            Assert.That(image.GetComponent<AffinityFill>().value, Is.EqualTo(1f));
            // the shadow falls down, but the middle of the rectangle is that of the circle, in the middle of the track
            var track = Find<Image>(_screen, "Timer track").rectTransform;
            var middle = track.parent.InverseTransformPoint(image.rectTransform.TransformPoint(image.rectTransform.rect.center));
            Assert.That(Vector2.Distance(middle, track.parent.InverseTransformPoint(track.TransformPoint(track.rect.center))), Is.LessThan(0.6f));
        }

        [Test]
        public void FillValue_CountsFromTheShape_NotFromItsGlow()
        {
            var go = new GameObject("bar", typeof(RectTransform), typeof(Image), typeof(AffinityFill));
            try
            {
                var image = go.GetComponent<Image>();
                var fill = go.GetComponent<AffinityFill>();
                fill.SetShape(0.1f, 0.9f, 0.5f);
                Assert.That(image.fillAmount, Is.EqualTo(0.5f).Within(1e-4f));
                fill.value = 0.25f;
                Assert.That(image.fillAmount, Is.EqualTo(0.3f).Within(1e-4f));
                fill.value = 0f;
                Assert.That(image.fillAmount, Is.Zero, "empty without a rest of the glow");
                fill.value = 2f;
                Assert.That(fill.value, Is.EqualTo(1f));
                Assert.That(image.fillAmount, Is.EqualTo(1f), "full with the glow at its end");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // ------------------------------------------------------------------ new exports

        // a copy of the sample, changed by a programmer and then by the designer
        private GameObject Reexport(string folder, System.Action<GameObject> programmer, System.Action<List<object>> designer, System.Action<List<object>> before = null)
        {
            string last = AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot + "/" + folder);
            string affui = Path.Combine(Path.GetDirectoryName(last), "DemoScreen.affui").Replace('\\', '/');
            void Change(System.Action<List<object>> change)
            {
                var json = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(affui));
                change(J.Arr(json, "root"));
                File.WriteAllText(affui, ReimportTests.Json(json));
                AssetDatabase.ImportAsset(affui, ImportAssetOptions.ForceUpdate);
            }
            if (before != null) Change(before);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(affui));
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            programmer(instance);
            string variant = TestRoot + "/" + folder + "/Variant.prefab";
            PrefabUtility.SaveAsPrefabAsset(instance, variant);
            Object.DestroyImmediate(instance);
            Change(designer);
            return AssetDatabase.LoadAssetAtPath<GameObject>(variant);
        }

        [Test]
        public void ProgrammersWorkOnAButton_SurvivesANewExport()
        {
            var tint = new Color(0.2f, 0.4f, 0.6f);
            var variant = Reexport("Listeners", instance =>
            {
                var button = Find<Button>(instance, "Button");
                UnityEventTools.AddPersistentListener(button.onClick, button.Select);
                button.interactable = false;
                var menu = Find<Button>(instance, "Menu button");
                var colours = menu.colors;
                colours.highlightedColor = tint;
                menu.colors = colours;
            }, root => ((Dictionary<string, object>)ReimportTests.Find(root, "Button background")["states"]).Remove("disabled"));

            var changed = Find<Button>(variant, "Button");
            Assert.That(changed.onClick.GetPersistentEventCount(), Is.EqualTo(1));
            Assert.That(changed.interactable, Is.False);
            Assert.That(changed.spriteState.disabledSprite, Is.Null, "the designer removed this state");
            Assert.That(changed.spriteState.pressedSprite, Is.Not.Null);
            Assert.That(changed.targetGraphic, Is.SameAs(Find<Image>(variant, "Button background")));
            Assert.That(Find<Button>(variant, "Menu button").colors.highlightedColor, Is.EqualTo(tint));
        }

        [Test]
        public void RemovedTags_RemoveWhatTheyMade()
        {
            var variant = Reexport("Removed", _ => { }, root =>
            {
                ReimportTests.Find(root, "Menu button").Remove("button");
                ReimportTests.Find(root, "XP bar").Remove("fill");
            });
            Assert.That(variant.GetComponentsInChildren<Button>(true).Select(b => b.name), Is.EqualTo(new[] { "Button" }));
            Assert.That(Find<Graphic>(variant, "XP bar").GetComponent<AffinityFill>(), Is.Null);
            Assert.That(Find<Image>(variant, "XP bar").type, Is.Not.EqualTo(Image.Type.Filled));
        }

        [Test]
        public void TagOnAnElement_ThatAlreadyHasTheProgrammersButton_KeepsThatButton()
        {
            object tag = null;
            var variant = Reexport("Later", instance =>
            {
                var button = Find<Transform>(instance, "Menu button").gameObject.AddComponent<Button>();
                UnityEventTools.AddPersistentListener(button.onClick, button.Select);
            }, root => ReimportTests.Find(root, "Menu button")["button"] = tag, root =>
            {
                tag = ReimportTests.Find(root, "Menu button")["button"];
                ReimportTests.Find(root, "Menu button").Remove("button");
            });
            var buttons = Find<Transform>(variant, "Menu button").GetComponents<Button>();
            Assert.That(buttons.Length, Is.EqualTo(1), "two buttons on one object fight for the pointer");
            Assert.That(buttons[0].onClick.GetPersistentEventCount(), Is.EqualTo(1));
        }
    }
}
