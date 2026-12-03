using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace AffinityUIExporter.Editor.Tests
{
    /// <summary>The pixels on their way into atlases, and the atlases of the sample with the default import settings.</summary>
    public class AtlasTests
    {
        private const string SampleFolder = "Packages/com.matbcontrol.affinity-ui-exporter/Samples~/Demo";
        private const string TestRoot = "Assets/__AffinityUIExporterAtlasTests";

        private GameObject _screen;
        private string _affuiPath;

        [OneTimeSetUp]
        public void ImportSample()
        {
            string last = AffuiMenu.CopyBundle(Path.GetFullPath(SampleFolder), TestRoot);
            _affuiPath = Path.Combine(Path.GetDirectoryName(last), "DemoScreen.affui").Replace('\\', '/');
            _screen = AssetDatabase.LoadAssetAtPath<GameObject>(AffuiPrefabSync.PrefabPathFor(_affuiPath));
        }

        [OneTimeTearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(TestRoot);

        /// <summary>The pixels of a sprite, also from a compressed texture without a copy in main memory.</summary>
        internal static PixelImage Read(Sprite sprite)
        {
            var source = sprite.texture;
            // an sRGB target keeps the values as they are in the texture, in Gamma and in Linear projects
            var target = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
            var all = copy.GetPixels32();
            Object.DestroyImmediate(copy);

            var r = sprite.rect;
            int w = (int)r.width, h = (int)r.height;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++) Array.Copy(all, ((int)r.y + y) * source.width + (int)r.x, px, y * w, w);
            return new PixelImage(w, h, px);
        }

        private Image ImageOf(string name) => _screen.GetComponentsInChildren<Image>(true).Single(i => i.name == name);

        // ------------------------------------------------------------------ packing

        [Test]
        public void Packing_IsTight_WithoutOverlaps()
        {
            var random = new System.Random(7);
            var cells = Enumerable.Range(0, 60).Select(_ => new Vector2Int(random.Next(4, 120) * 4, random.Next(4, 80) * 4)).ToList();
            var pages = AtlasPacker.Pack(cells, 2048, out var places);
            AssertValid(cells, pages, places, 2048);
            long used = cells.Sum(c => (long)c.x * c.y), area = pages.Sum(p => (long)p.width * p.height);
            Assert.That(pages.Count, Is.LessThanOrEqualTo(2));
            Assert.That((double)used / area, Is.GreaterThan(0.8), "share of the atlas that is used");
        }

        [Test]
        public void Packing_OpensMorePages_AndGivesLargeSpritesTheirOwn()
        {
            var cells = new List<Vector2Int> { new Vector2Int(3000, 200), new Vector2Int(800, 800), new Vector2Int(800, 800), new Vector2Int(800, 800), new Vector2Int(40, 40) };
            var pages = AtlasPacker.Pack(cells, 1024, out var places);
            AssertValid(cells, pages, places, 1024);
            Assert.That(pages.Count, Is.EqualTo(4), "the wide one, and three that do not fit on a page together");
            Assert.That(pages[places[0].page].width, Is.EqualTo(3000));
        }

        private static void AssertValid(List<Vector2Int> cells, List<AtlasPacker.Page> pages, AtlasPacker.Place[] places, int maxSize)
        {
            for (int i = 0; i < cells.Count; i++)
            {
                var page = pages[places[i].page];
                var a = new RectInt(places[i].x, places[i].y, cells[i].x, cells[i].y);
                Assert.That(a.xMin >= 0 && a.yMin >= 0 && a.xMax <= page.width && a.yMax <= page.height, $"cell {i} {a} on a page of {page.width} x {page.height}");
                Assert.That(a.x % 4 == 0 && a.y % 4 == 0, $"cell {i} at {a.position}");
                for (int j = 0; j < i; j++)
                    if (places[j].page == places[i].page)
                        Assert.That(a.Overlaps(new RectInt(places[j].x, places[j].y, cells[j].x, cells[j].y)), Is.False, $"cells {i} and {j}");
            }
            foreach (var page in pages)
            {
                Assert.That(page.width % 4 == 0 && page.height % 4 == 0);
                Assert.That(page.width <= maxSize && page.height <= maxSize || places.Count(p => pages[p.page].Equals(page)) == 1);
            }
        }

        // ------------------------------------------------------------------ pixels

        private static PixelImage Draw(int w, int h, Func<int, int, Color32> colour)
        {
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = colour(x, y);
            return new PixelImage(w, h, px);
        }

        [Test]
        public void SmoothGlow_IsStoredSmaller()
        {
            var glow = Draw(400, 300, (x, y) =>
            {
                float d = Mathf.Clamp01(1f - new Vector2((x - 200) / 200f, (y - 150) / 150f).magnitude);
                return new Color32(255, 190, 90, (byte)(255 * d * d * (3 - 2 * d)));
            });
            var small = glow.Reduced();
            Assert.That(small.width, Is.LessThanOrEqualTo(100));
            Assert.That(small.height, Is.LessThanOrEqualTo(75));
        }

        [Test]
        public void DetailedImage_KeepsItsSize()
        {
            var detailed = Draw(200, 200, (x, y) => (x / 7 + y / 5) % 2 == 0 ? new Color32(200, 40, 40, 255) : new Color32(30, 30, 60, 255));
            Assert.That(detailed.Reduced(), Is.SameAs(detailed));
            // one hard edge in an otherwise even image
            var edge = Draw(200, 200, (x, y) => x < 100 ? new Color32(200, 40, 40, 255) : new Color32(30, 30, 60, 255));
            Assert.That(edge.Reduced(), Is.SameAs(edge));
        }

        [Test]
        public void TransparentPixels_TakeTheColourNextToThem()
        {
            var image = Draw(20, 10, (x, y) => x >= 8 && x < 12 ? new Color32(250, 120, 10, 255) : new Color32(0, 0, 0, 0));
            image.FillTransparentColours();
            foreach (var c in image.px)
            {
                Assert.That(new Vector3Int(c.r, c.g, c.b), Is.EqualTo(new Vector3Int(250, 120, 10)));
            }
            Assert.That(image.px.Count(c => c.a == 255), Is.EqualTo(40), "alpha does not change");
        }

        // a purple rounded shape with an orange glow below it, as Affinity draws it, with and without the glow
        private static (PixelImage with, PixelImage without) Glowing(Func<int, int, float> shape, Func<int, int, float> glow, int w, int h)
        {
            var without = Draw(w, h, (x, y) => new Color32(90, 60, 140, (byte)Mathf.Round(255 * shape(x, y))));
            var with = Draw(w, h, (x, y) =>
            {
                float s = shape(x, y), g = glow(x, y) * (1 - s), a = s + g;
                return a <= 0 ? new Color32(0, 0, 0, 0) : new Color32((byte)Mathf.Round((90 * s + 255 * g) / a), (byte)Mathf.Round((60 * s + 120 * g) / a), (byte)Mathf.Round((140 * s + 40 * g) / a), (byte)Mathf.Round(255 * a));
            });
            return (with, without);
        }

        [Test]
        public void Glow_IsTheDifferenceOfTwoPictures()
        {
            float Distance(int x, int y) => new Vector2(x - 99.5f, y - 99.5f).magnitude;
            float Glow(int x, int y) => 0.7f * Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(30f, 95f, Distance(x, y)));
            var (with, without) = Glowing((x, y) => Mathf.Clamp01(50.5f - Distance(x, y)), Glow, 200, 200);
            var glow = with.EffectBehind(without, true);
            Assert.That(new[] { glow.px[0].r, glow.px[0].g, glow.px[0].b }, Is.EqualTo(new byte[] { 255, 120, 40 }).Within(2), "one colour");
            for (int y = 0; y < 200; y += 7)
                for (int x = 0; x < 200; x += 7)
                    if (Distance(x, y) > 52) Assert.That(glow.px[y * 200 + x].a / 255f, Is.EqualTo(Glow(x, y)).Within(0.01f), $"{x}, {y}");
            Assert.That(glow.px[100 * 200 + 100].a / 255f, Is.EqualTo(Glow(99 + 51, 99)).Within(0.06f), "filled below the layer");
            Assert.That(glow.Reduced().width, Is.LessThanOrEqualTo(100), "smooth enough to be stored smaller");
        }

        [Test]
        public void Glow_OfATranslucentLayer_IsMeasuredBelowIt()
        {
            var (with, without) = Glowing((x, y) => x >= 20 && x < 60 ? 0.5f : 0f, (x, y) => x < 40 ? 0.6f : 0f, 80, 20);
            var glow = with.EffectBehind(without, true);
            Assert.That(glow.px[10 * 80 + 30].a, Is.EqualTo(153).Within(3));
            Assert.That(glow.px[10 * 80 + 50].a, Is.EqualTo(0).Within(3), "a shadow that does not show through its layer");
        }

        [Test]
        public void Glow_AroundAPanel_CanBeSliced()
        {
            float Outside(int v, int from, int to) => v < from ? from - v : v > to ? v - to : 0;
            var (with, without) = Glowing((x, y) => x >= 30 && x < 270 && y >= 30 && y < 130 ? 1f : 0f,
                (x, y) => 0.6f * Mathf.Clamp01(1f - new Vector2(Outside(x, 30, 269), Outside(y, 30, 129)).magnitude / 28f), 300, 160);
            var glow = with.EffectBehind(without, false);
            var border = SpriteSlicer.Auto(ref glow, false, false);
            Assert.That(border, Is.Not.EqualTo(Vector4.zero));
            Assert.That(glow.width, Is.LessThan(150));
        }

        // ------------------------------------------------------------------ the sample with default settings

        [Test]
        public void ScreenGlow_IsAnImageOfItsOwn_BelowItsLayer()
        {
            Image glow = ImageOf("Badge glow"), badge = ImageOf("Badge");
            Assert.That(glow.material.name, Does.EndWith("Screen"));
            Assert.That(badge.material.name, Does.EndWith("Normal"));
            Assert.That(glow.transform.parent, Is.SameAs(badge.transform.parent));
            Assert.That(glow.transform.GetSiblingIndex(), Is.EqualTo(badge.transform.GetSiblingIndex() - 1));
            Assert.That(glow.rectTransform.anchorMin, Is.EqualTo(badge.rectTransform.anchorMin));
            Assert.That(glow.rectTransform.anchorMax, Is.EqualTo(badge.rectTransform.anchorMax));
            Assert.That(glow.rectTransform.rect.width, Is.GreaterThan(badge.rectTransform.rect.width + 20));
            var px = Read(glow.sprite).px;
            Assert.That(px.All(c => c.a < 8 || (Math.Abs(c.r - 255) < 8 && Math.Abs(c.g - 90) < 8 && Math.Abs(c.b - 120) < 8)), "only the colour of the glow, without the badge");
        }

        [Test]
        public void Sprites_ShareOneCompressedAtlas()
        {
            var textures = _screen.GetComponentsInChildren<Image>(true).Select(i => i.sprite.texture).Distinct().ToList();
            Assert.That(textures.Count, Is.EqualTo(1));
            Assert.That(textures[0].isReadable, Is.False, "a readable texture takes the memory twice");
            Assert.That(UnityEngine.Experimental.Rendering.GraphicsFormatUtility.IsCompressedFormat(textures[0].format), textures[0].format.ToString());
            Assert.That(textures[0].width % 4 == 0 && textures[0].height % 4 == 0);
        }

        [Test]
        public void IdenticalSprites_AreStoredOnce()
        {
            Sprite a = ImageOf("Slot 1").sprite, b = ImageOf("Slot 2").sprite;
            Assert.That(a, Is.Not.SameAs(b), "references to one slot's sprite must not depend on the other");
            Assert.That(a.rect, Is.EqualTo(b.rect));
        }

        [Test]
        public void SmoothSprites_KeepTheirNativeSize()
        {
            var image = ImageOf("Background"); // a gradient over the whole screen
            Assert.That(image.sprite.rect.width, Is.LessThanOrEqualTo(960));
            Assert.That(image.sprite.rect.width / image.sprite.pixelsPerUnit * 100f, Is.EqualTo(1920f).Within(0.5f), "Set Native Size");
        }

        [Test]
        public void CompressedSprites_LookLikeTheOriginals()
        {
            foreach (var image in _screen.GetComponentsInChildren<Image>(true).Where(i => i.type == Image.Type.Simple))
            {
                string png = Path.Combine(Path.GetFullPath(SampleFolder), "DemoScreen_assets~", image.sprite.name + ".png");
                if (image.name.StartsWith("Background + ") || image.name.EndsWith(" glow")) continue; // cut out of the background or from behind its layer
                var expected = PixelImage.Load(png).Trimmed(out _);
                var actual = Read(image.sprite);
                if (actual.width != expected.width || actual.height != expected.height) expected = expected.Resample(actual.width, actual.height);
                double error = 0;
                for (int i = 0; i < actual.px.Length; i++)
                {
                    Color32 a = actual.px[i], b = expected.px[i];
                    error += Math.Abs(a.a - b.a) + (Math.Abs(a.r * a.a - b.r * b.a) + Math.Abs(a.g * a.a - b.g * b.a) + Math.Abs(a.b * a.a - b.b * b.a)) / 255.0;
                }
                error /= actual.px.Length * 4;
                Assert.That(error, Is.LessThan(1.0), $"{image.name}: mean difference in 1/255");
            }
        }

        [Test]
        public void MockUp_IsNotReferencedByThePrefab()
        {
            Assert.That(AssetDatabase.LoadAllAssetsAtPath(_affuiPath).OfType<Texture2D>().Any(t => t.name.StartsWith("_mock_")), "the picture is an asset of the file");
            var used = EditorUtility.CollectDependencies(new Object[] { _screen }).OfType<Texture2D>().Select(t => t.name).ToList();
            Assert.That(used.Where(n => n.StartsWith("_mock_")), Is.Empty, "a reference would put the full-screen picture into builds");

            var mockup = _screen.GetComponentInChildren<AffinityMockup>(true);
            Assert.That(mockup.mainTexture.name, Does.StartWith("_mock_"), "the editor still finds it");
        }
    }
}
