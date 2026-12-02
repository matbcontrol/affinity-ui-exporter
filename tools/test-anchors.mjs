// Tests of the exporter's anchor rules (the pure block between <anchors> and </anchors>), no Affinity needed.
// Usage: node tools/test-anchors.mjs
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';

const source = readFileSync(new URL('../affinity/exporter/export-to-unity.js', import.meta.url), 'utf8');
const block = source.match(/\/\/ <anchors>[\s\S]*?\/\/ <\/anchors>/)[0];
const { assignAnchors, splitByAnchor, parseAnchorTags, hasHole } = new Function(`${block}\nreturn { assignAnchors, splitByAnchor, parseAnchorTags, hasHole };`)();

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
  'layers of the same place stay one sprite'() {
    assert.deepEqual(splitByAnchor([item(700, 400, 50, 50), item(900, 500, 50, 50), item(1100, 600, 50, 50)], W, H), [[0, 1, 2]]);
  },
};

let failed = 0;
for (const [name, run] of Object.entries(tests)) {
  try { run(); console.log('ok   ' + name); } catch (e) { failed++; console.log(`FAIL ${name}\n     ${e.message.replace(/\n/g, '\n     ')}`); }
}
console.log(failed ? `${failed} of ${Object.keys(tests).length} failed` : `${Object.keys(tests).length} passed`);
process.exitCode = failed ? 1 : 0;
