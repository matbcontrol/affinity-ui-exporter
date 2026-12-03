// Creates the sample document of Unity UI Exporter for Affinity: two artboards, "DemoScreen" and "DemoPopup", each
// exported as its own screen.
//
// The document exercises the exporter's rules: live text with effects TextMeshPro can reproduce and with gradients, frame text with coloured, bold and italic runs and paragraph spacing, Add / Multiply /
// Overlay blend modes, a group kept as a container (button with a live label), a group baked whole (badge with an
// effect), an artboard fill, elements anchored to the corners and edges of the screen (a HUD group, corner decoration, a
// bar that stretches), 9-sliced panels, a group whose layers become separate objects, and [mock] / [bake] / [stretch:x] / [9slice:28] / [split] layer tags. Its export is the package sample and the fixture of the
// importer tests.
//
// Run inside Affinity 3.3+ (Scripts panel, or `node tools/affinity-mcp.mjs run affinity/samples/create-demo-screen.js`).
// A new document is created; save it yourself. Uses the font Roboto (Apache License 2.0, fonts.google.com).
'use strict';

const { Document, NewDocumentOptions, InsertionMode } = require('/document.js');
const { AddChildNodesCommandBuilder, CompoundCommandBuilder, DocumentCommand } = require('/commands.js');
const { Rectangle, Point, Transform } = require('/geometry.js');
const { ShapeNodeDefinition, ArtTextNodeDefinition, FrameTextNodeDefinition, ContainerNodeDefinition } = require('/nodes.js');
const { Selection } = require('/selections.js');
const { ShapeRectangle, ShapeEllipse, ShapeCornerType } = require('/shapes.js');
const { StoryBuilder } = require('/storybuilder.js');
const { StoryDelta, GlyphAttDoubleType, ParagraphAttDoubleType, ParagraphAlignXType } = require('/storydelta.js');
const { FontWeight } = require('/fonts.js');
const { Colour, ColourStop, Gradient } = require('/colours.js');
const { FillDescriptor, GradientFill, GradientFillType } = require('/fills.js');
const { OuterShadowLayerEffect, OuterGlowLayerEffect, OutlineLayerEffect, GradientOverlayLayerEffect, GaussianBlurLayerEffect } = require('/layereffects.js');
const Common = require('affinity:common');

const W = 1920, H = 1080; // DemoScreen
const POPUP = { x: W + 160, y: 0, w: 960, h: 600 }; // DemoPopup
const FONT = 'Roboto';
const steps = [];

function step(name, fn) {
  try {
    const v = fn();
    steps.push({ step: name, ok: true });
    return v;
  } catch (e) {
    steps.push({ step: name, ok: false, error: String(e && e.message ? e.message : e) });
    return null;
  }
}

const rgba = (r, g, b, a = 255) => Colour.createRGBA8({ r, g, b, alpha: a });
const solid = (c) => FillDescriptor.createSolid(c, Common.BlendMode.Normal);

// linear gradient across a box (the fill's unit square is mapped onto the box)
function gradient(stops, { x, y, width, height }) {
  const g = Gradient.create(stops.map(([c, at]) => new ColourStop(c, at)));
  const xf = Transform.createTranslate(x, y).multiply(Transform.createScale(width, height));
  return FillDescriptor.create(GradientFill.create(g, GradientFillType.Linear), true, xf, Common.BlendMode.Normal, false);
}

// vertical gradient overlay of a text; effects place their gradients in units of the text's height, from its baseline up
function gradientOverlay(node, bottomColour, topColour) {
  const g = Gradient.create([new ColourStop(bottomColour, 0), new ColourStop(topColour, 1)]);
  const xf = Transform.createRotate(-Math.PI / 2).multiply(Transform.createScale(0.83, 1));
  const fx = GradientOverlayLayerEffect.create();
  fx.enabled = true;
  fx.fillDescriptor = FillDescriptor.create(GradientFill.create(g, GradientFillType.Linear), true, xf, Common.BlendMode.Normal, false);
  run(DocumentCommand.createSetGradientOverlayLayerEffect(sel(node), fx, 0));
}

// ---------------------------------------------------------------- document

const doc = step('create document', () => {
  const o = NewDocumentOptions.createDefault();
  o.units = Common.UnitType.Pixel;
  o.dpi = 72;
  o.width = W;
  o.height = H;
  o.isTransparentBackground = true;
  o.createArtboard = false;
  return Document.create(o);
});

let screenRoot = null; // artboard that receives top-level layers

function add(def, parent) {
  // explicit target: otherwise new nodes go next to the selection or into the current layer.
  // Inside_AtBack appends to the child list, i.e. on top of the earlier siblings.
  doc.selection = null;
  const b = AddChildNodesCommandBuilder.create();
  b.setInsertionTarget(parent || screenRoot || doc.currentSpread);
  b.setInsertionMode(InsertionMode.Inside_AtBack);
  b.addNode(def);
  doc.executeCommand(b.createCommand(true));
  return doc.selection.firstNode;
}

const sel = (node) => Selection.create(doc, node);
const run = (cmd) => doc.executeCommand(cmd);

function shape(name, shapeObj, [x, y, w, h], fill, parent) {
  const def = ShapeNodeDefinition.createDefault();
  def.shape = shapeObj;
  def.setBoundingRectangle(new Rectangle(x, y, w, h));
  def.userDescription = name;
  const node = add(def, parent);
  run(DocumentCommand.createSetBrushFill(sel(node), fill));
  run(DocumentCommand.createSetPenFill(sel(node), FillDescriptor.createNone()));
  return node;
}

function roundedRect(w, h, r) {
  const s = ShapeRectangle.create();
  for (const c of [s.topLeft, s.topRight, s.bottomRight, s.bottomLeft]) {
    c.cornerType = ShapeCornerType.Round;
    c.setRadius(r / Math.min(w, h), w, h); // the SDK takes the radius relative to the shorter side
  }
  return s;
}

function story(isFrame, runs, { align = null, spaceAfter = null } = {}) {
  const sb = StoryBuilder.create();
  if (isFrame) sb.setToFrameTextDefaultStyle(doc.dpi, doc.rasterFormat);
  else sb.setToArtisticTextDefaultStyle(doc.dpi, doc.rasterFormat);
  if (align !== null) sb.applyParagraphDelta(StoryDelta.createAlignX(align));
  if (spaceAfter !== null) sb.applyParagraphDelta(StoryDelta.createParagraphDouble(ParagraphAttDoubleType.SpaceAfter, spaceAfter));
  for (const r of runs) {
    if (r.paragraphBreak) { sb.addParagraphBreak(); continue; }
    sb.applyGlyphDelta(StoryDelta.createFamilyName(r.font || FONT));
    sb.applyGlyphDelta(StoryDelta.createWeight(r.bold ? FontWeight.Bold : FontWeight.Normal));
    sb.applyGlyphDelta(StoryDelta.createItalic(!!r.italic));
    sb.applyGlyphDelta(StoryDelta.createGlyphDouble(GlyphAttDoubleType.Height, r.size));
    sb.applyGlyphDelta(StoryDelta.createBrushFill(solid(r.colour)));
    sb.addText(r.text);
  }
  return sb;
}

function artText(name, runs, [x, baselineY], opts, parent) {
  const def = ArtTextNodeDefinition.createFromStoryBuilder(new Point(x, baselineY), story(false, runs, opts));
  def.userDescription = name;
  return add(def, parent);
}

function frameText(name, runs, [x, y, w, h], opts, parent) {
  const def = FrameTextNodeDefinition.createFromStoryBuilder(new Rectangle(x, y, w, h), story(true, runs, opts));
  def.userDescription = name;
  return add(def, parent);
}

function container(name) {
  return add(ContainerNodeDefinition.create(name));
}

const hide = (node) => run(DocumentCommand.createSetVisibility(sel(node), false));

function outerShadow(node, { radius, offset, angleDeg, colour, opacity = 1 }) {
  const fx = OuterShadowLayerEffect.create();
  fx.enabled = true;
  fx.radius = radius;
  fx.offset = offset;
  fx.angle = angleDeg * Math.PI / 180;
  fx.colour = colour;
  fx.opacity = opacity;
  run(DocumentCommand.createSetOuterShadowLayerEffect(sel(node), fx, 0));
}

// ---------------------------------------------------------------- layers, bottom to top

if (doc) {
  const [mainBoard, popupBoard] = step('artboards', () => {
    const b = CompoundCommandBuilder.create();
    for (const [x, y, w, h] of [[0, 0, W, H], [POPUP.x, POPUP.y, POPUP.w, POPUP.h]]) {
      const def = ShapeNodeDefinition.createDefault();
      def.shape = ShapeRectangle.create();
      def.setBoundingRectangle(new Rectangle(x, y, w, h));
      b.addCommand(DocumentCommand.createAddArtboard(def));
    }
    run(b.createCommand());
    const boards = [];
    for (let c = doc.currentSpread.firstChild; c; c = c.nextSibling) if (c.isArtboardEnabled) boards.push(c);
    run(DocumentCommand.createSetDescription(sel(boards[0]), 'DemoScreen'));
    run(DocumentCommand.createSetDescription(sel(boards[1]), 'DemoPopup'));
    return boards;
  }) || [];
  screenRoot = mainBoard;

  step('reference mock', () => {
    // [mock]: reference only, not exported as UI; at the bottom like a screenshot of the target design
    shape('Reference [mock]', ShapeRectangle.create(), [0, 0, W, H], solid(rgba(255, 0, 255)));
  });

  step('background', () => {
    shape('Background', ShapeRectangle.create(), [0, 0, W, H], gradient([[rgba(40, 46, 84), 0], [rgba(12, 14, 26), 1]], { x: 0, y: 0, width: W, height: H }));
  });

  step('light (Add)', () => {
    const n = shape('Light', ShapeEllipse.create(), [560, 120, 800, 360], solid(rgba(255, 150, 60, 200)));
    const blur = GaussianBlurLayerEffect.create();
    blur.enabled = true;
    blur.radius = 90;
    run(DocumentCommand.createSetGaussianBlurLayerEffect(sel(n), blur));
    run(DocumentCommand.createSetBlendMode(sel(n), Common.BlendMode.Add));
  });

  step('panel', () => {
    const n = shape('Panel', roundedRect(1040, 640, 36), [440, 300, 1040, 640], solid(rgba(30, 36, 66, 235)));
    outerShadow(n, { radius: 40, offset: 16, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.6 });
  });

  step('sheen (Overlay)', () => {
    const n = shape('Sheen', roundedRect(1040, 120, 36), [440, 300, 1040, 120], solid(rgba(255, 255, 255, 90)));
    run(DocumentCommand.createSetBlendMode(sel(n), Common.BlendMode.Overlay));
  });

  step('panel shade (Multiply)', () => {
    const n = shape('Panel shade', roundedRect(1040, 200, 36), [440, 740, 1040, 200], solid(rgba(120, 110, 200, 255)));
    run(DocumentCommand.createSetBlendMode(sel(n), Common.BlendMode.Multiply));
  });

  step('title', () => {
    const n = artText('Title', [{ text: 'DEMO SCREEN', size: 84, bold: true, colour: rgba(255, 244, 214) }], [W / 2, 250], { align: ParagraphAlignXType.Centre });
    outerShadow(n, { radius: 12, offset: 6, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.7 });
  });

  step('title spark (Add over live text)', () => {
    // a light over live text cannot be baked with the background: it stays a separate Add sprite blended by Unity
    const n = shape('Title spark', ShapeEllipse.create(), [1150, 170, 220, 90], solid(rgba(255, 220, 150, 230)));
    const blur = GaussianBlurLayerEffect.create();
    blur.enabled = true;
    blur.radius = 28;
    run(DocumentCommand.createSetGaussianBlurLayerEffect(sel(n), blur));
    run(DocumentCommand.createSetBlendMode(sel(n), Common.BlendMode.Add));
  });

  step('subtitle (gradient overlay)', () => {
    const n = artText('Subtitle', [{ text: 'exported from Affinity', size: 40, bold: false, colour: rgba(255, 255, 255) }], [W / 2, 380], { align: ParagraphAlignXType.Centre });
    gradientOverlay(n, rgba(255, 90, 140), rgba(255, 220, 110));
  });

  step('body (frame text)', () => {
    const grey = rgba(210, 212, 230), accent = rgba(255, 170, 70);
    frameText('Body', [
      { text: 'Text stays ', size: 32, colour: grey },
      { text: 'live', size: 32, bold: true, colour: accent },
      { text: ' in Unity: TextMeshPro with the same font, size, colours and spacing.', size: 32, colour: grey },
      { paragraphBreak: true },
      { text: 'Decoration is baked by Affinity itself, so effects and blend modes match.', size: 32, colour: grey },
    ], [520, 430, 880, 240], { spaceAfter: 14 });
  });

  step('bar [fill:left]', () => {
    // the design shows the bar at 65%; the full one is hidden
    shape('XP track', ShapeRectangle.create(), [520, 690, 880, 24], solid(rgba(12, 14, 30, 220)));
    shape('XP [mock]', ShapeRectangle.create(), [520, 690, 572, 24], solid(rgba(110, 220, 150)));
    const full = shape('XP bar [fill:left,65%]', ShapeRectangle.create(), [520, 690, 880, 24], solid(rgba(110, 220, 150)));
    hide(full);
  });

  step('button [button] (group with live label and hidden states)', () => {
    const c = container('Button [button]');
    const bg = shape('Button background', roundedRect(360, 96, 48), [780, 790, 360, 96], solid(rgba(255, 150, 60)), c);
    outerShadow(bg, { radius: 10, offset: 4, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.5 });
    const label = artText('Button label', [{ text: 'PLAY', size: 44, bold: true, colour: rgba(255, 255, 255) }], [960, 854], { align: ParagraphAlignXType.Centre }, c);
    const fx = OutlineLayerEffect.create();
    fx.enabled = true;
    fx.radius = 3;
    fx.colour = rgba(120, 50, 10);
    run(DocumentCommand.createSetOutlineLayerEffect(sel(label), fx, 0));
    // a light above the normal look, and two versions that replace it
    hide(shape('Light [hover]', roundedRect(340, 40, 20), [790, 796, 340, 40], solid(rgba(255, 255, 255, 110)), c));
    hide(shape('Button down [pressed]', roundedRect(360, 96, 48), [780, 794, 360, 96], solid(rgba(200, 100, 30)), c));
    const off = shape('Button off [disabled]', roundedRect(360, 96, 48), [780, 790, 360, 96], solid(rgba(110, 112, 130)), c);
    hide(off);
  });

  step('badge (group with effect, baked whole)', () => {
    const c = container('Badge');
    shape('Badge background', ShapeEllipse.create(), [1340, 250, 170, 170], solid(rgba(230, 60, 90)), c);
    artText('Badge label', [{ text: 'NEW', size: 40, bold: true, colour: rgba(255, 255, 255) }], [1425, 350], { align: ParagraphAlignXType.Centre }, c);
    const fx = OuterGlowLayerEffect.create();
    fx.enabled = true;
    fx.radius = 24;
    fx.colour = rgba(255, 90, 120);
    run(DocumentCommand.createSetOuterGlowLayerEffect(sel(c), fx));
  });

  step('footer [bake]', () => {
    artText('Footer [bake]', [{ text: 'sample screen', size: 24, colour: rgba(150, 156, 190) }], [W - 120, H - 70], { align: ParagraphAlignXType.Right });
  });

  step('corner decoration (one sprite per corner)', () => {
    // next to each other in the layer list, so without anchors they would be one sprite as wide as the screen
    shape('Corner left', roundedRect(150, 150, 75), [-40, H - 110, 150, 150], solid(rgba(255, 150, 60, 140)));
    shape('Corner right', roundedRect(150, 150, 75), [W - 110, H - 110, 150, 150], solid(rgba(230, 60, 90, 140)));
  });

  step('bottom bar [stretch:x]', () => {
    const n = shape('Bottom bar [stretch:x]', roundedRect(W - 320, 36, 18), [160, H - 54, W - 320, 36], solid(rgba(20, 24, 46, 220)));
    outerShadow(n, { radius: 6, offset: 2, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.5 });
  });

  step('slots [split] (one object per slot)', () => {
    const slots = container('Slots [split]');
    for (let i = 0; i < 3; i++) shape('Slot ' + (i + 1), roundedRect(72, 72, 14), [170 + i * 84, H - 150, 72, 72], solid(rgba(20, 24, 46, 220)), slots);
  });

  // Three rewards are instances of one prefab: other colours, texts and a check mark that only one of them shows.
  const reward = (name, [x, y], colour, amount, done, parent) => {
    const c = parent ? add(ContainerNodeDefinition.create(name), parent) : container(name);
    const bg = shape('Reward background', roundedRect(250, 96, 20), [x, y, 250, 96], solid(rgba(44, 50, 92)), c);
    outerShadow(bg, { radius: 8, offset: 4, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.5 });
    shape('Reward icon', ShapeEllipse.create(), [x + 18, y + 18, 60, 60], solid(colour), c);
    artText('Reward amount', [{ text: amount, size: 34, bold: true, colour: rgba(255, 244, 214) }], [x + 98, y + 60], {}, c);
    const check = shape('Reward check', ShapeEllipse.create(), [x + 206, y + 34, 28, 28], solid(rgba(110, 220, 150)), c);
    if (!done) hide(check);
  };
  step('rewards [prefab] (instances of one prefab)', () => {
    reward('Reward 1 [prefab]', [110, 320], rgba(255, 200, 70), '250', true);
    reward('Reward 2 [prefab]', [110, 436], rgba(110, 190, 255), '12', false);
    reward('Reward 3 [prefab]', [110, 552], rgba(230, 60, 90), '1 x', false);
  });

  step('HUD (group spread over the screen)', () => {
    const hud = container('HUD');
    const coins = add(ContainerNodeDefinition.create('Coins'), hud);
    shape('Coins background', roundedRect(240, 64, 32), [40, 36, 240, 64], solid(rgba(20, 24, 46, 220)), coins);
    shape('Coin', ShapeEllipse.create(), [50, 46, 44, 44], solid(rgba(255, 200, 70)), coins);
    const amount = artText('Coins amount', [{ text: '1 250', size: 34, bold: true, colour: rgba(255, 244, 214) }], [112, 80], {}, coins);
    gradientOverlay(amount, rgba(255, 190, 70), rgba(255, 250, 230));
    const timer = add(ContainerNodeDefinition.create('Timer'), hud);
    shape('Timer track', ShapeEllipse.create(), [W - 188, 36, 64, 64], solid(rgba(20, 24, 46, 220)), timer);
    const pie = shape('Timer pie [fill:radial]', ShapeEllipse.create(), [W - 180, 44, 48, 48], solid(rgba(110, 190, 255)), timer);
    outerShadow(pie, { radius: 4, offset: 3, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.6 });
    const menu = add(ContainerNodeDefinition.create('Menu button [button]'), hud);
    shape('Menu background', roundedRect(64, 64, 20), [W - 104, 36, 64, 64], solid(rgba(20, 24, 46, 220)), menu);
    for (const y of [54, 66, 78]) shape('Menu line', ShapeRectangle.create(), [W - 88, y, 32, 4], solid(rgba(255, 244, 214)), menu);
  });

  // ---------------------------------------------------------------- DemoPopup
  screenRoot = popupBoard;
  const px = POPUP.x, py = POPUP.y;

  step('popup artboard fill', () => {
    run(DocumentCommand.createSetBrushFill(sel(popupBoard), solid(rgba(10, 12, 24, 200))));
  });

  step('popup panel', () => {
    // the gradient leaves no uniform middle, so the borders are given: the corner radius
    const box = { x: px + 80, y: py + 70, width: 800, height: 460 };
    const n = shape('Popup panel [9slice:28]', roundedRect(800, 460, 28), [box.x, box.y, 800, 460], gradient([[rgba(54, 60, 112), 0], [rgba(30, 34, 64), 1]], box));
    outerShadow(n, { radius: 30, offset: 12, angleDeg: 90, colour: rgba(0, 0, 0, 255), opacity: 0.6 });
  });

  step('popup reward [prefab] (the same prefab on another screen)', () => {
    reward('Daily reward [prefab:Reward]', [px + 590, py + 320], rgba(200, 120, 255), '3 x', false);
  });

  step('popup title', () => {
    artText('Popup title', [{ text: 'SETTINGS', size: 52, bold: true, colour: rgba(255, 244, 214) }], [px + POPUP.w / 2, py + 160], { align: ParagraphAlignXType.Centre });
  });

  step('popup body (bold and italic runs)', () => {
    const grey = rgba(210, 212, 230), accent = rgba(255, 170, 70);
    frameText('Popup body', [
      { text: 'Sound effects: ', size: 30, colour: grey },
      { text: 'on', size: 30, bold: true, colour: accent },
      { paragraphBreak: true },
      { text: 'Music: ', size: 30, colour: grey },
      { text: 'off', size: 30, bold: true, colour: accent },
      { paragraphBreak: true },
      { text: 'Changes apply ', size: 26, colour: grey },
      { text: 'after a restart', size: 26, italic: true, colour: grey },
      { text: '.', size: 26, colour: grey },
    ], [px + 160, py + 210, 640, 200], { spaceAfter: 10 });
  });

  step('popup button', () => {
    const c = container('OK button');
    shape('OK button background', roundedRect(240, 80, 40), [px + 360, py + 420, 240, 80], solid(rgba(255, 150, 60)), c);
    artText('OK button label', [{ text: 'OK', size: 40, bold: true, colour: rgba(255, 255, 255) }], [px + 480, py + 474], { align: ParagraphAlignXType.Centre }, c);
  });

  step('deselect', () => { doc.selection = null; });
}

console.log(JSON.stringify({ document: doc ? doc.title : null, steps }, null, 1));
