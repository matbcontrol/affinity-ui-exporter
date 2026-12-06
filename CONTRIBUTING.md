# Contributing

## Reporting a difference

Open an issue with a picture from Affinity next to one from Unity, the layers involved (type, effects, blend modes, name tags) and
the versions you use. Issues are public: if you may not show the design, build a small document with the same problem. The
report at the end of the `.affui` file lists what the exporter decided about the layers.

## What is where

| Path | What it is |
|---|---|
| `affinity/exporter/export-to-unity.js` | the exporter, one file that runs inside Affinity |
| `affinity/exporter/export-to-unity.afscript` | the same script as a file for Affinity's Scripts Library, made by Affinity for every release |
| `affinity/samples/create-demo-screen.js` | creates the demo document that the sample and the tests are made from |
| `unity/com.matbcontrol.affinity-ui-exporter/` | the Unity package: `.affui` importer, shaders, font tools, URP feature, sample and EditMode tests |
| `unity/harness/` | editor scripts for test projects: render a bundle to PNG, check an installation |
| `tools/` | Node scripts without dependencies (Node 22.15 or newer) |
| `docs/ARCHITECTURE.md` | how the exporter and the importer decide, and the file format |

## Checks

These need neither Affinity nor Unity, and GitHub runs them for every pull request:

```
node tools/check-repo.mjs
node tools/test-anchors.mjs
```

`test-anchors.mjs` tests the pure rules of the exporter, the block between `// <anchors>` and `// </anchors>`. Rules that can be
written without SDK calls belong there.

The Unity package is checked in an empty project: install it, import the sample like a new user, run the EditMode tests. Please
run it with the oldest supported version and a current one:

```
node tools/unity-check.mjs 6000.0.64f1 6000.3.23f1
```

To work on the package, add it to a project with **Install package from disk** and to `testables` in the project's
`Packages/manifest.json`:

```json
"testables": [ "com.matbcontrol.affinity-ui-exporter" ]
```

The tests are then in **Window → General → Test Runner → EditMode**. The project needs TextMesh Pro's essential resources.

## Trying the exporter

Turn on **Settings → Model Context Protocol → Enable Affinity MCP** and **Access files on your Desktop** in Affinity. Then scripts run
from a terminal, without pasting them into the editor:

```
node tools/affinity-mcp.mjs run affinity/samples/create-demo-screen.js
node tools/affinity-mcp.mjs run affinity/exporter/export-to-unity.js --set exportName=Demo --set writeIds=false --set exportPreview=true
```

With `writeIds=false` the document gets no id tags. `node tools/affinity-mcp.mjs docs <folder> preamble` saves a page of the SDK documentation,
which must not be added to this repository.

## Comparing with Affinity

An export with `--set exportPreview=true` (**Export a preview image** in the dialog) contains `_preview.png`, Affinity's own render of the screen. The harness renders the imported prefab at the same size.
Copy `unity/harness/*.cs` into `Assets/Editor` of a test project with the package and URP (`AffuiUrpHarness.cs` needs it), and run:

```
<Unity> -batchmode -projectPath <project> -executeMethod AffuiTestHarness.Setup -logFile setup.log
<Unity> -batchmode -projectPath <project> -executeMethod AffuiTestHarness.Run -affuiBundle <export folder> -affuiOut <output folder> -affuiFonts Assets/Fonts -logFile run.log
node tools/png-compare.mjs <export folder>/<Screen>_assets~/_preview.png <output folder>/<Screen>_with_mock.png out/cmp 0.25
```

`Setup` imports TextMesh Pro's resources and is needed once. `-affuiFonts` is a folder with the fonts of the design. Other options:
`-affuiLinear`, `-affuiUrp off|gamma`, `-affuiSizes 2340x1080,1440x1080`, `-affuiStates` (all buttons in each of their states). `png-compare.mjs` prints the mean difference and writes a picture of it.
Please compare before and after a change of the exporter, the importer or the shaders. On the demo screens the mean difference is about
1.5 of 255.

## Changing the sample

The sample is an export of the document that `create-demo-screen.js` makes. After a change of the document or of what the exporter
writes, run both scripts as above and replace the content of
`unity/com.matbcontrol.affinity-ui-exporter/Samples~/Demo`.

## Releasing

1. Set the version in `package.json`, in the first line and the `generator` of the exporter, in the git URLs of both READMEs, and in
   `CHANGELOG.md` with the date.
2. Make `export-to-unity.afscript` from the new exporter. In Affinity open **Window → Scripting → Script Editor**, **New Script**, paste
   `export-to-unity.js`, turn on only **File System** under the gear, and save it as "Unity UI Exporter" with the version in the
   description. Then right click it in the Scripts Library, **Export Script...**, and replace the file in `affinity/exporter`.
3. `node tools/check-repo.mjs --tag v<version>` tells what is missing, also when the script in the file is an older one.
4. Run `unity-check.mjs`, and export and compare the demo document.
5. Push the tag `v<version>`. GitHub then prepares a draft release with both files attached. Read it and publish it.

## Licence

Contributions are released under the [MIT licence](LICENSE) of the project.
