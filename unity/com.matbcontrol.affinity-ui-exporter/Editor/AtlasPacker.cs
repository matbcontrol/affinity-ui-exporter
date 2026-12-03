using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AffinityUIExporter.Editor
{
    /// <summary>Places sprites on as little texture area as it finds: skyline packing, tried for many page widths. Pages need
    /// no power-of-two size, only multiples of four for block compression.</summary>
    internal static class AtlasPacker
    {
        public const int Align = 4;

        /// <summary>Pixels repeated around every sprite, so that filtering and compression blocks at its edges see only itself.
        /// </summary>
        public const int Padding = 4;

        public struct Page
        {
            public int width, height;
        }

        /// <summary>A cell on a page, from the page's bottom-left corner.</summary>
        public struct Place
        {
            public int page, x, y;
        }

        public static int AlignUp(int v) => (v + Align - 1) / Align * Align;

        /// <param name="cells">sizes including padding, multiples of <see cref="Align"/></param>
        public static List<Page> Pack(IReadOnlyList<Vector2Int> cells, int maxSize, out Place[] places)
        {
            places = new Place[cells.Count];
            var pages = new List<Page>();
            var order = Enumerable.Range(0, cells.Count).OrderByDescending(i => cells[i].y).ThenByDescending(i => cells[i].x).ToList();

            // larger than a page: a page of its own
            foreach (int i in order.Where(i => cells[i].x > maxSize || cells[i].y > maxSize).ToList())
            {
                places[i] = new Place { page = pages.Count };
                pages.Add(new Page { width = cells[i].x, height = cells[i].y });
                order.Remove(i);
            }

            while (order.Count > 0)
            {
                // the smallest page that holds everything
                int widest = order.Max(i => cells[i].x);
                long area = order.Sum(i => (long)cells[i].x * cells[i].y);
                int widthLimit = Math.Min(maxSize, Math.Max(widest, AlignUp((int)Math.Sqrt(area) * 2)));
                (int width, int height, Dictionary<int, Vector2Int> at) best = default;
                const int Tries = 64;
                for (int t = 0; t <= Tries; t++)
                {
                    int width = AlignUp(widest + (int)((long)(widthLimit - widest) * t / Tries));
                    if (width > maxSize || (t > 0 && width == best.width)) continue;
                    var at = Skyline(cells, order, width, maxSize, out int usedWidth, out int height);
                    if (at.Count < order.Count) continue;
                    if (best.at == null || (long)usedWidth * height < (long)best.width * best.height) best = (usedWidth, height, at);
                }
                // too much for one page: fill one and go on with the rest
                if (best.at == null)
                {
                    var at = Skyline(cells, order, maxSize, maxSize, out int usedWidth, out int height);
                    best = (usedWidth, height, at);
                }
                foreach (var pair in best.at) places[pair.Key] = new Place { page = pages.Count, x = pair.Value.x, y = pair.Value.y };
                pages.Add(new Page { width = best.width, height = best.height });
                order.RemoveAll(i => best.at.ContainsKey(i));
            }
            return pages;
        }

        // bottom-left skyline; cells that do not fit below maxHeight are left out
        private static Dictionary<int, Vector2Int> Skyline(IReadOnlyList<Vector2Int> cells, List<int> order, int width, int maxHeight, out int usedWidth, out int usedHeight)
        {
            var result = new Dictionary<int, Vector2Int>();
            var line = new List<(int x, int y, int w)> { (0, 0, width) };
            usedWidth = usedHeight = 0;
            foreach (int cell in order)
            {
                int w = cells[cell].x, h = cells[cell].y;
                int bestIndex = -1, bestTop = int.MaxValue, bestY = 0, bestWidth = int.MaxValue;
                for (int i = 0; i < line.Count; i++)
                {
                    if (line[i].x + w > width) break;
                    int y = 0, rest = w;
                    for (int j = i; rest > 0; j++) { y = Math.Max(y, line[j].y); rest -= line[j].w; }
                    int top = y + h;
                    if (top > maxHeight || top > bestTop || (top == bestTop && line[i].w >= bestWidth)) continue;
                    (bestIndex, bestTop, bestY, bestWidth) = (i, top, y, line[i].w);
                }
                if (bestIndex < 0) continue;
                int x = line[bestIndex].x;
                result[cell] = new Vector2Int(x, bestY);
                usedWidth = Math.Max(usedWidth, x + w);
                usedHeight = Math.Max(usedHeight, bestTop);

                // the cell's top becomes part of the skyline
                line.Insert(bestIndex, (x, bestTop, w));
                for (int i = bestIndex + 1; i < line.Count;)
                {
                    int covered = x + w - line[i].x;
                    if (covered <= 0) break;
                    if (covered >= line[i].w) { line.RemoveAt(i); continue; }
                    line[i] = (line[i].x + covered, line[i].y, line[i].w - covered);
                    break;
                }
                for (int i = line.Count - 2; i >= 0; i--)
                    if (line[i].y == line[i + 1].y)
                    {
                        line[i] = (line[i].x, line[i].y, line[i].w + line[i + 1].w);
                        line.RemoveAt(i + 1);
                    }
            }
            return result;
        }

        /// <summary>Copies a sprite into a page, repeating its edge pixels over the rest of the cell.</summary>
        public static void Draw(Color32[] page, int pageWidth, PixelImage sprite, Vector2Int cellAt, Vector2Int cellSize, int padding)
        {
            for (int y = 0; y < cellSize.y; y++)
            {
                int sy = Mathf.Clamp(y - padding, 0, sprite.height - 1) * sprite.width;
                int row = (cellAt.y + y) * pageWidth + cellAt.x;
                for (int x = 0; x < cellSize.x; x++) page[row + x] = sprite.px[sy + Mathf.Clamp(x - padding, 0, sprite.width - 1)];
            }
        }
    }
}
