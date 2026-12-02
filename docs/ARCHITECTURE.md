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
   - **Live text**: text layers whose effects TextMeshPro can reproduce (outer shadow, outer glow, outline) and whose
     blend mode is Normal. Tags `[live]` / `[bake]` override.
   - **Group** kept as a container: a group with live text inside and no effects, masks, adjustments or non-normal
     blend. Otherwise the group is baked whole.
   - **Mock-up**: `[mock]`, or a raster at the bottom covering at least 90% of the screen. Exported to `_assets~` as a
     reference only.
   - Everything else is **decoration**: consecutive decoration layers are merged into one **bake run**.
3. **Blend modes**: Normal, Add, Screen and Multiply runs are kept separate and blended by the Unity shader.
   Backdrop-dependent modes (Overlay, Soft Light, ...) need their backdrop, which Unity cannot read, so they are
   baked together with the decoration below them: the chain of consecutive decoration runs right below the layer is
   collapsed into one run with it (separable runs absorbed this way are rendered by Affinity, which is exact). When
   live elements lie between the layer and the nearest decoration, the layer joins that decoration and is drawn below
   them; the report warns if it overlaps them. With no decoration below it at all, it is baked on its own and drawn
   as Normal.
   Exporting a selection renders these modes as Normal, so runs containing them are rendered as the whole spread with
   every other layer hidden for the moment of the export (visibility is restored); the importer trims the borders.
4. **Bake** each run: the run's layers become the document selection, and the union of their exact visible boxes,
   snapped outwards to whole pixels, is exported as PNG at `bakeScale`. The user's selection is restored afterwards.
5. **Ids**: each exported element gets a persistent id from the layer tag `unity.id`; missing or duplicated ids are
   generated and written back in one undo step.
6. **Fonts**: every font used by live or baked text is checked against the fonts Affinity can see; missing fonts are
   reported as errors.
7. **Write** `<Doc>.affui` and `_preview.png` (the whole spread, for visual comparison).

Text sizes: art text glyph height × the scale of its base-to-spread transform; frame text uses the local-to-spread
transform (the node transform of a frame only resizes the frame).

## `.affui` format, version 1

UTF-8 JSON, one file per screen. Coordinates are document pixels, origin at the top-left of the screen (artboard or
spread), Y down. Element ids are unique across all screens of a document. Colours are `#RRGGBBAA`.

```jsonc
{
  "format": "affui",
  "version": 1,
  "generator": "Unity UI Exporter for Affinity 0.1.0",
  "exportedAt": "2026-12-01T22:40:00.000Z",
  "source": { "title": "Screens", "path": "C:/.../Screens.af", "artboard": "Main menu" },   // artboard: null without artboards
  "screen": { "name": "Main_menu", "width": 3840, "height": 2160, "bakeScale": 1 },
  "assetsFolder": "Screen_assets~",
  "preview": "_preview.png",                 // or null
  "mocks": [ { "name": "...", "rect": Rect, "image": "_mock_01_x.png", "scale": 1 } ],
  "fonts": [ { "ps": "PTSans-NarrowBold", "family": "PT Sans Narrow", "live": 21, "baked": 6, "installed": true } ],
  "root": [ Element, ... ],                  // bottom to top
  "report": [ { "level": "info|warning|error", "layer": "/path/of/layer" | null, "message": "..." } ]
}
```

`Rect` is `{ "x", "y", "w", "h" }`.

**Elements** (`kind` decides the shape):

```jsonc
// container
{ "kind": "group", "id": "u6bf1daefa13a", "name": "...", "rect": Rect, "opacity": 1, "children": [ Element, ... ] }

// sprite rendered by Affinity
{ "kind": "bake", "id": "...", "name": "...", "rect": Rect, "image": "003_frame.png", "scale": 1,
  "blend": "Normal|Add|Screen|Multiply", "opacity": 1, "sources": [ "/layer/paths" ] }

// live text
{ "kind": "text", "id": "...", "name": "...", "rect": Rect,
  "textKind": "art|frame",                   // art text: rect is the text box; frame text: rect is the frame
  "text": "full text, \n between paragraphs",
  "runs": [ { "text": "...", "font": { "ps": "...", "family": "...", "weight": 700, "italic": false },
              "size": 42, "tracking": 0, "colour": "#..." } ],
  "align": "Left|Centre|Right|JustifyLeft|...",
  "leading": { "type": "RelativeToIdeal|...", "relative": 1, "absolute": 0, "modern": true },
  "paragraphSpacing": { "before": 0, "after": 12 },    // px
  "opacity": 1, "blend": "Normal",
  "effects": [ { "type": "OuterShadow|OuterGlow|Outline|...", "opacity": 1, "blend": "...", "radius": 8,
                 "intensity": 0, "angle": 0.78, "offset": 6, "colour": "#...", "alignment": "Outside" } ] }
                                             // angle in radians; alignment only for strokes (Inside|Centre|Outside)
```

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
`CanvasGroup`, `AffinityNode`) from the template. Anything else on the prefab is left alone.

Template contents:

- Root `RectTransform` of screen size; children anchored and pivoted top-left:
  `anchoredPosition = (x − parent.x, −(y − parent.y))`. Everything is on the `UI` layer.
- **bake** → `Image` with a sprite (sub-asset). Fully transparent borders are trimmed and the rect adjusted. Every
  image uses a material with the "Affinity UI Exporter/Blend" shader, with blend factors per mode (Normal
  `One, OneMinusSrcAlpha`; Add `One, One`; Screen `One, OneMinusSrcColor`; Multiply `DstColor, OneMinusSrcAlpha`;
  light-type modes keep the destination alpha).
- **text** → `TextMeshProUGUI` with the first run's font. Runs become rich text (`<color>`, `<size>`, `<cspace>`,
  `<font-weight>` and `<i>` for runs of another weight or style of the same family); art text does not wrap and is
  centred on its box, frame text wraps inside the frame. Paragraph spacing maps to `paragraphSpacing`; the first line
  of frame text is lifted from the ascent to the cap height. Effects map to the TMP SDF material: outer shadow / glow
  → underlay, outline → outline (plus face dilate when the stroke is outside), with sizes converted from pixels to SDF
  units (`samplingPointSize / (gradientScale × fontSize)` per pixel).
- **Fonts**: Font Map assets (PostScript name → TMP font asset), then TMP assets named after the PostScript name or
  family, then a fallback with a warning. The font tools fill each font asset's weight table with the other weights of
  its family (read from the TTF/OTF `name` and `OS/2` tables), so `<font-weight=700>` uses the real bold typeface.
- **group** → empty `RectTransform` (a `CanvasGroup` when opacity < 1).
- Each element gets an `AffinityNode` component with its id; the report is shown as import warnings.
- Mock-ups go under a disabled, `EditorOnly` child "_Mockup (editor only)".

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
(`unity/harness`, `tools/png-compare.mjs`). On the screen the tool was developed with (3840×2160): mean difference
1.06/255 in a Gamma project and 1.05/255 in a Linear URP project with the gamma UI feature (2.38/255 without it).
