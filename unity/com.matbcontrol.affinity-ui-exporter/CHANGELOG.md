# Changelog

## [0.1.0] - unreleased

First version.

- `.affui` importer (ScriptedImporter): uGUI prefab with baked sprites (`Image`) and live `TextMeshProUGUI` text,
  stable ids in `AffinityNode`, Add / Screen / Multiply blend modes, text shadow / glow / outline via TMP materials,
  paragraph spacing and first-baseline placement like Affinity.
- Font Map asset and **Assets > Affinity UI Exporter > Create TMP Font Asset and Map Entry**; weights of a family are
  linked through the TMP weight table, runs of another weight / style use `<font-weight>` / `<i>`.
- Backdrop-dependent blend modes (Overlay, ...) are baked with all decoration below them, back to the last live element.
- **Tools > Affinity UI Exporter > Import Bundle Folder...**
- Each `.affui` keeps a regular `<Screen>.prefab` in sync by element id (`AffuiPrefabSync`): Prefab Variant overrides
  survive renamed, reordered and regrouped layers. The `.affui` itself now holds the sprites, materials and a template.
- Exporter: settings dialog when run from Affinity's Scripts panel (export folder, name, artboards, sprite scale,
  options; remembered in the document), summary after the export, `outputFolder` setting with a clear error when
  Affinity refuses to write there; `tools/affinity-mcp.mjs run --set key=value` and `save` (adds the script to the
  library).
- Anchors: inferred from the layout (edges, corners, middle, HUD groups, full-width bars) or set with the layer name tags
  `[anchor:...]` and `[stretch]`; full screens stretch to their parent, backgrounds cover it (`AffinityCover`), decoration
  that belongs to different places of the screen becomes separate sprites. Files without anchors import as before.
- 9-slice: the uniform middle of panels, buttons and lines is found on import and cut out of the texture, and the image is
  sliced; layer name tags `[9slice:24]`, `[9slice]` and `[9slice:off]` override it.
- Textures: the sprites of a screen share an atlas in the compressed format of the platform, identical sprites are stored once,
  and glows, soft shadows and gradients are stored smaller. Sprites are no longer readable. The mock-up picture is not part of
  builds. The exporter can write sprites at half size (0.5x).
- Outer glows and shadows with the blend mode Screen or Add are images of their own below their layer and light up what is under
  them. With other blend modes, and on live text, they have the colour they have over the design. Glows of live text are as strong
  near the letters as in Affinity.
- Text with linear gradients and colour overlays stays live: the exporter measures the resulting colours, `AffinityTextGradient`
  and the text shader draw them, also after code changes the text and together with outlines and shadows.
- The painted scene behind the UI (pictures, fog, light, and what an opaque picture hides) is recognised as a mock-up as a
  whole. Groups with Add / Screen / Multiply layers stay containers so that these layers blend with what is below them.
  `[split]` turns every layer of a group into an object.
- Sprites and art text are placed to a fraction of a pixel. Leading set on the characters and tracking between kerned letters
  come through. Text of one style has no rich text tags, so it keeps its look when code replaces it.
- Artboards: one `.affui` screen per artboard (coordinates relative to the artboard, artboard fill as the bottom layer).
- "Demo Screens" sample (export of `affinity/samples/create-demo-screen.js`, two artboards) and EditMode tests that
  import it.
- URP: `AffinityGammaUIFeature` blends UI in gamma space in Linear projects, single camera and camera stacks;
  **Tools > Affinity UI Exporter > Set Up Gamma UI for URP**.
