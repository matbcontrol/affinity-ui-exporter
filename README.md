# Unity UI Exporter for Affinity

Moves UI screens from [Affinity by Canva](https://www.affinity.studio/) to Unity (uGUI) so that they look the same as in Affinity:

- **Text stays live** (`TextMeshProUGUI`): content, font, size, per-run colours, tracking, alignment, paragraph spacing, shadow, glow and outline.
- **Decoration is baked by Affinity's own renderer**: frames, ornaments, glows, painted textures and anything with special blend modes. Baking is done from the vector source on every export, at the scale you choose.
- **Hierarchy and positions** follow the document. Every element carries a stable id (`AffinityNode.id`) that survives re-exports.
- **Linear projects in URP** blend UI like Affinity does (in sRGB) with the included renderer feature.

[Русская версия](README.ru.md)

> **Status: 0.1, experimental.** Tested with Affinity 3.3.3 on Windows and Unity 6000.0 and 6000.3 (built-in pipeline and URP 17).
> The `.affui` format may still change. See [Limitations](#limitations).

Not affiliated with Canva. Affinity is a trademark of Canva.

## How it works

1. A script runs inside Affinity (JavaScript SDK, Affinity 3.3+). It walks the layers, keeps text live, groups the
   remaining layers into z-ordered runs and asks Affinity to render each run to PNG. It writes a `.affui` file (JSON
   layout) next to the PNGs and stores a stable `unity.id` tag in each exported layer.
2. A Unity package imports the `.affui` file as a prefab (ScriptedImporter): `Image` for baked runs,
   `TextMeshProUGUI` for text, `RectTransform`s in the document's layout.
3. The `.affui` file keeps a regular `<Screen>.prefab` next to it in sync: objects are matched by their id, so re-exports
   update positions, sprites and texts while the programmers' work in a **Prefab Variant** stays where it was, even when
   the designer renames, reorders or regroups layers.

Details and the file format: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Repository layout

| Path | What it is |
|---|---|
| `affinity/exporter/export-to-unity.js` | the exporter, runs inside Affinity 3.3+ |
| `affinity/samples/create-demo-screen.js` | creates the demo document used by the package sample and the tests |
| `unity/com.matbcontrol.affinity-ui-exporter/` | Unity package (UPM): `.affui` importer, shaders, font tools, URP feature, the "Demo Screens" sample and EditMode tests |
| `unity/harness/` | batchmode test harness: imports a bundle and renders the prefab to PNG |
| `tools/affinity-mcp.mjs` | client for Affinity's MCP server, runs Affinity scripts from a terminal |
| `tools/png-*.mjs` | PNG inspection and render comparison |

## Exporting from Affinity

The exporter is a single script, `affinity/exporter/export-to-unity.js`.

**From Affinity's Scripts panel** (for designers), once:
1. In **Settings → Scripting** turn on **Enable Affinity Scripting** and add the export folder (by default
   `Desktop/AffinityExport`, create it first) to the list under **File System access**.
2. Add the script to the library. The script itself needs the **File System** permission: **Edit Script**, the gear next
   to **Run** (scripts added through the MCP server get it by default).

Then open the document and run the script. A dialog asks for the export folder, the name, the artboards, the sprite scale
and the options; the choice is remembered in the document (save it to keep it). A summary is shown when the export is done.

Add the script to the library from the Scripts panel, or with Affinity's MCP server enabled:

```powershell
node tools/affinity-mcp.mjs save affinity/exporter/export-to-unity.js "Unity UI Exporter" "Exports screens for Unity"
```

Affinity does not overwrite a library script: to update it, delete the old entry in the Scripts panel first.

**From a terminal through Affinity's MCP server** (automation): enable **Settings → Model Context Protocol → Enable
Affinity MCP** and **Access files on your Desktop**, open the document, then:

```powershell
node tools/affinity-mcp.mjs run affinity/exporter/export-to-unity.js --set exportName=Menu --set bakeScale=2
```

Runs through MCP show no dialog and can only write to the Desktop.

**Screens.** Every visible artboard of the current spread is a screen of its own, with coordinates relative to the
artboard; its fill becomes the bottom layer. A document without artboards is one screen (the whole spread). Layers on
the pasteboard outside artboards are not exported (the result lists them).

The output goes to `<export folder>/<name>/` (by default `Desktop/AffinityExport/<Document>/`), one pair per screen.
Pick a folder inside a Unity project's `Assets` and the screens import by themselves on every export:
- `<Screen>.affui`: layout (JSON);
- `<Screen>_assets~/`: baked PNGs, `_preview.png` (reference render of the whole screen) and `_mock_*.png`
  (mock-up backgrounds). The folder name ends with `~`, so Unity does not import it on its own.

The exporter writes `unity.id` tags into the layers, so the document becomes modified. **Save it** to keep the ids.

All fonts of the document must be installed on the machine that exports. When a font is missing, Affinity silently
draws a substitute, and the preview and any baked text use the wrong font. The exporter checks this: its result lists
`missingFonts`, and the `.affui` report contains an error that Unity shows on import.

Options (the dialog, `--set key=value`, or `CONFIG` at the top of the script): `outputFolder`, `exportName` (folder
name, and the screen name of a document without artboards), `artboards` (names of the artboards to export; all by
default), `bakeScale`, `writeIds`, `exportPreview`, `documentTitle`, `dialog`.

Layers with Overlay-like blend modes are rendered as the whole screen with the other layers hidden for a moment, so the
document background must be transparent (document setup); the exporter reports it when it is not.

### Layer name tags

| Tag | Effect |
|---|---|
| `[mock]` | not exported (mock-up, reference) |
| `[bake]` | baked even if it is text |
| `[live]` | text stays live even if TextMeshPro cannot reproduce its effects |

Automatic rules:
- full-screen rasters at the bottom of the screen are treated as mock-up backgrounds;
- text with effects TextMeshPro cannot reproduce (gradient overlay, inner shadow, inner glow, a non-normal blend mode)
  is baked;
- groups with masks, adjustments or effects are baked whole; the report says when they contained text.

## Importing into Unity

Requirements: Unity 6000.0 or newer, `com.unity.ugui` 2.0 (TextMesh Pro included).

1. Install the package: **Window → Package Manager → + → Install package from git URL** with
   `https://github.com/matbcontrol/affinity-ui-exporter.git?path=/unity/com.matbcontrol.affinity-ui-exporter`
   (or **Install package from disk** and pick `package.json`).
2. Import TextMesh Pro's essential resources if the project has not done it yet.
3. **Tools → Affinity UI Exporter → Import Bundle Folder...** and pick the export folder. It is copied to
   `Assets/AffinityUI/<Document>/`; each `<Screen>.affui` gets a `<Screen>.prefab` next to it.
4. Put the prefab under a Canvas with a `CanvasScaler` (Scale With Screen Size, reference resolution = document size).
5. Fonts: add the TTF/OTF files to the project, select them and choose
   **Assets → Affinity UI Exporter → Create TMP Font Asset and Map Entry**. This creates a dynamic SDF font asset named
   after the font's PostScript name, registers it in the Font Map (`Assets/AffinityUI/AffinityFontMap.asset`), links the
   weights of each family (so a bold word inside regular text uses the real bold font) and reimports all `.affui` files. Without a map entry the importer looks for a TMP font asset by PostScript name, then by
   family, and otherwise falls back with a warning.
6. Write logic in a **Prefab Variant** of `<Screen>.prefab`. Find elements from code by `AffinityNode.id`.

### Re-exports and Prefab Variants

Every import of a `.affui` updates `<Screen>.prefab` in place, matching objects by `AffinityNode.id` (the `unity.id` tag the
exporter keeps in each Affinity layer):

- **Updated from the design:** object names, order and parents, `RectTransform` layout, and the `Image`,
  `TextMeshProUGUI` and `CanvasGroup` components. New layers are added; removed layers are deleted with everything
  under them.
- **Kept:** everything in Prefab Variants (property overrides, added components and children, active state), and
  components or children added to the base prefab itself.

Overrides survive renamed, reordered and regrouped layers because ids do not change. Copying a layer in Affinity
gives the copy a new id on the next export. The package tests check this with a variant and a modified re-export.

### Demo Screens sample

**Window → Package Manager → Unity UI Exporter for Affinity → Samples → Demo Screens → Import** copies an exported demo
document (two artboards: a screen and a popup) into the project and creates a prefab for each. It was made with
`affinity/samples/create-demo-screen.js`, which
builds the same document in Affinity (font: Roboto), so you can also try the whole round trip yourself.

### Linear colour space and URP

Affinity blends layers in sRGB. In a Linear project Unity blends in linear space, so translucent and additive UI (glows,
light rays, text shadows) comes out with a different brightness. The package includes `AffinityGammaUIFeature` for URP:

1. **Tools → Affinity UI Exporter → Set Up Gamma UI for URP.** It adds the feature to every Universal Renderer used by
   the project's pipeline assets and removes the `UI` layer from their Transparent Layer Mask.
2. Use a **Screen Space - Camera** (or World Space) canvas on the `UI` layer. Imported prefabs are already on that layer.
   Both a single camera and a camera stack (base camera + overlay UI camera) work; in a stack, remove `UI` from the base
   camera's culling mask. Screen Space - Overlay canvases are drawn by URP itself and are not affected.

The feature draws the `UI` layers into an 8-bit buffer that holds sRGB values. While it does, the package's shaders
("Affinity UI Exporter/Blend" on images, "Affinity UI Exporter/TMP SDF" on text) re-encode their inputs to sRGB, so all
blending happens in gamma space. The buffer is then composited over the camera colour in sRGB, after post-processing
by default. Outside the feature both shaders behave like `UI/Default` and TextMesh Pro's mobile SDF shader. In Gamma
projects the feature does nothing.

## Limitations

- Only the current spread is exported (multi-page documents: one spread per export).
- Everything is anchored to the top-left corner of its parent; no stretching, no 9-slice yet.
- Vector shapes are baked to sprites (at `bakeScale`), not rebuilt as live vectors.
- Rotated or skewed text is exported unrotated.
- TextMesh Pro draws no ligatures ("ffi", "fl"), so a line with one in Affinity ends up slightly different in Unity.
- Different font families inside one text layer are drawn with the first run's font (weights and italics of the same family are fine).
- Text frames: the first baseline is placed at the cap height below the top of the frame. This was measured on one
  document; Affinity's "first baseline" frame setting is not exposed by the SDK.
- URP gamma UI: Screen and Multiply directly over the 3D scene (with no UI background under them) are approximated;
  scene HDR values under the UI are clamped to 1; other UI shaders blend in linear space inside the buffer.
- Tested on Windows only.

Planned: a settings dialog in Affinity, anchors and 9-slice, symbols as nested prefabs, texture atlases,
live vector shapes, macOS.

## Tests

The package has EditMode tests that import the Demo Screens sample and check every prefab against its `.affui` file. To
run them, add the package to `testables` in the project's `Packages/manifest.json`:

```json
"testables": [ "com.matbcontrol.affinity-ui-exporter" ]
```

then use **Window → General → Test Runner → EditMode**, or from a terminal:

```powershell
& "<Unity>EditorUnity.exe" -batchmode -projectPath <project> -runTests -testPlatform EditMode -testResults results.xml
```

The project needs TextMesh Pro's essential resources (for the fallback font).

## Testing in batchmode (visual comparison)

```powershell
& "<Unity>\Editor\Unity.exe" -batchmode -projectPath <test-project> -executeMethod AffuiTestHarness.Setup -logFile setup.log
```

```powershell
& "<Unity>\Editor\Unity.exe" -batchmode -projectPath <test-project> -executeMethod AffuiTestHarness.Run -affuiBundle <bundle-folder> -affuiOut <out-dir> -affuiFonts Assets/Fonts [-affuiLinear] [-affuiUrp off|gamma] -logFile run.log
```

```powershell
node tools/png-compare.mjs <bundle>\<Screen>_assets~\_preview.png <out-dir>\<Screen>_with_mock.png out\cmp 0.25
```

The harness files go into the test project's `Assets/Editor/`; `AffuiUrpHarness.cs` needs URP in that project.

## License

MIT, see [LICENSE](LICENSE). `TMP_SDF_Affinity.shader` is derived from TextMesh Pro and is covered by the Unity
Companion License, see [THIRD-PARTY-NOTICES.md](unity/com.matbcontrol.affinity-ui-exporter/THIRD-PARTY-NOTICES.md).
