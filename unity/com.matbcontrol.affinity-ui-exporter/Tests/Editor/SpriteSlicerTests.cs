using NUnit.Framework;
using UnityEngine;

namespace AffinityUIExporter.Editor.Tests
{
    public class SpriteSlicerTests
    {
        private Texture2D _tex;

        [TearDown]
        public void Cleanup() => Object.DestroyImmediate(_tex);

        private delegate Color32 Shader(int x, int y);

        private Color32[] Draw(int w, int h, Shader colour)
        {
            _tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    px[y * w + x] = colour(x, y);
            _tex.SetPixels32(px);
            _tex.Apply();
            return px;
        }

        private static readonly Color32 Clear = new Color32(0, 0, 0, 0), Blue = new Color32(40, 60, 200, 255);

        private static Shader RoundedRect(int w, int h, int r, Shader fill = null) => (x, y) =>
        {
            float dx = Mathf.Max(0, Mathf.Max(r - x - 0.5f, x + 0.5f - (w - r))), dy = Mathf.Max(0, Mathf.Max(r - y - 0.5f, y + 0.5f - (h - r)));
            return dx * dx + dy * dy > r * r ? Clear : fill != null ? fill(x, y) : Blue;
        };

        /// <summary>What a sliced Image of the original size draws from the sliced texture.</summary>
        internal static Color32[] Expand(Texture2D tex, Vector4 border, int w, int h)
        {
            int Source(int i, int size, int texSize, float start, float end)
            {
                if (i < start) return i;
                if (i >= size - end) return texSize - (size - i);
                return (int)(start + (i - start) * (texSize - start - end) / (size - start - end));
            }
            var src = tex.GetPixels32();
            var result = new Color32[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    result[y * w + x] = src[Source(y, h, tex.height, border.y, border.w) * tex.width + Source(x, w, tex.width, border.x, border.z)];
            return result;
        }

        [Test]
        public void Panel_IsCutToItsCorners_AndDrawsTheSame()
        {
            var original = Draw(200, 120, RoundedRect(200, 120, 20));
            var border = SpriteSlicer.Auto(ref _tex, false, false);
            // without antialiasing the last pixels of the corner already equal the edge
            Assert.That(border.x, Is.InRange(15, 21));
            Assert.That(border, Is.EqualTo(Vector4.one * border.x));
            Assert.That(new Vector2(_tex.width, _tex.height), Is.EqualTo(Vector2.one * (2 * border.x + 2)));
            Assert.That(Expand(_tex, border, 200, 120), Is.EqualTo(original));
        }

        [Test]
        public void Pill_KeepsItsRoundEnds_WhenItGetsHigher()
        {
            var original = Draw(200, 60, RoundedRect(200, 60, 29));
            var border = SpriteSlicer.Auto(ref _tex, false, false);
            Assert.That(border.x, Is.InRange(25, 30));
            Assert.That(border.y, Is.InRange(25, 30), "the few equal rows in the middle are enough");
            Assert.That(Expand(_tex, border, 200, 60), Is.EqualTo(original));
        }

        [Test]
        public void VerticalGradient_IsSlicedHorizontally()
        {
            var original = Draw(200, 120, RoundedRect(200, 120, 20, (x, y) => new Color32((byte)(y * 2), 60, 200, 255)));
            var border = SpriteSlicer.Auto(ref _tex, false, false);
            Assert.That(border.x, Is.InRange(15, 21));
            Assert.That(border, Is.EqualTo(new Vector4(border.x, 0, border.x, 0)));
            Assert.That(_tex.height, Is.EqualTo(120));
            Assert.That(Expand(_tex, border, 200, 120), Is.EqualTo(original));
        }

        [Test]
        public void SlowGradient_IsNotUniform()
        {
            // neighbouring columns differ by at most one step
            Draw(400, 40, (x, y) => new Color32((byte)(x / 4), 60, 200, 255));
            var cols = SpriteSlicer.LongestUniform(_tex.GetPixels32(), 400, 40, true);
            Assert.That(cols.Length, Is.LessThanOrEqualTo(8));
        }

        [Test]
        public void SolidColour_NeedsNoBorders()
        {
            Draw(300, 4, (x, y) => Blue);
            Assert.That(SpriteSlicer.Auto(ref _tex, false, false), Is.EqualTo(Vector4.zero));
            Assert.That(new Vector2Int(_tex.width, _tex.height), Is.EqualTo(new Vector2Int(4, 4)));
        }

        [Test]
        public void Icon_StaysWhole_UnlessAsked()
        {
            // three lines in a square: equal columns in the middle, but less than half of them
            Shader icon = (x, y) => x >= 20 && x < 44 && y % 12 < 4 ? Blue : new Color32((byte)(x < 20 || x >= 44 ? x * 4 : 0), 0, 0, 255);
            Draw(64, 64, icon);
            Assert.That(SpriteSlicer.Auto(ref _tex, false, false), Is.EqualTo(Vector4.zero));
            Assert.That(_tex.width, Is.EqualTo(64));
            Assert.That(SpriteSlicer.Auto(ref _tex, true, false).x, Is.EqualTo(21));
        }

        [Test]
        public void Background_IsNeverGivenBorders()
        {
            Draw(200, 120, RoundedRect(200, 120, 20));
            Assert.That(SpriteSlicer.Auto(ref _tex, false, true), Is.EqualTo(Vector4.zero));
            Assert.That(_tex.width, Is.EqualTo(200));
        }

        [Test]
        public void GivenBorders_AreKept_AroundAPaintedMiddle()
        {
            var original = Draw(200, 120, RoundedRect(200, 120, 20, (x, y) => new Color32((byte)(x ^ y), (byte)x, (byte)y, 255)));
            var border = SpriteSlicer.AtBorders(ref _tex, new Vector4(20, 24, 20, 28));
            Assert.That(border, Is.EqualTo(new Vector4(20, 24, 20, 28)));
            Assert.That(_tex.GetPixels32(), Is.EqualTo(original));
        }

        [Test]
        public void GivenBorders_LargerThanTheSprite_AreFitted()
        {
            Draw(40, 40, RoundedRect(40, 40, 10));
            var border = SpriteSlicer.AtBorders(ref _tex, new Vector4(60, -5, 20, 30));
            Assert.That(border.x + border.z, Is.LessThan(40));
            Assert.That(border.x, Is.GreaterThan(border.z));
            Assert.That(border.y, Is.EqualTo(0));
            Assert.That(border.w, Is.EqualTo(30));
        }
    }
}
