// Composite an RGBA PNG over a solid background colour and write an RGB PNG (for visual checks).
// Usage: node tools/png-composite.mjs in.png out.png [r,g,b] [scale]
import { readFileSync, writeFileSync } from 'node:fs';
import { deflateSync } from 'node:zlib';
import { decodePng } from './png-info.mjs';

const [input, output, bgArg = '42,36,64', scaleArg = '1'] = process.argv.slice(2);
const bg = bgArg.split(',').map(Number);
const step = Math.max(1, Math.round(1 / Number(scaleArg)));
const { w, h, bpp, ch, px } = decodePng(readFileSync(input));
const ow = Math.floor(w / step), oh = Math.floor(h / step);
const raw = Buffer.alloc(oh * (ow * 3 + 1));
for (let y = 0; y < oh; y++) {
  raw[y * (ow * 3 + 1)] = 0;
  for (let x = 0; x < ow; x++) {
    const i = (y * step) * w * bpp + (x * step) * bpp;
    const a = ch === 4 ? px[i + 3] / 255 : 1;
    for (let c = 0; c < 3; c++) raw[y * (ow * 3 + 1) + 1 + x * 3 + c] = Math.round(px[i + c] * a + bg[c] * (1 - a));
  }
}
const crcTable = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (buf) => { let c = 0xffffffff; for (const b of buf) c = crcTable[(c ^ b) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
const chunk = (type, data) => { const len = Buffer.alloc(4); len.writeUInt32BE(data.length); const td = Buffer.concat([Buffer.from(type), data]); const c = Buffer.alloc(4); c.writeUInt32BE(crc(td)); return Buffer.concat([len, td, c]); };
const ihdr = Buffer.alloc(13); ihdr.writeUInt32BE(ow, 0); ihdr.writeUInt32BE(oh, 4); ihdr[8] = 8; ihdr[9] = 2;
writeFileSync(output, Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]));
console.log(`${output}: ${ow}x${oh}`);
