// Side-by-side and difference image of two same-size PNGs (e.g. Affinity preview vs Unity render).
// Usage: node tools/png-compare.mjs a.png b.png out-prefix [scale] [x,y,w,h]   (optional crop, in source pixels)
import { readFileSync, writeFileSync } from 'node:fs';
import { deflateSync } from 'node:zlib';
import { decodePng } from './png-info.mjs';

const [fa, fb, prefix, scaleArg = '0.25', cropArg] = process.argv.slice(2);
const A = decodePng(readFileSync(fa)), B = decodePng(readFileSync(fb));
if (A.w !== B.w || A.h !== B.h) throw new Error(`size mismatch ${A.w}x${A.h} vs ${B.w}x${B.h}`);
const step = Math.max(1, Math.round(1 / Number(scaleArg)));
const [cx, cy, cw, ch] = cropArg ? cropArg.split(",").map(Number) : [0, 0, A.w, A.h];
const rgb = (P, x, y) => { const i = ((y + cy) * P.w + x + cx) * P.bpp; const a = P.ch === 4 ? P.px[i + 3] / 255 : 1; return [P.px[i] * a, P.px[i + 1] * a, P.px[i + 2] * a]; };

const crcT = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (b) => { let c = 0xffffffff; for (const x of b) c = crcT[(c ^ x) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
const chunk = (t, d) => { const l = Buffer.alloc(4); l.writeUInt32BE(d.length); const td = Buffer.concat([Buffer.from(t), d]); const c = Buffer.alloc(4); c.writeUInt32BE(crc(td)); return Buffer.concat([l, td, c]); };
function writePng(file, w, h, fill) {
  const raw = Buffer.alloc(h * (w * 3 + 1));
  for (let y = 0; y < h; y++) { raw[y * (w * 3 + 1)] = 0; for (let x = 0; x < w; x++) raw.set(fill(x, y).map((v) => Math.max(0, Math.min(255, Math.round(v)))), y * (w * 3 + 1) + 1 + x * 3); }
  const ih = Buffer.alloc(13); ih.writeUInt32BE(w, 0); ih.writeUInt32BE(h, 4); ih[8] = 8; ih[9] = 2;
  writeFileSync(file, Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ih), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]));
}

const W = Math.floor(cw / step), H = Math.floor(ch / step);
writePng(`${prefix}_side_by_side.png`, W * 2 + 8, H, (x, y) => (x < W ? rgb(A, x * step, y * step) : x < W + 8 ? [255, 255, 255] : rgb(B, (x - W - 8) * step, y * step)));
let sum = 0, n = 0, big = 0;
writePng(`${prefix}_diff.png`, W, H, (x, y) => {
  const a = rgb(A, x * step, y * step), b = rgb(B, x * step, y * step);
  const d = (Math.abs(a[0] - b[0]) + Math.abs(a[1] - b[1]) + Math.abs(a[2] - b[2])) / 3;
  sum += d; n++; if (d > 24) big++;
  const g = (a[0] + a[1] + a[2]) / 9; // faint greyscale context
  return [g + d * 3, g, g];
});
console.log(`mean |diff| ${(sum / n).toFixed(2)}/255, pixels off by >24: ${(100 * big / n).toFixed(2)}%`);
