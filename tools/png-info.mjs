// Quick PNG inspector: size, colour type, alpha coverage, transparent border, opaque bbox.
import { readFileSync } from 'node:fs';
import { inflateSync } from 'node:zlib';

export function decodePng(buf) {
  let p = 8, w, h, depth, ctype, idat = [];
  while (p < buf.length) {
    const len = buf.readUInt32BE(p), type = buf.toString('ascii', p + 4, p + 8), data = buf.subarray(p + 8, p + 8 + len);
    if (type === 'IHDR') { w = data.readUInt32BE(0); h = data.readUInt32BE(4); depth = data[8]; ctype = data[9]; }
    if (type === 'IDAT') idat.push(data);
    p += 12 + len;
  }
  const ch = { 0: 1, 2: 3, 4: 2, 6: 4 }[ctype];
  const bpp = ch * depth / 8, stride = w * bpp, raw = inflateSync(Buffer.concat(idat)), px = Buffer.alloc(h * stride);
  for (let y = 0; y < h; y++) {
    const f = raw[y * (stride + 1)], src = raw.subarray(y * (stride + 1) + 1, (y + 1) * (stride + 1)), out = px.subarray(y * stride, (y + 1) * stride), prev = y ? px.subarray((y - 1) * stride, y * stride) : null;
    for (let x = 0; x < stride; x++) {
      const a = x >= bpp ? out[x - bpp] : 0, b = prev ? prev[x] : 0, c = prev && x >= bpp ? prev[x - bpp] : 0;
      let v = src[x];
      if (f === 1) v += a; else if (f === 2) v += b; else if (f === 3) v += (a + b) >> 1;
      else if (f === 4) { const pp = a + b - c, pa = Math.abs(pp - a), pb = Math.abs(pp - b), pc = Math.abs(pp - c); v += pa <= pb && pa <= pc ? a : pb <= pc ? b : c; }
      out[x] = v & 255;
    }
  }
  return { w, h, depth, ctype, ch, bpp, px };
}

export function pngInfo(file) {
  const { w, h, depth, ctype, ch, bpp, px } = decodePng(readFileSync(file));
  const info = { file, w, h, depth, ctype, hasAlpha: ch === 2 || ch === 4 };
  if (info.hasAlpha && depth === 8) {
    let minX = w, minY = h, maxX = -1, maxY = -1, transparent = 0, partial = 0;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const a = px[y * w * bpp + x * bpp + (ch - 1)];
      if (a === 0) transparent++; else { if (a < 255) partial++; if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y; }
    }
    info.transparentPct = +(100 * transparent / (w * h)).toFixed(1);
    info.partialPct = +(100 * partial / (w * h)).toFixed(1);
    info.contentBox = { x: minX, y: minY, w: maxX - minX + 1, h: maxY - minY + 1 };
    info.margins = { l: minX, t: minY, r: w - 1 - maxX, b: h - 1 - maxY };
  }
  return info;
}

if (process.argv[1] && process.argv[1].endsWith('png-info.mjs')) {
  for (const f of process.argv.slice(2)) console.log(JSON.stringify(pngInfo(f)));
}
