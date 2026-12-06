// Tests of the exporter's rules (the pure block between <anchors> and </anchors>) and of the changes it makes to a document for a
// moment (between <changes> and </changes>), no Affinity needed.
// Usage: node tools/test-anchors.mjs
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';

const source = readFileSync(new URL('../affinity/exporter/export-to-unity.js', import.meta.url), 'utf8');
const block = source.match(/\/\/ <anchors>[\s\S]*?\/\/ <\/anchors>/)[0];
const names = 'assignAnchors, splitByAnchor, parseAnchorTags, hasHole, parseSliceTag, sceneEnd, fitPaint, colourAt, blended, drawOver, looksNormal, effectLook, parseFillTag, replacesNormal, onSameGrid, parsePrefabTag, uprightBox, turnBack, paragraphSpacing, frameAlignment, largestGap, keptSprites';
const { assignAnchors, splitByAnchor, parseAnchorTags, hasHole, parseSliceTag, sceneEnd, fitPaint, colourAt, blended, drawOver, looksNormal, effectLook, parseFillTag, replacesNormal, onSameGrid, parsePrefabTag, uprightBox, turnBack, paragraphSpacing, frameAlignment, largestGap, keptSprites } = new Function(`${block}\nreturn { ${names} };`)();

const changes = source.match(/\/\/ <changes>[\s\S]*?\/\/ <\/changes>/)[0];

// A document as far as the changes need it: a set of hidden layers and a history that drops its oldest step when it is full.
// Commands are [name, what to do, what undoes it].
function model(limit = Infinity) {
  const steps = [], hidden = new Set();
  let position = 0;
  const doc = {
    hidden, selection: 'selection', history: { get position() { return position; } },
    get undoDescription() { return steps[position - 1].name; },
    get canRedo() { return position < steps.length; },
    executeCommand(step) {
      steps.length = position;
      step.run();
      steps.push(step);
      if (steps.length > limit) steps.shift();
      position = steps.length;
    },
    undo() { steps[--position].undo(); },
    names: () => steps.slice(0, position).map((s) => s.name),
  };
  class CompoundCommandBuilder {
    list = [];
    static create() { return new CompoundCommandBuilder(); }
    addCommand(c) { this.list.push(c); }
    createCommand() { return { name: this.list[0].name, run: () => this.list.forEach((c) => c.run()), undo: () => [...this.list].reverse().forEach((c) => c.undo()) }; }
  }
  const DocumentCommand = { createSetSelection: () => ({ name: 'select', run() {}, undo() {} }) };
  const api = new Function('CompoundCommandBuilder', 'DocumentCommand', `${changes.split('const visibility =')[0]}\nreturn { withChange, dropUndoneChanges };`)(CompoundCommandBuilder, DocumentCommand);
  const hide = (layer) => ({ name: 'visibility', run: () => hidden.add(layer), undo: () => hidden.delete(layer) });
  const show = (layer) => ({ name: 'visibility', run: () => hidden.delete(layer), undo: () => hidden.add(layer) });
  const own = (name) => doc.executeCommand({ name, run() {}, undo() {} });
  return { doc, own, hide, show, ...api, hidden: (layers, fn) => api.withChange(doc, layers.map(hide), () => layers.map(show), fn) };
}

const W = 1920, H = 1080;
const item = (x, y, w, h, extra = {}) => ({ box: { x, y, w, h }, tag: null, ...extra });
const anchors = (items, auto) => assignAnchors(items, W, H, auto).map((a) => `${a.x}/${a.y}`);

const tests = {
  'corners, edges and the middle'() {
    assert.deepEqual(anchors([item(40, 30, 200, 80), item(1680, 30, 200, 80), item(40, 960, 200, 80), item(1680, 960, 200, 80), item(860, 500, 200, 80), item(860, 20, 200, 60)]),
      ['start/start', 'end/start', 'start/end', 'end/end', 'center/center', 'center/start']);
  },
  'an element at the top keeps its side even away from the corner'() {
    assert.deepEqual(anchors([item(260, 30, 160, 60)]), ['start/start']);
  },
  'a title below the edge zone belongs to the composition in the middle'() {
    assert.deepEqual(anchors([item(680, 190, 560, 60)]), ['center/center']);
  },
  'a background stretches and ties nothing together'() {
    assert.deepEqual(anchors([item(0, 0, W, H), item(40, 30, 200, 80), item(1680, 960, 200, 80)]), ['stretch/stretch', 'start/start', 'end/end']);
  },
  'a badge stays with the panel it overlaps'() {
    const alone = anchors([item(1740, 400, 170, 170)]);
    const onPanel = anchors([item(440, 300, 1360, 640), item(1740, 400, 170, 170)]);
    assert.deepEqual(alone, ['end/center']);
    assert.equal(onPanel[0], onPanel[1]);
  },
  'an icon and its number stay together, a row of cards keeps its spacing'() {
    const icon = item(560, 30, 60, 60), number = item(630, 35, 120, 50);
    assert.notDeepEqual(anchors([icon]), anchors([number]));
    assert.equal(new Set(anchors([icon, number])).size, 1);
    const cards = [0, 1, 2, 3, 4].map((i) => item(80 + i * 355, 350, 340, 400));
    assert.deepEqual(new Set(anchors(cards)), new Set(['center/center']));
  },
  'a full-width bar stretches, its icons stay at their sides'() {
    assert.deepEqual(anchors([item(0, 0, W, 100), item(30, 20, 60, 60), item(930, 20, 60, 60), item(1830, 20, 60, 60)]),
      ['stretch/start', 'start/start', 'center/start', 'end/start']);
  },
  'a HUD group stretches with its margins, a sprite of the same size does not'() {
    assert.deepEqual(anchors([item(40, 40, 1840, 1000, { stretch: { x: true, y: true } })]), ['stretch/stretch']);
    assert.deepEqual(anchors([item(40, 40, 1840, 1000)]), ['center/center']);
  },
  'a HUD group counts by its pieces, not by its empty box'() {
    const hud = item(40, 36, 1840, 64, { stretch: { x: true, y: false } });
    const title = item(700, 90, 520, 900);
    assert.deepEqual(anchors([hud, title]), ['stretch/center', 'center/center']);
    const pieces = [{ x: 40, y: 36, w: 220, h: 64 }, { x: 1816, y: 36, w: 64, h: 64 }];
    assert.deepEqual(anchors([{ ...hud, pieces }, title])[0], 'stretch/start');
  },
  'light and shadow follow what they lie on and tie nothing together'() {
    const coins = item(40, 36, 240, 64), panel = item(440, 300, 1040, 640);
    const glow = item(200, 0, 1500, 560, { soft: true });
    assert.deepEqual(anchors([glow, coins, panel]), ['center/center', 'start/start', 'center/center']);
    assert.deepEqual(anchors([coins, item(30, 30, 300, 120, { soft: true })]), ['start/start', 'start/start']);
  },
  'nothing is inferred on an axis the container keeps'() {
    const r = assignAnchors([item(0, 0, W, 100), item(1816, 20, 64, 60)], W, 100, true, { x: true, y: false });
    assert.deepEqual(r, [{ x: 'stretch', y: 'start' }, { x: 'end', y: 'start' }]);
    assert.deepEqual(splitByAnchor([item(0, 0, W, 100), item(1816, 20, 64, 60)], W, 100, true, { x: false, y: false }), [[0, 1]]);
  },
  'tags win and move what they overlap'() {
    const bottom = parseAnchorTags({ anchor: 'bottom' });
    assert.deepEqual(anchors([item(700, 400, 500, 200, { tag: bottom }), item(800, 450, 100, 50)]), ['center/end', 'center/end']);
    assert.deepEqual(anchors([item(700, 30, 500, 60, { tag: parseAnchorTags({ stretch: 'x' }) })]), ['stretch/start']);
  },
  'tag syntax'() {
    assert.deepEqual(parseAnchorTags({ anchor: 'top-right' }), { x: 'end', y: 'start' });
    assert.deepEqual(parseAnchorTags({ anchor: 'Right Top' }), { x: 'end', y: 'start' });
    assert.deepEqual(parseAnchorTags({ anchor: 'center' }), { x: 'center', y: 'center' });
    assert.deepEqual(parseAnchorTags({ stretch: true }), { x: 'stretch', y: 'stretch' });
    assert.equal(parseAnchorTags({ bake: true }), null);
  },
  '9-slice tag syntax'() {
    assert.equal(parseSliceTag(true), true);
    assert.equal(parseSliceTag('off'), false);
    assert.deepEqual(parseSliceTag('24'), { left: 24, top: 24, right: 24, bottom: 24 });
    assert.deepEqual(parseSliceTag('24px'), parseSliceTag('24'));
    assert.deepEqual(parseSliceTag('24, 16'), { left: 24, top: 16, right: 24, bottom: 16 });
    assert.deepEqual(parseSliceTag('1 2 3 4.5'), { left: 1, top: 2, right: 3, bottom: 4.5 });
    for (const wrong of ['', 'auto', '1,2,3', '-4']) assert.equal(parseSliceTag(wrong), null, wrong);
  },
  'the scene behind the UI'() {
    const ui = { painting: false }, picture = { painting: true, filled: 1, opaque: 1 }, fog = { painting: true, filled: 0.9, opaque: 0 }, rays = { painting: true, filled: 0.2, opaque: 0 };
    const end = (...items) => { const r = sceneEnd(items); return [r.end, r.hiding.length, r.reference - items.length]; };
    assert.deepEqual(end(ui, ui), [0, 0, 0]);
    assert.deepEqual(end(picture, ui, ui), [1, 0, 0]);
    assert.deepEqual(end(picture, rays, fog, ui), [3, 0, 0]); // an effect between paintings
    assert.deepEqual(end(picture, fog, rays, ui), [2, 0, 0]); // a frame or a HUD in one picture is kept
    assert.deepEqual(end(picture, ui, fog), [1, 0, 0]); // a vignette over the UI is part of it
    assert.deepEqual(end(picture, ui, ui, picture, fog, ui), [5, 1, 0]); // an older version of the UI under the new scene
    assert.deepEqual(end(ui, ui, picture, ui), [3, 1, 0]);
    assert.deepEqual(end(picture, ui, ui, picture), [1, 0, -1]); // a screenshot laid over everything
  },
  'the colours of a text: one, a linear gradient, or something else'() {
    const pixels = (colour) => { const out = []; for (let y = 0; y < 60; y++) for (let x = 0; x < 200; x++) if ((x * 7 + y * 3) % 11 < 4) out.push({ x: 500 + x, y: 300 + y, c: colour(x, y).map((v) => Math.round(Math.max(0, Math.min(255, v)))) }); return out; };
    assert.deepEqual(fitPaint(pixels(() => [200, 10, 30])).colour.map(Math.round), [200, 10, 30]);

    // every pixel of the text gets its colour back from the gradient
    const check = (colour, tolerance) => {
      const points = pixels(colour), paint = fitPaint(points);
      assert.ok(paint && paint.stops, 'a gradient');
      for (const p of points) {
        const c = colourAt(paint.stops, (p.x * paint.direction[0] + p.y * paint.direction[1] - paint.start) / (paint.end - paint.start));
        p.c.forEach((v, k) => assert.ok(Math.abs(v - c[k]) <= tolerance, `${v} and ${c[k]} at ${p.x},${p.y}`));
      }
      return paint;
    };
    assert.equal(check((x, y) => [255, 230 - y, 100 + y * 2], 2).stops.length, 2);
    check((x, y) => [(x + y * 2) * 0.7, 255 - (x + y * 2) * 0.4, 128], 4); // at an angle
    assert.equal(fitPaint(pixels((x, y) => [x, y * 4, 128])), null); // two gradients at once
    const clamped = check((x, y) => [40 + Math.max(0, y - 20) * 4, 20, 20], 5); // flat at the top
    assert.ok(clamped.stops.length >= 3 && clamped.stops.length <= 6, clamped.stops.length + ' stops');

    const strays = (points) => points.map((p, i) => (i % 70 ? p : { ...p, c: [30, 20, 60] })); // edges of an outline
    assert.deepEqual(fitPaint(strays(pixels(() => [200, 10, 30]))).colour, [200, 10, 30]);
    assert.equal(fitPaint(strays(pixels((x, y) => [255, 230 - y, 100 + y * 2]))).stops.length, 2);

    assert.equal(fitPaint(pixels((x, y) => [Math.hypot(x - 100, y - 30) * 2, 0, 0])), null); // radial
    assert.equal(fitPaint(pixels((x) => (Math.floor(x / 10) % 2 && x % 10 < 5 ? [255, 0, 0] : [0, 0, 255])).map((p, i) => ({ ...p, c: i % 3 ? p.c : [0, 255, 0] }))), null); // noise
  },
  'a colour of a polyline is found by halving, as by walking along it'() {
    // the walk that colourAt did before: the first point after the first one that is not before t, or the last point
    const walked = (line, t) => {
      let i = 1;
      while (i < line.length - 1 && line[i][0] < t) i++;
      if (line.length === 1) return line[0][1];
      const [a, b] = [line[i - 1], line[i]];
      const f = Math.max(0, Math.min(1, (t - a[0]) / (b[0] - a[0] || 1)));
      return a[1].map((v, k) => v + (b[1][k] - v) * f);
    };
    let seed = 7;
    const random = () => ((seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648);
    for (let n = 1; n <= 50; n++) {
      const line = [];
      for (let k = 0, at = random() * 0.1; k < n; k++, at += random() < 0.2 ? 0 : random() * 0.05) line.push([at, [random() * 255, random() * 255, random() * 255]]);
      for (const t of [-1, 0, 2, NaN, ...line.map((p) => p[0]), ...Array.from({ length: 20 }, () => random() * 1.2 - 0.1)]) {
        assert.deepStrictEqual(colourAt(line, t), walked(line, t), `${n} points, at ${t}`); // equal points too
      }
    }
  },
  'without inference only tags count'() {
    assert.deepEqual(anchors([item(0, 0, W, H), item(1680, 30, 200, 80), item(1680, 960, 200, 80, { tag: parseAnchorTags({ anchor: 'bottom-right' }) })], false),
      ['start/start', 'start/start', 'end/end']);
  },
  'sprites split by place, overlapping layers never do'() {
    const frames = [item(20, 20, 300, 100), item(1600, 20, 300, 100), item(60, 40, 50, 50), item(1600, 960, 300, 100)];
    assert.deepEqual(splitByAnchor(frames, W, H), [[0, 2], [1], [3]]);
    assert.deepEqual(splitByAnchor([item(20, 20, 300, 100), item(200, 50, 1600, 900), item(1700, 900, 200, 150)], W, H), [[0, 1, 2]]);
  },
  'a background is its own sprite, what lies on it is split by place'() {
    const bg = item(0, 0, W, H), panel = item(440, 300, 1040, 640), left = item(0, 900, 120, 180), right = item(1800, 900, 120, 180);
    assert.deepEqual(splitByAnchor([bg, panel, left, right], W, H), [[0], [1], [2], [3]]);
    assert.deepEqual(splitByAnchor([bg, bg, panel], W, H), [[0, 1], [2]]);
    assert.deepEqual(splitByAnchor([bg, panel, bg, panel], W, H), [[0], [1], [2], [3]]); // a vignette keeps its order
  },
  'icons on a full-width bar do not stretch with it'() {
    assert.deepEqual(splitByAnchor([item(0, 0, W, 100), item(30, 20, 60, 60), item(1830, 20, 60, 60), item(100, 20, 60, 60)], W, H), [[0], [1, 3], [2]]);
  },
  'shadows do not tie elements, but keep the order of layers'() {
    const panel = item(440, 300, 1040, 640, { visible: { x: 380, y: 250, w: 1160, h: 790 } }), bar = item(260, 1000, 1400, 36, { visible: { x: 130, y: 990, w: 1660, h: 60 } });
    assert.deepEqual(anchors([panel, bar]), ['center/center', 'center/end']);
    // the first and third belong together, but the bar's shadow lies between them
    const left = item(20, 950, 300, 60), over = item(20, 1020, 120, 50);
    assert.deepEqual(splitByAnchor([left, { ...bar, tag: parseAnchorTags({ stretch: 'x' }) }, over], W, H), [[0], [1], [2]]);
  },
  'a layer can ask for a sprite of its own'() {
    const back = item(700, 400, 500, 300), panel = item(720, 420, 400, 200, { own: true }), icon = item(800, 500, 40, 40), sheen = item(1150, 650, 50, 50, { dependent: true });
    assert.deepEqual(splitByAnchor([back, panel, icon], W, H), [[0], [1], [2]]);
    assert.deepEqual(splitByAnchor([back, panel, icon], W, H, false), [[0], [1], [2]]);
    assert.deepEqual(splitByAnchor([panel, sheen], W, H), [[0], [1]]);
    assert.deepEqual(splitByAnchor([back, panel, sheen], W, H), [[0, 1, 2]]); // the backdrop cannot be split
  },
  'an Overlay layer stays with its backdrop'() {
    const bg = item(0, 0, W, H), panel = item(440, 300, 1040, 640), corner = item(0, 900, 120, 180);
    const sheen = item(440, 300, 1040, 120, { dependent: true });
    assert.deepEqual(splitByAnchor([bg, corner, panel, sheen, corner], W, H), [[0, 2, 3], [1, 4]]);
    assert.deepEqual(splitByAnchor([corner, panel, sheen], W, H), [[0], [1, 2]]);
    assert.deepEqual(splitByAnchor([bg, item(0, 0, W, H, { dependent: true }), panel], W, H), [[0, 1], [2]]);
  },
  'a stretched line does not drag its neighbours along'() {
    const line = item(160, 1030, 1600, 4, { tag: parseAnchorTags({ stretch: 'x' }) });
    assert.deepEqual(splitByAnchor([item(1670, 990, 130, 26), line], W, H), [[0], [1]]);
  },
  'a HUD group has a hole inside, windows and rows do not'() {
    const box = { x: 40, y: 36, w: 1840, h: 64 };
    assert.equal(hasHole([{ x: 40, y: 36, w: 220, h: 64 }, { x: 1816, y: 36, w: 64, h: 64 }], box), true);
    assert.equal(hasHole([box, { x: 60, y: 40, w: 40, h: 40 }], box), false);
    assert.equal(hasHole([0, 1, 2, 3, 4].map((i) => ({ x: 40 + i * 370, y: 36, w: 360, h: 64 })), box), false);
  },
  'blend modes as Affinity draws them'() {
    // measured in Affinity 3.3: 60, 150, 230, 60, 150, 230 over 30, 128, 220, 90, 180, 5
    const backdrop = [30, 128, 220, 90, 180, 5], layer = [60, 150, 230, 60, 150, 230];
    const measured = {
      Multiply: [7, 75, 198, 21, 106, 5], Screen: [83, 203, 252, 129, 224, 230], Add: [90, 255, 255, 150, 255, 235], Overlay: [14, 150, 248, 42, 193, 9],
      SoftLight: [15, 137, 233, 59, 186, 29], HardLight: [14, 150, 248, 42, 193, 206], ColourDodge: [39, 255, 255, 117, 255, 51], ColourBurn: [0, 40, 217, 0, 128, 0],
      LinearLight: [0, 172, 255, 0, 224, 209], VividLight: [0, 155, 255, 0, 218, 25], Difference: [30, 22, 10, 30, 30, 225], Exclusion: [76, 128, 54, 108, 119, 226],
    };
    for (const [mode, goal] of Object.entries(measured))
      goal.forEach((v, i) => assert.ok(Math.abs(255 * blended(mode, backdrop[i] / 255, layer[i] / 255) - v) <= 1.5, `${mode} ${i}`));
    assert.deepEqual(drawOver([0, 0, 0, 0], [1, 0.5, 0, 0.5], 'Multiply'), [1, 0.5, 0, 0.5]); // nothing below: the layer itself
    assert.deepEqual(drawOver([1, 1, 1, 1], [0, 0, 0, 0.25], 'Normal'), [0.75, 0.75, 0.75, 1]);
  },
  'black shadows and white glows look the same as Normal'() {
    assert.equal(looksNormal({ blend: 'Multiply', colour: [0, 0, 0] }), true);
    assert.equal(looksNormal({ blend: 'Screen', colour: [1, 1, 1] }), true);
    assert.equal(looksNormal({ blend: 'Screen', colour: [0, 1, 0] }), false);
    assert.equal(looksNormal({ blend: 'Screen', colour: [0, 0, 0] }), false); // a black Screen shadow is invisible
    assert.equal(looksNormal({ blend: 'Hue', colour: [1, 0, 0] }), true); // cannot tell: stays as it is
  },
  'a glow only matters where its sprite does not cover the backdrop'() {
    const glow = { blend: 'Screen', colour: [0, 1, 0] }, under = [0.5, 0.4, 0.3, 1];
    const ring = (cover) => Array.from({ length: 100 }, (_, i) => ({ own: i < 40 ? 1 : 0.4, cover, under }));
    assert.equal(effectLook(glow, ring(0)).differs, true);
    assert.equal(effectLook(glow, ring(1)).differs, false);
    assert.equal(effectLook(glow, ring(0).map((p) => ({ ...p, own: 1 }))).differs, false); // the layer itself, no glow
    // over black it looks like Normal, but the game may be brighter there
    const dark = effectLook(glow, ring(0).map((p) => ({ ...p, under: [0, 0, 0, 1] })));
    assert.equal(dark.differs, true);
    assert.equal(dark.colour, null);
  },
  'an effect takes the colour it has over the design'() {
    const ring = [0.45, 0.5, 0.55].flatMap((d) => Array.from({ length: 20 }, () => ({ own: 0.6, cover: 0, under: [d, d, d, 1] })));
    const { colour } = effectLook({ blend: 'Multiply', colour: [0.2, 0, 1] }, ring);
    [0.1, 0, 0.5].forEach((v, k) => assert.ok(Math.abs(colour[k] - v) < 0.01));
    // mostly above its own sprite, where it already blends: a new colour would be wrong there
    const covered = ring.map((p, i) => ({ ...p, cover: i % 10 ? 1 : 0, under: i % 10 ? [0, 0, 0, 1] : [1, 1, 1, 1] }));
    const look = effectLook({ blend: 'Multiply', colour: [0.2, 0, 1] }, covered);
    assert.equal(look.differs, true);
    assert.equal(look.colour, null);
  },
  'fill tags'() {
    assert.deepEqual(parseFillTag('left'), { from: 'left', value: 1 });
    assert.deepEqual(parseFillTag('Radial, 40%'), { from: 'radial', value: 0.4 });
    assert.deepEqual(parseFillTag('12.5 bottom'), { from: 'bottom', value: 0.125 });
    assert.deepEqual(parseFillTag('top,150%'), { from: 'top', value: 1 });
    for (const wrong of [true, '', '50%', 'middle', 'left,half', 'left,10,20']) assert.equal(parseFillTag(wrong), null, String(wrong));
  },
  'prefab tags'() {
    for (const layer of ['Slot', 'Slot 1', 'Slot 12', 'Slot (3)', 'Slot copy', 'Slot copy 2', 'Slot #4']) assert.deepEqual(parsePrefabTag(true, layer), { name: 'Slot', main: false }, layer);
    assert.deepEqual(parsePrefabTag('main', 'Slot 2'), { name: 'Slot', main: true });
    assert.deepEqual(parsePrefabTag('Item slot, main', 'Slot 2'), { name: 'Item slot', main: true });
    assert.deepEqual(parsePrefabTag('Слот', 'Группа'), { name: 'Слот', main: false });
    assert.deepEqual(parsePrefabTag(true, '42'), { name: '42', main: false });
  },
  'a state of a button replaces the normal look or lies on it'() {
    const grid = (normal, state) => Array.from({ length: 100 }, (_, i) => ({ normal: normal(i), state: state(i) }));
    assert.equal(replacesNormal(grid(() => 1, () => 1)), true); // another version
    assert.equal(replacesNormal(grid(() => 1, (i) => (i < 85 ? 1 : 0))), true); // pressed, a little smaller
    assert.equal(replacesNormal(grid(() => 1, (i) => (i < 40 ? 1 : 0))), false); // a sheen on the upper half
    assert.equal(replacesNormal(grid((i) => (i % 2 ? 1 : 0), (i) => (i % 2 ? 0.1 : 0.9))), false); // a glow around it
    assert.equal(replacesNormal(grid(() => 0.3, () => 0)), true); // nothing solid to lie on
  },
  'pictures that can replace each other lie on the same pixels'() {
    const normal = { x: 10.25, y: 20, w: 100, h: 40 };
    assert.equal(onSameGrid({ x: 8.25, y: 17, w: 104, h: 46 }, normal, 1), true);
    assert.equal(onSameGrid({ x: 10.75, y: 20, w: 100, h: 40 }, normal, 1), false);
    assert.equal(onSameGrid({ x: 10.75, y: 20, w: 100, h: 40 }, normal, 2), true); // half a pixel of the document is one of the sprite
    assert.equal(onSameGrid({ x: 10.25, y: 20, w: 100.4, h: 40 }, normal, 1), false);
  },
  'a HUD has a large empty area, a window has none'() {
    const screen = { x: 0, y: 0, w: 1600, h: 900 }, box = (x, y, w, h) => ({ x, y, w, h });
    const wideBar = box(300, 0, 1000, 80), cards = box(0, 120, 260, 340), quest = box(1150, 420, 450, 480), counter = box(620, 110, 420, 160);
    assert.equal(hasHole([wideBar, cards, quest, counter], screen), true); // the bar lies above all columns
    assert.equal(hasHole([box(0, 0, 1600, 900), cards, quest], screen), false); // a background
    const row = [0, 1, 2, 3].map((i) => box(i * 410, 200, 370, 500));
    assert.equal(hasHole([...row, box(400, 0, 800, 150), box(500, 750, 600, 150)], screen), false);
    assert.equal(hasHole([box(0, 0, 1600, 120), box(200, 160, 1200, 560), box(500, 780, 600, 120)], screen), false); // a title, a panel, buttons
  },
  'the largest gap between boxes'() {
    const area = { x: 10, y: 20, w: 100, h: 100 }, box = (x, y, w, h) => ({ x, y, w, h });
    assert.equal(largestGap([], area), 10000);
    assert.equal(largestGap([area], area), 0);
    assert.equal(largestGap([box(10, 20, 100, 40)], area), 6000);
    assert.equal(largestGap([box(50, 60, 20, 20)], area), 4000); // a strip on one side of the box in the middle
    assert.equal(largestGap([box(-50, -50, 500, 90), box(500, 500, 10, 10)], area), 8000); // boxes reach out of the area
  },
  'spaces between paragraphs'() {
    const gaps = (settings) => { const g = paragraphSpacing({ before: 30, after: 12, sum: false, beforeMode: 'OnlyBetweenParagraphs', sameStyle: null, ...settings }); return [g.between, g.top || 0]; };
    assert.deepEqual(gaps({}), [30, 0]); // the larger one
    assert.deepEqual(gaps({ before: 0 }), [12, 0]);
    assert.deepEqual(gaps({ sum: true }), [42, 0]);
    assert.deepEqual(gaps({ beforeMode: 'Always' }), [30, 30]);
    assert.deepEqual(gaps({ beforeMode: 'OnlyAtColumnTop' }), [12, 30]);
    assert.deepEqual(gaps({ beforeMode: 'Always', sum: true }), [42, 30]);
    assert.deepEqual(gaps({ sameStyle: 25 }), [25, 0]);
  },
  'the vertical alignment of a frame shows when it gets higher'() {
    const text = { x0: 10, y0: 20, x1: 210, y1: 60 }, extra = 2000, down = [0, 1];
    const moved = (first, last = first, way = down) => ({ x0: 10 + first * way[0], y0: 20 + first * way[1], x1: 210 + last * way[0], y1: 60 + last * way[1] });
    assert.equal(frameAlignment(text, moved(0), extra, down), 'Top');
    assert.equal(frameAlignment(text, moved(1000), extra, down), 'Middle');
    assert.equal(frameAlignment(text, moved(2000), extra, down), 'Bottom');
    assert.equal(frameAlignment(text, moved(0, 2000), extra, down), 'Justify');
    assert.equal(frameAlignment(text, moved(0, 35), extra, down), 'Top'); // hidden lines that fit now
    // text that did not fit by 60 px: it started at the top
    assert.equal(frameAlignment(text, moved(970), extra, down), 'Top');
    assert.equal(frameAlignment(text, moved(1940), extra, down), 'Top');
    const turned = [Math.sin(-0.5), Math.cos(-0.5)];
    assert.equal(frameAlignment(text, moved(1000, 1000, turned), extra, turned), 'Middle');
    assert.equal(frameAlignment(text, moved(2000, 2000, [1, 0]), extra, [1, 0]), 'Bottom'); // a quarter turn
  },
  'turned texts keep their middle and size'() {
    const turn = (degrees, sx = 1, sy = sx) => { // around the middle of the box, as [xx, xy, x, yx, yy, y]
      const a = degrees * Math.PI / 180, m = [Math.cos(a) * sx, -Math.sin(a) * sy, 0, Math.sin(a) * sx, Math.cos(a) * sy, 0];
      return [m[0], m[1], 300 - m[0] * 300 - m[1] * 120, m[3], m[4], 120 - m[3] * 300 - m[4] * 120];
    };
    const text = { x: 200, y: 100, width: 200, height: 40 };
    const round = (b) => Object.fromEntries(Object.entries(b).map(([k, v]) => [k, typeof v === 'number' ? Math.round(v * 100) / 100 + 0 : v]));
    const straight = { x: 200, y: 100, width: 200, height: 40, rotation: 0, skewed: false, mirrored: false };
    assert.deepEqual(round(uprightBox(text, [1, 0, 0, 0, 1, 0])), straight);
    for (const degrees of [-90, -15, 30, 90, 180]) assert.deepEqual(round(uprightBox(text, turn(degrees))), { ...straight, rotation: degrees });
    assert.deepEqual(round(uprightBox(text, turn(20, 1.5))), { ...straight, x: 150, y: 90, width: 300, height: 60, rotation: 20 });
    assert.equal(uprightBox(text, turn(0.005)).rotation, 0); // noise
  },
  'skewed and mirrored texts are recognised'() {
    const text = { x: 0, y: 0, width: 200, height: 40 };
    assert.equal(uprightBox(text, [1, 0.4, 0, 0, 1, 0]).skewed, true);
    assert.equal(uprightBox(text, [2, 0, 0, 0, 1, 0]).skewed, false); // only wider
    const flipped = (m) => { const b = uprightBox(text, m); return [b.mirrored, Math.abs(b.rotation)]; };
    assert.deepEqual(flipped([-1, 0, 0, 0, 1, 0]), [true, 0]);
    assert.deepEqual(flipped([1, 0, 0, 0, -1, 0]), [true, 0]);
    assert.deepEqual(flipped([-1, 0, 0, 0, -1, 0]), [false, 180]); // both axes: upside down, not mirrored
  },
  'points of a turned text go back to where they were'() {
    const box = { x: 200, y: 100, w: 200, h: 40 };
    const p = turnBack({ x: 300, y: 220 }, box, 90); // a quarter clockwise puts the right end below the middle
    assert.deepEqual([Math.round(p.x), Math.round(p.y)], [400, 120]);
    assert.deepEqual(turnBack({ x: 1, y: 2 }, box, 0), { x: 1, y: 2 });
  },
  'changes for a moment leave no steps in the history'() {
    const m = model();
    m.own('first');
    m.own('second');
    const result = m.hidden(['a', 'b'], () => m.hidden(['c'], () => [...m.doc.hidden].join('')));
    assert.equal(result, 'abc');
    assert.deepEqual([[...m.doc.hidden], m.doc.names()], [[], ['first', 'second']]);
    assert.throws(() => m.hidden(['a'], () => { throw new Error('export failed'); }), /export failed/);
    assert.deepEqual([[...m.doc.hidden], m.doc.names()], [[], ['first', 'second']]);
    m.dropUndoneChanges(m.doc); // nothing that could be repeated
    assert.deepEqual([m.doc.canRedo, m.doc.names()], [false, ['first', 'second', 'select']]);
    m.dropUndoneChanges(m.doc);
    assert.equal(m.doc.names().length, 3);
  },
  'an export without changes keeps the steps that can be repeated'() {
    const m = model();
    m.own('first');
    m.own('undone by the designer');
    m.doc.undo();
    assert.equal(m.hidden([], () => 1), 1);
    m.dropUndoneChanges(m.doc);
    assert.deepEqual([m.doc.canRedo, m.doc.names()], [true, ['first']]);
  },
  'a full history only loses its oldest steps'() {
    const m = model(5);
    for (const name of ['1', '2', '3', '4', '5']) m.own(name);
    m.hidden(['a'], () => { m.hidden(['b'], () => {}); m.hidden(['c'], () => {}); });
    assert.deepEqual([...m.doc.hidden], []);
    assert.deepEqual(m.doc.names(), ['3', '4', '5']);
  },
  'a step of somebody else is never undone'() {
    const m = model();
    m.own('first');
    m.hidden(['a'], () => m.own('in between'));
    assert.deepEqual([[...m.doc.hidden], m.doc.names()], [[], ['first', 'visibility', 'in between', 'visibility']]);
  },
  'layers of the same place stay one sprite'() {
    assert.deepEqual(splitByAnchor([item(700, 400, 50, 50), item(900, 500, 50, 50), item(1100, 600, 50, 50)], W, H), [[0, 1, 2]]);
  },
  'an export of the selected layers keeps the pictures of the others'() {
    const box = (x, y, w = 100, h = 40) => ({ x, y, w, h });
    const sprite = (key, more = {}) => ({ key, family: key, touched: false, persistent: true, base: box(10, 10), whole: false, ...more });
    const earlier = new Map([
      ['a', { base: box(10, 10), whole: false }], ['b', { base: box(10, 10), whole: false }], ['screen', { base: box(10, 10), whole: true }],
      ['fill', { base: null, whole: true }], ['state', { base: box(10, 10), whole: true }],
    ]);
    const kept = (...items) => [...keptSprites(items, earlier)].sort();
    assert.deepEqual(kept(sprite('a'), sprite('b')), ['a', 'b']);
    assert.deepEqual(kept(sprite('a', { touched: true }), sprite('b')), ['b']); // selected
    assert.deepEqual(kept(sprite('a', { persistent: false })), []); // a new id: maybe another layer
    assert.deepEqual(kept(sprite('new')), []); // not in the last export
    assert.deepEqual(kept(sprite('a', { base: box(300, 200) })), ['a']); // moved: the same picture in another place
    assert.deepEqual(kept(sprite('a', { base: box(10, 10, 120, 40) })), []); // another size: changed
    assert.deepEqual(kept(sprite('a', { base: null })), []);
    assert.deepEqual(kept(sprite('a', { whole: true })), []); // a picture of the whole screen now, a sprite before
    assert.deepEqual(kept(sprite('screen', { whole: true }), sprite('fill', { whole: true, base: null })), ['fill', 'screen']);
    assert.deepEqual(kept(sprite('screen', { whole: true, base: box(11, 10) })), []); // a picture of the whole screen cannot move
    assert.deepEqual(kept(sprite('state')), ['state']); // drawn as the whole screen to match its button, as before
    assert.deepEqual(kept(sprite('state', { base: box(20, 10) })), []);
    assert.deepEqual(kept(sprite('a'), sprite('a'), sprite('b')), ['b']); // two layers of the same path and id: which is which?
    // a family is rendered together: a button and its state
    assert.deepEqual(kept(sprite('a', { family: 'button' }), sprite('state', { family: 'button', touched: true }), sprite('b')), ['b']);
    assert.deepEqual(kept(sprite('a', { family: 'button' }), sprite('state', { family: 'button' }), sprite('b', { touched: true })), ['a', 'state']);
  },
};

let failed = 0;
for (const [name, run] of Object.entries(tests)) {
  try { run(); console.log('ok   ' + name); } catch (e) { failed++; console.log(`FAIL ${name}\n     ${e.message.replace(/\n/g, '\n     ')}`); }
}
console.log(failed ? `${failed} of ${Object.keys(tests).length} failed` : `${Object.keys(tests).length} passed`);
process.exitCode = failed ? 1 : 0;
