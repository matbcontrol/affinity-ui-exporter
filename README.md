# Unity UI Exporter for Affinity

Moves UI screens from [Affinity by Canva](https://www.affinity.studio/) to Unity (uGUI) so that they look the same as in Affinity:

| Affinity | Unity |
|---|---|
| ![A screen of a game in Affinity](docs/images/game-affinity.jpg) | ![The same screen as a Unity prefab](docs/images/game-unity.jpg) |

A screen of a game in development, drawn in Affinity at 3840×2160 over a picture of the game, and the prefab that Unity made of it. The
mean difference between the two is 0.61 of 255. The same prefab on screens of other proportions, without the picture of the game:

![On a phone, 2340×1080](docs/images/game-unity-phone.jpg) ![On a tablet, 1440×1080](docs/images/game-unity-tablet.jpg)

- **Text stays live** (`TextMeshProUGUI`): content, font, size, per-run colours, tracking, alignment, paragraph spacing, rotation, highlights and the stroke of letters (all since 1.2), shadow, glow, outline and linear gradients.
- **Decoration is baked by Affinity's own renderer**: frames, ornaments, glows, painted textures and anything with special blend modes. Baking is done from the vector source on every export, at the scale you choose.
- **Screens adapt to other resolutions**: elements are anchored to the edges, corners or middle of the screen by their position in the layout (or by layer name tags), and backgrounds cover the screen.
- **Buttons and bars** come out working when the designer tags them, with hover, pressed and disabled looks from the design (since 1.1).
- **Repeated groups** like slots and cards become instances of one nested prefab, also across screens (since 1.1).
- **Small textures**: the sprites of a screen share a compressed atlas, uniform middles are 9-sliced, and glows and gradients are stored smaller.
- **Hierarchy and positions** follow the document. Every element carries a stable id (`AffinityNode.id`) that survives re-exports.
- **Linear projects in URP** blend UI like Affinity does (in sRGB) with the included renderer feature.

[Русская версия](README.ru.md)

> **Status: 1.2.** Tested with Affinity 3.3.3 on Windows, and with Unity 6000.0 and 6000.3 in the built-in pipeline and URP 17.
> Nobody has tried it on macOS yet, and only Windows builds were run: on Android and WebGL only the texture formats were checked.

Not affiliated with Canva. Affinity is a trademark of Canva.

## Quick start

You need Affinity 3.3 or newer and Unity 6 (6000.0 or newer).

**1. Affinity**
1. Create the folder `AffinityExport` on your desktop. In **Settings → Scripting** turn on **Enable Affinity Scripting** and add this
   folder to the list under **File System access**.
2. Download `export-to-unity.afscript` from the [latest release](https://github.com/matbcontrol/affinity-ui-exporter/releases/latest). Open
   **Window → Scripting → Scripts Library**, click the list icon of a category, for example **Default**, and choose **Import Script...**
3. Open your design and click **Unity UI Exporter** in the Scripts Library. The first time Affinity asks whether you trust the
   script: **Trust & Run**.

**2. Unity**
1. **Window → Package Manager → + → Install package from git URL**:

   ```
   https://github.com/matbcontrol/affinity-ui-exporter.git?path=/unity/com.matbcontrol.affinity-ui-exporter#v1.3.0
   ```

   Or from [OpenUPM](https://openupm.com/packages/com.matbcontrol.affinity-ui-exporter/): `openupm add com.matbcontrol.affinity-ui-exporter`.
2. If the project has no TextMesh Pro resources yet: **Window → TextMeshPro → Import TMP Essential Resources**.
3. **Tools → Affinity UI Exporter → Import Bundle Folder...** and pick the folder that Affinity exported.
4. Select the font files of the design in the project and choose **Assets → Affinity UI Exporter → Create TMP Font Asset and Map
   Entry**.
5. Drag the new `<Screen>.prefab` under a Canvas. [Importing into Unity](#importing-into-unity) has the recommended canvas settings.

To look at a result without Affinity, import the **Demo Screens** sample from the Package Manager.

## How it works

1. A script runs inside Affinity (JavaScript SDK). It walks the layers, keeps text live, groups the
   remaining layers into z-ordered runs and asks Affinity to render each run to PNG. It writes a `.affui` file (JSON
   layout) next to the PNGs and stores a stable `unity.id` tag in each exported layer.
2. A Unity package imports the `.affui` file as a prefab (ScriptedImporter): `Image` for baked runs,
   `TextMeshProUGUI` for text, `RectTransform`s in the document's layout.
3. The `.affui` file keeps a regular `<Screen>.prefab` next to it in sync: objects are matched by their id, so re-exports
   update positions, sprites and texts while the programmers' work in a **Prefab Variant** stays where it was, even when
   the designer renames, reorders or regroups layers.

Details and the file format: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Exporting from Affinity

The exporter is a single script, `affinity/exporter/export-to-unity.js`.

**From Affinity's Scripts Library** (for designers): import `export-to-unity.afscript` once as in the [quick start](#quick-start). It
contains the script from `export-to-unity.js` and the permission to write files. To see what you run first, paste the `.js` file
instead: **Window → Scripting → Script Editor**, **New Script**, turn on **File System** under the gear next to **Run**, **Save As...**

Then open the document and run the script. A dialog asks for the export folder, the name, the artboards, the sprite scale
and the options; the choice is remembered in the document (save it to keep it). A summary is shown when the export is done.

With Affinity's MCP server enabled, a command adds the script to the library, with the permission to write files:

```
node tools/affinity-mcp.mjs save affinity/exporter/export-to-unity.js "Unity UI Exporter" "Exports screens for Unity"
```

Affinity does not overwrite a script in the library, it adds a second one with the same name. To update, delete the old entry first:
right click, **Delete Script...**

**From a terminal through Affinity's MCP server** (automation): enable **Settings → Model Context Protocol → Enable
Affinity MCP** and **Access files on your Desktop**, open the document, then:

```
node tools/affinity-mcp.mjs run affinity/exporter/export-to-unity.js --set exportName=Menu --set bakeScale=2
```

Runs through MCP show no dialog and can only write to the Desktop.

**Screens.** Every visible artboard of the current spread is a screen of its own, with coordinates relative to the
artboard; its fill becomes the bottom layer. A document without artboards is one screen (the whole spread). Layers on
the pasteboard outside artboards are not exported (the result lists them).

The output goes to `<export folder>/<name>/` (by default `Desktop/AffinityExport/<Document>/`), one pair per screen.
Pick a folder inside a Unity project's `Assets` and the screens import by themselves on every export:
- `<Screen>.affui`: layout (JSON);
- `<Screen>_assets~/`: baked PNGs, `_mock_*.png` (mock-up backgrounds) and, with **Export a preview image**, `_preview.png`
  (reference render of the whole screen). The folder name ends with `~`, so Unity does not import it on its own.

The exporter writes `unity.id` tags into the layers, so the document becomes modified. **Save it** to keep the ids.

All fonts of the document must be installed on the machine that exports. When a font is missing, Affinity silently
draws a substitute, and the preview and any baked text use the wrong font. The exporter checks this: its result lists
`missingFonts`, and the `.affui` report contains an error that Unity shows on import.

Options (the dialog, `--set key=value`, or `CONFIG` at the top of the script): `outputFolder`, `exportName` (folder
name, and the screen name of a document without artboards), `artboards` (names of the artboards to export; all by
default), `bakeScale` (sprite pixels per document pixel, 0.5 to 4), `writeIds`, `autoAnchors`, `exportPreview`, `onlySelected`, `documentTitle`, `dialog`.

A screen of 3840×2160 with many effects takes about a minute, most of it in Affinity rendering the sprites. `_preview.png` renders
the whole screen once more, about a fifth of that time, and Unity does not use it, so it is off by default. Turn on **Export a
preview image** to compare Unity with Affinity.

To change a part of a screen, select its layers and turn on **Render only the selected layers again** (`onlySelected`). The
sprites of these layers, and of the layers inside and around them, are rendered again; the others come from the last export into
the same folder, which lists them in `<Screen>_assets~/_sprites.json`. A new layer, a layer of another size, a layer without a
`unity.id` tag and a moved picture of the whole screen are rendered anyway, and a moved sprite gets its new place. A change that
keeps the size, like another colour, is not noticed, so select every layer you changed. On the screen above, a new picture of one
card took 16 s instead of 35 to 57 s, and an export with nothing selected 5 s.

Layers with Overlay-like blend modes are rendered as the whole screen with the other layers hidden for a moment, so the
document background must be transparent (document setup); the exporter reports it when it is not. Glows with a blend mode are
also switched off and on again during the export. These changes are undone at once, so your own steps stay in the undo history, and your
selection stays, too (since 1.2; before, each change was a step). New ids and changed settings of the dialog are one step each, and after an export there can be one
step "Set current selection" or "Clear selection", which changes nothing. When the history is full, every change pushes out its oldest step.

### Layer name tags

| Tag | Effect |
|---|---|
| `[mock]` | not exported (mock-up, reference) |
| `[bake]` | baked even if it is text |
| `[live]` | text stays live even if TextMeshPro cannot reproduce its effects |
| `[split]` | on a group: every layer in it becomes an object of its own (inventory slots, rows of buttons) |
| `[anchor:top-left]`, `[anchor:right]`, `[anchor:bottom]`, `[anchor:center]`, ... | anchored to this corner, edge or the middle of its parent |
| `[stretch]`, `[stretch:x]`, `[stretch:y]` | keeps its margins to both sides and changes its size with the parent |
| `[9slice:24]`, `[9slice:24,16]`, `[9slice:8,16,24,16]` | own sprite with these borders, in document pixels from the edges of the shape (all sides; horizontal and vertical; left, top, right, bottom) |
| `[9slice]`, `[9slice:off]` | own sprite with borders found automatically; own sprite that is never sliced |
| `[prefab]`, `[prefab:Name]`, `[prefab:Name,main]` | on repeated groups: instances of one prefab, see [Repeated groups as nested prefabs](#repeated-groups-as-nested-prefabs) (since 1.1) |
| `[button]` | on a group or a single layer: a button, see [Buttons and bars](#buttons-and-bars) (since 1.1) |
| `[normal]`, `[hover]`, `[pressed]`, `[selected]`, `[disabled]` | on layers directly inside a `[button]` group: its states |
| `[fill:left]`, `[fill:right]`, `[fill:top]`, `[fill:bottom]`, `[fill:radial]` | a bar that grows from this side, or a timer that turns clockwise from the top; `[fill:left,70%]` sets the first value (since 1.1) |

Automatic rules:
- the painted scene behind the UI is a mock-up and not exported: full-screen pictures and effects (fog, light, darkening)
  from the bottom up, and everything an opaque full-screen picture hides, such as an older version of the UI. The report
  lists these layers; tag one `[bake]` to keep it. Unity gets the scene as one picture for alignment checks. A fill layer on top of the
  scene belongs to the UI: it darkens the game behind a window (since 1.2);
- text with effects TextMeshPro cannot reproduce (inner shadow, inner glow, gradients that are not linear, a gradient over
  parts of different colours, a non-normal blend mode) is baked;
- groups with masks, adjustments or effects are baked whole; the report says when they contained text;
- other groups without live text become one sprite, unless they contain Add, Screen or Multiply layers, which have to blend
  with what is below the group;
- outer glows and shadows with the blend mode Screen or Add become an image of their own right below their layer ("Icon glow"),
  so they light up whatever the game draws there. To move a layer and its glow together, group it in Affinity and tag the
  group `[split]`. Outer glows and shadows with other blend modes, and those of live text, get the colour they have over the
  design.

### Buttons and bars

New in 1.1, both the script and the package.

**Buttons.** Tag a group `[button]` and the prefab gets a Unity `Button` that reacts to the shape of its background, without the
shadow. Put other looks next to the background, in layers tagged `[hover]`, `[pressed]`, `[selected]` or `[disabled]`. They can stay
hidden in the design. Unity swaps the sprite of the background for them, and the label stays above:
- a layer that covers most of the background replaces it, like a darker or lower version for `[pressed]`;
- a smaller one, like a light for `[hover]`, is drawn together with the background.

The background is the lowest layer of the group; tag another one `[normal]` to choose it. Without states the button has Unity's
colour tint. The scene needs an **EventSystem**, as for every uGUI button.

**Bars and timers.** Tag the layer that shows the value, for example `HP [fill:left]` or `Cooldown [fill:radial]`, and draw it full.
When the design should show a half empty bar, hide the full layer, and tag the one you see `[mock]`. In code set the value from 0 to 1:

```csharp
hpBar.GetComponent<AffinityFill>().value = hp / maxHp;
```

`AffinityFill` sits next to a filled `Image`. It counts from the edges of the shape, so a glow around the bar does not shift the value.
It can be animated, too.

### Repeated groups as nested prefabs

New in 1.1. Tag the groups that repeat, like the slots of an inventory or the cards of a shop: `Slot 1 [prefab]`, `Slot 2 [prefab]`, ... Their
common name is the name of the prefab; write `[prefab:Slot]` when the groups have other names. Groups with the same name are instances
of `Components/Slot.prefab` next to the screens, on all artboards of the document.

- The first group in the document defines the prefab, or the one tagged `[prefab:Slot,main]`. The others only store what differs: texts,
  pictures, positions, hidden layers.
- Every layer directly in the group becomes an object, so that all instances have the same parts. Put decoration that belongs together
  into a group inside.
- Hidden layers are exported as inactive objects. A check mark or a lock can be hidden in most slots and visible in one.
- All groups need the same layers in the same order. One that has others becomes plain objects, and Unity says so on import.

Programmers add scripts and objects to `Components/Slot.prefab`, and all instances have them. New exports keep them, also when the designer
deletes the first group. Pictures, texts and layout of that prefab come from the design; change them in a variant of the screen.

### Screens of other sizes and proportions

Affinity does not let scripts read layer constraints, so the exporter infers anchors from the layout:

- an element close to an edge or a corner stays there; everything else belongs to the composition in the middle;
- elements that overlap or stand next to each other move together: a badge stays on its panel, a row of cards keeps its
  spacing; lights and shadows (Add, Screen, Multiply) follow what they lie on;
- backgrounds keep their proportions and cover the screen; bars as wide or high as the screen stretch;
- a group that is spread over the screen with a large empty area inside (a HUD) stretches, and its content is anchored within it;
- artboards of the largest size in the document are full screens and stretch to their parent in Unity. Smaller artboards
  are popups and widgets that keep their size (add `[stretch]` to the artboard's name to change that).

Decoration that belongs to different places becomes separate sprites. When the result is not what you want, tag the layer
or its group: a tag on an element also applies to its untagged neighbours. Tags work at the top level of a screen and inside
groups that stretch; other groups move as one piece. The option `autoAnchors` (**Anchor elements by their position**)
turns the inference off; then only tagged elements are anchored, the rest to the top-left corner.

A layer with an Overlay-like blend mode has to be baked together with what is below it. If that includes the screen's
background, the sprite stays in the middle and the background alone is exported a second time to cover the rest.

### 9-slice

Panels, buttons and lines usually have a middle where all columns or rows look the same. The importer finds it, cuts it out
of the texture and draws the sprite as a sliced `Image`: a 1040×200 panel becomes a 76×76 texture, looks the same at the
design size, and keeps its corners when it stretches with the screen or a programmer resizes it. Sprites whose uniform
middle takes less than half of both axes (icons, painted art) stay whole.

Use a tag on the panel's layer when that is not enough:
- `[9slice:24]` for panels with a gradient or a texture in the middle. The borders count from the shape itself, without its
  shadow or glow, so for a rounded rectangle the corner radius is the right value;
- `[9slice]` when the panel would otherwise be baked together with the decoration on it: the tag gives it its own sprite;
- `[9slice:off]` when the sprite should scale as a picture.

Inside a button or window group, the tag belongs on the background layer. The automatic part can be turned off per file
in the `.affui` import settings (**Slice Uniform Sprites**).

## Importing into Unity

Requirements: Unity 6000.0 or newer, `com.unity.ugui` 2.0 (TextMesh Pro included).

1. Install the package: **Window → Package Manager → + → Install package from git URL** with
   `https://github.com/matbcontrol/affinity-ui-exporter.git?path=/unity/com.matbcontrol.affinity-ui-exporter#v1.3.0`
   (the version of the exporter you use; without `#v...` you get the newest, unreleased state)
   (or **Install package from disk** and pick `package.json`).
2. Import TextMesh Pro's essential resources if the project has not done it yet.
3. **Tools → Affinity UI Exporter → Import Bundle Folder...** and pick the export folder. It is copied to
   `Assets/AffinityUI/<Document>/`; each `<Screen>.affui` gets a `<Screen>.prefab` next to it.
4. Put the prefab under a Canvas with a `CanvasScaler` (Scale With Screen Size, reference resolution = document size,
   Screen Match Mode **Expand** so that nothing is cut off on other proportions). Full screens stretch to their parent, so a
   safe-area panel between the canvas and the prefab works as usual.
5. Fonts: add the TTF/OTF files to the project, select them and choose
   **Assets → Affinity UI Exporter → Create TMP Font Asset and Map Entry**. This creates a dynamic SDF font asset named
   after the font's PostScript name, registers it in the Font Map (`Assets/AffinityUI/AffinityFontMap.asset`), links the
   weights of each family (so a bold word inside regular text uses the real bold font) and reimports all `.affui` files. Without a map entry the importer looks for a TMP font asset by PostScript name, then by
   family, and otherwise falls back with a warning.
6. Write logic in a **Prefab Variant** of `<Screen>.prefab`. Find elements from code by `AffinityNode.id`. Text of one style
   keeps its look when code sets `text`: font, size, colour, tracking and gradient are properties of the object, and tags
   are only used for parts of another style.

### Re-exports and Prefab Variants

Every import of a `.affui` updates `<Screen>.prefab` in place, matching objects by `AffinityNode.id` (the `unity.id` tag the
exporter keeps in each Affinity layer):

- **Updated from the design:** object names, order and parents, `RectTransform` layout, and the `Image`,
  `TextMeshProUGUI`, `CanvasGroup`, `AffinityCover`, `AffinityTextGradient`, `AffinityTextHighlight` and `AffinityFill` components, and the target and the sprites of a
  `Button`. New layers are added; removed layers are deleted with everything under them.
- **Kept:** everything in Prefab Variants (property overrides, added components and children, active state), and
  components or children added to the base prefab itself. Listeners, colours, navigation and **Interactable** of a `Button` are yours
  in both.

Overrides survive renamed, reordered and regrouped layers because ids do not change. Copying a layer in Affinity
gives the copy a new id on the next export. The package tests check this with a variant and a modified re-export.

### Demo Screens sample

**Window → Package Manager → Unity UI Exporter for Affinity → Samples → Demo Screens → Import** copies an exported demo
document (two artboards: a screen and a popup) into the project and creates a prefab for each. It was made with
`affinity/samples/create-demo-screen.js`, which
builds the same document in Affinity (font: Roboto), so you can also try the whole round trip yourself.

### Textures

All sprites of a screen are packed into one atlas (more when they do not fit), so neighbouring images with the same blend mode can
share a batch. The settings are in the Inspector of the `.affui` file:

| Setting | Default | What it does |
|---|---|---|
| **Compression** | High Quality | Desktop: BC7. Mobile: ASTC 4x4, or ETC2 when that is the format in **Player Settings → Texture compression format**. WebGL: DXT5 or ASTC, as in the build settings. Normal Quality is DXT5 or ASTC 6x6 |
| **Pack Atlas** | on | off: a texture per sprite |
| **Max Atlas Size** | 4096 | larger screens get several atlases, larger sprites a texture of their own |
| **Reduce Smooth Sprites** | on | glows, soft shadows and gradients are stored at a half to an eighth of their size when the difference stays within 2/255 |

To change the defaults for a project, add a preset of the importer to the **Preset Manager**.

Two 3840×2160 screens as examples, sizes in the player:

| | Uncompressed sprites | Atlas, BC7 | Exported at 0.5x |
|---|---|---|---|
| Choice screen with painted cards | 32 MB | 6.3 MB | 1.6 MB |
| Battle HUD | 5.5 MB | 1.3 MB | 0.4 MB |

Export at **0.5x** (the sprite scale in the dialog) when a 4K design is for a game that runs at 1080p: Affinity renders the
sprites at that size from the original layers.

The mock-up picture is only drawn in the editor, and prefabs do not reference it, so it is not part of builds. Keep the
`.affui` files themselves out of `Resources` folders: Unity would include everything in them. Put the prefab or its variant
there instead.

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
- Stretched sprites without a uniform middle are distorted on other proportions, unless they have a `[9slice:...]` tag.
- Sliced sprites expect the canvas' **Reference Pixels Per Unit** to be 100 (Unity's default); other values scale the borders.
- Vector shapes are baked to sprites (at `bakeScale`), not rebuilt as live vectors.
- Skewed and mirrored text becomes a sprite. Up to 1.1 it was exported straight, and so was rotated text.
- Very large live text has slightly rounded corners, like all TextMesh Pro text; tag a decorative title `[bake]` to keep it exact.
- Add layers over bright areas come out a little brighter than in Affinity, which limits the sum before it applies the
  opacity. GPU blending cannot do that.
- The glow of live text is narrower than in Affinity, because TextMesh Pro only draws it near the letters. Its strength there is
  the same.
- Text with tracking is drawn without kerning (TextMesh Pro drops the tracking between kerned letters of dynamic fonts).
- TextMesh Pro draws no ligatures ("ffi", "fl"), so a line with one in Affinity ends up slightly different in Unity.
- Different font families inside one text layer are drawn with the first run's font (weights and italics of the same family are fine).
- Frames that justify their text vertically keep its lines together at the top, and the report says so. The other vertical alignments work
  (since 1.2).
- Justified text can wrap at another word, because TextMesh Pro squeezes a line by up to 5% to fit one more.
- Outlines, strokes and shadows of live text grow with the letters. In a text with several font sizes they are right for the average letter.
- Text with a stroke on some of its letters, or with a stroke and an outline effect, becomes a sprite.
- A paragraph that has several font sizes and is too long for one line can have slightly larger distances between its lines.
- URP gamma UI: Screen and Multiply directly over the 3D scene (with no UI background under them) are approximated;
  scene HDR values under the UI are clamped to 1; other UI shaders blend in linear space inside the buffer.
- Tested on Windows only. Please tell how it works on macOS.

## Contributing

Reports of screens that look different in Unity are the most useful help. [CONTRIBUTING.md](CONTRIBUTING.md) explains how the
repository is organised, how to run the tests and how to compare a screen with Affinity's own render.

## License

MIT, see [LICENSE](LICENSE). `TMP_SDF_Affinity.shader` is derived from TextMesh Pro and is covered by the Unity
Companion License, see [THIRD-PARTY-NOTICES.md](unity/com.matbcontrol.affinity-ui-exporter/THIRD-PARTY-NOTICES.md).
