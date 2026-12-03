# Third-party notices

This package is licensed under the MIT License (see `LICENSE.md`), except for the file listed below.

## TextMesh Pro shader

`Runtime/Shaders/TMP_SDF_Affinity.shader` is derived from the "TextMeshPro/Mobile/Distance Field" shader of
TextMesh Pro, part of the Unity UI package (`com.unity.ugui`).

TextMesh Pro / uGUI copyright © Unity Technologies ApS. Licensed under the Unity Companion License for
Unity-dependent projects: https://unity.com/legal/licenses/unity-companion-license

Changes: the shader is renamed to "Affinity UI Exporter/TMP SDF", declares the material properties it uses inline
instead of including `TMPro_Properties.cginc`, re-encodes its input colours to sRGB when the global
`_AffinityUIGamma` is 1 (set by `AffinityGammaUIFeature`), and can colour the letters with a gradient from a ramp texture (keyword
`AFFINITY_GRADIENT`, set up by `AffinityTextGradient`).
