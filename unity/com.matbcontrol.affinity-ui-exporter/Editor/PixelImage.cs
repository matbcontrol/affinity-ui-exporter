using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AffinityUIExporter.Editor
{
    /// <summary>Pixels of a baked sprite on their way into an atlas: rows from the bottom up, straight alpha.</summary>
    internal sealed class PixelImage
    {
        public readonly int width, height;
        public readonly Color32[] px;

        public PixelImage(int width, int height, Color32[] px)
        {
            this.width = width;
            this.height = height;
            this.px = px;
        }

        public static PixelImage Load(string path)
        {
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                tex.LoadImage(File.ReadAllBytes(path), false);
                return new PixelImage(tex.width, tex.height, tex.GetPixels32());
            }
            finally
            {
                Object.DestroyImmediate(tex);
            }
        }

        // ------------------------------------------------------------------ trimming

        /// <summary>Without fully transparent borders. crop: the kept part, in pixels from the top-left corner.</summary>
        public PixelImage Trimmed(out RectInt crop)
        {
            crop = new RectInt(0, 0, width, height);
            int minX = width, minY = height, maxX = -1, maxY = -1;
            for (int y = 0; y < height; y++)
                for (int x = 0, i = y * width; x < width; x++, i++)
                {
                    if (px[i].a == 0) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            if (maxX < 0) return this; // nothing visible: keep as is
            int w = maxX - minX + 1, h = maxY - minY + 1;
            if (w == width && h == height) return this;
            var result = new Color32[w * h];
            for (int y = 0; y < h; y++) Array.Copy(px, (minY + y) * width + minX, result, y * w, w);
            crop = new RectInt(minX, height - 1 - maxY, w, h);
            return new PixelImage(w, h, result);
        }

        /// <summary>This image on a transparent canvas of another size. x, y: where its top-left corner lies on the canvas,
        /// from the canvas' top-left corner; what sticks out is cut off.</summary>
        public PixelImage OnCanvas(int x, int y, int canvasWidth, int canvasHeight)
        {
            if (x == 0 && y == 0 && canvasWidth == width && canvasHeight == height) return this;
            var result = new Color32[canvasWidth * canvasHeight];
            int bottom = canvasHeight - y - height; // rows go up
            int from = Math.Max(0, -x), count = Math.Min(width, canvasWidth - x) - from;
            for (int row = 0; row < height && count > 0; row++)
                if (bottom + row >= 0 && bottom + row < canvasHeight)
                    Array.Copy(px, row * width + from, result, (bottom + row) * canvasWidth + x + from, count);
            return new PixelImage(canvasWidth, canvasHeight, result);
        }

        // ------------------------------------------------------------------ background

        /// <summary>A sprite that had to be baked together with the screen's background (below an Overlay-like layer) lies
        /// on a sprite with that background alone. Where it shows nothing but the background it becomes transparent: the
        /// background can then cover a screen of other proportions without a visible border around this sprite, and the
        /// sprite can be trimmed. Only areas connected to the image border are cut, so colours inside that happen to match
        /// the background stay. Soft transitions (glows, shadows) fade out; the result differs from the original by at
        /// most a quarter of <c>Fade</c>.</summary>
        public void CutBackground(PixelImage background)
        {
            const int Fade = 8; // difference from the background, in 1/255, at which a pixel is fully kept
            if (background.width != width || background.height != height) return;
            var b = background.px;
            var seen = new bool[px.Length];
            var queue = new Stack<int>();
            void Visit(int i)
            {
                if (seen[i]) return;
                seen[i] = true;
                int d = Math.Max(Math.Abs(px[i].r - b[i].r), Math.Max(Math.Abs(px[i].g - b[i].g), Math.Abs(px[i].b - b[i].b)));
                if (d >= Fade || b[i].a < 255) return;
                px[i].a = (byte)(255 * d / Fade);
                queue.Push(i);
            }
            for (int x = 0; x < width; x++) { Visit(x); Visit((height - 1) * width + x); }
            for (int y = 0; y < height; y++) { Visit(y * width); Visit(y * width + width - 1); }
            while (queue.Count > 0)
            {
                int i = queue.Pop(), x = i % width;
                if (x > 0) Visit(i - 1);
                if (x < width - 1) Visit(i + 1);
                if (i >= width) Visit(i - width);
                if (i < px.Length - width) Visit(i + width);
            }
        }

        // ------------------------------------------------------------------ shadows and glows

        /// <summary>The outer shadow or glow of a layer: what this picture of the layer shows and the one without the effect
        /// does not. The effect has one colour and lies below the layer, so the part the layer hides is unknown. It is filled
        /// from the visible part: smoothly, or with the closest pixels, which keeps straight edges uniform for slicing.</summary>
        public PixelImage EffectBehind(PixelImage layer, bool smooth)
        {
            var b = layer.px;
            var alpha = new float[px.Length];
            var known = new float[px.Length];
            double red = 0, green = 0, blue = 0, total = 0;
            bool Opaque(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && b[y * width + x].a >= 242;
            for (int y = 0, i = 0; y < height; y++)
                for (int x = 0; x < width; x++, i++)
                {
                    // the antialiased edge of an opaque layer hides too much to measure the effect there
                    if (Opaque(x, y) || (b[i].a > 127 && (Opaque(x - 1, y) || Opaque(x + 1, y) || Opaque(x, y - 1) || Opaque(x, y + 1)))) continue;
                    int more = px[i].a - b[i].a;
                    known[i] = 1f;
                    alpha[i] = Mathf.Clamp01(more / (255f - b[i].a));
                    if (more <= 0) continue;
                    red += px[i].r * px[i].a - b[i].r * b[i].a;
                    green += px[i].g * px[i].a - b[i].g * b[i].a;
                    blue += px[i].b * px[i].a - b[i].b * b[i].a;
                    total += more;
                }
            if (smooth) FillSmoothly(alpha, known, width, height);
            else FillWithClosest(alpha, known);

            var result = new Color32[px.Length];
            if (total <= 0) return new PixelImage(width, height, result);
            byte r = Byte((float)(red / total)), g = Byte((float)(green / total)), bl = Byte((float)(blue / total));
            for (int i = 0; i < result.Length; i++) result[i] = new Color32(r, g, bl, Byte(alpha[i] * 255f));
            return new PixelImage(width, height, result);
        }

        // from a version of half the size, and so on; then evens out the steps
        private static void FillSmoothly(float[] values, float[] known, int w, int h)
        {
            if (Array.TrueForAll(known, k => k > 0f) || (w == 1 && h == 1)) return;
            int cw = (w + 1) / 2, ch = (h + 1) / 2;
            var coarse = new float[cw * ch];
            var coarseKnown = new float[cw * ch];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (known[y * w + x] <= 0f) continue;
                    coarse[y / 2 * cw + x / 2] += values[y * w + x];
                    coarseKnown[y / 2 * cw + x / 2]++;
                }
            for (int i = 0; i < coarse.Length; i++)
                if (coarseKnown[i] > 0f) coarse[i] /= coarseKnown[i];
            FillSmoothly(coarse, coarseKnown, cw, ch);

            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (known[y * w + x] > 0f) continue;
                    float u = Mathf.Clamp((x + 0.5f) / 2f - 0.5f, 0f, cw - 1f), v = Mathf.Clamp((y + 0.5f) / 2f - 0.5f, 0f, ch - 1f);
                    int x0 = (int)u, y0 = (int)v, x1 = Math.Min(cw - 1, x0 + 1), y1 = Math.Min(ch - 1, y0 + 1);
                    values[y * w + x] = Mathf.Lerp(Mathf.Lerp(coarse[y0 * cw + x0], coarse[y0 * cw + x1], u - x0), Mathf.Lerp(coarse[y1 * cw + x0], coarse[y1 * cw + x1], u - x0), v - y0);
                }
            for (int pass = 0; pass < 4; pass++)
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (known[i] > 0f) continue;
                        values[i] = (values[x > 0 ? i - 1 : i] + values[x < w - 1 ? i + 1 : i] + values[y > 0 ? i - w : i] + values[y < h - 1 ? i + w : i]) / 4f;
                    }
        }

        private void FillWithClosest(float[] values, float[] known)
        {
            var queue = new Queue<int>();
            for (int i = 0; i < known.Length; i++)
                if (known[i] > 0f) queue.Enqueue(i);
            void Spread(int from, int to)
            {
                if (known[to] > 0f) return;
                known[to] = 1f;
                values[to] = values[from];
                queue.Enqueue(to);
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % width;
                if (x > 0) Spread(i, i - 1);
                if (x < width - 1) Spread(i, i + 1);
                if (i >= width) Spread(i, i - width);
                if (i < known.Length - width) Spread(i, i + width);
            }
        }

        // ------------------------------------------------------------------ transparent pixels

        /// <summary>Gives fully transparent pixels the colour of the closest visible ones. They are black in the PNG, and
        /// filtering (a sprite drawn at another size) and block compression would darken the edges with it.</summary>
        public void FillTransparentColours()
        {
            var queue = new Queue<int>();
            var done = new bool[px.Length];
            for (int i = 0; i < px.Length; i++)
                if (px[i].a > 0) done[i] = true;
            for (int i = 0; i < px.Length; i++)
                if (done[i] && HasOpenNeighbour(i, done)) queue.Enqueue(i);
            void Spread(int from, int to)
            {
                if (done[to]) return;
                done[to] = true;
                px[to] = new Color32(px[from].r, px[from].g, px[from].b, 0);
                queue.Enqueue(to);
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), x = i % width;
                if (x > 0) Spread(i, i - 1);
                if (x < width - 1) Spread(i, i + 1);
                if (i >= width) Spread(i, i - width);
                if (i < px.Length - width) Spread(i, i + width);
            }
        }

        private bool HasOpenNeighbour(int i, bool[] done)
        {
            int x = i % width;
            return (x > 0 && !done[i - 1]) || (x < width - 1 && !done[i + 1]) || (i >= width && !done[i - width]) || (i < px.Length - width && !done[i + width]);
        }

        // ------------------------------------------------------------------ smooth images

        private const int MinPixelsToReduce = 4096;
        private const float SmallError = 2f, LargeError = 5f, ShareOfLargerErrors = 0.005f; // premultiplied, in 1/255

        /// <summary>Glows, soft shadows and gradients look the same when the GPU enlarges them from a half, a quarter or an
        /// eighth of their size. Returns the smallest such version, or the image itself when it has details.</summary>
        public PixelImage Reduced()
        {
            var best = this;
            if (px.Length < MinPixelsToReduce || !LooksSmooth()) return best;
            foreach (int factor in new[] { 2, 4, 8 })
            {
                int w = Math.Max(4, (width + factor - 1) / factor), h = Math.Max(4, (height + factor - 1) / factor);
                if (w >= best.width && h >= best.height) break;
                var small = Resample(Math.Min(w, width), Math.Min(h, height));
                if (!LooksLike(small)) break;
                best = small;
            }
            return best;
        }

        // a quick look at some neighbours, to spare most images the full comparison
        private bool LooksSmooth()
        {
            int step = Math.Max(1, px.Length / 20000), count = 0, steep = 0;
            for (int i = 0; i < px.Length - width - 1; i += step)
            {
                if (i % width == width - 1) continue;
                count++;
                if (Difference(px[i], px[i + 1]) > 12 || Difference(px[i], px[i + width]) > 12) steep++;
            }
            return steep <= count * 0.01f;
        }

        private static int Difference(Color32 a, Color32 b) => Math.Max(Math.Abs(a.a - b.a),
            Math.Max(Math.Abs(a.r * a.a - b.r * b.a), Math.Max(Math.Abs(a.g * a.a - b.g * b.a), Math.Abs(a.b * a.a - b.b * b.a))) / 255);

        /// <summary>The whole image on fewer pixels: every new pixel is the average of the area it covers.</summary>
        internal PixelImage Resample(int w, int h)
        {
            // columns first, premultiplied; plus the plain colours for fully transparent areas
            var narrow = new float[w * height * 4];
            var plain = new float[w * height * 3];
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    float from = (float)x * width / w, to = (float)(x + 1) * width / w;
                    float r = 0, g = 0, b = 0, a = 0, pr = 0, pg = 0, pb = 0;
                    for (int s = (int)from; s < to && s < width; s++)
                    {
                        float part = Math.Min(to, s + 1) - Math.Max(from, s);
                        var c = px[y * width + s];
                        r += part * c.r * c.a; g += part * c.g * c.a; b += part * c.b * c.a; a += part * c.a;
                        pr += part * c.r; pg += part * c.g; pb += part * c.b;
                    }
                    float n = 1f / (to - from);
                    int i = y * w + x;
                    narrow[i * 4] = r * n; narrow[i * 4 + 1] = g * n; narrow[i * 4 + 2] = b * n; narrow[i * 4 + 3] = a * n;
                    plain[i * 3] = pr * n; plain[i * 3 + 1] = pg * n; plain[i * 3 + 2] = pb * n;
                }
            });
            var result = new Color32[w * h];
            Parallel.For(0, h, y =>
            {
                float from = (float)y * height / h, to = (float)(y + 1) * height / h;
                for (int x = 0; x < w; x++)
                {
                    float r = 0, g = 0, b = 0, a = 0, pr = 0, pg = 0, pb = 0;
                    for (int s = (int)from; s < to && s < height; s++)
                    {
                        float part = Math.Min(to, s + 1) - Math.Max(from, s);
                        int i = s * w + x;
                        r += part * narrow[i * 4]; g += part * narrow[i * 4 + 1]; b += part * narrow[i * 4 + 2]; a += part * narrow[i * 4 + 3];
                        pr += part * plain[i * 3]; pg += part * plain[i * 3 + 1]; pb += part * plain[i * 3 + 2];
                    }
                    float n = 1f / (to - from);
                    result[y * w + x] = a > 1e-3f ? new Color32(Byte(r / a), Byte(g / a), Byte(b / a), Byte(a * n)) : new Color32(Byte(pr * n), Byte(pg * n), Byte(pb * n), 0);
                }
            });
            return new PixelImage(w, h, result);
        }

        private static byte Byte(float v) => (byte)Math.Max(0f, Math.Min(255f, v + 0.5f));

        // compares with what bilinear filtering makes of the small version at this image's size
        private bool LooksLike(PixelImage small)
        {
            int larger = 0, limit = (int)(px.Length * ShareOfLargerErrors);
            bool failed = false;
            Parallel.For(0, height, (y, state) =>
            {
                float v = Math.Max(0f, Math.Min(small.height - 1f, (y + 0.5f) * small.height / height - 0.5f));
                int y0 = (int)v, y1 = Math.Min(small.height - 1, y0 + 1);
                float fy = v - y0;
                int own = 0;
                for (int x = 0; x < width; x++)
                {
                    float u = Math.Max(0f, Math.Min(small.width - 1f, (x + 0.5f) * small.width / width - 0.5f));
                    int x0 = (int)u, x1 = Math.Min(small.width - 1, x0 + 1);
                    float fx = u - x0;
                    Color32 a = small.px[y0 * small.width + x0], b = small.px[y0 * small.width + x1], c = small.px[y1 * small.width + x0], d = small.px[y1 * small.width + x1];
                    float Mix(byte p, byte q, byte r, byte s) => (p + (q - p) * fx) * (1 - fy) + (r + (s - r) * fx) * fy;
                    float alpha = Mix(a.a, b.a, c.a, d.a), k = alpha / 255f;
                    var o = px[y * width + x];
                    float ok = o.a / 255f;
                    float error = Math.Max(Math.Abs(alpha - o.a), Math.Max(Math.Abs(Mix(a.r, b.r, c.r, d.r) * k - o.r * ok),
                        Math.Max(Math.Abs(Mix(a.g, b.g, c.g, d.g) * k - o.g * ok), Math.Abs(Mix(a.b, b.b, c.b, d.b) * k - o.b * ok))));
                    if (error > LargeError) { failed = true; state.Stop(); return; }
                    if (error > SmallError) own++;
                }
                if (own > 0 && Interlocked.Add(ref larger, own) > limit) { failed = true; state.Stop(); }
            });
            return !failed;
        }

        // ------------------------------------------------------------------ comparing

        public bool SameAs(PixelImage other)
        {
            if (width != other.width || height != other.height) return false;
            for (int i = 0; i < px.Length; i++)
            {
                Color32 a = px[i], b = other.px[i];
                if (a.r != b.r || a.g != b.g || a.b != b.b || a.a != b.a) return false;
            }
            return true;
        }

        public int ContentHash()
        {
            unchecked
            {
                int hash = width * 397 ^ height;
                foreach (var c in px) hash = hash * 31 + (c.r | c.g << 8 | c.b << 16 | c.a << 24);
                return hash;
            }
        }
    }
}
