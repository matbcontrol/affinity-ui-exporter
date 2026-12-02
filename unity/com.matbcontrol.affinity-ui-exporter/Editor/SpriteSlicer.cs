using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AffinityUIExporter.Editor
{
    /// <summary>9-slicing of baked sprites. Panels, buttons and lines have a middle where all columns (or rows) are the
    /// same: it is cut out of the texture, and the sprite gets borders so that a sliced Image draws the original picture
    /// at the design size and keeps the corners when the element is resized. Sprites without such a middle stay whole,
    /// unless the designer gave the borders.</summary>
    internal static class SpriteSlicer
    {
        private const int Tolerance = 1; // in 1/255, premultiplied
        private const float MinUniform = 0.5f; // part of an axis that must be uniform to slice a sprite without being asked
        private const int Kept = 4; // columns or rows left of a uniform range: one on each side joins the borders

        /// <summary>A range of equal columns or rows, [from, to).</summary>
        internal struct Range
        {
            public int from, to;
            public int Length => to - from;
        }

        /// <summary>Slices a sprite by its uniform middle. Replaces the texture when it gets smaller; returns the borders
        /// in texture pixels (left, bottom, right, top), zero when the sprite needs none.</summary>
        /// <param name="requested">the designer asked for slicing: accept uniform ranges of any size</param>
        /// <param name="scalesAsWhole">the element is only ever scaled (a background that covers the screen): cut uniform
        /// axes, but add no borders</param>
        public static Vector4 Auto(ref Texture2D tex, bool requested, bool scalesAsWhole)
        {
            int w = tex.width, h = tex.height;
            var px = tex.GetPixels32();
            Range cols = LongestUniform(px, w, h, true), rows = LongestUniform(px, w, h, false);

            bool useCols, useRows;
            if (scalesAsWhole)
            {
                useCols = cols.Length == w;
                useRows = rows.Length == h;
            }
            else if (requested)
            {
                useCols = cols.Length >= 2;
                useRows = rows.Length >= 2;
            }
            else
            {
                useCols = cols.Length >= MinUniform * w;
                useRows = rows.Length >= MinUniform * h;
                // the round ends of a pill leave only a few equal rows in the middle: enough to keep its shape
                if (useCols && cols.Length < w && !useRows) useRows = IsCentral(rows, h);
                else if (useRows && rows.Length < h && !useCols) useCols = IsCentral(cols, w);
            }

            var border = Vector4.zero;
            if (useCols && cols.Length < w) { border.x = cols.from + 1; border.z = w - cols.to + 1; }
            if (useRows && rows.Length < h) { border.y = rows.from + 1; border.w = h - rows.to + 1; }
            Cut(ref tex, px, useCols ? cols : default, useRows ? rows : default);
            return border;
        }

        /// <summary>Slices a sprite at the given borders (left, bottom, right, top; texture pixels). The middle is cut
        /// out where it is uniform, and kept otherwise.</summary>
        public static Vector4 AtBorders(ref Texture2D tex, Vector4 border)
        {
            int w = tex.width, h = tex.height;
            Clamp(ref border.x, ref border.z, w);
            Clamp(ref border.y, ref border.w, h);
            var px = tex.GetPixels32();
            var cols = new Range { from = (int)border.x, to = w - (int)border.z };
            var rows = new Range { from = (int)border.y, to = h - (int)border.w };
            Cut(ref tex, px, IsUniform(px, w, h, true, cols) ? cols : default, IsUniform(px, w, h, false, rows) ? rows : default);
            return border;
        }

        // whole pixels, at least one of them left between the borders
        private static void Clamp(ref float a, ref float b, int size)
        {
            a = Mathf.Max(0, Mathf.Round(a));
            b = Mathf.Max(0, Mathf.Round(b));
            if (a + b < size) return;
            a = Mathf.Floor((size - 1) * a / (a + b));
            b = size - 1 - a;
        }

        private static bool IsCentral(Range r, int size) =>
            r.Length >= 2 && Mathf.Abs((r.from + r.to - size) * 0.5f) <= 0.1f * size;

        internal static Range LongestUniform(Color32[] px, int w, int h, bool columns)
        {
            int count = columns ? w : h, start = 0;
            var best = new Range();
            for (int i = 1; i <= count; i++)
            {
                // against the first column of the range, so a slow gradient does not count as uniform
                if (i < count && Same(px, w, h, columns, start, i)) continue;
                if (i - start > best.Length) best = new Range { from = start, to = i };
                start = i;
            }
            return best;
        }

        private static bool IsUniform(Color32[] px, int w, int h, bool columns, Range r)
        {
            for (int i = r.from + 1; i < r.to; i++)
                if (!Same(px, w, h, columns, r.from, i)) return false;
            return true;
        }

        private static bool Same(Color32[] px, int w, int h, bool columns, int i, int j)
        {
            int a = columns ? i : i * w, b = columns ? j : j * w, step = columns ? w : 1;
            for (int n = columns ? h : w; n > 0; n--, a += step, b += step)
            {
                Color32 p = px[a], q = px[b];
                if (Math.Abs(p.a - q.a) > Tolerance ||
                    Math.Abs(p.r * p.a - q.r * q.a) > Tolerance * 255 ||
                    Math.Abs(p.g * p.a - q.g * q.a) > Tolerance * 255 ||
                    Math.Abs(p.b * p.a - q.b * q.a) > Tolerance * 255) return false;
            }
            return true;
        }

        private static void Cut(ref Texture2D tex, Color32[] px, Range cols, Range rows)
        {
            int cutX = Math.Max(0, cols.Length - Kept), cutY = Math.Max(0, rows.Length - Kept);
            if (cutX == 0 && cutY == 0) return;
            int w = tex.width, newW = w - cutX, newH = tex.height - cutY;
            int firstX = cols.from + Kept / 2, firstY = rows.from + Kept / 2; // first removed column and row
            var result = new Color32[newW * newH];
            for (int y = 0; y < newH; y++)
            {
                int src = (cutY > 0 && y >= firstY ? y + cutY : y) * w, dst = y * newW;
                if (cutX == 0)
                {
                    Array.Copy(px, src, result, dst, newW);
                    continue;
                }
                Array.Copy(px, src, result, dst, firstX);
                Array.Copy(px, src + firstX + cutX, result, dst + firstX, newW - firstX);
            }
            Object.DestroyImmediate(tex);
            tex = new Texture2D(newW, newH, TextureFormat.RGBA32, false);
            tex.SetPixels32(result);
            tex.Apply(false, false);
        }
    }
}
