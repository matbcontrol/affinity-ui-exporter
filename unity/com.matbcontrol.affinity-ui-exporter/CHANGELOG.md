# Changelog

## [0.1.0] - unreleased

First version.

- `.affui` importer (ScriptedImporter): uGUI prefab with baked sprites (`Image`) and live `TextMeshProUGUI` text,
  stable ids in `AffinityNode`, Add / Screen / Multiply blend modes, text shadow / glow / outline via TMP materials,
  paragraph spacing and first-baseline placement like Affinity.
- Font Map asset and **Assets > Affinity UI Exporter > Create TMP Font Asset and Map Entry**.
- **Tools > Affinity UI Exporter > Import Bundle Folder...**
- URP: `AffinityGammaUIFeature` blends UI in gamma space in Linear projects, single camera and camera stacks;
  **Tools > Affinity UI Exporter > Set Up Gamma UI for URP**.
