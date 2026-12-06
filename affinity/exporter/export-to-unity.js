// Unity UI Exporter for Affinity 1.2.0 - exports UI screens from Affinity by Canva for Unity (uGUI).
// https://github.com/matbcontrol/affinity-ui-exporter (MIT)
//
// Runs inside Affinity 3.3+ on the current document: from the Scripts Library (shows a settings dialog, remembers the
// settings in the document), or through Affinity's MCP server (tools/affinity-mcp.mjs run ... --set key=value).
//
// Output: <export folder>/<name>/, for each screen (every visible artboard, or the whole spread without artboards):
//   <Screen>.affui                  layout (JSON, format v1, see docs/ARCHITECTURE.md)
//   <Screen>_assets~/*.png          baked sprites (the "~" keeps Unity from importing the folder by itself)
//   <Screen>_assets~/_preview.png   with exportPreview: render of the whole screen, reference for visual comparison
//   <Screen>_assets~/_sprites.json  the sprites, so that an export with onlySelected can keep those of other layers
// The Unity package imports each .affui and keeps a <Screen>.prefab next to it in sync.
//
// What it does:
//   * text stays LIVE (TextMeshPro in Unity): content, per-run font / weight / size / colour / tracking, alignment,
//     paragraph spacing, shadow / glow / outline, linear gradients; text with effects TextMeshPro cannot reproduce is baked;
//   * everything else is BAKED by Affinity's own renderer into PNG "runs" (consecutive decorative layers rendered
//     together), so effects and blend modes are exact;
//   * outer glows and shadows with the blend mode Screen or Add become sprites of their own, below their layer;
//   * groups that contain live text are kept as containers, unless the group has effects, masks or a non-normal blend:
//     then it is baked whole and the report says so;
//   * the painted scene behind the UI (full-screen pictures and effects at the bottom of a screen, and whatever an opaque
//     picture hides) is treated as a mock-up: one picture, for reference only;
//   * writes a persistent id into every exported layer as the tag "unity.id" (one undo step).
//     THE DOCUMENT BECOMES MODIFIED: save it so the ids survive.
//
// Layer name tags (case-insensitive): [mock] skip, [bake] force bake, [live] force live (text), [anchor:top-right],
// [stretch], [stretch:x], [stretch:y] how the element follows its parent when the screen has another size; [9slice],
// [9slice:24], [9slice:24,16], [9slice:left,top,right,bottom] own sprite with fixed corners and edges, [9slice:off] own
// sprite without; [split] on a group: every layer in it becomes an object of its own; [button] a button, with the layers
// [normal], [hover], [pressed], [selected] and [disabled] in its group as states (they can be hidden); [fill:left],
// [fill:right], [fill:top], [fill:bottom], [fill:radial] a bar or a timer, drawn full, [fill:left,70%] with a first value;
// [prefab] or [prefab:Name] on repeated groups: instances of one prefab, [prefab:Name,main] on the one that defines it.
//
// Never saves or closes the document and never edits geometry (text frames get another height in a preview, which Affinity
// throws away); layers hidden and effects changed for a moment during an export are restored, and their steps are taken out of the history. The selection stays.

const { Document, FileExportOptions, FileExportArea } = require('/document.js');
const { Selection } = require('/selections.js');
const { Application } = require('/application.js');
const { Buffer } = require('/buffer.js');
const { Dialog, DialogResult } = require('/dialog.js');
const { DocumentCommand, CompoundCommandBuilder } = require('/commands.js');
const { File } = require('/fs.js');
const { FileSystemApi, CopyOptions } = require('affinity:fs');
const { NodeRenderingEngine, NodeRenderingEngineOptions, RasterFormat } = require('/rasterobject.js');
const { NodeApi } = require('affinity:dom');
const { Transform } = require('/geometry.js');
const Common = require('affinity:common');
const FillsNative = require('affinity:fills');
const { FillDescriptor } = require('/fills.js');
const { Colour } = require('/colours.js');
const LayerFxNative = require('affinity:layereffects');
const LineNative = require('affinity:linestyles');
const StoryNative = require('affinity:story');
const FontsNative = require('affinity:fonts');

const CONFIG = {
  dialog: true, // ask for the settings below in a dialog (Scripts Library); runs through MCP pass dialog: false
  documentTitle: null, // null = current document; otherwise the title of an open document
  exportName: null, // export folder name, and the screen name when the document has no artboards; null = document title
  artboards: null, // null = every visible artboard is a screen; or a list of artboard names to export
  outputFolder: null, // where export folders are written; null = <Desktop>/AffinityExport. A folder inside a Unity
                      // project's Assets imports by itself. From the Scripts Library the folder must be listed in
                      // Settings > Scripting > File System access; through MCP only the Desktop is writable.
  bakeScale: 1, // sprite pixels per document pixel: 1; 2 = @2x sprites; 0.5 for a 4K design of a 1080p game (layout stays in document pixels)
  writeIds: true,
  idKey: 'unity.id',
  autoMockCoverage: 0.9, // pictures covering >= 90% of the screen can belong to the mock-up scene behind the UI
  exportPreview: false, // _preview.png, the whole screen as Affinity draws it, for comparing; it takes about a fifth of the time
  onlySelected: false, // render only the sprites of the selected layers again; the others come from the last export into the same folder
  autoAnchors: true, // infer anchors from the layout; false = only [anchor:...] / [stretch] tags, the rest top-left
};

// options passed by the caller (tools/affinity-mcp.mjs run --set key=value) override the defaults above
Object.assign(CONFIG, globalThis.SCRIPT_OPTIONS || {});

const SEPARABLE_BLENDS = new Set(['Normal', 'Add', 'Screen', 'Multiply']);
const LIVE_TEXT_FX = new Set(['OuterShadow', 'OuterGlow', 'Outline']);
const PAINT_FX = new Set(['GradientOverlay', 'ColourOverlay']); // recolour the glyphs: live when the result is a colour or a linear gradient

// ---------------------------------------------------------------- helpers

let report = [];
function warn(node, message, level = 'warning') {
  report.push({ level, layer: node ? pathOf(node) : null, message });
}

function safe(fn, fallback) {
  try {
    const v = fn();
    return v === undefined ? fallback : v;
  } catch (e) {
    return fallback;
  }
}

function enumName(E, v) {
  if (v === null || v === undefined || !E) return null;
  const raw = typeof v === 'object' && 'value' in v ? v.value : v;
  for (const k of E.keys) {
    const ev = E[k];
    if (ev === v || (ev && ev.value === raw) || ev === raw) return k;
  }
  return String(raw);
}

function hex(colour, alphaMul = 1) {
  const c = safe(() => colour.rgba8, null);
  if (!c) return null;
  const h = (n) => Math.max(0, Math.min(255, Math.round(n))).toString(16).padStart(2, '0');
  return '#' + h(c.r) + h(c.g) + h(c.b) + h(c.alpha * alphaMul);
}

function children(node) {
  const list = [];
  let c = safe(() => node.firstChild, null);
  while (c) {
    list.push(c);
    c = safe(() => c.nextSibling, null);
  }
  return list;
}

const parentPath = new Map();
function pathOf(node) {
  return parentPath.get(String(node.nodeId)) || safe(() => node.description, '?');
}

// A text layer that nobody named is called like its text, and square brackets in a text are no tags.
const hasOwnName = (node) => !isText(node) || safe(() => node.userDescription, '-') !== '';

function tagsOf(node) {
  const name = hasOwnName(node) ? safe(() => node.description, '') || '' : '';
  const tags = {};
  for (const m of name.matchAll(/\[([a-z0-9]+)(?::([^\]]*))?\]/gi)) tags[m[1].toLowerCase()] = m[2] === undefined ? true : m[2];
  return tags;
}

function cleanName(node) {
  const name = safe(() => node.description, '') || '';
  return (hasOwnName(node) ? name.replace(/\s*\[[^\]]*\]\s*/g, ' ') : name).trim() || 'Layer';
}

function rectsOverlap(a, b) {
  return a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
}

const isBox = (b) => !!b && isFinite(b.x) && isFinite(b.y) && b.width > 0 && b.height > 0 && Math.abs(b.x) <= 1e7;

function exactBox(node) {
  const b = safe(() => NodeApi.getExactSpreadVisibleBox(node.handle, false, false), null), all = endlessBox(node);
  if (!isBox(b)) return all;
  if (!all) return b;
  const x = Math.min(b.x, all.x), y = Math.min(b.y, all.y);
  return { x, y, width: Math.max(b.x + b.width, all.x + all.width) - x, height: Math.max(b.y + b.height, all.y + all.height) - y };
}

// Fill layers have no limits: Affinity draws them on the whole page or artboard, and knows no exact box of them. They look like
// empty pixel layers, which have no visible box either. -> the area that a fill layer covers, or those in a group; or null
const endlessBoxes = new Map(); // node id -> box
function endlessBox(node) {
  const raster = cls(node) === 'RasterNode';
  if (!raster && !isGroup(node)) return null;
  const id = String(node.nodeId);
  if (!endlessBoxes.has(id)) {
    let box = null;
    if (raster) {
      const visible = safe(() => node.spreadVisibleBox, null);
      if (isBox(visible) && !isBox(safe(() => NodeApi.getExactSpreadVisibleBox(node.handle, false, false), null))) box = visible;
    } else if (!children(node).some((c) => /Mask/.test(cls(c)))) { // a mask limits them
      box = children(node).filter((c) => safe(() => c.isVisible, true) !== false).map(endlessBox).find(Boolean) || null;
    }
    endlessBoxes.set(id, box);
  }
  return endlessBoxes.get(id);
}
const isFillLayer = (node) => cls(node) === 'RasterNode' && !!endlessBox(node);

// Visible box of nodes on the screen, to 1/1000 px. Affinity fits exactly this area into the PNG of a selection, also when
// it starts or ends between pixels.
function visibleRect(nodes) {
  let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
  for (const n of nodes) {
    const b = exactBox(n);
    if (!b) continue;
    x0 = Math.min(x0, b.x); y0 = Math.min(y0, b.y);
    x1 = Math.max(x1, b.x + b.width); y1 = Math.max(y1, b.y + b.height);
  }
  if (!isFinite(x0)) return null;
  const round = (v) => Math.round(v * 1000) / 1000;
  return { x: round(x0 - screen.x), y: round(y0 - screen.y), w: round(x1 - x0), h: round(y1 - y0) };
}

function rectOf(b) {
  return b ? { x: b.x - screen.x, y: b.y - screen.y, w: b.width, h: b.height } : null;
}

function unionRects(rects) {
  const rs = rects.filter(Boolean);
  if (!rs.length) return null;
  const x0 = Math.min(...rs.map((r) => r.x)), y0 = Math.min(...rs.map((r) => r.y));
  const x1 = Math.max(...rs.map((r) => r.x + r.w)), y1 = Math.max(...rs.map((r) => r.y + r.h));
  return { x: x0, y: y0, w: x1 - x0, h: y1 - y0 };
}

const cls = (n) => (n && n.constructor && n.constructor.name) || 'Unknown';
const isText = (n) => /TextNode$/.test(cls(n));
const isGroup = (n) => cls(n) === 'GroupNode' || cls(n) === 'ContainerNode';
const isRaster = (n) => cls(n) === 'RasterNode' || cls(n) === 'ImageNode';
const blendOf = (n) => enumName(Common.BlendMode, safe(() => n.blendMode, null)) || 'Normal';

function visibleEffects(node) {
  const lfx = safe(() => node.layerEffectsInterface, null);
  if (!lfx || !safe(() => lfx.hasAnyVisibleEffects, false)) return [];
  return (safe(() => lfx.effects, []) || []).filter((e) => safe(() => e.enabled, true));
}

function hasEnclosures(node) {
  return (safe(() => [...node.enclosures], []) || []).length > 0;
}

// ---------------------------------------------------------------- ids

const usedIds = new Set();
const pendingTags = []; // [node, id]
function newId() {
  let id;
  do id = 'u' + Math.random().toString(16).slice(2, 10) + Math.random().toString(16).slice(2, 6);
  while (usedIds.has(id));
  return id;
}

const idByNode = new Map(); // nodeId -> id given in this export (a node can start more than one entry while runs merge)
function idFor(node) {
  const key = String(node.nodeId);
  if (idByNode.has(key)) return idByNode.get(key);
  const id = assignId(node);
  idByNode.set(key, id);
  return id;
}

function assignId(node) {
  const existing = safe(() => (node.hasKey(CONFIG.idKey) ? node.getValueForKey(CONFIG.idKey) : null), null);
  if (existing && !usedIds.has(existing)) {
    usedIds.add(existing);
    return existing;
  }
  if (existing) warn(node, `duplicate ${CONFIG.idKey} "${existing}" (copied layer?), assigned a new id`, 'info');
  const id = newId();
  usedIds.add(id);
  pendingTags.push([node, id]);
  return id;
}

// ---------------------------------------------------------------- text

function dumpEffect(fx) {
  const type = enumName(LayerFxNative.LayerEffectType, safe(() => fx.type, null));
  const e = {
    type,
    opacity: safe(() => fx.opacity, 1),
    blend: enumName(Common.BlendMode, safe(() => fx.blendMode, null)),
  };
  for (const k of ['radius', 'intensity', 'angle', 'offset']) {
    const v = safe(() => fx[k], undefined);
    if (typeof v === 'number') e[k] = v;
  }
  const col = safe(() => fx.colour, null);
  if (col) e.colour = hex(col);
  const align = safe(() => fx.alignment, null);
  if (align !== null) e.alignment = enumName(LineNative.StrokeAlignment, align);
  return e;
}

function fillColour(fd) {
  if (!fd) return null;
  const fill = safe(() => fd.fill, null);
  const type = enumName(FillsNative.FillType, safe(() => fd.fillType, null));
  if (type === 'Solid') return { colour: hex(safe(() => fill.colour, null)), gradient: false };
  if (type === 'Gradient') {
    const stops = safe(() => fill.gradient.stops, []);
    return { colour: stops.length ? hex(stops[0].colour) : null, gradient: true };
  }
  return { colour: null, gradient: type !== 'None' && type !== null };
}

// ---------------------------------------------------------------- fonts

// PostScript name -> { ps, family, live, baked }. Missing fonts are reported: Affinity silently draws a substitute,
// so the preview and every baked sprite with that text would use the wrong font.
let fontsUsed = new Map();
function noteFont(ps, family, live) {
  if (!ps) return;
  const f = fontsUsed.get(ps) || { ps, family, live: 0, baked: 0 };
  if (live) f.live++; else f.baked++;
  fontsUsed.set(ps, f);
}

let installedPs = null;
function isFontInstalled(ps) {
  if (!installedPs) {
    installedPs = new Set();
    safe(() => FontsNative.FontFamilyApi.enumerate((fam) => {
      FontsNative.FontFamilyApi.enumerateFonts(fam, (font) => { installedPs.add(String(FontsNative.FontApi.getPostscriptName(font)).toLowerCase()); return 0; });
      return 0;
    }), null);
  }
  return installedPs.size === 0 || installedPs.has(String(ps).toLowerCase()); // empty set = enumeration unavailable, do not warn
}

function storyFonts(story) {
  const out = [];
  const len = safe(() => story.length, 0);
  let pos = 0, guard = 0;
  while (story && pos < len && guard++ < 500) {
    const end = Math.max(pos + 1, safe(() => story.getGlyphAttsRunEnd(pos, len), len));
    const font = safe(() => story.getGlyphAtts(pos).font, null);
    if (font) out.push({ ps: safe(() => font.postscriptName, null), family: safe(() => font.familyName, null) });
    pos = end;
  }
  return out;
}

// fonts of visible text inside layers that get baked
function collectBakedFonts(node) {
  if (safe(() => node.isVisible, true) === false) return;
  if (isText(node)) for (const f of storyFonts(safe(() => node.story, null))) noteFont(f.ps, f.family, false);
  for (const c of children(node)) collectBakedFonts(c);
}

// The colours a text ends up with, measured in a large render of the layer alone: all overlays, blend modes and opacities are
// in it. -> { colour } | { from, to, stops } (a linear gradient, points on the screen) | null (something else)
const textPaints = new Map();
function textPaint(node) {
  const key = String(node.nodeId);
  if (!textPaints.has(key)) textPaints.set(key, safe(() => measurePaint(node), null));
  return textPaints.get(key);
}

function measurePaint(node) {
  // parts of different colours would look like a gradient with hard steps
  const story = node.story, colours = new Set();
  for (let at = 0, end; at < story.length; at = end) {
    end = Math.max(at + 1, story.getGlyphAttsRunEnd(at, story.length));
    const fill = fillColour(safe(() => story.getGlyphAtts(at).brushFill, null));
    colours.add(fill && fill.gradient ? 'gradient' : fill && fill.colour);
  }
  if (colours.size > 1) return null;

  const box = exactBox(node), place = textPlace(node), text = place.rect;
  const options = NodeRenderingEngineOptions.create();
  options.scale = Math.min(160 / text.h, 2048 / box.width);
  options.isIsolatedRendering = true;
  const engine = NodeRenderingEngine.create(node, RasterFormat.RGBA8, options);
  const buffer = engine.createCompatibleBuffer(true).buffer;
  const px = new Uint8Array(buffer.arrayBuffer || buffer);
  const { width, height } = engine;
  // Pixels inside the glyphs: as opaque as the layer, not of an outline's colour, and no such pixels around them. Shadows
  // show through a translucent text, so it can only be measured without them.
  let most = 0;
  for (let i = 3; i < px.length; i += 4) most = Math.max(most, px[i]);
  const others = visibleEffects(node).filter((e) => !PAINT_FX.has(effectType(e)));
  if (most < 250 && (most < 25 || others.length)) return null;
  const outlines = others.filter((e) => effectType(e) === 'Outline').map((e) => hex(safe(() => e.colour, null))).filter(Boolean)
    .map((c) => [1, 3, 5].map((k) => parseInt(c.slice(k, k + 2), 16)));
  const face = new Uint8Array(width * height);
  for (let i = 0; i < face.length; i++) {
    face[i] = px[i * 4 + 3] >= most - 2 && !outlines.some((c) => c.every((v, k) => Math.abs(v - px[i * 4 + k]) <= 16)) ? 1 : 0;
  }
  const inside = [];
  const r = outlines.length ? 2 : 1; // the outline's edge is antialiased too
  for (let y = r; y < height - r; y++) for (let x = r; x < width - r; x++) {
    const i = y * width + x;
    if (face[i] && face[i - r] && face[i + r] && face[i - r * width] && face[i + r * width]) inside.push(i);
  }
  if (inside.length < 50) return null;
  const points = [];
  for (let k = 0; k < inside.length; k += Math.max(1, inside.length / 4000)) {
    const i = inside[Math.floor(k)], x = i % width, y = Math.floor(i / width);
    points.push({ x: box.x - screen.x + (x + 0.5) / width * box.width, y: box.y - screen.y + (y + 0.5) / height * box.height, c: [px[i * 4], px[i * 4 + 1], px[i * 4 + 2]] });
  }
  const paint = fitPaint(points);
  if (!paint) return null;
  const toHex = (c) => '#' + c.map((v) => Math.max(0, Math.min(255, Math.round(v))).toString(16).padStart(2, '0')).join('') + 'ff';
  if (paint.colour) return { colour: toHex(paint.colour) };
  // the axis through the middle of the text, as if the text was not turned
  const [dx, dy] = paint.direction;
  const cx = text.x + text.w / 2, cy = text.y + text.h / 2;
  const at = (p) => { const d = p - (cx * dx + cy * dy); return turnBack({ x: cx + dx * d, y: cy + dy * d }, text, place.rotation); };
  return { from: at(paint.start), to: at(paint.end), stops: paint.stops.map(([t, c]) => ({ at: Math.round(t * 1000) / 1000, colour: toHex(c) })) };
}

// How strong a glow is close to the letters: its average opacity up to a tenth of the font size away from them. The glow of
// TextMeshPro is narrow, so a wide and faint one would come out too strong with the opacity of the effect.
const GLOW_REACH = 0.1;
function glowNear(node, fontSize) {
  const box = exactBox(node);
  const options = NodeRenderingEngineOptions.create();
  options.scale = Math.min(80 / fontSize, 2048 / box.width);
  options.isIsolatedRendering = true;
  const engine = NodeRenderingEngine.create(node, RasterFormat.RGBA8, options);
  const buffer = engine.createCompatibleBuffer(true).buffer;
  const px = new Uint8Array(buffer.arrayBuffer || buffer);
  const { width, height } = engine, reach = GLOW_REACH * fontSize * options.scale;
  if (reach < 2) return undefined;
  // distances to the letters, from both corners
  const far = new Float32Array(width * height);
  for (let i = 0; i < far.length; i++) far[i] = px[i * 4 + 3] >= 250 ? 0 : 1e6;
  const pass = (from, to, step) => {
    for (let i = from; i !== to; i += step) {
      const x = i % width, left = step > 0 ? x > 0 : x < width - 1, right = step > 0 ? x < width - 1 : x > 0, up = i - step * width;
      let d = far[i];
      if (left) d = Math.min(d, far[i - step] + 1);
      if (up >= 0 && up < far.length) {
        d = Math.min(d, far[up] + 1);
        if (left) d = Math.min(d, far[up - step] + 1.41);
        if (right) d = Math.min(d, far[up + step] + 1.41);
      }
      far[i] = d;
    }
  };
  pass(0, far.length, 1);
  pass(far.length - 1, -1, -1);
  let sum = 0, count = 0;
  for (let i = 0; i < far.length; i++) if (far[i] >= 1.4 && far[i] <= reach) { sum += px[i * 4 + 3] / 255; count++; }
  return count ? Math.round(sum / count * 1000) / 1000 : undefined;
}

// the box of a text as if it was not turned, and its angle
function textPlace(node) {
  const upright = safe(() => uprightBox(node.baseBox, node.baseToSpreadTransform.data), null);
  const box = safe(() => node.spreadBaseBox, null);
  if (!upright || !isFinite(upright.x + upright.y + upright.width + upright.height)) return { rect: rectOf(box), rotation: 0 };
  return { rect: rectOf(upright.rotation ? upright : box), rotation: upright.rotation, skewed: upright.skewed, mirrored: upright.mirrored };
}

// The stroke of letters from the character settings (not the Outline effect): { width, colour, alignment }, or null.
function strokeOf(a) {
  const fill = fillColour(safe(() => a.penFill, null));
  if (!fill || (!fill.colour && !fill.gradient)) return null;
  const line = safe(() => a.lineStyleDescriptor, null), width = safe(() => line.lineStyle.weight, 0) || 0;
  if (!(width > 0)) return null;
  const alignment = enumName(LineNative.StrokeAlignment, safe(() => line.strokeAlignment, null)) || 'Centre', behind = safe(() => line.isBehind, false);
  if (behind && alignment === 'Inside') return null;
  const half = behind && alignment === 'Centre'; // the letter covers the inner half
  return {
    width: half ? width / 2 : width, alignment: half ? 'Outside' : alignment, colour: fill.colour,
    plain: !fill.gradient && enumName(LineNative.LineType, safe(() => line.lineStyle.type, null)) === 'Solid', scales: safe(() => line.isScale, false) === true,
  };
}

// The stroke that all letters of a text have. same: false when it is on some of them only, or one TextMeshPro cannot draw.
const letterStrokes = new Map();
function letterStroke(node) {
  const id = String(node.nodeId);
  if (!letterStrokes.has(id)) letterStrokes.set(id, safe(() => {
    const story = node.story, found = [];
    for (let at = 0, end; at < story.length; at = end) {
      end = Math.max(at + 1, story.getGlyphAttsRunEnd(at, story.length));
      if (story.getText(at, end - at).trim()) found.push(strokeOf(story.getGlyphAtts(at)));
    }
    const stroke = found.find(Boolean) || null;
    return { stroke, same: found.every((s) => JSON.stringify(s) === JSON.stringify(stroke)) && (!stroke || stroke.plain) };
  }, { stroke: null, same: true }));
  return letterStrokes.get(id);
}

function textNode(node, id) {
  const story = safe(() => node.story, null);
  const kind = cls(node) === 'FrameTextNode' ? 'frame' : 'art';
  // Art text: glyphs are scaled by the full base->spread transform. Frame text: the node transform only resizes
  // the frame, glyphs are scaled by the parents only (localToSpreadTransform).
  const xf = kind === 'art' ? safe(() => node.baseToSpreadTransform, null) : safe(() => node.localToSpreadTransform, null);
  const d = xf && xf.data ? xf.data : null;
  const scale = d ? Math.sqrt(Math.abs(d[0] * d[4] - d[1] * d[3])) : 1;
  if (d) {
    const sx = Math.hypot(d[0], d[3]), sy = Math.hypot(d[1], d[4]);
    if (Math.abs(sx - sy) / Math.max(sx, sy) > 0.02) warn(node, `text is scaled non-uniformly (${sx.toFixed(3)} x ${sy.toFixed(3)}); exported with the average scale`);
  }
  const place = textPlace(node);
  if (place.skewed || place.mirrored) warn(node, `live text cannot be ${place.skewed ? 'skewed' : 'mirrored'}; exported without it`);

  const len = safe(() => story.length, 0);
  let gradientFill = false;
  const runs = [];
  let pos = 0;
  let guard = 0;
  while (story && pos < len && guard++ < 500) {
    const end = Math.max(pos + 1, safe(() => story.getGlyphAttsRunEnd(pos, len), len));
    const a = safe(() => story.getGlyphAtts(pos), null);
    const font = a ? safe(() => a.font, null) : null;
    const fc = a ? fillColour(safe(() => a.brushFill, null)) : null;
    if (fc && fc.gradient) gradientFill = true;
    const highlight = a ? fillColour(safe(() => a.highlightFill, null)) : null;
    noteFont(safe(() => font.postscriptName, null), safe(() => font.familyName, null), true);
    runs.push({
      text: safe(() => story.getText(pos, end - pos), ''),
      font: { ps: safe(() => font.postscriptName, null), family: safe(() => font.familyName, null), weight: safe(() => font.weight, null), italic: safe(() => font.isItalic, null) },
      size: (safe(() => a.height, 0) || 0) * scale,
      tracking: safe(() => a.characterSpacing, 0) || 0,
      colour: fc ? fc.colour : null,
      highlight: (highlight && highlight.colour) || undefined,
    });
    pos = end;
  }

  const p = safe(() => story.getParagraphAtts(0), null);
  const paraKey = (q) => q ? [enumName(StoryNative.ParagraphAlignXType, safe(() => q.alignXType, null)), enumName(StoryNative.ParagraphLeadingType, safe(() => q.leadingType, null)), safe(() => q.relativeLeading, null), safe(() => q.absoluteLeading, null), safe(() => q.spaceBefore, null), safe(() => q.spaceAfter, null)].join('|') : '';
  for (let at = safe(() => story.getParagraphAttsRunEnd(0, len), len), g = 0; at < len && g < 200; g++) {
    const q = safe(() => story.getParagraphAtts(at), null);
    if (paraKey(q) !== paraKey(p)) { warn(node, 'paragraphs use different alignment, leading or spacing; settings of the first paragraph are exported'); break; }
    at = Math.max(at + 1, safe(() => story.getParagraphAttsRunEnd(at, len), len));
  }
  // the character panel's leading override replaces the paragraph's leading
  const overrideOf = (at) => { const a = safe(() => story.getGlyphAtts(at), null); return (a && (safe(() => a.leadingOverrideType.value ?? a.leadingOverrideType, 0) || 0) !== 0 && safe(() => a.absoluteLeading, 0)) || 0; };
  const leadingOverride = len ? overrideOf(0) * scale : 0;

  let visible = visibleEffects(node);
  const painted = visible.some((e) => PAINT_FX.has(effectType(e))) || gradientFill;
  const paint = painted ? textPaint(node) : null;
  if (paint) visible = visible.filter((e) => !PAINT_FX.has(effectType(e)));
  else if (gradientFill) warn(node, 'gradient text fill exported as its first colour');
  if (paint && paint.colour) for (const r of runs) r.colour = paint.colour;
  const effects = visible.map(dumpEffect);
  for (const effect of blendedEffects(node)) {
    // TextMeshPro draws effects as Normal: with the colour they have over the design they look the same there
    const { colour } = lookOf(effect, []);
    const shown = visible.filter((fx) => effectType(fx) === effect.type).map((fx) => effects[visible.indexOf(fx)])
      .find((e) => e.blend === effect.blend && e.colour && [0, 1, 2].every((k) => parseInt(e.colour.slice(1 + 2 * k, 3 + 2 * k), 16) === Math.round(effect.colour[k] * 255)));
    if (colour && shown) {
      shown.colour = '#' + colour.map((v) => Math.round(v * 255).toString(16).padStart(2, '0')).join('') + shown.colour.slice(7);
      shown.blend = 'Normal';
    }
  }
  for (const e of effects) {
    if (!LIVE_TEXT_FX.has(e.type)) warn(node, `text effect ${e.type} is not reproduced live yet (TextMeshPro)`);
  }
  const { stroke } = letterStroke(node);
  if (stroke && !effects.some((e) => e.type === 'Outline')) {
    effects.push({ type: 'Outline', opacity: 1, blend: 'Normal', radius: stroke.width * (stroke.scales ? scale : 1), colour: stroke.colour, alignment: stroke.alignment });
  }
  const glow = effects.find((e) => e.type === 'OuterGlow');
  if (glow && runs.length) glow.near = safe(() => glowNear(node, runs[0].size), undefined);
  const blend = blendOf(node);
  if (blend !== 'Normal') warn(node, `text layer blend ${blend} is approximated`);

  return {
    kind: 'text',
    id,
    name: cleanName(node),
    rect: place.rect,
    rotation: place.rotation || undefined,
    textKind: kind,
    text: safe(() => node.text, ''),
    runs,
    align: enumName(StoryNative.ParagraphAlignXType, p ? safe(() => p.alignXType, null) : null) || 'Left',
    leading: p ? { type: enumName(StoryNative.ParagraphLeadingType, safe(() => p.leadingType, null)), relative: safe(() => p.relativeLeading, null), absolute: (safe(() => p.absoluteLeading, 0) || 0) * scale, modern: safe(() => p.useModernLeading, null), override: leadingOverride || undefined } : null,
    paragraphSpacing: p ? paragraphSpacing({
      before: (safe(() => p.spaceBefore, 0) || 0) * scale,
      after: (safe(() => p.spaceAfter, 0) || 0) * scale,
      sum: safe(() => p.isSumBeforeAndAfterSpace, false),
      beforeMode: enumName(StoryNative.ParagraphUseSpaceBeforeMode, safe(() => p.useSpaceBeforeMode, null)),
      sameStyle: safe(() => p.useSpaceBetweenSameStyles, false) ? (safe(() => p.spaceBetweenSameStyles, 0) || 0) * scale : null,
    }) : null,
    opacity: safe(() => node.globalOpacity, 1),
    blend,
    effects,
    gradient: paint && paint.stops ? paint : undefined,
  };
}

// The SDK does not tell how a frame aligns its text vertically. So all frames get much higher in a preview, which is not
// recorded in the history, and their texts show where they go. entries: frame texts of a screen, gets "valign".
function alignFrames(doc, entries) {
  const frames = entries.map((e) => ({ e, node: entryNodes.get(e)[0] })).filter(({ node }) => !safe(() => node.textFrameInterface.isMultiFrameTextFlow, false));
  if (!frames.length) return;
  const corners = (node) => { const b = exactBox(node); return b && { x0: b.x, y0: b.y, x1: b.x + b.width, y1: b.y + b.height }; };
  const builder = CompoundCommandBuilder.create();
  for (const f of frames) safe(() => {
    const m = f.node.baseToSpreadTransform, box = f.node.baseBox;
    const height = box.height * Math.hypot(m.data[1], m.data[4]);
    f.before = corners(f.node);
    // much more than any text that does not fit
    f.extra = 20 * Math.max(height, f.before.x1 - f.before.x0 + f.before.y1 - f.before.y0);
    f.down = [m.data[1], m.data[4]].map((v) => v / Math.hypot(m.data[1], m.data[4]));
    const higher = Transform.createTranslate(0, box.y).multiply(Transform.createScale(1, 1 + f.extra / height)).multiply(Transform.createTranslate(0, -box.y));
    builder.addCommand(DocumentCommand.createTransform(Selection.create(doc, f.node), m.multiply(higher).multiply(f.node.spreadToBaseTransform), {}));
    f.ready = true;
  }, null);
  const asked = frames.filter((f) => f.ready);
  if (!asked.length) return;
  try {
    doc.executeCommand(builder.createCommand(), true);
    for (const f of asked) f.after = corners(f.node);
  } catch (err) {
    warn(asked[0].node, 'Affinity did not tell how text frames align their text vertically, so all start at the top: ' + (err && err.message || err));
  } finally {
    safe(() => doc.clearPreviews(), null);
  }
  for (const { e, node, before, after, extra, down } of asked) {
    if (!after) continue;
    const align = frameAlignment(before, after, extra, down);
    if (align === 'Justify') warn(node, 'text is justified vertically; Unity keeps its lines together at the top');
    else if (align !== 'Top') e.valign = align;
  }
}

// ---------------------------------------------------------------- classification

// Reasons a text layer would look wrong as live TextMeshPro text. Such text is baked unless tagged [live].
const effectType = (e) => enumName(LayerFxNative.LayerEffectType, safe(() => e.type, null));

function liveTextBlockers(node) {
  const reasons = [];
  const painted = [];
  for (const e of visibleEffects(node)) {
    const type = effectType(e);
    if (PAINT_FX.has(type)) painted.push(type);
    else if (!LIVE_TEXT_FX.has(type)) reasons.push(type);
  }
  if (painted.length && (reasons.length || !textPaint(node))) reasons.push(...painted);
  const blend = blendOf(node);
  if (blend !== 'Normal') reasons.push('blend ' + blend);
  const { stroke, same } = letterStroke(node);
  if (!same) reasons.push('stroke on some of the letters');
  else if (stroke && visibleEffects(node).some((e) => effectType(e) === 'Outline')) reasons.push('stroke and outline');
  const place = textPlace(node);
  if (place.skewed) reasons.push('skewed');
  if (place.mirrored) reasons.push('mirrored');
  return [...new Set(reasons)];
}

function isLiveText(node) {
  if (!isText(node)) return false;
  const tags = tagsOf(node);
  if (tags.bake || tags.fill !== undefined) return false;
  return tags.live || liveTextBlockers(node).length === 0;
}

// Layers inside a group that become buttons, states of a button, bars or nested prefabs: they need objects of their own.
function controlsIn(group) {
  return children(group).flatMap((n) => {
    const tags = tagsOf(n), bar = tags.fill !== undefined && !tags.mock;
    if (safe(() => n.isVisible, true) === false && !bar && !(stateOf(n) && tagsOf(group).button !== undefined)) return [];
    if (bar || tags.button !== undefined || componentOf(n) || (stateOf(n) && tagsOf(group).button !== undefined)) return [n];
    return isGroup(n) && !tags.bake && !tags.mock ? controlsIn(n) : [];
  });
}

function containsLive(node) {
  if (isText(node)) return isLiveText(node);
  if (!isGroup(node) || tagsOf(node).bake) return false;
  return children(node).some((c) => safe(() => c.isVisible, true) !== false && containsLive(c));
}

// Groups pass blending through (Affinity's default; the SDK cannot tell): an Add, Screen or Multiply layer inside blends
// with what lies below the group. Baked with the group it would blend with nothing, so the group stays a container. The same
// goes for Screen and Add glows that reach beyond the opaque layers of the sprite (cover: those below the group).
function blendsThrough(node, cover) {
  if (!isGroup(node) || tagsOf(node).bake || safe(() => node.globalOpacity, 1) < 0.999 || groupIsSplittable(node).length) return false;
  const layers = visibleLayers(children(node));
  return layers.some((c, i) => {
    const blend = blendOf(c), below = cover.concat(layers.slice(0, i));
    return (blend !== 'Normal' && SEPARABLE_BLENDS.has(blend)) || lightsBelow(c, below).length > 0 || blendsThrough(c, below);
  });
}

// ---------------------------------------------------------------- outer shadows and glows with a blend mode

const OUTER_FX = new Set(['OuterShadow', 'OuterGlow']);
// light on whatever the game draws below the sprite: a sprite of its own with the same blend mode
const LIGHT_BLENDS = new Set(['Screen', 'Add']);

// In drawing order: they lie below the layer, the shadows in their order and the glow on top of them.
function outerEffects(node) {
  if (!safe(() => node.layerEffectsInterface.hasAnyVisibleEffects, false)) return [];
  const found = [];
  let shadows = 0;
  for (const fx of safe(() => node.layerEffectsInterface.effects, []) || []) {
    const type = effectType(fx);
    if (!OUTER_FX.has(type)) continue;
    const index = type === 'OuterShadow' ? shadows++ : 0; // the commands count the shadows of a layer
    const blend = enumName(Common.BlendMode, safe(() => fx.blendMode, null)) || 'Normal', c = safe(() => fx.colour.rgba8, null);
    if (!c || !safe(() => fx.enabled, true) || !(safe(() => fx.opacity, 1) > 0)) continue;
    const reach = (safe(() => fx.radius, 0) || 0) + (safe(() => fx.offset, 0) || 0);
    found.push({ node, type, index, blend, reach, colour: [c.r / 255, c.g / 255, c.b / 255] });
  }
  return found.sort((a, b) => (a.type === 'OuterGlow') - (b.type === 'OuterGlow'));
}
const blendedEffects = (node) => (blendOf(node) === 'Normal' ? outerEffects(node).filter((e) => e.blend !== 'Normal') : []);

// small pictures of single layers: what a layer covers, and in which colours
const pictures = new Map();
function pictureOf(node) {
  const key = String(node.nodeId);
  if (!pictures.has(key)) {
    pictures.set(key, safe(() => {
      const box = exactBox(node);
      const options = NodeRenderingEngineOptions.create();
      options.scale = Math.min(1, 256 / Math.max(box.width, box.height));
      options.isIsolatedRendering = true;
      const engine = NodeRenderingEngine.create(node, RasterFormat.RGBA8, options);
      const buffer = engine.createCompatibleBuffer(true).buffer;
      return { box, width: engine.width, height: engine.height, px: new Uint8Array(buffer.arrayBuffer || buffer), blend: blendOf(node) };
    }, null));
  }
  return pictures.get(key);
}

function pixelAt(picture, x, y) {
  const { box, width, height, px } = picture;
  const u = Math.floor((x - box.x) / box.width * width), v = Math.floor((y - box.y) / box.height * height);
  if (u < 0 || v < 0 || u >= width || v >= height) return [0, 0, 0, 0];
  const i = (v * width + u) * 4;
  return [px[i] / 255, px[i + 1] / 255, px[i + 2] / 255, px[i + 3] / 255];
}

// layers shown for a moment during the export: states of buttons and hidden bars
const offstage = new Set();
const visibleLayers = (nodes) => nodes.filter((n) => safe(() => n.isVisible, true) !== false && !offstage.has(String(n.nodeId)) && exactBox(n));
function siblingsBelow(node) {
  const all = children(node.parent);
  return visibleLayers(all.slice(0, all.findIndex((n) => String(n.nodeId) === String(node.nodeId))));
}
function layersBelow(node) {
  const list = [];
  for (let n = node; n && String(n.nodeId) !== String(screen.root.nodeId); n = n.parent) list.unshift(...siblingsBelow(n));
  return list;
}

// cover: the layers below the node in the same sprite
const looks = new Map();
function lookOf(effect, cover) {
  const key = [effect.node, ...cover].map((n) => String(n.nodeId)).join(' ') + effect.type + effect.index;
  if (!looks.has(key)) looks.set(key, looksNormal(effect) ? SAME_LOOK : safe(() => measureLook(effect, cover), SAME_LOOK));
  return looks.get(key);
}

const SAME_LOOK = { differs: false, colour: null };
function measureLook(effect, cover) {
  const { node } = effect, own = pictureOf(node), b = exactBox(node), base = node.spreadBaseBox;
  const x0 = Math.max(b.x, screen.x, base.x - effect.reach), x1 = Math.min(b.x + b.width, screen.x + screen.w, base.x + base.width + effect.reach);
  const y0 = Math.max(b.y, screen.y, base.y - effect.reach), y1 = Math.min(b.y + b.height, screen.y + screen.h, base.y + base.height + effect.reach);
  if (!(x1 > x0) || !(y1 > y0)) return SAME_LOOK;
  const area = { x: x0, y: y0, width: x1 - x0, height: y1 - y0 };
  const picturesOf = (nodes) => nodes.filter((n) => rectsOverlap(exactBox(n), area)).map(pictureOf).filter(Boolean);

  const inSprite = picturesOf(visibleLayers(cover)).filter((p) => p.blend === 'Normal');
  const cols = Math.max(1, Math.min(48, Math.round(area.width))), rows = Math.max(1, Math.min(48, Math.round(area.height)));
  const samples = [];
  for (let r = 0; r < rows; r++) for (let c = 0; c < cols; c++) {
    const x = area.x + (c + 0.5) / cols * area.width, y = area.y + (r + 0.5) / rows * area.height;
    samples.push({ x, y, own: pixelAt(own, x, y)[3], cover: 1 - inSprite.reduce((open, p) => open * (1 - pixelAt(p, x, y)[3]), 1) });
  }
  if (samples.filter((p) => p.own * (1 - p.cover) > VISIBLE).length < 0.01 * samples.length) return SAME_LOOK;

  // the colours of everything below, only now: large pictures take a while
  const below = picturesOf(layersBelow(node));
  const fill = screen.artboard && fillColour(safe(() => screen.artboard.brushFillDescriptor, null));
  const bottom = fill && fill.colour ? [1, 3, 5, 7].map((k) => parseInt(fill.colour.slice(k, k + 2), 16) / 255) : [0, 0, 0, 0];
  for (const p of samples) p.under = below.reduce((colour, picture) => drawOver(colour, pixelAt(picture, p.x, p.y), picture.blend), bottom);
  return effectLook(effect, samples);
}

// In a component all instances need the same sprites, whatever lies below them.
const lightsBelow = (node, cover) => blendedEffects(node).filter((e) => LIGHT_BLENDS.has(e.blend) && (inComponent ? !looksNormal(e) : lookOf(e, cover).differs));

// effects that have sprites of their own: node id -> effects
const separated = new Map();
const sameEffect = (a, b) => String(a.node.nodeId) === String(b.node.nodeId) && a.type === b.type && a.index === b.index;

// Screen and Add effects of a layer that reach beyond its sprite, and the effects below them: the glow lies on the shadow.
// -> [{ effect, blend }] in drawing order
function effectSprites(node, cover) {
  const lights = lightsBelow(node, cover);
  const all = lights.length ? outerEffects(node) : [];
  const last = all.reduce((found, e, i) => (lights.some((l) => sameEffect(l, e)) ? i : found), -1);
  return all.slice(0, last + 1).map((effect) => ({ effect, blend: LIGHT_BLENDS.has(effect.blend) ? effect.blend : 'Normal' }));
}

// What to change on the effects while a sprite of these layers is rendered: effects with their own sprites disappear, and
// others that would blend with what is below the sprite get the colour they have over the design.
function effectChanges(nodes) {
  const changes = []; // { effect, hide, keepBox: hide it without making the layer smaller, colour }
  const visit = (node, cover) => {
    const own = separated.get(String(node.nodeId)) || [];
    for (const effect of own) changes.push({ effect, hide: true });
    for (const effect of blendedEffects(node)) {
      const colour = !own.some((e) => sameEffect(e, effect)) && lookOf(effect, cover).colour;
      if (colour) changes.push({ effect, colour });
    }
    let below = isGroup(node) ? cover : cover.concat(node);
    for (const child of visibleLayers(children(node))) {
      visit(child, below);
      below = below.concat(child);
    }
  };
  nodes.forEach((n, i) => visit(n, nodes.slice(0, i)));
  return changes;
}

// ---------------------------------------------------------------- changes for the moment of the export

// <changes> Tested by tools/test-anchors.mjs with a model of a document.
// Affinity saves pictures of the document as it is, without previews, so layers are hidden and effects changed for real. Every
// such change is one step that is undone afterwards: the steps of the designer stay, and nothing piles up in the history.
// Affinity also draws the open document again after every command, so commands that belong together are one.
const openChanges = []; // the latest one last
let changedForNow = false;

function runAsOne(doc, commands) {
  const builder = CompoundCommandBuilder.create();
  for (const command of commands) builder.addCommand(command);
  doc.executeCommand(builder.createCommand());
}

// -> a function that takes the change back; the latest change goes first. opposite: () => commands that do the same, in case
// the last step of the history is another one.
function changeForNow(doc, commands, opposite) {
  const before = doc.history.position;
  runAsOne(doc, commands);
  changedForNow = true;
  const change = { position: doc.history.position, name: doc.undoDescription };
  if (change.position === before) for (const c of openChanges) c.position--; // the history is full and lost its oldest step
  openChanges.push(change);
  return () => {
    openChanges.splice(openChanges.indexOf(change), 1);
    if (doc.history.position === change.position && doc.undoDescription === change.name) doc.undo();
    else runAsOne(doc, opposite());
  };
}

function withChange(doc, commands, opposite, fn) {
  if (!commands.length) return fn();
  const takeBack = changeForNow(doc, commands, opposite);
  try { return fn(); } finally { takeBack(); }
}

// "Redo" could still repeat the undone changes, which would hide layers of the designer. After any new step it does not (Affinity
// keeps them as another future of the step before), and setting the selection that is there anyway changes nothing.
function dropUndoneChanges(doc) {
  if (changedForNow && doc.canRedo) doc.executeCommand(DocumentCommand.createSetSelection(doc.selection));
  changedForNow = false;
}
// </changes>

const visibility = (doc, layers, visible) => (layers.length ? [DocumentCommand.createSetVisibility(Selection.create(doc, layers), visible)] : []);

// Runs fn while hidden layers are shown.
const withShown = (doc, layers, fn) => withChange(doc, visibility(doc, layers, true), () => visibility(doc, layers, false), fn);

// Runs fn while the effects are changed.
function withEffects(doc, changes, fn) {
  if (!changes.length) return fn();
  const current = ({ node, type, index }) => node.layerEffectsInterface.effects.filter((fx) => effectType(fx) === type)[index];
  const set = (list) => list.map(([{ node, type, index }, fx]) => (type === 'OuterGlow'
    ? DocumentCommand.createSetOuterGlowLayerEffect(Selection.create(doc, node), fx)
    : DocumentCommand.createSetOuterShadowLayerEffect(Selection.create(doc, node), fx, index)));
  const originals = changes.map(({ effect }) => [effect, current(effect).clone()]);
  const changed = changes.map(({ effect, colour, hide, keepBox }) => {
    const fx = current(effect).clone();
    if (hide && keepBox) fx.opacity = 0;
    else if (hide) fx.enabled = false;
    if (colour) {
      fx.colour = Colour.createRGBA8({ r: Math.round(colour[0] * 255), g: Math.round(colour[1] * 255), b: Math.round(colour[2] * 255), alpha: fx.colour.rgba8.alpha });
      fx.blendMode = Common.BlendMode.Normal;
    }
    return [effect, fx];
  });
  return withChange(doc, set(changed), () => set(originals), fn);
}

// ---------------------------------------------------------------- buttons

const BUTTON_STATES = ['hover', 'pressed', 'selected', 'disabled'];
const stateOf = (node) => BUTTON_STATES.find((state) => tagsOf(node)[state] !== undefined);

// What the pointer hits: the shape of the layers without their shadows and glows.
const hitBox = (nodes) => boxIn(screenAreaBox(), nodes);

// The layer that the states replace: [normal], or the lowest sprite of the button.
function normalLayer(button) {
  const layers = visibleLayers(children(button)).filter((n) => !stateOf(n) && !tagsOf(n).mock);
  return layers.find((n) => tagsOf(n).normal !== undefined) || layers.find((n) => !isText(n) || !isLiveText(n)) || null;
}

// ---------------------------------------------------------------- nested prefabs

// Groups with the same [prefab] name are instances of one prefab: node id -> { name, main }. The first group in the document
// defines it, or the one tagged main.
const components = new Map();
let inComponent = 0; // > 0 while the layers of such a group are walked

function collectComponents(roots) {
  components.clear();
  const byName = new Map();
  (function walk(list, inside) {
    for (const n of list) {
      const tags = tagsOf(n);
      if ((safe(() => n.isVisible, true) === false && !inside) || tags.mock || tags.bake) continue;
      if (tags.prefab !== undefined) {
        const component = parsePrefabTag(tags.prefab, cleanName(n));
        component.name = component.name.replace(/[\/:*?"<>|]+/g, '_'); // the name of the prefab file
        if (!isGroup(n)) component.problem = 'the [prefab] tag works on groups; it is ignored here';
        else if (groupIsSplittable(n).length) component.problem = `the [prefab] tag is ignored, because the group has ${groupIsSplittable(n).join(', ')}`;
        components.set(String(n.nodeId), component);
        if (!component.problem) byName.set(component.name, (byName.get(component.name) || []).concat(component));
      }
      if (isGroup(n)) walk(children(n), inside || tags.prefab !== undefined);
    }
  })(roots, false);
  for (const list of byName.values()) {
    const main = list.find((c) => c.main) || list[0];
    for (const c of list) c.main = c === main;
  }
}

const componentOf = (node) => { const c = components.get(String(node.nodeId)); return c && !c.problem ? c : null; };

// Hidden layers of a component become inactive objects: instances that show other layers have the same structure then.
const inactive = new Set(), shownLayers = [], hideShownLayers = [];
const hiddenParts = (container) => children(container).filter((n) => safe(() => n.isVisible, true) === false && !tagsOf(n).mock && tagsOf(n).fill === undefined &&
  !(stateOf(n) && tagsOf(container).button !== undefined) && exactBox(n));
function showParts(doc, nodes) {
  if (!nodes.length) return;
  hideShownLayers.push(changeForNow(doc, visibility(doc, nodes, true), () => visibility(doc, nodes, false)));
  shownLayers.push(...nodes);
  for (const n of nodes) { inactive.add(String(n.nodeId)); offstage.add(String(n.nodeId)); }
}

function groupIsSplittable(node) {
  const reasons = [];
  if (visibleEffects(node).length) reasons.push('layer effects');
  if (hasEnclosures(node)) reasons.push('mask/adjustment');
  const blend = blendOf(node);
  if (blend !== 'Normal') reasons.push(`blend ${blend}`);
  return reasons;
}

// ---------------------------------------------------------------- walk

// ---------------------------------------------------------------- anchors

// <anchors> Pure layout rules without SDK calls, tested by tools/test-anchors.mjs.
// Boxes are { x, y, w, h } relative to their container of size W x H. Anchors per axis: start, center, end, stretch.
const ANCHOR_EDGE = 0.1; // closer to an edge than this part of the container: the box belongs to that edge
const ANCHOR_BLEED = 0.01; // reaches both edges within this: the box fills the axis
const ANCHOR_NEAR = 0.025; // boxes closer than this part of the shorter side belong together (an icon and its number)
const ANCHOR_WIDE = 0.8; // boxes larger than this belong to no edge; container groups of this size can stretch

const fillsAxis = (lo, size, total) => lo <= ANCHOR_BLEED * total && lo + size >= (1 - ANCHOR_BLEED) * total;
const fillsBoth = (b, W, H) => fillsAxis(b.x, b.w, W) && fillsAxis(b.y, b.h, H);

function edgeOf(lo, size, total) {
  if (size >= ANCHOR_WIDE * total) return null;
  const before = lo / total, after = (total - lo - size) / total;
  if (before <= ANCHOR_EDGE && after > 2 * before) return 'start';
  if (after <= ANCHOR_EDGE && before > 2 * after) return 'end';
  return null;
}

function thirdOf(lo, size, total) {
  const c = (lo + size / 2) / total;
  return c < 1 / 3 ? 'start' : c > 2 / 3 ? 'end' : 'center';
}

// An element at an edge also follows the nearest side on the other axis (a coin counter in the top bar stays left);
// an element away from all edges belongs to the composition in the middle of the screen.
function inferAnchor(b, W, H) {
  const x = edgeOf(b.x, b.w, W), y = edgeOf(b.y, b.h, H);
  return {
    x: x || (y && b.w < ANCHOR_WIDE * W ? thirdOf(b.x, b.w, W) : 'center'),
    y: y || (x && b.h < ANCHOR_WIDE * H ? thirdOf(b.y, b.h, H) : 'center'),
  };
}

function unionBox(boxes) {
  const x = Math.min(...boxes.map((b) => b.x)), y = Math.min(...boxes.map((b) => b.y));
  return { x, y, w: Math.max(...boxes.map((b) => b.x + b.w)) - x, h: Math.max(...boxes.map((b) => b.y + b.h)) - y };
}

// groups of indices whose boxes overlap or nearly touch, directly or through others, in order of their first member
function clusters(boxes, gap) {
  const near = (a, b) => a.x < b.x + b.w + gap && b.x < a.x + a.w + gap && a.y < b.y + b.h + gap && b.y < a.y + a.h + gap;
  const group = boxes.map((_, i) => i);
  const find = (i) => { while (group[i] !== i) i = group[i]; return i; };
  for (let i = 0; i < boxes.length; i++) for (let j = 0; j < i; j++) if (near(boxes[i], boxes[j])) {
    const a = find(i), b = find(j);
    group[Math.max(a, b)] = Math.min(a, b);
  }
  const out = new Map();
  boxes.forEach((_, i) => { const r = find(i); if (!out.has(r)) out.set(r, []); out.get(r).push(i); });
  return [...out.values()];
}

// [anchor:top-right] / [stretch] / [stretch:x] -> { x?, y? }, or null without such tags
function parseAnchorTags(tags) {
  const a = {};
  if (tags.anchor !== undefined) {
    const words = String(tags.anchor).toLowerCase().split(/[^a-z]+/);
    const pick = (map) => { const w = words.find((k) => map[k]); return w && map[w]; };
    a.x = pick({ left: 'start', right: 'end' }) || 'center';
    a.y = pick({ top: 'start', bottom: 'end' }) || 'center';
  }
  if (tags.stretch !== undefined) {
    const axes = tags.stretch === true ? 'xy' : String(tags.stretch).toLowerCase();
    if (axes.includes('x')) a.x = 'stretch';
    if (axes.includes('y')) a.y = 'stretch';
  }
  return a.x || a.y ? a : null;
}

// value of a [9slice...] tag -> true (find the borders), false (off), { left, top, right, bottom } or null (not understood)
function parseSliceTag(value) {
  if (value === true) return true;
  if (/^\s*(off|no|none)\s*$/i.test(value)) return false;
  if (!String(value).trim()) return null;
  const n = String(value).replace(/px/gi, '').trim().split(/[\s,;]+/).map(Number);
  if (!n.every((v) => v >= 0 && isFinite(v)) || ![1, 2, 4].includes(n.length)) return null;
  const [left, top = left, right = left, bottom = top] = n;
  return { left, top, right, bottom };
}

// [fill:left] etc. -> { from, value }, or null when it is not understood. The bar grows from this side, a radial one clockwise
// from the top.
function parseFillTag(value) {
  const words = String(value).toLowerCase().split(/[\s,;]+/).filter(Boolean);
  const from = words.find((w) => ['left', 'right', 'top', 'bottom', 'radial'].includes(w));
  const rest = words.filter((w) => w !== from);
  if (!from || rest.length > 1 || (rest.length && !/^\d+(\.\d+)?%?$/.test(rest[0]))) return null;
  return { from, value: rest.length ? Math.min(1, parseFloat(rest[0]) / 100) : 1 };
}

// [prefab], [prefab:Name], [prefab:main], [prefab:Name,main] -> { name, main }. Without a name the groups "Slot 1", "Slot 2" and
// "Slot copy" are all a "Slot".
function parsePrefabTag(value, layerName) {
  const words = value === true ? [] : String(value).split(',').map((w) => w.trim()).filter(Boolean);
  const main = words.some((w) => w.toLowerCase() === 'main');
  const given = words.find((w) => w.toLowerCase() !== 'main');
  return { name: given || layerName.replace(/(\s*(\(\d+\)|#?\d+|copy|копия))+$/i, '').trim() || layerName, main };
}

// How a state of a button relates to its normal look. samples: { normal, state } opacities on a grid, 0 to 1.
// A layer that covers most of the normal look is another version of it; a sheen or a glow is drawn together with it.
function replacesNormal(samples) {
  const normal = samples.filter((p) => p.normal >= 0.5);
  return normal.length === 0 || normal.filter((p) => p.state >= 0.5).length >= 0.6 * normal.length;
}

// Two pictures { x, y, w, h } of the same thing can take each other's place when their pixels lie on the same grid.
function onSameGrid(a, b, scale) {
  const whole = (v) => Math.abs(v - Math.round(v)) <= 0.05;
  const sizes = (p, q) => Math.abs(p - q) <= 0.02 || (whole(p * scale) && whole(q * scale));
  return whole((a.x - b.x) * scale) && whole((a.y - b.y) * scale) && sizes(a.w, b.w) && sizes(a.h, b.h);
}

const overlapArea = (a, b) => Math.max(0, Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x)) * Math.max(0, Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y));
const BOTH_AXES = { x: true, y: true };

// Anchors { x, y } of the elements of a container. items: {
//   box, tag,
//   stretch: { x, y }  a container group that changes its size (see groupResizes),
//   pieces: [boxes]    what such a group really covers, instead of its mostly empty box,
//   soft: true         light or shadow (Add, Multiply, ...): follows what it lies on and ties nothing together }
// Neighbours share an anchor, so a badge stays on its panel and a row of cards keeps its spacing. What fills an axis (a
// background, a full-width bar) ties nothing together on it. A tag also moves the untagged neighbours.
// resizes: the axes on which the container itself can change its size; nothing is inferred on the others.
function assignAnchors(items, W, H, auto = true, resizes = BOTH_AXES) {
  const gap = auto ? ANCHOR_NEAR * Math.min(W, H) : 0;
  const piecesOf = (it) => it.pieces || [it.box];
  const axisAnchors = (axis, size, total) => {
    const tagged = (it) => (it.tag && it.tag[axis]) || null;
    if (!resizes[axis]) return items.map((it) => tagged(it) || 'start');
    const fills = items.map((it) => tagged(it) === 'stretch' || fillsAxis(it.box[axis], it.box[size], total) || !!(it.stretch && it.stretch[axis]));
    const result = items.map((it) => tagged(it) || (auto ? 'stretch' : 'start'));

    const solid = items.map((_, i) => i).filter((i) => !fills[i] && !items[i].soft);
    const pieces = solid.flatMap((i) => piecesOf(items[i]).map((box) => ({ i, box })));
    const placed = [];
    const merged = new Map(); // item -> cluster, as the pieces of one item always belong together
    for (const c of clusters(pieces.map((p) => p.box), gap)) {
      const members = new Set(c.map((k) => pieces[k].i));
      for (const i of [...members]) for (const j of merged.get(i) || []) members.add(j);
      for (const i of members) merged.set(i, members);
    }
    for (const members of new Set(merged.values())) {
      const anchor = [...members].map((i) => tagged(items[i])).find(Boolean) ||
        (auto ? inferAnchor(unionBox([...members].map((i) => items[i].box)), W, H)[axis] : 'start');
      for (const i of members) {
        result[i] = tagged(items[i]) || anchor;
        placed.push(...piecesOf(items[i]).map((box) => ({ box, anchor: result[i] })));
      }
    }

    items.forEach((it, i) => {
      if (!it.soft || fills[i] || tagged(it)) return;
      const under = placed.map((p) => ({ anchor: p.anchor, area: overlapArea(p.box, it.box) })).filter((p) => p.area > 0).sort((p, q) => q.area - p.area)[0];
      result[i] = under ? under.anchor : auto ? inferAnchor(it.box, W, H)[axis] : 'start';
    });
    return result;
  };
  const xs = axisAnchors('x', 'w', W), ys = axisAnchors('y', 'h', H);
  return items.map((_, i) => ({ x: xs[i], y: ys[i] }));
}

// Splits consecutive decoration (in z-order) into sprites that can move apart on a screen of another size: one per anchor.
// The picture does not change: overlapping layers keep their order, and a layer that depends on its backdrop
// (items[i].dependent, Overlay-like blends) stays in one sprite with what is below it. items[i].visible is the box with
// shadows and glows, when it differs from box; items[i].own asks for a sprite of its own. Returns lists of indices.
function splitByAnchor(items, W, H, auto = true, resizes = BOTH_AXES) {
  const boxOf = (list) => unionBox(list.map((i) => items[i].box));
  const visible = (i) => items[i].visible || items[i].box;
  const full = items.map((it) => auto && resizes.x && resizes.y && fillsBoth(it.box, W, H));
  const isMixed = (list) => list.some((i) => full[i]) && !list.every((i) => full[i]);

  // units: layers that cannot be separated
  const all = items.map((_, i) => i);
  const head = all.slice(0, items.reduce((r, it, i) => (it.dependent ? i + 1 : r), 0));
  const background = head.filter((i) => full[i]).pop();
  const above = background === undefined ? head : head.filter((i) => i > background);
  const glued = background === undefined ? [] : [head.filter((i) => i <= background)];
  const units = all.slice(head.length).map((i) => [i]);
  for (const cluster of clusters(above.map(visible), 0)) {
    const members = cluster.map((k) => above[k]);
    if (!members.some((i) => items[i].dependent)) units.push(...members.map((i) => [i]));
    else if (glued.length) glued[0].push(...members);
    else units.push(members);
  }
  units.sort((a, b) => a[0] - b[0]);
  units.unshift(...glued); // whatever is not part of the sprite with the background lies above it

  const middle = { x: 'center', y: 'center' };
  const unitItems = units.map((u) => ({ box: boxOf(u), tag: isMixed(u) ? middle : u.map((i) => items[i].tag).find(Boolean) || null }));
  const pinned = units.filter(isMixed).flat().filter((i) => !full[i] && !items[i].soft).map((i) => ({ box: items[i].box, tag: middle }));
  const anchors = assignAnchors(unitItems.concat(pinned), W, H, auto, resizes);

  const parts = []; // { key, members, boxes }
  units.forEach((u, k) => {
    const box = unionBox(u.map(visible));
    const key = (u.some((i) => full[i]) ? (isMixed(u) ? 'mixed ' : 'background ') : '') + anchors[k].x + '/' + anchors[k].y +
      (u.length === 1 && items[u[0]].own ? ' own ' + k : '');
    // join the topmost sprite of the same anchor, unless something between them overlaps this layer
    let p = parts.length - 1;
    while (p >= 0 && parts[p].key !== key && clusters([box, ...parts[p].boxes], 0)[0].length === 1) p--;
    if (p < 0 || parts[p].key !== key) parts.push({ key, members: [...u], boxes: [box] });
    else { parts[p].members.push(...u); parts[p].boxes.push(box); }
  });
  return parts.map((p) => p.members.sort((a, b) => a - b));
}

// A container group spreads its content over the screen (a HUD) when there is a hole inside: boxes = its layers.
// Windows (a background covers them) and rows of cards have none and stay one piece. A hole is an empty strip from one side to
// the other, or a large empty area.
const HOLE = 0.3; // of the area of the group
function hasHole(boxes, box) {
  const hole = (axis, size) => {
    let end = box[axis], widest = 0;
    for (const b of [...boxes].sort((p, q) => p[axis] - q[axis])) {
      widest = Math.max(widest, b[axis] - end);
      end = Math.max(end, b[axis] + b[size]);
    }
    return widest >= 0.15 * box[size];
  };
  return hole('x', 'w') || hole('y', 'h') || largestGap(boxes, box) >= HOLE * box.w * box.h;
}

// area of the largest rectangle in box that no other box touches
function largestGap(boxes, box) {
  const inside = boxes.filter((b) => b.x < box.x + box.w && b.x + b.w > box.x && b.y < box.y + box.h && b.y + b.h > box.y);
  const lines = (axis, size) => [...new Set([box[axis], box[axis] + box[size], ...inside.flatMap((b) => [b[axis], b[axis] + b[size]])])]
    .filter((v) => v >= box[axis] && v <= box[axis] + box[size]).sort((a, b) => a - b);
  const xs = lines('x', 'w'), ys = lines('y', 'h');
  const height = new Array(xs.length - 1).fill(0); // of the empty columns above the current row
  let best = 0;
  for (let r = 0; r + 1 < ys.length; r++) {
    for (let c = 0; c + 1 < xs.length; c++) {
      const taken = inside.some((b) => b.x < xs[c + 1] && b.x + b.w > xs[c] && b.y < ys[r + 1] && b.y + b.h > ys[r]);
      height[c] = taken ? 0 : height[c] + ys[r + 1] - ys[r];
    }
    for (let from = 0; from < height.length; from++) {
      for (let to = from, low = Infinity; to < height.length && (low = Math.min(low, height[to])) > 0; to++) best = Math.max(best, low * (xs[to + 1] - xs[from]));
    }
  }
  return best;
}

// Finds out how the pixels of a text are coloured. points: { x, y, c: [r, g, b] }, 0 to 255
// -> { colour }, { direction, start, end, stops: [[0..1, colour], ...] } for a linear gradient (positions are projections on
// the direction), or null when the colour depends on something else (inner shadows, several colours, other gradients).
// A few stray points (antialiased edges) do not matter.
function fitPaint(points) {
  const channels = [0, 1, 2];
  const part = (values, share) => [...values].sort((a, b) => a - b)[Math.min(values.length - 1, Math.floor(values.length * share))];
  const middle = channels.map((k) => part(points.map((p) => p.c[k]), 0.5));
  const same = points.filter((p) => channels.every((k) => Math.abs(p.c[k] - middle[k]) <= 2));
  if (same.length >= 0.97 * points.length) return { colour: middle };

  // colours along a direction as a polyline through the averages of equal parts, and how far the points are off it.
  // This runs for every point in some 60 directions, so it uses plain loops (in the order and with the sums of the array methods).
  const along = (degrees, parts, points, range = null) => {
    const direction = [Math.cos(degrees * Math.PI / 180), Math.sin(degrees * Math.PI / 180)];
    const n = points.length, at = new Array(n);
    for (let i = 0; i < n; i++) at[i] = points[i].x * direction[0] + points[i].y * direction[1];
    let [start, end] = range || [Infinity, -Infinity];
    if (!range) for (let i = 0; i < n; i++) { start = Math.min(start, at[i]); end = Math.max(end, at[i]); }
    const sums = Array.from({ length: parts }, () => [0, 0, 0, 0, 0]); // count, position, r, g, b
    for (let i = 0; i < n; i++) {
      const v = at[i], s = sums[Math.min(parts - 1, Math.floor((v - start) / (end - start) * parts))], c = points[i].c;
      s[0]++; s[1] += v; s[2] += c[0]; s[3] += c[1]; s[4] += c[2];
    }
    const line = sums.filter((s) => s[0]).map((s) => [(s[1] / s[0] - start) / (end - start), channels.map((k) => s[2 + k] / s[0])]);
    // the distance of every point from colourAt(line, its position)
    const errors = new Array(n);
    let squares = 0;
    for (let i = 0; i < n; i++) {
      const p = points[i].c;
      let c0, c1, c2;
      if (line.length === 1) [c0, c1, c2] = line[0][1];
      else {
        const t = (at[i] - start) / (end - start), j = segmentEnd(line, t), a = line[j - 1], b = line[j];
        const f = Math.max(0, Math.min(1, (t - a[0]) / (b[0] - a[0] || 1))), ca = a[1], cb = b[1];
        c0 = ca[0] + (cb[0] - ca[0]) * f; c1 = ca[1] + (cb[1] - ca[1]) * f; c2 = ca[2] + (cb[2] - ca[2]) * f;
      }
      const e = Math.sqrt(0 + (p[0] - c0) ** 2 + (p[1] - c1) ** 2 + (p[2] - c2) ** 2);
      errors[i] = e;
      squares += e * e;
    }
    return { degrees, direction, start, end, line, errors, rms: Math.sqrt(squares / n) };
  };
  let best = null;
  const search = (from, to, step, parts) => { for (let d = from; d <= to; d += step) { const r = along(d, parts, points); if (!best || r.rms < best.rms) best = r; } };
  search(0, 175, 5, 24);
  let centre = best.degrees;
  best = null;
  search(centre - 5, centre + 5, 1, 32);
  centre = best.degrees;
  best = null;
  search(centre - 1, centre + 1, 0.25, 48);
  const limit = part(best.errors, 0.97);
  if (limit > 12) return null;
  best = along(best.degrees, 48, points.filter((_, i) => best.errors[i] <= limit), [best.start, best.end]);
  if (best.rms > 3 || part(best.errors, 0.97) > 8) return null;

  // continue to both ends, then keep only the points that bend the line
  const line = best.line.map(([t, c]) => [t, c]);
  const extend = (i, j, t) => channels.map((k) => line[i][1][k] + (line[i][1][k] - line[j][1][k]) * (t - line[i][0]) / (line[i][0] - line[j][0] || 1));
  if (line.length > 1) {
    const first = extend(0, 1, 0), last = extend(line.length - 1, line.length - 2, 1);
    line.unshift([0, first]);
    line.push([1, last]);
  }
  const simplify = (from, to) => {
    let worst = 1.5, at = -1;
    for (let i = from + 1; i < to; i++) {
      const c = colourAt([line[from], line[to]], line[i][0]);
      const d = Math.max(...channels.map((k) => Math.abs(line[i][1][k] - c[k])));
      if (d > worst) { worst = d; at = i; }
    }
    return at < 0 ? [line[to]] : [...simplify(from, at), ...simplify(at, to)];
  };
  return { direction: best.direction, start: best.start, end: best.end, stops: [line[0], ...simplify(0, line.length - 1)] };
}

// The end of the part of a polyline [[position, colour], ...] that holds a position: the first point after the first one that is
// not before it, or the last point. The positions go up, so it halves the search.
function segmentEnd(line, t) {
  let lo = 1, hi = line.length - 1;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (line[mid][0] < t) lo = mid + 1;
    else hi = mid;
  }
  return lo;
}

// Which sprites of the last export an export of the selected layers keeps. items: the sprites of this export, { key, family,
// touched (a selected layer is one of its layers, or inside or around them), persistent (the layer had its id before this export),
// base: the box of its layers without effects, or null, whole: it would be a picture of the whole screen }; earlier: key ->
// { base, whole: it is one } from _sprites.json. A sprite is kept when nobody selected its layers and their box has the same size;
// a picture of the whole screen cannot move, so there also the same place. The sprites of a family (a button and its states, a
// layer and its effects, a sprite and the background below it) are rendered together, so that they keep matching.
// -> the keys to keep
function keptSprites(items, earlier) {
  const count = new Map();
  for (const it of items) count.set(it.key, (count.get(it.key) || 0) + 1);
  const near = (a, b) => Math.abs(a - b) <= 0.01;
  const sameBox = (a, b, place) => (!a || !b ? !a && !b : near(a.w, b.w) && near(a.h, b.h) && (!place || (near(a.x, b.x) && near(a.y, b.y))));
  const fits = (it) => {
    const old = earlier.get(it.key);
    return !!old && !it.touched && it.persistent && count.get(it.key) === 1 && (!!old.whole || !it.whole) && sameBox(it.base, old.base, !!old.whole);
  };
  const redone = new Set(items.filter((it) => !fits(it)).map((it) => it.family));
  return new Set(items.filter((it) => !redone.has(it.family)).map((it) => it.key));
}

// colour of a polyline [[position, colour], ...] at a position
function colourAt(line, t) {
  if (line.length === 1) return line[0][1];
  const i = segmentEnd(line, t);
  const [a, b] = [line[i - 1], line[i]];
  const f = Math.max(0, Math.min(1, (t - a[0]) / (b[0] - a[0] || 1)));
  return a[1].map((v, k) => v + (b[1][k] - v) * f);
}

// The painted scene behind the UI. items: the layers of a screen from the bottom up, { painting, filled, opaque } (how much
// of the screen a painting covers with anything, and without showing what is below).
// The scene reaches from the bottom to the last painting in a row that fills the screen: one that leaves most of it empty is
// an effect when other paintings follow (light rays), and a frame or a HUD in one picture otherwise. An opaque painting
// further up moves the end there, because nothing below it is visible (older versions of the UI a designer kept).
// When such a painting has nothing above it, it is a reference picture laid over the UI, not a scene below it.
// -> { end: number of scene layers, hiding: [{ by, from }], reference: index of the first reference layer }
function sceneEnd(items) {
  const row = (i) => {
    let end = i;
    for (; i < items.length && items[i].painting; i++) if (items[i].filled >= 0.5) end = i + 1;
    return end;
  };
  let end = row(0);
  const hiding = [];
  for (let i = end; i < items.length; i++) {
    if (!items[i].painting || items[i].opaque < 0.95) continue;
    const next = row(i);
    if (next === items.length) return { end, hiding, reference: i };
    hiding.push({ by: i, from: end });
    end = next;
    i = next - 1;
  }
  return { end, hiding, reference: items.length };
}

// What a blend mode makes of a backdrop d and a layer s: per channel, 0 to 1, before opacity and clamping. The modes that
// mix the channels (Hue, Saturation, ...) are missing.
const BLENDS = {
  Normal: (d, s) => s,
  Multiply: (d, s) => d * s,
  Screen: (d, s) => d + s - d * s,
  Add: (d, s) => d + s,
  Subtract: (d, s) => d - s,
  Darken: (d, s) => Math.min(d, s),
  Lighten: (d, s) => Math.max(d, s),
  Overlay: (d, s) => (d < 0.5 ? 2 * d * s : 1 - 2 * (1 - d) * (1 - s)),
  HardLight: (d, s) => BLENDS.Overlay(s, d),
  SoftLight: (d, s) => (s < 0.5 ? 2 * d * s + d * d * (1 - 2 * s) : 2 * d * (1 - s) + Math.sqrt(d) * (2 * s - 1)),
  ColourDodge: (d, s) => (s >= 1 ? 1 : d / (1 - s)),
  ColourBurn: (d, s) => (s <= 0 ? 0 : 1 - (1 - d) / s),
  LinearBurn: (d, s) => d + s - 1,
  LinearLight: (d, s) => d + 2 * s - 1,
  VividLight: (d, s) => (s < 0.5 ? BLENDS.ColourBurn(d, 2 * s) : BLENDS.ColourDodge(d, 2 * s - 1)),
  PinLight: (d, s) => (s < 0.5 ? Math.min(d, 2 * s) : Math.max(d, 2 * s - 1)),
  HardMix: (d, s) => (d + s >= 1 ? 1 : 0),
  Difference: (d, s) => Math.abs(d - s),
  Exclusion: (d, s) => d + s - 2 * d * s,
  Average: (d, s) => (d + s) / 2,
  Negation: (d, s) => 1 - Math.abs(1 - d - s),
  Divide: (d, s) => (s <= 0 ? 1 : d / s),
  Reflect: (d, s) => (s >= 1 ? 1 : d * d / (1 - s)),
  Glow: (d, s) => (d >= 1 ? 1 : s * s / (1 - d)),
};
const blended = (mode, d, s) => Math.max(0, Math.min(1, BLENDS[mode](d, s)));
const VISIBLE = 4 / 255;
// a black Multiply shadow or a white Screen glow looks the same as Normal over any backdrop
const looksNormal = ({ blend, colour }) => !BLENDS[blend] || [0, 0.25, 0.5, 0.75, 1].every((d) => colour.every((s) => Math.abs(blended(blend, d, s) - s) <= VISIBLE));

// Draws the colour p over c, both [r, g, b, a] from 0 to 1.
function drawOver(c, p, mode) {
  const a = p[3] + c[3] * (1 - p[3]);
  if (!p[3] || !a) return c;
  const channel = (k) => (p[3] * (1 - c[3]) * p[k] + p[3] * c[3] * blended(BLENDS[mode] ? mode : 'Normal', c[k], p[k]) + (1 - p[3]) * c[3] * c[k]) / a;
  return [channel(0), channel(1), channel(2), a];
}

// An outer shadow or glow with a blend mode of its own: it blends with what lies below it in the sprite, but not with what
// the game draws below the sprite. effect: { blend, colour: [r, g, b] }. samples: the area around the layer on a grid,
// { own: opacity of the layer with its effects, cover: opacity of the layers below it in the same sprite,
// under: [r, g, b, a] of everything below it }, all from 0 to 1.
// -> differs: in a sprite drawn as Normal the effect looks different, over the design or over a medium grey;
//    colour: the colour that looks the same over the design when drawn as Normal, null when the effect's own is closer
function effectLook({ blend, colour }, samples) {
  const channels = [0, 1, 2];
  const points = samples.filter((p) => p.own >= 0.02 && p.own <= 0.98) // nothing there, or the layer itself
    .map((p) => ({ own: p.own, open: p.own * (1 - p.cover), goal: channels.map((k) => p.under[3] * blended(blend, p.under[k], colour[k]) + (1 - p.under[3]) * colour[k]) }));
  const distance = (a, b) => Math.max(...channels.map((k) => Math.abs(a[k] - b[k])));
  const onGrey = distance(channels.map((k) => blended(blend, 0.5, colour[k])), colour);
  const seen = points.filter((p) => p.open * Math.max(onGrey, distance(p.goal, colour)) > VISIBLE).length;
  if (seen < 0.01 * samples.length || !seen) return { differs: false, colour: null };
  const total = points.reduce((sum, p) => sum + p.own, 0);
  const average = channels.map((k) => points.reduce((sum, p) => sum + p.own * p.goal[k], 0) / total);
  const asItIs = points.reduce((sum, p) => sum + p.open * distance(p.goal, colour), 0);
  const recoloured = points.reduce((sum, p) => sum + p.own * distance(p.goal, average), 0);
  return { differs: true, colour: recoloured < 0.7 * asItIs ? average : null };
}

// Affinity uses the larger one of the spaces after a paragraph and before the next, unless it is told to add them.
function paragraphSpacing({ before, after, sum, beforeMode, sameStyle }) {
  const above = beforeMode === 'OnlyAtColumnTop' ? 0 : before;
  const between = sameStyle !== null ? sameStyle : sum ? above + after : Math.max(above, after);
  const top = beforeMode === 'OnlyAtColumnTop' || beforeMode === 'Always' ? before : 0;
  return { before, after, between, top: top || undefined };
}

// How a frame aligns its text, from the corners of the text before and after the frame got higher by extra along down.
// Text that does not fit into its frame starts at the top, whatever the alignment is.
function frameAlignment(before, after, extra, down) {
  const first = (after.x0 - before.x0) * down[0] + (after.y0 - before.y0) * down[1];
  const last = (after.x1 - before.x1) * down[0] + (after.y1 - before.y1) * down[1];
  if (Math.abs(first - last) > 0.01 * extra) return Math.max(Math.abs(first), Math.abs(last)) > 0.75 * extra ? 'Justify' : 'Top';
  if (first < 0.25 * extra) return 'Top';
  const middle = first < 0.75 * extra;
  return extra - first * (middle ? 2 : 1) > 0.5 ? 'Top' : middle ? 'Middle' : 'Bottom';
}

// Where a turned text lies: b is its box before the transform m ([xx, xy, x, yx, yy, y], Y down). The result has the same
// middle and the size of the text along its own axes; it has to be turned by rotation (degrees, clockwise) around its middle.
function uprightBox(b, m) {
  const cx = b.x + b.width / 2, cy = b.y + b.height / 2;
  const w = Math.hypot(m[0], m[3]), h = Math.hypot(m[1], m[4]);
  const mirrored = m[0] * m[4] - m[1] * m[3] < 0;
  const skewed = Math.abs(m[0] * m[1] + m[3] * m[4]) > 0.01 * w * h;
  const degrees = Math.atan2(mirrored && m[0] < 0 ? -m[3] : m[3], mirrored ? Math.abs(m[0]) : m[0]) * 180 / Math.PI;
  const rotation = Math.abs(degrees) < 0.02 ? 0 : Math.round(degrees * 1000) / 1000;
  return {
    x: m[0] * cx + m[1] * cy + m[2] - b.width * w / 2, y: m[3] * cx + m[4] * cy + m[5] - b.height * h / 2,
    width: b.width * w, height: b.height * h, rotation, skewed, mirrored,
  };
}

// a point of the turned text, where it was before the turn
function turnBack(p, box, rotation) {
  if (!rotation) return p;
  const a = -rotation * Math.PI / 180, cx = box.x + box.w / 2, cy = box.y + box.h / 2;
  const x = p.x - cx, y = p.y - cy;
  return { x: cx + x * Math.cos(a) - y * Math.sin(a), y: cy + x * Math.sin(a) + y * Math.cos(a) };
}
// </anchors>

const ANCHOR_NAMES = { x: { start: 'left', center: 'center', end: 'right', stretch: 'stretch' }, y: { start: 'top', center: 'middle', end: 'bottom', stretch: 'stretch' } };
const tagOfNodes = (nodes) => nodes.map((n) => parseAnchorTags(tagsOf(n))).find(Boolean) || null;

// The shape of a layer without the shadows and glows around it: they reach over to neighbours and over the screen's edges,
// which says nothing about where the layer belongs.
function shapeBox(node) {
  const v = exactBox(node);
  const b = v && !endlessBox(node) && safe(() => node.spreadBaseBox, null);
  if (!b || !(b.width > 0) || !(b.height > 0)) return v;
  const x = Math.max(b.x, v.x), y = Math.max(b.y, v.y);
  const width = Math.min(b.x + b.width, v.x + v.width) - x, height = Math.min(b.y + b.height, v.y + v.height) - y;
  return width > 0 && height > 0 ? { x, y, width, height } : v;
}

// box of nodes relative to `area` (spread coordinates), clipped to it
function boxIn(area, nodes, boxOf = shapeBox) {
  const boxes = nodes.map(boxOf).filter(Boolean).map((b) => {
    const x = Math.max(0, b.x - area.x), y = Math.max(0, b.y - area.y);
    return { x, y, w: Math.max(1, Math.min(area.width, b.x - area.x + b.width) - x), h: Math.max(1, Math.min(area.height, b.y - area.y + b.height) - y) };
  });
  return boxes.length ? unionBox(boxes) : { x: 0, y: 0, w: 1, h: 1 };
}

const screenAreaBox = () => ({ x: screen.x, y: screen.y, width: screen.w, height: screen.h, resizes: BOTH_AXES });
// popups and widgets keep their size: only tags anchor their content
const autoAnchors = () => CONFIG.autoAnchors && screen.fill;

// Container groups that change their size with the screen: entry id -> { x, y, pieces }. HUD groups spread their content
// over the screen, others only fill one of its axes (a bar with its background). Their children are anchored inside them.
const resizingGroups = new Map();
// area: box of the parent with resizes: { x, y }
function groupResizes(group, id, area) {
  const r = boxIn(area, [group]);
  const tag = parseAnchorTags(tagsOf(group));
  let x, y, pieces = null;
  if (tag || !autoAnchors()) {
    x = !!tag && tag.x === 'stretch';
    y = !!tag && tag.y === 'stretch';
  } else {
    const leaves = [];
    (function collect(n) {
      for (const c of children(n)) {
        if (safe(() => c.isVisible, true) === false) continue;
        if (isGroup(c)) collect(c); else if (exactBox(c)) leaves.push(boxIn(area, [c]));
      }
    })(group);
    const hud = hasHole(leaves, r);
    if (hud) pieces = leaves;
    x = fillsAxis(r.x, r.w, area.width) || (hud && r.w >= ANCHOR_WIDE * area.width);
    y = fillsAxis(r.y, r.h, area.height) || (hud && r.h >= ANCHOR_WIDE * area.height);
  }
  const resizes = { x: x && area.resizes.x, y: y && area.resizes.y };
  if (!resizes.x && !resizes.y) return null;
  resizingGroups.set(id, { x: resizes.x, y: resizes.y, pieces });
  return resizes;
}

// writes "anchor" into the entries of a container; box = where the container lies on the screen
function anchorEntries(entries, box, resizes) {
  const local = (b) => ({ x: b.x - box.x, y: b.y - box.y, w: b.w, h: b.h });
  const runOf = (e) => runsToBake.find((r) => r.entry === e);
  const fixed = { x: 'center', y: 'center' };
  // a glow with a sprite of its own follows its layer
  const glows = entries.filter((e) => e.kind === 'bake' && runOf(e) && runOf(e).effect);
  entries = entries.filter((e) => !glows.includes(e));
  const items = entries.map((e) => {
    const run = e.kind === 'bake' ? runOf(e) : null;
    const stretch = e.kind === 'group' ? resizingGroups.get(e.id) : null;
    return {
      box: local(e.box),
      tag: run && run.fixedBoxes ? fixed : tagOfNodes(run ? run.nodes : entryNodes.get(e) || []),
      stretch,
      pieces: stretch && stretch.pieces, // relative to the parent, like box
      soft: e.kind === 'bake' && e.blend !== 'Normal',
    };
  });
  // layers baked together with a background stay in the middle, and so does everything on top of them
  const pinned = entries.flatMap((e) => (e.kind === 'bake' && runOf(e) && runOf(e).fixedBoxes) || []).map((b) => ({ box: local(b), tag: fixed }));
  const anchors = assignAnchors(items.concat(pinned), box.w, box.h, autoAnchors(), resizes);
  entries.forEach((e, i) => {
    const a = anchors[i];
    if (a.x !== 'start' || a.y !== 'start') e.anchor = { x: ANCHOR_NAMES.x[a.x], y: ANCHOR_NAMES.y[a.y] };
    // a background keeps its proportions and covers the screen, unless the designer asks for stretching or slicing
    if (e.kind === 'bake' && a.x === 'stretch' && a.y === 'stretch' && !items[i].tag && !e.slice) e.anchor.cover = true;
    if (e.kind === 'group' && (a.x === 'stretch' || a.y === 'stretch')) anchorEntries(e.children, e.box, { x: a.x === 'stretch', y: a.y === 'stretch' });
  });
  for (const e of glows) {
    const id = String(runOf(e).nodes[0].nodeId);
    const layer = entries.find((o) => o.kind === 'bake' && runOf(o) && runOf(o).nodes.some((n) => String(n.nodeId) === id));
    if (layer && layer.anchor) e.anchor = Object.assign({}, layer.anchor);
  }
}

// The "slice" field of a sprite from the [9slice] tags of its layers. The designer counts the borders from the edges of
// the shape, the file from the edges of the sprite, which also holds shadows and glows around the shape.
function sliceOf(nodes, rect) {
  const tagged = nodes.filter((n) => tagsOf(n)['9slice'] !== undefined);
  if (!tagged.length) return undefined;
  const value = parseSliceTag(tagsOf(tagged[0])['9slice']);
  if (value === null) {
    warn(tagged[0], `[9slice:${tagsOf(tagged[0])['9slice']}] is not understood; use [9slice], [9slice:24], [9slice:24,16], [9slice:left,top,right,bottom] or [9slice:off]`);
    return undefined;
  }
  if (nodes.length > 1) {
    warn(tagged[0], 'the [9slice] tag is ignored: the layer is baked together with others because of a blend mode like Overlay');
    return undefined;
  }
  if (typeof value === 'boolean') return value;
  const b = safe(() => tagged[0].spreadBaseBox, null);
  if (!b) return true;
  const round = (v) => Math.max(0, Math.round(v * 100) / 100);
  const x = b.x - screen.x - rect.x, y = b.y - screen.y - rect.y; // the shape inside the sprite
  return {
    left: round(value.left && value.left + x),
    top: round(value.top && value.top + y),
    right: round(value.right && value.right + rect.w - x - b.width),
    bottom: round(value.bottom && value.bottom + rect.h - y - b.height),
  };
}

// state of the screen being exported (the spread, or one artboard)
const screen = { w: 0, h: 0, x: 0, y: 0, root: null, artboard: null, fill: true };
let runsToBake = []; // { entry, nodes }
let entryNodes = new Map(); // emitted entry -> Affinity nodes it was made from (for overlap checks)
let mocks = []; // lists of nodes, one picture each

function beginScreen(root, artboard, box) {
  Object.assign(screen, { root, artboard, x: box.x, y: box.y, w: box.width, h: box.height });
  report = [];
  runsToBake = [];
  entryNodes = new Map();
  mocks = [];
  fontsUsed = new Map();
  endlessBoxes.clear();
}

// export area of the current screen
const screenArea = () => (screen.artboard ? FileExportArea.createForArtboard(screen.artboard.artboardInterface) : FileExportArea.createForCurrentSpread());

// ---------------------------------------------------------------- the mock-up scene behind the UI

// How much of the screen a layer covers, from a small render: `filled` with anything, `opaque` without showing what is below.
function screenCoverage(node) {
  const box = exactBox(node);
  if (!box) return { filled: 0, opaque: 0 };
  try {
    const options = NodeRenderingEngineOptions.create();
    options.scale = 128 / Math.max(screen.w, screen.h);
    options.isIsolatedRendering = true;
    const engine = NodeRenderingEngine.create(node, RasterFormat.RGBA8, options);
    const buffer = engine.createCompatibleBuffer(true).buffer;
    const px = new Uint8Array(buffer.arrayBuffer || buffer);
    const { width, height } = engine;
    const cols = 64, rows = Math.max(1, Math.round(64 * screen.h / screen.w));
    let filled = 0, opaque = 0;
    for (let r = 0; r < rows; r++) for (let c = 0; c < cols; c++) {
      const x = Math.floor((screen.x + (c + 0.5) / cols * screen.w - box.x) / box.width * width);
      const y = Math.floor((screen.y + (r + 0.5) / rows * screen.h - box.y) / box.height * height);
      if (x < 0 || y < 0 || x >= width || y >= height) continue;
      const alpha = px[(y * width + x) * 4 + 3];
      if (alpha >= 3) filled++;
      if (alpha >= 250) opaque++;
    }
    return { filled: filled / cols / rows, opaque: opaque / cols / rows };
  } catch (e) {
    return { filled: 1, opaque: 0 }; // cannot tell: judge by the box, hide nothing
  }
}

function boxCoverage(node) {
  const b = exactBox(node);
  if (!b) return 0;
  const w = Math.min(b.x + b.width, screen.x + screen.w) - Math.max(b.x, screen.x), h = Math.min(b.y + b.height, screen.y + screen.h) - Math.max(b.y, screen.y);
  return w > 0 && h > 0 ? w * h / (screen.w * screen.h) : 0;
}

// Pictures of the scene: rasters, adjustments, and groups of them in which every layer is large. A HUD painted in pixels
// consists of small ones.
function isPainting(node, top = true) {
  const tags = tagsOf(node);
  if (tags.bake || tags.live) return false;
  if (tags.mock) return true;
  const coverage = boxCoverage(node);
  if (top && coverage < CONFIG.autoMockCoverage) return false;
  if (isGroup(node)) {
    const layers = children(node).filter((c) => safe(() => c.isVisible, true) !== false && exactBox(c));
    return layers.length > 0 && layers.every((c) => isPainting(c, false));
  }
  return /RasterNode$|^ImageNode$/.test(cls(node)) && coverage >= 0.25;
}

// The layers of the screen that belong to the scene behind the UI, see sceneEnd.
function findScene(layers) {
  const onlyFills = (n) => isFillLayer(n) || (isGroup(n) && !!endlessBox(n) && children(n).every((c) => safe(() => c.isVisible, true) === false || !exactBox(c) || onlyFills(c)));
  const items = layers.map((n) => {
    if (!isPainting(n)) return { painting: false };
    if (onlyFills(n) && !tagsOf(n).mock) return { painting: true, filled: 0, opaque: 0 }; // darkens what is below for the UI, or lies between paintings
    if (tagsOf(n).mock) return { painting: true, filled: 1, opaque: 0 };
    const { filled, opaque } = screenCoverage(n);
    return { painting: true, filled, opaque: blendOf(n) === 'Normal' ? opaque : 0 };
  });
  const { end, hiding, reference } = sceneEnd(items);
  for (const { by, from } of hiding) {
    const hidden = layers.slice(from, by).filter((_, k) => !items[from + k].painting);
    if (hidden.length) warn(layers[by], `hides the layers below it, so they are not exported: ${hidden.map(cleanName).join(', ')}`, 'info');
  }
  if (reference < layers.length) {
    warn(layers[reference], 'covers the whole screen: treated as a reference picture, not exported (tag [bake] to keep it)');
    mocks.push(layers.slice(reference));
  }
  return { scene: layers.slice(0, end), reference: layers.slice(reference) };
}

// full-screen backgrounds get a sprite of their own, unless an Overlay layer ties them to what lies above
const coversScreen = (node) => fillsBoth(boxIn(screenAreaBox(), [node]), screen.w, screen.h);

// area: box of the container when it can change its size (the screen or a resizing group), with resizes: { x, y }; or null
function walkContainer(container, out, depth, isScreenRoot, area) {
  let run = null;
  const makeBake = (nodes, blend, idNode = nodes[0]) => {
    const entry = { kind: 'bake', id: idFor(idNode), name: nodes.map(cleanName).join(' + ').slice(0, 80), rect: null, image: null, blend: blend || 'Normal', opacity: 1, sources: nodes.map(pathOf) };
    runsToBake.push({ entry, nodes });
    return entry;
  };
  // a sprite, and others for the Screen and Add glows in it that light up what is below
  const makeSprites = (nodes, blend) => {
    const sprites = [];
    let start = 0;
    if (!blend) nodes.forEach((node, i) => {
      if (needsSpreadRender(nodes.slice(i))) return; // an Overlay layer needs everything below it in its sprite
      const effects = effectSprites(node, nodes.slice(start, i));
      if (!effects.length) return;
      if (i > start) sprites.push(makeBake(nodes.slice(start, i)));
      separated.set(String(node.nodeId), effects.map((e) => e.effect));
      for (const { effect, blend } of effects) {
        if (blend !== 'Normal' && Math.max(...effect.colour) <= VISIBLE) continue; // black light shows nothing
        const kind = effect.type === 'OuterGlow' ? 'glow' : 'shadow' + (effect.index ? ' ' + (effect.index + 1) : '');
        const entry = { kind: 'bake', id: idFor(node) + '-' + kind.replace(' ', ''), name: cleanName(node).slice(0, 72) + ' ' + kind, rect: null, image: null, blend, opacity: 1, sources: [pathOf(node)] };
        runsToBake.push({ entry, nodes: [node], effect });
        sprites.push(entry);
      }
      start = i;
    });
    return [...sprites, makeBake(nodes.slice(start), blend)];
  };
  // one sprite per place of the screen the layers belong to, and one for every layer with a [9slice] tag
  const makeBakes = (nodes, blend) => {
    for (const n of nodes) separated.delete(String(n.nodeId)); // they come again when an Overlay layer joins them
    const own = (n) => splitAll || ['9slice', 'fill', 'button'].some((tag) => tagsOf(n)[tag] !== undefined) || (states.length > 0 && normal && String(n.nodeId) === String(normal.nodeId));
    if (nodes.length < 2 || (!area && !nodes.some(own))) return makeSprites(nodes, blend);
    const within = area || screenAreaBox(), auto = !!area && autoAnchors();
    const items = nodes.map((n) => ({
      box: boxIn(within, [n]), visible: boxIn(within, [n], exactBox), tag: area && parseAnchorTags(tagsOf(n)),
      dependent: needsSpreadRender([n]), soft: blendOf(n) !== 'Normal', own: own(n),
    }));
    return splitByAnchor(items, within.width, within.height, auto, within.resizes).flatMap((part) => {
      const isFull = (i) => auto && area.resizes.x && area.resizes.y && fillsBoth(items[i].box, area.width, area.height);
      const backgrounds = part.filter(isFull).map((i) => nodes[i]), others = part.filter((i) => !isFull(i)).map((i) => nodes[i]);
      const content = others.filter((n) => blendOf(n) === 'Normal'); // light and shadow alone belong to the background
      if (!backgrounds.length || !content.length) return makeSprites(part.map((i) => nodes[i]), blend);
      // A background that cannot be separated from what lies on it: the sprite keeps its place in the middle, and the
      // background alone goes below it to cover what a wider or taller screen shows around the sprite.
      const underlay = makeBake(backgrounds);
      const mixed = makeBake(part.map((i) => nodes[i]), blend, content[0]);
      const [underlayRun, mixedRun] = runsToBake.slice(-2);
      mixedRun.fixedBoxes = content.map((n) => boxIn(screenAreaBox(), [n]));
      mixedRun.underlay = underlayRun;
      underlayRun.wholeScreen = true; // same pixels as the sprite above, so the importer can compare them
      warn(content[0], 'baked together with the background because of a blend mode like Overlay, so it stays in the middle on screens of other proportions', 'info');
      return [underlay, mixed];
    });
  };
  const flush = () => {
    if (run && run.nodes.length) out.push(...makeBakes(run.nodes, run.blend));
    run = null;
  };

  const splitAll = !isScreenRoot && (!!tagsOf(container).split || !!componentOf(container));
  if (inComponent) showParts(screen.doc, hiddenParts(container));
  const isButton = !isScreenRoot && tagsOf(container).button !== undefined;
  const states = isButton ? children(container).filter((n) => stateOf(n) && exactBox(n)) : [];
  const normal = isButton ? normalLayer(container) : null;
  for (const n of states) offstage.add(String(n.nodeId));
  let scene = [], reference = [];
  if (isScreenRoot) {
    const layers = children(container).filter((n) => safe(() => n.isVisible, true) !== false && exactBox(n));
    for (const n of layers) parentPath.set(String(n.nodeId), (parentPath.get(String(container.nodeId)) || '') + '/' + safe(() => n.description, '?'));
    ({ scene, reference } = findScene(layers));
    if (scene.length) {
      mocks.unshift(scene);
      const auto = scene.filter((n) => !tagsOf(n).mock && isPainting(n));
      if (auto.length) warn(auto[0], `treated as the mock-up scene behind the UI, not exported (tag [bake] to keep a layer): ${auto.map(cleanName).join(', ')}`, 'info');
    }
  }
  const inScene = new Set(scene.concat(reference).map((n) => String(n.nodeId)));

  for (const node of children(container)) {
    if (inScene.has(String(node.nodeId))) continue;
    parentPath.set(String(node.nodeId), (parentPath.get(String(container.nodeId)) || '') + '/' + safe(() => node.description, '?'));
    const tags = tagsOf(node);
    if (states.includes(node)) continue;
    if (safe(() => node.isVisible, true) === false) {
      if (tags.fill === undefined || tags.mock) continue;
      offstage.add(String(node.nodeId)); // a design can show a bar half empty and keep the full one hidden
    }
    if (tags.mock) {
      mocks.push([node]);
      continue;
    }
    if (!exactBox(node) && !isGroup(node)) continue; // empty layers (e.g. 0x0 adjustments)
    if (tags.prefab !== undefined && (components.get(String(node.nodeId)) || {}).problem) warn(node, components.get(String(node.nodeId)).problem);

    if (isText(node) && isLiveText(node)) {
      flush();
      const textEntry = textNode(node, idFor(node));
      if (tags.button !== undefined) textEntry.button = { target: textEntry.id };
      if (inactive.has(String(node.nodeId))) textEntry.hidden = true;
      entryNodes.set(textEntry, [node]);
      out.push(textEntry);
      continue;
    }
    if (isText(node) && !tags.bake) {
      warn(node, `text baked to keep its look (${liveTextBlockers(node).join(', ')}); tag the layer [live] if code must change it`, 'info');
    }

    if (isGroup(node) && tags.fill === undefined && (tags.split || componentOf(node) || tags.button !== undefined || controlsIn(node).length || containsLive(node) || blendsThrough(node, run && !run.blend ? run.nodes.filter((n) => !coversScreen(n)) : []))) {
      const blockers = groupIsSplittable(node);
      if (!blockers.length) {
        if (tags['9slice'] !== undefined) warn(node, 'the [9slice] tag works on sprites: put it on the background layer inside this group');
        flush();
        const group = { kind: 'group', id: idFor(node), name: cleanName(node), opacity: safe(() => node.globalOpacity, 1), children: [] };
        const box = area && exactBox(node);
        const resizes = box && groupResizes(node, group.id, area);
        const component = componentOf(node);
        if (component) {
          group.prefab = { name: component.name, main: component.main };
          inComponent++;
        }
        const button = walkContainer(node, group.children, depth + 1, false, resizes ? { x: box.x, y: box.y, width: box.width, height: box.height, resizes } : null);
        if (component) inComponent--;
        if (button) group.button = button;
        if (inactive.has(String(node.nodeId))) group.hidden = true;
        entryNodes.set(group, [node]);
        out.push(group);
        continue;
      }
      const texts = [];
      (function collect(n) { for (const c of children(n)) { if (isText(c)) texts.push(cleanName(c)); else if (isGroup(c)) collect(c); } })(node);
      warn(node, `group has ${blockers.join(', ')}; baked whole${tags.split ? ', [split] is ignored' : ''}${controlsIn(node).length ? `, the tags of these layers are ignored: ${controlsIn(node).map(cleanName).join(', ')}` : ''}${texts.length ? `, so text inside is baked too: ${texts.join(', ')}` : ''}`);
    }

    // decorative node -> bake
    const blend = blendOf(node);
    if (blend !== 'Normal') {
      if (SEPARABLE_BLENDS.has(blend)) {
        flush();
        run = { nodes: [node], blend };
        flush();
      } else {
        // Backdrop-dependent blend (Overlay, Soft Light, ...): Affinity has to render it over its real backdrop, so it is
        // baked together with the decoration below it: the pending run plus the chain of bake entries before it.
        // When live elements separate it from the nearest decoration, it joins that decoration and is drawn below them
        // (reported when it overlaps them). Separable runs absorbed this way are rendered by Affinity, which is exact.
        const hadRun = !!(run && run.nodes.length);
        let chainEnd = out.length;
        if (!hadRun) while (chainEnd > 0 && out[chainEnd - 1].kind !== 'bake') chainEnd--;
        let chainStart = chainEnd;
        while (chainStart > 0 && out[chainStart - 1].kind === 'bake') chainStart--;
        const between = out.slice(chainEnd);
        const absorbed = out.splice(chainStart, chainEnd - chainStart);
        const nodes = [];
        for (const e of absorbed) {
          const i = runsToBake.findIndex((r) => r.entry === e);
          if (i >= 0) {
            nodes.push(...runsToBake[i].nodes.filter((n) => !nodes.includes(n)));
            runsToBake.splice(i, 1);
          }
        }
        if (hadRun) nodes.push(...run.nodes);
        nodes.push(node);
        const box = exactBox(node);
        const overlaps = (list) => list.some((e) => (entryNodes.get(e) || []).some((n) => { const b = exactBox(n); return !box || (b && rectsOverlap(box, b)); }));
        if (!absorbed.length && !hadRun) {
          warn(node, `blend ${blend} has no decoration below it in this container; baked on its own, colours will differ`);
          run = { nodes };
        } else if (between.length) {
          const names = between.map((e) => e.name).join(', ');
          if (overlaps(between)) warn(node, `blend ${blend} baked with the decoration below it, so it is drawn below ${names}, which it overlaps`);
          else warn(node, `blend ${blend} baked with the decoration below ${names} (no overlap)`, 'info');
          out.splice(chainStart, 0, ...makeBakes(nodes));
          run = null;
        } else {
          if (overlaps(out)) warn(node, `blend ${blend} overlaps live layers below it; in Unity it does not blend with them, colours will differ there`);
          warn(node, `blend ${blend} baked together with the decoration below it (${absorbed.length + (hadRun ? 1 : 0)} run(s))`, 'info');
          run = { nodes };
        }
      }
      continue;
    }
    if (!run || run.blend) {
      flush();
      run = { nodes: [] };
    }
    run.nodes.push(node);
  }
  flush();
  if (!isButton) return null;

  // the graphic that reacts to the pointer, and the states that replace it
  const runOfNormal = normal && runsToBake.find((r) => !r.effect && r.nodes.some((n) => String(n.nodeId) === String(normal.nodeId)));
  const firstOf = (list, kind) => { for (const e of list) { if (e.kind === kind) return e; const inside = e.children && firstOf(e.children, kind); if (inside) return inside; } return null; };
  const target = (runOfNormal && runOfNormal.entry) || firstOf(out, 'bake') || firstOf(out, 'text');
  if (!target) {
    warn(container, 'a button needs a visible layer that reacts to the pointer; exported as a plain group');
    return null;
  }
  for (const node of states) {
    const state = stateOf(node);
    parentPath.set(String(node.nodeId), (parentPath.get(String(container.nodeId)) || '') + '/' + safe(() => node.description, '?'));
    if (!runOfNormal) warn(node, `[${state}] is ignored: the button has no sprite of its own that it could replace (tag one [normal])`);
    else if (runsToBake.some((r) => r.state === state && r.of === runOfNormal)) warn(node, `there is already a layer for [${state}], this one is ignored`);
    else runsToBake.push({ entry: { name: cleanName(node) + ' ' + state, sources: [pathOf(node)] }, nodes: [node], state, of: runOfNormal });
  }
  return { target: target.id };
}

function computeGroupRects(entries) {
  for (const e of entries) if (e.kind === 'group') {
    computeGroupRects(e.children);
    // by content: the rect of a sprite rendered as the whole screen says nothing about its size
    e.rect = unionRects(e.children.map((c) => c.box || c.rect));
    e.box = e.rect;
  }
}

// ---------------------------------------------------------------- output

function writeText(path, text) {
  const f = File.create(path, 'wb'); // text mode would write other line ends on Windows
  f.writeStringAsUtf8(text);
  f.close();
}

// ---------------------------------------------------------------- sprites kept from the last export

// What an export of the selected layers needs to know about the sprites of the last export: <Screen>_assets~/_sprites.json.
const SPRITES_FILE = '_sprites.json';
let picked = null; // ids of the selected layers, when only their sprites are rendered again

// a selected layer is one of these, or lies inside or around them
function touched(nodes) {
  if (!picked) return true;
  const inside = (n) => picked.has(String(n.nodeId)) || children(n).some(inside);
  const around = (n) => {
    for (let p = safe(() => n.parent, null); p; p = safe(() => p.parent, null)) if (picked.has(String(p.nodeId))) return true;
    return false;
  };
  return nodes.some((n) => inside(n) || around(n));
}

// the box of layers without their effects, also of hidden ones: as long as its size stays, so does the picture, unless the layers
// were changed, and then they are selected
const baseBox = (nodes) => unionRects(nodes.map((n) => safe(() => (isBox(n.spreadBaseBox) ? rectOf(n.spreadBaseBox) : null), null)));

// The sprites of the last export of the screen, moved to a folder of their own while the new ones are written:
// { dir, sprites: key -> { key, file, rect, base, whole } }, or null
function earlierSprites(assets) {
  const list = safe(() => JSON.parse(File.readAll(assets + '/' + SPRITES_FILE).toString('utf8')), null);
  if (!list || list.version !== 1 || list.scale !== CONFIG.bakeScale || list.screen[0] !== screen.w || list.screen[1] !== screen.h) {
    warn(null, 'the folder holds no export of this screen in the same size and bakeScale, so all of its sprites are rendered', 'info');
    return null;
  }
  const dir = assets.replace(/_assets~$/, '_earlier~'); // the "~" keeps Unity out of it too
  if (safe(() => FileSystemApi.exists(dir), false)) FileSystemApi.removeAll(dir);
  FileSystemApi.rename(assets, dir);
  return { dir, sprites: new Map(list.sprites.map((s) => [s.key, s])) };
}

// Affinity only saves layers that are selected. A preview selects them, so the designer's selection stays.
function exportNodes(doc, nodes, file, rect) {
  doc.executeCommand(DocumentCommand.createSetSelection(Selection.create(doc, nodes)), true);
  try {
    const area = FileExportArea.createForSelection(doc.selection);
    const opts = FileExportOptions.createWithPresetName('PNG');
    // the closest whole size: Affinity's own choice is up to a pixel larger and would stretch the picture
    const pixels = (v) => Math.max(1, Math.round(v * CONFIG.bakeScale));
    return collectExportError(doc.export(file, opts, area, { width: pixels(rect.w), height: pixels(rect.h) }));
  } finally {
    doc.clearPreviews();
  }
}

function collectExportError(records) {
  let error = null;
  records.enumerate((rec) => {
    const msg = safe(() => rec.errorMessage, null);
    if (msg) error = msg;
    return 0;
  });
  return error;
}

// Exporting a selection renders backdrop-dependent blend modes (Overlay, ...) as Normal. Runs containing them are
// rendered as the whole screen (spread or artboard) instead, with every layer outside the run hidden for the moment of
// the export and the artboard's own fill removed; the Unity importer trims the transparent borders. Everything is
// restored afterwards.
function needsSpreadRender(nodes) {
  const dependsOnBackdrop = (n) => safe(() => n.isVisible, true) !== false && (!SEPARABLE_BLENDS.has(blendOf(n)) || children(n).some(dependsOnBackdrop));
  return nodes.some(dependsOnBackdrop);
}

const hasVisibleFill = (node) => (enumName(FillsNative.FillType, safe(() => node.brushFillDescriptor.fillType, null)) || 'None') !== 'None';

function withScreenAlone(doc, keepNodes, keepFill, fn) {
  const keep = new Set(keepNodes.map((n) => String(n.nodeId)));
  const contains = (n) => keep.has(String(n.nodeId)) || children(n).some(contains);
  const hidden = [];
  (function hideOthers(parent) {
    for (const c of children(parent)) {
      if (keep.has(String(c.nodeId))) continue;
      if (contains(c)) { hideOthers(c); continue; }
      if (safe(() => c.isVisible, true) === false) continue;
      hidden.push(c);
    }
  })(screen.root);
  const artboard = screen.artboard;
  const savedFill = artboard && !keepFill && hasVisibleFill(artboard) ? artboard.brushFillDescriptor : null;
  const set = (visible, fill) => visibility(doc, hidden, visible).concat(savedFill ? DocumentCommand.createSetBrushFill(Selection.create(doc, artboard), fill) : []);
  return withChange(doc, set(false, FillDescriptor.createNone()), () => set(true, savedFill), fn);
}

const screenPixels = () => (CONFIG.bakeScale === 1 ? null : { width: Math.round(screen.w * CONFIG.bakeScale), height: Math.round(screen.h * CONFIG.bakeScale) });

// checkAlpha: the rendered layers do not cover the whole screen, so an opaque PNG means an opaque document background
// (a fully opaque render is written without alpha, which is fine)
function exportScreenArea(doc, file, checkAlpha) {
  const opts = FileExportOptions.createWithPresetName('PNG');
  const size = screenPixels();
  const error = collectExportError(doc.export(file, opts, screenArea(), size));
  if (!error && checkAlpha && !pngHasAlpha(file)) {
    warn(null, 'the document background is not transparent, so whole-screen renders come out opaque and cover the UI below them. ' +
      'Turn on a transparent background in the document setup and export again.', 'error');
  }
  return error;
}

// the artboard's own fill can be part of a sprite, as the backdrop of an Overlay-like layer
const hasArtboardFill = (nodes) => !!screen.artboard && nodes.some((n) => String(n.nodeId) === String(screen.artboard.nodeId));

function exportNodesAsSpread(doc, nodes, file) {
  const r = visibleRect(nodes);
  const coversScreen = r && r.x <= 0 && r.y <= 0 && r.x + r.w >= screen.w && r.y + r.h >= screen.h;
  return withScreenAlone(doc, nodes, hasArtboardFill(nodes), () => exportScreenArea(doc, file, !coversScreen));
}

// the artboard's own fill, without its content
function exportArtboardBackground(doc, file) {
  return withScreenAlone(doc, [], true, () => exportScreenArea(doc, file, false));
}

function pngHasAlpha(path) {
  try {
    const f = File.create(path, 'rb');
    const buf = Buffer.create(26);
    f.read(buf, 26);
    f.close();
    const colourType = new Uint8Array(buf.arrayBuffer)[25];
    return colourType === 4 || colourType === 6;
  } catch (e) {
    return true; // cannot tell: do not warn
  }
}

const sanitize = (s) => s.replace(/[^A-Za-z0-9_\-]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 40) || 'layer';

const isArtboard = (n) => safe(() => n.isArtboardEnabled, false) === true;

// the opacity of a button's normal look and of one of its states, on a grid
function opacitiesOf(normal, state) {
  const b = unionBox(normal.map(exactBox).filter(Boolean).map((r) => ({ x: r.x, y: r.y, w: r.width, h: r.height })));
  const looks = normal.map(pictureOf).filter(Boolean), other = pictureOf(state);
  const samples = [];
  for (let r = 0; r < 24; r++) for (let c = 0; c < 24; c++) {
    const x = b.x + (c + 0.5) / 24 * b.w, y = b.y + (r + 0.5) / 24 * b.h;
    samples.push({ normal: Math.max(0, ...looks.map((p) => pixelAt(p, x, y)[3])), state: other ? pixelAt(other, x, y)[3] : 0 });
  }
  return samples;
}

// [fill] and [button] on the layer of a sprite
function describeControl(r) {
  const tagged = (tag) => r.nodes.find((n) => tagsOf(n)[tag] !== undefined);
  const bar = tagged('fill');
  if (bar) {
    const fill = parseFillTag(tagsOf(bar).fill);
    if (!fill) warn(bar, `[fill:${tagsOf(bar).fill === true ? '' : tagsOf(bar).fill}] is not understood; use [fill:left], [fill:right], [fill:top], [fill:bottom] or [fill:radial], with [fill:left,70%] for a first value`);
    else if (r.nodes.length > 1) warn(bar, 'the [fill] tag is ignored: the layer is baked together with others because of a blend mode like Overlay');
    else {
      r.entry.fill = { ...fill, box: hitBox([bar]) };
      r.entry.slice = false;
    }
  }
  if (tagged('button')) r.entry.button = { target: r.entry.id };
}

// Layers of components that are hidden in the design are shown until the screen is written.
function exportScreen(doc, dir, name) {
  screen.doc = doc;
  try {
    const groups = [];
    (function find(list) {
      for (const n of list) {
        if (safe(() => n.isVisible, true) === false || !isGroup(n)) continue;
        if (componentOf(n)) groups.push(n);
        find(children(n));
      }
    })(children(screen.root));
    showParts(doc, groups.flatMap(hiddenParts)); // one command for most of them, because Affinity draws the document after each
    return writeScreen(doc, dir, name);
  } finally {
    while (hideShownLayers.length) hideShownLayers.pop()();
    shownLayers.length = 0;
  }
}

function writeScreen(doc, dir, name) {
  const assets = dir + '/' + name + '_assets~';
  const earlier = picked ? earlierSprites(assets) : null;
  // start from an empty assets folder so renamed runs do not leave stale sprites behind
  if (safe(() => FileSystemApi.exists(assets), false)) FileSystemApi.removeAll(assets);
  FileSystemApi.createDirectories(assets);
  parentPath.set(String(screen.root.nodeId), '');

  const rootChildren = [];
  if (screen.artboard && hasVisibleFill(screen.artboard)) {
    // the artboard's fill is the bottom layer of the screen
    const entry = { kind: 'bake', id: idFor(screen.artboard), name: cleanName(screen.artboard) + ' background', rect: null, image: null, blend: 'Normal', opacity: 1, sources: ['/'] };
    runsToBake.push({ entry, nodes: [screen.artboard], background: true });
    rootChildren.push(entry);
  }
  walkContainer(screen.root, rootChildren, 0, true, screenAreaBox());

  // bake runs
  let index = 0;
  const fileFor = (name) => `${String(++index).padStart(3, '0')}_${sanitize(name)}.png`;
  const visible = runsToBake.filter((r) => {
    if (r.background || visibleRect(r.nodes)) return true;
    warn(r.nodes[0], 'nothing visible to bake, skipped', 'info');
    r.entry.skip = true;
    return false;
  });
  // An effect alone is the difference between two pictures of its layer, with it and without.
  const glowing = new Map(); // node id -> { run: the layer without effects, effects: runs of its effects }
  for (const r of visible) {
    const id = r.effect && String(r.nodes[0].nodeId);
    if (r.effect && !glowing.has(id)) glowing.set(id, { run: { nodes: r.nodes, file: fileFor(cleanName(r.nodes[0]) + ' without effects') }, effects: [] });
    if (r.effect) {
      glowing.get(id).effects.push(r);
      r.entry.without = glowing.get(id).run.file;
    }
    r.file = fileFor(r.entry.name);
  }
  const wholeScreen = { x: 0, y: 0, w: screen.w, h: screen.h };
  const pictures = [...visible, ...[...glowing.values()].map((g) => g.run)]; // all sprites but the mock-ups
  // what tells a sprite from the others in the next export: the id of its layer, its role, the paths of its layers
  const isNew = new Set(pendingTags.map(([, id]) => id));
  for (const r of pictures) {
    const id = r.state ? r.of.entry.id : r.entry ? r.entry.id : idFor(r.nodes[0]);
    const role = r.background ? 'background' : r.state ? 'state ' + r.state : r.entry ? 'sprite' : 'without effects';
    r.key = [role, id, ...(r.background ? [] : r.nodes.map(pathOf))].join('|');
    r.persistent = !isNew.has(id.split('-')[0]);
    r.base = r.background ? wholeScreen : baseBox(r.nodes);
    r.whole = !!(r.background || r.wholeScreen || needsSpreadRender(r.nodes) || hasArtboardFill(r.nodes) || r.nodes.some(endlessBox));
    r.touched = r.background ? !picked || picked.has(String(screen.artboard.nodeId)) : touched(r.nodes);
  }
  // keep the sprites of layers that are not selected from the last export
  const underlays = new Map(visible.filter((r) => r.underlay).map((r) => [r.underlay, r]));
  const familyOf = (r) => (underlays.has(r) ? familyOf(underlays.get(r)) : r.state ? familyOf(r.of) : r.effect || !r.entry ? 'layer|' + String(r.nodes[0].nodeId) : r.key);
  const keep = (r, old) => {
    try {
      if (old.file) FileSystemApi.copyFile(earlier.dir + '/' + old.file, assets + '/' + r.file, CopyOptions.OverwriteExisting); // none: not needed
    } catch (e) {
      return false; // rendered after all
    }
    // where the layers went, rounded as visibleRect rounds
    const moved = (k) => (r.base && old.base && Math.abs(r.base[k] - old.base[k]) > 1e-6 ? Math.round((old.rect[k] + r.base[k] - old.base[k]) * 1000) / 1000 : old.rect[k]);
    r.rect = old.whole ? wholeScreen : { ...old.rect, x: moved('x'), y: moved('y') };
    r.whole = !!old.whole;
    return true;
  };
  if (earlier) {
    const kept = keptSprites(pictures.map((r) => ({ key: r.key, family: familyOf(r), touched: r.touched, persistent: r.persistent, base: r.base, whole: r.whole })), earlier.sprites);
    for (const r of pictures) if (kept.has(r.key)) r.kept = keep(r, earlier.sprites.get(r.key));
  }
  const render = (r) => {
    const path = assets + '/' + r.file;
    r.whole = !!(r.background || r.wholeScreen || needsSpreadRender(r.nodes) || hasArtboardFill(r.nodes) || r.nodes.some(endlessBox));
    if (r.background) {
      r.rect = wholeScreen;
      r.error = exportArtboardBackground(doc, path);
    } else if (r.whole) {
      r.rect = wholeScreen;
      r.error = exportNodesAsSpread(doc, r.nodes, path);
    } else {
      r.rect = visibleRect(r.nodes);
      r.error = exportNodes(doc, r.nodes, path, r.rect);
    }
  };
  for (const r of visible) if (!r.background && !r.effect) for (const n of r.nodes) collectBakedFonts(n);
  const redo = [...glowing.values()].filter((g) => !g.run.kept);
  const hiddenLayers = visible.filter((r) => !r.kept).flatMap((r) => (r.background ? [] : r.nodes)).filter((n) => safe(() => n.isVisible, true) === false);
  withShown(doc, hiddenLayers, () => {
    for (const r of visible) {
      if (!r.state) continue;
      r.alone = r.nodes[0];
      if (!replacesNormal(opacitiesOf(r.of.nodes, r.alone))) r.nodes = r.of.nodes.concat(r.alone); // drawn together
      if (isGroup(r.alone) && containsLive(r.alone)) warn(r.alone, `text inside a [${r.state}] layer is baked; the label of the button stays above it`);
    }
    // first the layers of the whole screen without the effects that have sprites of their own
    const layers = visible.filter((r) => !r.effect && !r.kept), changes = [];
    for (const r of layers) {
      if (r.background) continue;
      for (const c of effectChanges(r.nodes)) if (!changes.some((o) => sameEffect(o.effect, c.effect))) changes.push(c);
    }
    withEffects(doc, changes, () => {
      layers.forEach(render);
      // the states of a button must lie on the same pixels as its normal look
      for (const normal of new Set(layers.filter((r) => r.state).map((r) => r.of))) {
        const looks = [normal, ...layers.filter((r) => r.of === normal)];
        if (looks.some((r) => !onSameGrid(r.rect, normal.rect, CONFIG.bakeScale))) for (const r of looks) { r.wholeScreen = true; render(r); }
      }
    });
    // then the layers with such effects: without all of them, with the first ones, with the second ones...
    const hidden = redo.flatMap((g) => effectChanges(g.run.nodes)).map((c) => (c.hide ? { ...c, keepBox: true } : c)); // all pictures cover the same area
    withEffects(doc, hidden, () => redo.forEach((g) => render(g.run)));
    for (let i = 0, shown; (shown = redo.map((g) => g.effects[i]).filter(Boolean)).length; i++) {
      const others = hidden.filter((c) => !shown.some((r) => sameEffect(c.effect, r.effect)));
      const recoloured = shown.filter((r) => r.entry.blend === 'Normal').map(({ effect }) => ({ effect, colour: lookOf(effect, []).colour })).filter((c) => c.colour);
      withEffects(doc, others.concat(recoloured), () => shown.forEach(render));
    }
  });
  for (const r of visible) {
    const { file, rect, error } = r;
    if (error) warn(r.nodes[0], 'export failed: ' + error, 'error');
    if (r.state) {
      if (!error) (r.of.entry.states = r.of.entry.states || {})[r.state] = { image: file, rect };
      continue;
    }
    if (r.underlay && !error) {
      if (pngHasAlpha(assets + '/' + file)) {
        // the sprite is not opaque, so the background below it would show through twice
        r.underlay.entry.skip = true;
        safe(() => FileSystemApi.removeAll(assets + '/' + r.underlay.file), null);
      } else {
        r.entry.background = r.underlay.file;
      }
    }
    if (!r.background) r.entry.slice = sliceOf(r.nodes, rect);
    if (!r.background && !r.effect) describeControl(r);
    if (r.nodes.every((n) => inactive.has(String(n.nodeId)))) r.entry.hidden = true;
    Object.assign(r.entry, { rect, image: file, scale: CONFIG.bakeScale, box: r.background ? rect : boxIn(screenAreaBox(), r.nodes) });
  }
  // the area that the pointer hits, for every graphic a button reacts with
  (function hits(list) {
    for (const e of list) {
      if (e.button) {
        const r = runsToBake.find((run) => run.entry.id === e.button.target && !run.state);
        if (r && r.rect) e.button.hit = hitBox(r.nodes);
      }
      if (e.children) hits(e.children);
    }
  })(rootChildren);
  const prune = (list) => list.filter((e) => !e.skip).map((e) => (e.kind === 'group' ? Object.assign(e, { children: prune(e.children) }) : e));
  const tree = prune(rootChildren);
  const frameTexts = [];
  (function collect(list) { for (const e of list) { if (e.kind === 'text' && e.textKind === 'frame') frameTexts.push(e); if (e.children) collect(e.children); } })(tree);
  alignFrames(doc, frameTexts);
  (function textBoxes(list) { for (const e of list) { if (e.kind === 'text') e.box = e.rotation ? rectOf(safe(() => entryNodes.get(e)[0].spreadBaseBox, null)) || e.rect : e.rect; if (e.children) textBoxes(e.children); } })(tree);
  computeGroupRects(tree);
  anchorEntries(tree, { x: 0, y: 0, w: screen.w, h: screen.h }, BOTH_AXES);
  (function dropBoxes(list) { for (const e of list) { delete e.box; if (e.children) dropBoxes(e.children); } })(tree);

  // mock-ups and preview, for reference only
  const mockEntries = [];
  const mockPictures = mocks.map((nodes) => ({ nodes, key: ['mock', ...nodes.map(pathOf)].join('|'), touched: touched(nodes), persistent: true, base: baseBox(nodes), whole: nodes.length > 1 }));
  const keptMocks = earlier ? keptSprites(mockPictures.map((m) => ({ ...m, family: m.key })), earlier.sprites) : new Set();
  for (const m of mockPictures) {
    const { nodes } = m;
    const name = nodes.length > 1 ? 'Scene' : cleanName(nodes[0]);
    m.file = `_mock_${String(mockEntries.length + 1).padStart(2, '0')}_${sanitize(name)}.png`;
    if (keptMocks.has(m.key) && keep(m, earlier.sprites.get(m.key))) {
      m.kept = true;
    } else {
      m.rect = nodes.length > 1 ? wholeScreen : visibleRect(nodes);
      if (!m.rect) continue;
      // several layers as the whole screen, with the blend modes between them
      if (nodes.length > 1) withScreenAlone(doc, nodes, false, () => exportScreenArea(doc, assets + '/' + m.file, false));
      else exportNodes(doc, nodes, assets + '/' + m.file, m.rect);
    }
    mockEntries.push({ name, rect: m.rect, image: m.file, scale: CONFIG.bakeScale });
  }
  // for the next export of the selected layers
  // a background below a sprite that is not opaque is left out, and stays out while its family is kept
  const listed = [...pictures.filter((r) => r.rect && !r.error && (!(r.entry && r.entry.skip) || underlays.has(r))), ...mockPictures.filter((m) => m.rect)];
  const once = listed.filter((r) => listed.filter((o) => o.key === r.key).length === 1);
  writeText(assets + '/' + SPRITES_FILE, JSON.stringify({ version: 1, scale: CONFIG.bakeScale, screen: [screen.w, screen.h],
    sprites: once.map(({ key, file, rect, base, whole, entry }) => ({ key, file: entry && entry.skip ? null : file, rect, base, whole })) }, null, 1));
  if (earlier) safe(() => FileSystemApi.removeAll(earlier.dir), null);
  if (CONFIG.exportPreview) {
    withChange(doc, visibility(doc, shownLayers, false), () => visibility(doc, shownLayers, true),
      () => doc.export(assets + '/_preview.png', FileExportOptions.createWithPresetName('PNG'), screenArea(), screenPixels()));
  }

  const fonts = [...fontsUsed.values()].map((f) => Object.assign(f, { installed: isFontInstalled(f.ps) }));
  for (const f of fonts.filter((x) => !x.installed)) {
    warn(null, `font "${f.ps}" (${f.family}) is not installed in Affinity: Affinity draws a substitute, so _preview.png` +
      (f.baked ? ` and ${f.baked} baked text run(s)` : '') + ' use the wrong font. Install it, restart Affinity and export again.', 'error');
  }

  const bundle = {
    format: 'affui',
    version: 1,
    generator: 'Unity UI Exporter for Affinity 1.2.0',
    exportedAt: new Date().toISOString(),
    source: { title: doc.title, path: doc.path, artboard: screen.artboard ? cleanName(screen.artboard) : null },
    screen: { name, width: screen.w, height: screen.h, bakeScale: CONFIG.bakeScale, fill: screen.fill },
    assetsFolder: name + '_assets~',
    preview: CONFIG.exportPreview ? '_preview.png' : null,
    mocks: mockEntries,
    fonts,
    root: tree,
    report,
  };
  writeText(dir + '/' + name + '.affui', JSON.stringify(bundle, null, 1));

  const count = (list, k) => list.reduce((n, e) => n + (e.kind === k ? 1 : 0) + (e.children ? count(e.children, k) : 0), 0);
  return {
    name,
    size: [screen.w, screen.h],
    texts: count(tree, 'text'),
    bakes: count(tree, 'bake'),
    groups: count(tree, 'group'),
    mocks: mockEntries.length,
    keptSprites: listed.filter((r) => r.kept).length,
    renderedSprites: listed.filter((r) => !r.kept).length,
    warnings: report.filter((r) => r.level !== 'info').length,
    missingFonts: fonts.filter((f) => !f.installed).map((f) => f.ps),
  };
}

// ---------------------------------------------------------------- settings dialog

// Settings are remembered as JSON in a tag of a top-level layer (an artboard, usually). The spread itself cannot hold
// tags: a selection made from it is empty, and the command then silently does nothing.
const SETTINGS_KEY = 'unity.export';
const settingsLayer = (spread) => children(spread).find((n) => safe(() => n.hasKey(SETTINGS_KEY), false) === true) || null;

function loadSettings(spread) {
  const layer = settingsLayer(spread);
  const raw = layer ? safe(() => layer.getValueForKey(SETTINGS_KEY), null) : null;
  try { return raw ? JSON.parse(raw) : {}; } catch (e) { return {}; }
}

function saveSettings(doc, spread, settings) {
  const json = JSON.stringify(settings);
  const layer = settingsLayer(spread) || children(spread)[0];
  if (!layer || json === JSON.stringify(loadSettings(spread))) return;
  safe(() => doc.executeCommand(DocumentCommand.createSetTagValueForKey(Selection.create(doc, layer), SETTINGS_KEY, json)), null);
}

const defaultOutputFolder = () => Application.userDesktopPath.replace(/\\/g, '/') + '/AffinityExport';
const normalizeFolder = (text) => (text || '').trim().replace(/^"|"$/g, '').replace(/\\/g, '/').replace(/\/+$/, '');

const isOk = (result) => (result?.value ?? result) == DialogResult.Ok.value;

// Asks for the export settings; false when cancelled. The choice is remembered in the document.
function askSettings(doc, spread, artboards) {
  const saved = loadSettings(spread);
  const dlg = Dialog.create('Export to Unity');
  const col = dlg.addColumn();

  const exportGroup = col.addGroup('Export');
  const output = exportGroup.addTextBox('Export to folder', saved.outputFolder || CONFIG.outputFolder || defaultOutputFolder()).setIsFullWidth();
  const folder = exportGroup.addTextBox('Name', saved.exportName || CONFIG.exportName || sanitize(doc.title || 'Screen')).setIsFullWidth();
  const scales = [0.5, 1, 2, 3, 4];
  const wantedScale = scales.indexOf(saved.bakeScale || CONFIG.bakeScale);
  const scale = exportGroup.addComboBox('Sprite scale', scales.map((v) => v + 'x'), wantedScale < 0 ? scales.indexOf(1) : wantedScale);

  const boxes = [];
  if (artboards.length) {
    const boards = col.addGroup('Artboards (one screen each)');
    const chosen = saved.artboards || CONFIG.artboards;
    for (const a of artboards) boxes.push([cleanName(a), boards.addCheckBox(cleanName(a), !chosen || chosen.includes(cleanName(a)))]);
  } else {
    col.addGroup('Screen').addStaticText('', `The whole spread, ${doc.widthPixels} x ${doc.heightPixels} px`);
  }

  const options = col.addGroup('Options');
  const ids = options.addCheckBox('Store unity.id tags in the layers', saved.writeIds ?? CONFIG.writeIds).setIsFullWidth();
  const anchors = options.addCheckBox('Anchor elements by their position', saved.autoAnchors ?? CONFIG.autoAnchors).setIsFullWidth();
  const preview = options.addCheckBox('Export a preview image', saved.exportPreview ?? CONFIG.exportPreview).setIsFullWidth();
  // not remembered: a selection is made for one export
  const selected = safe(() => doc.selection.nodes.length, 0);
  const only = options.addCheckBox(`Render only the selected layers again (${selected} selected), keep the other pictures`, CONFIG.onlySelected).setIsFullWidth();
  col.addGroup('Output').addStaticText('', 'Files go to <export folder>/<name>/. Inside a Unity project\'s Assets folder they import by themselves.').setIsFullWidth();

  if (!isOk(dlg.runModal())) return false;
  CONFIG.outputFolder = normalizeFolder(output.text) || defaultOutputFolder();
  CONFIG.exportName = sanitize(folder.text || doc.title || 'Screen');
  CONFIG.bakeScale = scales[scale.selectedIndex];
  CONFIG.artboards = artboards.length ? boxes.filter(([, box]) => box.value).map(([name]) => name) : null;
  CONFIG.writeIds = ids.value;
  CONFIG.autoAnchors = anchors.value;
  CONFIG.exportPreview = preview.value;
  CONFIG.onlySelected = only.value;
  // the default folder is not stored: it is a path of this user's machine
  const outputFolder = CONFIG.outputFolder === defaultOutputFolder() ? null : CONFIG.outputFolder;
  saveSettings(doc, spread, { outputFolder, exportName: CONFIG.exportName, bakeScale: CONFIG.bakeScale, artboards: CONFIG.artboards, writeIds: CONFIG.writeIds, autoAnchors: CONFIG.autoAnchors, exportPreview: CONFIG.exportPreview });
  return true;
}

function summary(result) {
  if (!result.ok) return result.cancelled ? null : 'Export failed: ' + result.error;
  const lines = [`Exported ${result.screens.length} screen(s) to ${result.dir}`];
  for (const sc of result.screens) {
    const kept = sc.keptSprites ? ` (${sc.keptSprites} of the pictures from the last export)` : '';
    lines.push(`  ${sc.name}: ${sc.texts} live texts, ${sc.bakes} sprites${kept}${sc.warnings ? `, ${sc.warnings} warning(s)` : ''}`);
  }
  if (result.missingFonts.length) lines.push('Missing fonts (Affinity draws substitutes): ' + result.missingFonts.join(', '));
  if (result.layersOutsideArtboards.length) lines.push('Not exported, outside artboards: ' + result.layersOutsideArtboards.join(', '));
  if (result.idsWritten) lines.push(`${result.idsWritten} unity.id tag(s) written: save the document to keep them.`);
  return lines.join(String.fromCharCode(10));
}

function main() {
  const t0 = Date.now();
  const doc = CONFIG.documentTitle ? Document.all.find((d) => d.title === CONFIG.documentTitle) : Document.current;
  if (!doc) throw new Error(CONFIG.documentTitle ? 'Document not open: ' + CONFIG.documentTitle : 'No open document');

  const spread = doc.currentSpread;
  const artboards = children(spread).filter(isArtboard).filter((a) => safe(() => a.isVisible, true) !== false && !tagsOf(a).mock);
  if (CONFIG.dialog && !askSettings(doc, spread, artboards)) return { ok: false, cancelled: true };
  if (CONFIG.onlySelected) picked = new Set(safe(() => [...doc.selection.nodes], []).map((n) => String(n.nodeId))); // a Collection, not an array
  const wanted = CONFIG.artboards ? artboards.filter((a) => CONFIG.artboards.includes(cleanName(a))) : artboards;
  if (artboards.length && !wanted.length) return { ok: false, error: 'no artboard selected for export' };

  const exportName = sanitize(CONFIG.exportName || doc.title || 'Screen');
  const dir = (normalizeFolder(CONFIG.outputFolder) || defaultOutputFolder()) + '/' + exportName;
  try {
    FileSystemApi.createDirectories(dir);
  } catch (e) {
    const hint = CONFIG.dialog
      ? 'Add the export folder in Settings > Scripting > File System access, and check that the script itself has the File System permission (Edit Script, the gear next to Run).'
      : 'Scripts run through MCP can only write to the Desktop, with Settings > Model Context Protocol > Access files on your Desktop turned on.';
    return { ok: false, error: `cannot write to ${dir} (${e && e.message ? e.message : e}). ${hint}` };
  }

  collectComponents(artboards.length ? wanted.flatMap(children) : children(spread));
  const screens = [];
  // layers lying on the pasteboard next to artboards belong to no screen
  const outsideArtboards = artboards.length ? children(spread).filter((n) => !isArtboard(n) && safe(() => n.isVisible, true) !== false).map(cleanName) : [];
  try {
    if (artboards.length) {
      const used = new Set();
      // artboards of the largest size are full screens; smaller ones are popups and widgets of a fixed size
      const areaOf = (a) => a.spreadBaseBox.width * a.spreadBaseBox.height;
      const largest = Math.max(...artboards.map(areaOf));
      for (const a of wanted) {
        let name = sanitize(cleanName(a));
        for (let i = 2; used.has(name); i++) name = sanitize(cleanName(a)) + '_' + i;
        used.add(name);
        beginScreen(a, a, a.spreadBaseBox);
        screen.fill = areaOf(a) >= 0.8 * largest || tagsOf(a).stretch !== undefined;
        screens.push(exportScreen(doc, dir, name));
      }
    } else {
      beginScreen(spread, null, { x: 0, y: 0, width: doc.widthPixels, height: doc.heightPixels });
      screen.fill = true;
      screens.push(exportScreen(doc, dir, exportName));
    }
    // persistent ids, one undo step
    if (CONFIG.writeIds && pendingTags.length) runAsOne(doc, pendingTags.map(([node, id]) => DocumentCommand.createSetTagValueForKey(Selection.create(doc, node), CONFIG.idKey, id)));
  } finally {
    dropUndoneChanges(doc);
  }

  return {
    ok: true,
    dir,
    seconds: (Date.now() - t0) / 1000,
    screens,
    skippedArtboards: artboards.filter((a) => !wanted.includes(a)).map(cleanName),
    layersOutsideArtboards: outsideArtboards,
    idsWritten: CONFIG.writeIds ? pendingTags.length : 0,
    selectedLayers: picked ? picked.size : null,
    missingFonts: [...new Set(screens.flatMap((sc) => sc.missingFonts))],
    documentModified: safe(() => doc.isDirty, null),
  };
}

let result;
try {
  result = main();
} catch (e) {
  result = { ok: false, error: String(e && e.message ? e.message : e), stack: String(e && e.stack) };
}
console.log(JSON.stringify(result));
if (CONFIG.dialog) {
  const text = summary(result);
  if (text) alert(text);
}
