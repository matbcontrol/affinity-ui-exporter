# Architecture

Unity UI Exporter for Affinity has two halves that only share a file format:

```
Affinity document ──(export-to-unity.js, inside Affinity)──► <Doc>.affui + <Doc>_assets~/*.png
                                                                  │
                                    Unity package (ScriptedImporter) ◄┘ ──► uGUI prefab
```

The exporter decides what stays live and what is baked; the importer only rebuilds what the file describes.
Any other engine could get its own importer for the same `.affui` file.

## Why not PSD

Affinity can export PSD with "preserve editability", but layer effects that have no Photoshop equivalent are
rasterised, live filters are dropped, text may turn into curves, and the result depends on what the PSD writer keeps.
The exporter uses Affinity's JavaScript SDK instead: it reads the real layer tree, text and effects, and asks
Affinity's own renderer to bake whatever Unity cannot reproduce, so baked parts are pixel-identical to Affinity.

## Exporter (Affinity side)

`affinity/exporter/export-to-unity.js`, Affinity 3.3+ JavaScript SDK.

1. **Screens**: every visible artboard of the current spread is a screen (coordinates relative to the artboard, its
   fill baked as the bottom layer); without artboards the spread is one screen. Then, per screen:
   **walk** the visible layers from bottom to top.
2. **Classify** every layer:
   - **Live text**: text layers whose effects TextMeshPro can reproduce (outer shadow, outer glow, outline, and overlays that
     end in one colour or a linear gradient), whose blend mode is Normal and which are neither skewed nor mirrored. Tags
     `[live]` / `[bake]` override.
   - **Group** kept as a container: a group with live text inside, tagged `[split]`, or with Add / Screen / Multiply layers or
     glows (groups pass blending through by default, so these blend with what is below the group), and without effects,
     masks, adjustments or a non-normal blend. Otherwise the group is baked whole. The SDK does not tell whether a group
     passes blending through.
   - **Mock-up**: `[mock]`, or the painted scene behind the UI (below). Exported to `_assets~` as a reference only, the
     scene as one picture with its blend modes.
   - Everything else is **decoration**: consecutive decoration layers are merged into one **bake run** (per anchor, see
     below). A layer with a `[9slice]` tag is a run of its own.
3. **Blend modes**: Normal, Add, Screen and Multiply runs are kept separate and blended by the Unity shader.
   Backdrop-dependent modes (Overlay, Soft Light, ...) need their backdrop, which Unity cannot read, so they are
   baked together with the decoration below them: the chain of consecutive decoration runs right below the layer is
   collapsed into one run with it (separable runs absorbed this way are rendered by Affinity, which is exact). When
   live elements lie between the layer and the nearest decoration, the layer joins that decoration and is drawn below
   them; the report warns if it overlaps them. With no decoration below it at all, it is baked on its own and drawn
   as Normal.
   Exporting a selection renders these modes as Normal, so runs containing them are rendered as the whole spread with
   every other layer hidden for the moment of the export (see [Changes during the export](#changes-during-the-export)); the importer
   trims the borders.
4. **Bake** each run: a preview selects the run's layers, and the union of their exact visible boxes is
   exported as PNG at `bakeScale`. Affinity fits this area into the PNG exactly, also when it starts between pixels, so the
   rect in the file is fractional too; the PNG gets the closest whole size.
5. **Ids**: each exported element gets a persistent id from the layer tag `unity.id`; missing or duplicated ids are
   generated and written back in one undo step.
6. **Fonts**: every font used by live or baked text is checked against the fonts Affinity can see; missing fonts are
   reported as errors.
7. **Write** `<Doc>.affui`, and with `exportPreview` also `_preview.png` (the whole spread, for visual comparison).

### The scene behind the UI

Designers draw game UI over a screenshot or a painted scene, with fog, light and darkening on top of it, and often keep older
versions of the UI underneath. A *painting* is a raster, image or adjustment layer covering at least 90% of the screen, or a
group of such layers in which each covers at least a quarter of it; a HUD painted in pixels consists of smaller layers. Small
renders (`NodeRenderingEngine`, a few milliseconds each, no undo step) tell how much of the screen a painting really fills and
how much of it is opaque. From the bottom up, the scene is:

1. the paintings in a row, up to the last one that fills at least half of the screen. A sparse painting between others is an
   effect (light rays); at the end of the row it may be a frame or a HUD in one picture, and is exported;
2. everything below an opaque painting further up (at least 95% of the screen, Normal blend), and the row that starts there.

When an opaque painting is the topmost layer, it is a reference picture laid over the UI: it is skipped with a warning, and the
layers below it are exported. The rules are in `sceneEnd` and tested by `tools/test-anchors.mjs`.

Fill layers have no limits: the exact box of the SDK is as invalid as that of an empty pixel layer, but their visible box is the page
(`endlessBox`). They are rendered as the whole screen. Between paintings a fill layer belongs to the scene; at the end of the row it
darkens the scene for the UI and is exported.

### Anchors

The SDK has no getter for layer constraints, so anchors are inferred from the boxes of the elements, without their shadows
and glows. The rules are
pure functions in the exporter (the block between `<anchors>` and `</anchors>`), tested by `tools/test-anchors.mjs`. They
apply to the top level of a full screen and, recursively, to groups that change their size. Per axis:

1. An element that reaches both edges (within 1%) **stretches**. Backgrounds (both axes) are marked `cover`.
2. The others are clustered: elements that overlap or are closer than 2.5% of the shorter side share one anchor. Elements
   that stretch on an axis tie nothing together on it. Sprites with Add / Screen / Multiply blend do not tie either; they
   follow the element they overlap most.
3. A cluster within 10% of one edge, and more than twice as far from the other, belongs to that **edge**. At an edge, the
   other axis follows the nearest third of the screen; away from all edges both axes are **centred**. Clusters larger than
   80% of an axis are centred on it.
4. A container group covering at least 80% of an axis stretches on it when there is a gap between its layers (a HUD): an empty
   strip of at least 15% from one side to the other, or an empty rectangle of at least 30% of its area. It is clustered by its
   layers, not by its empty bounding box.
5. Tags win, and also move the untagged members of the cluster.

Decoration runs are split by the same rules: one sprite per anchor, as long as overlapping layers keep their order. A layer
with a backdrop-dependent blend stays in one sprite with everything it overlaps below it. When that includes the background,
the sprite is centred, what lies on it is centred too, and the background is exported once more on its own below it
(`background` in the format), provided the sprite is opaque.

Artboards with at least 80% of the area of the document's largest artboard are full screens (`screen.fill`). On smaller ones
only tags anchor elements.

### Glows and shadows with a blend mode

The blend mode of an inner effect is part of the sprite. An outer shadow or glow blends with the backdrop, and in a sprite drawn
as Normal it would only do so where the sprite itself has something below it. Affinity draws the shadows of a layer in their
order, the glow on top of them and then the layer. `effectLook` compares, on a grid of at most 48 × 48 points, the colour of
the effect with the one its blend mode makes of the design below and of a medium grey. Small renders of the single layers tell
what lies below and what the same sprite covers. Black Multiply shadows and white Screen glows look the same in both cases and
need nothing.

- **Screen and Add** (`effectSprites`): the effect becomes a `bake` element of its own, directly below its layer, with the id of
  the layer and `-glow` or `-shadow` appended. Effects that lie below it get elements too, otherwise a shadow would darken the
  glow. The SDK cannot set the fill opacity, so the effect cannot be rendered alone. The file holds two pictures of the layer
  instead, with the effect (`image`) and without it (`without`), and the reader takes the difference. Layers that an Overlay-like
  layer ties to their backdrop are not split.
- **Other modes** (Overlay, Multiply, ...) are rendered as Normal with the average colour they have over the design, unless most
  of the effect lies on its own sprite. Multiply is not a sprite of its own because it would show nothing over the empty parts of
  the gamma UI buffer.
- **Live text**: the same colour, for all modes. `near` tells how strong a glow is close to the letters.

While the pictures are rendered, the effects are changed in the document. Affinity draws an open document again
after every command, so the changes of all layers are one command: one pass for all sprites, one for the layers without their
effects, and one each for the first effects, the second effects and so on.

### Changes during the export

The designer's history and selection stay as they are:

- `doc.export` uses the selection of a preview, so selecting the layers of a sprite leaves no step. A new preview replaces the one before.
- It does **not** use the visibility and the effects of a preview. These are changed for real (`changeForNow`), each time as one
  compound command, which is one step, and Affinity does not merge it with the step before. Afterwards the step is undone, the latest
  first. When the last step of the history is another one, commands that do the opposite are used instead.
- "Redo" could still repeat the undone step, which would hide layers. After any new step it does not: the new ids, or else
  `dropUndoneChanges`, which sets the selection that is there anyway. Affinity keeps undone steps as another future of the step before,
  with an icon in the History panel.
- A full history loses its oldest step with every command, also when the command is undone.

### Time of an export

`tools/profile-export.mjs` writes a copy of the exporter that times its functions and every export and command. On a screen of
3840×2160 with three cards that have glows and shadows, an export took 52 to 62 s (the same export, run after run):

- `doc.export` takes three quarters of it. Affinity renders the layers with their effects, 0.3 to 5 s per sprite, also for a
  strip of 969×9 pixels; writing the file takes milliseconds. The area matters little: the area of the selection instead of the
  whole screen saved a fifth of the time of those renders.
- `_preview.png` renders the whole screen once more: 10 to 15 s, about a fifth of the export (3 of 12 s on a smaller screen). So it
  is off by default.
- After a command that changes the document, Affinity draws the open document again, and the next call waits for it: 1.5 to 3 s
  after effects change, a few times per export. A document behind another one is not drawn, but a new document in front changes
  the document the designer sees, and closing it took 5 s.
- Pictures for the analysis (`NodeRenderingEngine`, up to 256 px) take about 3 s, JavaScript less than a second. `fitPaint`
  avoids arrays in its loops and halves its way along the polyline, which makes it about three times as fast with the same results.

What does not help: `exportAsync` and `executeCommandAsync` (Affinity runs exports one after the other, and commands wait for
them), and a preview that hides all layers in the window (the next real command removes it).

### Export of the selected layers

With `onlySelected`, the exporter analyses the whole screen as always but renders only the sprites of the selected layers again.
Every export writes `<Screen>_assets~/_sprites.json`: the bake scale, the size of the screen, and for every sprite and mock-up

```jsonc
{ "key": "sprite|u1b9e0d5773ac|/Card/Frame",   // role | id of the layer | paths of the layers of the sprite
  "file": "002_Frame.png", "rect": { ... },      // as in the .affui
  "base": { "x": 856.7, "y": 603.8, "w": 646.8, "h": 1145.9 },  // the layers without effects (spreadBaseBox), also hidden ones
  "whole": false }                               // a picture of the whole screen
```

The roles are `sprite`, `state hover` and the other states, `without effects`, `background` and `mock`. The next export with
`onlySelected` moves the folder to `<Screen>_earlier~`, and `keptSprites` decides which pictures to copy back: those whose layers
are not selected, not inside or around a selected layer, had their `unity.id` before, and still have a base box of the same size.
A picture of the whole screen must also be in the same place; a sprite that moved gets its rect moved by the same distance. Sprites
of one family are rendered together, so that they keep matching: a button and its states, a layer and the sprites of its effects,
a sprite and the background below it. Only the rendered sprites need the document to change for a moment, so an export with a
small selection also makes fewer changes.

A change that keeps the base box, like another colour or a wider glow, is not noticed: the designer selects what they changed.
Other bake scales or screen sizes, and folders without `_sprites.json`, render everything.

### Buttons and bars

Buttons and bars are tagged, not guessed. A group with such a layer inside stays a container, because the layer needs an object of its
own; inside a group with effects or masks the tags are ignored and reported.

- **`[button]`**: the graphic that reacts is the sprite of the `[normal]` layer or of the lowest one. When the group has states, that
  layer is a sprite alone, so that a swap does not take an icon away. Layers with `[hover]`, `[pressed]`, `[selected]` and `[disabled]`
  are no elements. `replacesNormal` compares their opacity with the normal look on a 24 × 24 grid: a layer that covers at least 60% of
  its solid part is rendered alone, others together with it.
- A sprite swap draws the new sprite into the same rectangle, so all looks must lie on the same pixels. When their boxes differ by a
  fraction of a pixel (`onSameGrid`), all of them are rendered as the whole screen, and the importer trims them to a common area.
- **`[fill:...]`**: a sprite alone, never sliced, with the box of the shape without its effects.
- Hidden layers are shown while the pictures are rendered. The SDK tells their boxes, but draws them empty.

### Nested prefabs

`collectComponents` looks for groups with a `[prefab]` tag on all exported screens, before anything is written, and picks the one that
defines each prefab. The SDK documentation has nothing about Affinity's own symbols, so a tag is the only way.

All instances must come out with the same objects, whatever lies around them. Inside such a group every layer is an element, glows with
Screen or Add are always separate, and hidden layers are shown during the export and written with `hidden`. They are shown in one command
as far as possible, because Affinity draws an open document again after every command. The preview is rendered without them.

### Gradient text

Colour and gradient overlays have blend modes, opacities and their own coordinate systems. The exporter does not recompute them:
it renders the text alone at about 160 px height (`NodeRenderingEngine`) and looks at the pixels inside the glyphs, leaving out
the colour of outlines. `fitPaint` then finds the direction along which the colour depends on the position only, tries all
angles down to 0.25°, and reduces the colours along it to a few stops. A text of one colour gets that colour. When no direction
fits (97% of the pixels within 8/255), or the text has parts of different fill colours, it is baked.

### Text sizes

Art text: glyph height × the scale of its base-to-spread transform; frame text uses the local-to-spread
transform (the node transform of a frame only resizes the frame).

### Lines of text

Measured in Affinity with three fonts, see `TextLineTests`:

- The first baseline of a frame is the height of a "d" below its top. The largest font size of the first line counts, whatever the
  leading is. TextMesh Pro starts with the ascent of the font, so the importer lifts the text with a margin.
- The distance to every other line only depends on the size of that line and the leading. TextMesh Pro adds the descent of the line
  above and the ascent of the line below, which is the same as long as both have one size. Texts with several sizes get
  `<line-height>` tags before their line breaks.
- Between paragraphs Affinity uses the larger one of "space after" and "space before", unless the paragraph is set to add them.
- A line break inside a paragraph (U+2028, Shift+Enter) adds no such space. TextMesh Pro has the vertical tab for it.
- A frame that aligns its text to the bottom puts the last baseline on its lower edge. The middle is half way between this and the top.
  Text that does not fit starts at the top, whatever the alignment is.

The SDK does not tell how a frame aligns its text. `alignFrames` finds out: it runs a command that makes all frames much higher as a
preview, like a dialog does while it is open, looks how far the texts move, and clears the preview. That takes a fraction of a second,
also in large documents, and nothing is recorded in the history.

### Turned text

`spreadBaseBox` of a turned text is the upright box around it, which is too large. `uprightBox` takes the box of the text before any
transform and its base-to-spread transform instead, so turned groups are included. It returns a box with the same middle and the size
along the text's own axes, plus the angle. The anchors still look at the area that the text covers on the screen. Text whose axes are
not perpendicular, or that is mirrored, is baked.

In Unity the pivot of a turned text is its middle, whatever its anchor. Affinity does not turn the direction of a shadow with its
layer, but a TextMesh Pro material turns with its text, so the importer turns the offset back. Gradients do turn with the text in
Affinity; their points are exported as if the text was straight.

## `.affui` format, version 1

UTF-8 JSON, one file per screen. Coordinates are document pixels, origin at the top-left of the screen (artboard or
spread), Y down. Element ids are unique across all screens of a document. Colours are `#RRGGBBAA`.

```jsonc
{
  "format": "affui",
  "version": 1,
  "generator": "Unity UI Exporter for Affinity 1.2.0",
  "exportedAt": "2026-12-01T22:40:00.000Z",
  "source": { "title": "Screens", "path": "C:/.../Screens.af", "artboard": "Main menu" },   // artboard: null without artboards
  "screen": { "name": "Main_menu", "width": 3840, "height": 2160, "bakeScale": 1,
              "fill": true },                // the screen follows the size of its parent; false: fixed size, centred
  "assetsFolder": "Screen_assets~",
  "preview": "_preview.png",                 // or null
  "mocks": [ { "name": "...", "rect": Rect, "image": "_mock_01_x.png", "scale": 1 } ],
  "fonts": [ { "ps": "PTSans-NarrowBold", "family": "PT Sans Narrow", "live": 21, "baked": 6, "installed": true } ],
  "root": [ Element, ... ],                  // bottom to top
  "report": [ { "level": "info|warning|error", "layer": "/path/of/layer" | null, "message": "..." } ]
}
```

`Rect` is `{ "x", "y", "w", "h" }`.

Every element can have an `anchor`: how it follows its parent when the parent has another size than in the design. Without
it the element keeps its distance to the parent's top-left corner.

```jsonc
"anchor": { "x": "left|center|right|stretch", "y": "top|middle|bottom|stretch",
            "cover": true }                  // optional: scale uniformly around the parent's centre to cover it
```

**Elements** (`kind` decides the shape):

```jsonc
// container; optional "prefab": { "name": "Slot", "main": true }: an instance of this prefab, main: the group that defines it
{ "kind": "group", "id": "u6bf1daefa13a", "name": "...", "rect": Rect, "opacity": 1, "children": [ Element, ... ] }

// sprite rendered by Affinity
{ "kind": "bake", "id": "...", "name": "...", "rect": Rect, "image": "003_frame.png", "scale": 1,
  "blend": "Normal|Add|Screen|Multiply", "opacity": 1, "sources": [ "/layer/paths" ],
  "background": "001_background.png" }       // optional: the image repeats this background sprite, which lies below it;
                                             // same size, so readers can cut out the pixels that show nothing else
                                             // optional "without": "004_frame_without_effects.png": the sprite is
                                             // a shadow or glow, the part of image that this picture of the same
                                             // layer does not have; it lies below the layer and has one colour
                                             // optional "states": { "hover|pressed|selected|disabled": { "image",
                                             // "rect" } }: other looks of this sprite, on the same pixel grid
                                             // optional "fill": { "from": "left|right|top|bottom|radial",
                                             // "value": 0.7, "box": Rect }: a bar; box is the shape without effects
                                             // optional "slice": { "left", "top", "right", "bottom" }: 9-slice borders in
                                             // document pixels from the edges of rect; true: the reader should find them;
                                             // false: never slice. Without the field the reader decides

// live text
{ "kind": "text", "id": "...", "name": "...", "rect": Rect,
  "rotation": -15,                           // optional, degrees clockwise around the middle of rect; rect and gradient
                                             // are those of the straight text
  "textKind": "art|frame",                   // art text: rect is the text box; frame text: rect is the frame
  "text": "full text, \n between paragraphs",
  "runs": [ { "text": "...", "font": { "ps": "...", "family": "...", "weight": 700, "italic": false },
              "size": 42, "tracking": 0, "colour": "#...", "highlight": "#..." } ],   // highlight optional (since 1.2)
  "align": "Left|Centre|Right|JustifyLeft|...",
  "valign": "Middle|Bottom",                 // optional, frames only (since 1.2)
  "leading": { "type": "RelativeToIdeal|...", "relative": 1, "absolute": 0, "modern": true,
               "override": 29.2 },           // optional, px between lines: set on the characters, replaces the rest
  "paragraphSpacing": { "before": 0, "after": 12,    // px, as set in Affinity
                        "between": 12,               // what lies between two paragraphs (since 1.2)
                        "top": 30 },                 // optional, space above the first paragraph of a frame (since 1.2)
  "opacity": 1, "blend": "Normal",
  "gradient": { "from": { "x", "y" }, "to": { "x", "y" },   // optional, replaces the colours of the runs; on the screen, px
                "stops": [ { "at": 0, "colour": "#..." }, ... ] },
  "effects": [ { "type": "OuterShadow|OuterGlow|Outline|...", "opacity": 1, "blend": "...", "radius": 8,
                 "intensity": 0, "angle": 0.78, "offset": 6, "colour": "#...", "alignment": "Outside" } ] }
                                             // angle in radians; alignment only for strokes (Inside|Centre|Outside)
                                             // optional "near" for glows: average opacity up to a tenth of the font
                                             // size away from the letters
```

Every element can have `"hidden": true`: a layer that the design hides inside a `prefab` group; the object is inactive.

Every element can have `"button": { "target": "<id>", "hit": Rect }`: the element is a button, target is the sprite or text that reacts
(itself or an element inside), and hit is the area for the pointer. Without `hit` it is the whole target.

Readers must ignore unknown fields. Breaking changes increase `version`.

## Importer (Unity side)

`unity/com.matbcontrol.affinity-ui-exporter`: `AffuiImporter` (`ScriptedImporter` for `.affui`) and `AffuiPrefabSync`.

The importer builds the uGUI hierarchy described below as a **template** sub-asset of the `.affui` (with the sprites and
materials), and `AffuiPrefabSync` (an `AssetPostprocessor`) then updates a regular `<Screen>.prefab` next to it.
The two steps exist because objects inside a prefab produced by a ScriptedImporter get file ids derived from their
names and hierarchy path, which Unity recomputes on every import (explicit identifiers for hierarchy objects are
ignored): a renamed or regrouped layer would get new file ids and drop the overrides of Prefab Variants. A regular
prefab stores its file ids, so the sync matches objects by `AffinityNode.id`, creates missing ones, deletes removed
ones, re-parents and re-orders, and copies the layout and the design components (`Image`, `TextMeshProUGUI`,
`CanvasGroup`, `AffinityCover`, `AffinityTextGradient`, `AffinityTextHighlight`, `AffinityNode`) from the template. Anything else on the prefab is left alone.

**Nested prefabs.** A group with `prefab` is an instance of `Components/<Name>.prefab` in the folder of the screens. `AffuiPrefabSync` first
updates these prefabs from the groups that define them, inner ones before outer ones, like it updates a screen. Then it writes the screens:

- An instance gets overrides only for properties that differ between its own group and the defining group **in the templates**, not for
  what differs from the prefab. So changes that programmers made in the prefab reach the instances, and properties that became equal in
  the design lose their override. Two sprites are equal when they show the same part of the same atlas.
- `AffinityNode.id` is always an override, so code finds the elements of every instance.
- When the structure differs (other objects, components or order), the group becomes plain objects and the console says why.
- When another group defines the prefab, because the first one was deleted, the prefab keeps its objects and takes over the new ids.
  `AffinityNode.definedIn` remembers the screen that defined it last.
- Screens that were not imported again are written again when a prefab they use has changed: their groups keep the look of the design.

Importing the same files again does not change the prefabs. The tests compare them byte by byte, because every difference would be a change
in version control.

Template contents:

- Root `RectTransform`: stretched to its parent (`fill`) or of screen size in the middle. Children are anchored as the file
  says, with offsets that put them exactly at `rect` while the parent has its design size; the pivot follows the anchor.
  Everything is on the `UI` layer.
- `cover` → an `AffinityCover` component, which scales the element like CSS `background-size: cover` when the parent's
  proportions change. `AspectRatioFitter` is not used because it would move backgrounds that bleed over the screen's edges.
- `background` → pixels that differ by less than 8/255 from the background sprite and are connected to the image border
  fade out, so the background below can be scaled without a visible border around the sprite, and the sprite is trimmed.
- **bake** → `Image` with a sprite (sub-asset) on an atlas. Fully transparent borders are trimmed and the rect adjusted. Every
  image uses a material with the "Affinity UI Exporter/Blend" shader, with blend factors per mode (Normal
  `One, OneMinusSrcAlpha`; Add `One, One`; Screen `One, OneMinusSrcColor`; Multiply `DstColor, OneMinusSrcAlpha`;
  light-type modes keep the destination alpha).
- `without` → `PixelImage.EffectBehind`: the effect has one colour, and its opacity is
  (alpha with − alpha without) / (1 − alpha without). The part an opaque layer hides is filled smoothly from coarser versions of the
  image, so that the sprite can be stored small. For slicing it is filled with the closest pixels, which keeps the columns and
  rows along straight edges equal.
- `button` → a `Button` on the element. The target gets `raycastTarget`, and `raycastPadding` for the difference between its rectangle and
  `hit`. With `states` the transition is a sprite swap. The pictures of the states are put on a canvas of the size they need together;
  they are sliced only when the normal look is. `AffuiPrefabSync` only writes the target, the transition and the sprites, and removes
  the `Button` only when it came from the design (`AffinityNode.button`).
- `fill` → a filled `Image` with `AffinityFill`, which maps its value to the part of the sprite that the shape covers. The canvas of a
  radial one is extended until the middle of the shape is the middle of the sprite.
- **9-slice** (`SpriteSlicer`): the longest range of equal columns and of equal rows is found in each sprite (premultiplied,
  tolerance 1/255, compared with the first column of the range so that slow gradients do not count). A sprite is sliced when
  a range takes at least half of its axis; then a central range of two pixels is enough on the other axis, which keeps the
  round ends of pills. All but four columns or rows of a range are cut out, the borders end inside the range, and the
  `Image` is `Sliced`. The result equals the original at the design size, also between pixels. Axes that are uniform
  from edge to edge need no border. Sprites with `cover` are only cut on such axes. Borders given in the file are used as
  they are, corrected for trimmed transparency, and the middle is cut only where it is uniform.
- **Atlases** (`PixelImage`, `AtlasPacker`): after trimming and slicing, transparent pixels take the colour of the closest visible
  ones, because filtering and block compression would otherwise darken the edges. Smooth sprites are averaged down to a half, a
  quarter or an eighth, as long as bilinear filtering brings back the original (99.5% of the pixels within 2/255, none off by
  more than 5). Identical sprites share their pixels, but every element keeps a Sprite asset of its own, so references to it do
  not depend on other layers. Skyline packing tries 64 page widths; pages are multiples of four pixels, not powers of two.
  Every sprite is surrounded by four pixels that repeat its edge. `TextureGenerator` compresses the pages for the build target,
  without a readable copy.
- **text** → `TextMeshProUGUI` with the first run's font, size, colour and tracking as properties. Runs of another style
  become rich text (`<color>`, `<size>`, `<cspace>`, `<font-weight>` and `<i>` for another weight or style of the same
  family); art text does not wrap, frame text wraps inside the frame. The box of art text is that of its visible glyphs, while
  TMP aligns lines with the blank space beside them, so negative margins add the side bearings of the first and last glyph
  (read from the source font). Leading becomes `lineSpacing` relative to the font's line height. Text with tracking has
  kerning turned off: the kerning pairs of dynamic font assets can carry garbage lookup flags, which make TMP ignore the
  character spacing between them. Paragraph spacing maps to `paragraphSpacing`; see [Lines of text](#lines-of-text) for where
  the lines lie. Effects map to the TMP SDF material: outer shadow / glow
  → underlay, outline and the stroke of letters → outline, with sizes converted from pixels to SDF
  units (`samplingPointSize / (gradientScale × fontSize)` per pixel). TMP draws an outline on both sides of the edge, so it gets
  half of the width, and the face dilate moves the edge outside or inside by the same amount. The underlay cannot reach further than the padding of the
  font atlas, so the opacity of a glow is set to give the average of `near` close to the letters.
- **highlight** → `<mark>` tags and an `AffinityTextHighlight` component. TMP adds the quads of highlights after those of the letters,
  and without a scale for the distance field, which makes them half transparent. The component sets the scale and changes the order
  of the triangles whenever TMP builds the mesh, so the letters are drawn last.
- **justified text** → `Justified`, or `Flush` when the last lines are justified, too. For last lines in the middle or on the right, the
  importer finds where the last line of every paragraph starts, with the widths of the glyphs, and puts an `<align>` tag there.
- **gradient** → a material with a ramp texture (keyword `AFFINITY_GRADIENT` of the text shader) and an `AffinityTextGradient`
  component, which writes every vertex's position on the gradient into the second UV channel whenever TMP builds the mesh. The
  gradient belongs to the rect, so it stays in place when code changes the text. TMP's own vertex gradient is not used: it
  starts anew in every glyph and only has corner colours.
- **Fonts**: Font Map assets (PostScript name → TMP font asset), then TMP assets named after the PostScript name or
  family, then a fallback with a warning. The font tools fill each font asset's weight table with the other weights of
  its family (read from the TTF/OTF `name` and `OS/2` tables), so `<font-weight=700>` uses the real bold typeface.
- **group** → empty `RectTransform` (a `CanvasGroup` when opacity < 1).
- Each element gets an `AffinityNode` component with its id; the report is shown as import warnings.
- Mock-ups go under a disabled child "_Mockup (editor only)". `AffinityMockup` finds the picture by the GUID of the `.affui` and its
  name, in the editor only: the `EditorOnly` tag removes objects from scenes, but a prefab in `Resources` or an asset bundle
  would still bring a referenced texture into the build.

## Gamma UI in Linear URP projects

Affinity composites in sRGB. GPUs blend in linear space when the target is sRGB or floating point, so Linear projects
get different results for anything translucent. `AffinityGammaUIFeature` (URP 17, Render Graph):

1. draws the renderers of the `UI` layers (transparent queue) into an `R8G8B8A8_UNorm` buffer with its own
   depth/stencil, with the global `_AffinityUIGamma = 1`. The package's UI and TMP shaders then re-encode every input
   colour (texture, vertex colour, material colours) to sRGB, so all blending inside the buffer happens on sRGB values;
2. copies the camera colour and composites the buffer over it in sRGB (`ui + scene × (1 − ui.a)`), writing back into
   the camera colour target (so camera stacks keep working);
3. runs after post-processing by default and only in Linear projects; cameras that do not see the `UI` layers are
   skipped.

## Verification

The repository's tools compare Affinity's `_preview.png` with a render of the imported prefab
(`unity/harness`, `tools/png-compare.mjs`). Mean difference on two real screens of 3840×2160: 0.61/255 (a choice screen with
large cards) and 0.24/255 (a battle HUD over a painted scene); on the demo screens 1.16/255 and 1.24/255. Compression and
reduced sprites account for 0.01 to 0.2 of that. A Linear URP project with
the gamma UI feature gives the same within 0.03/255.
