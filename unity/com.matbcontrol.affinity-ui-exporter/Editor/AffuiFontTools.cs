using System;
using System.IO;
using System.Linq;
using System.Text;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace AffinityUIExporter.Editor
{
    /// <summary>Creates TextMeshPro SDF font assets from TTF/OTF fonts and registers them in an
    /// Affinity Font Map under the font's PostScript name, which is the key the exporter writes.</summary>
    public static class AffuiFontTools
    {
        public const string DefaultMapPath = "Assets/AffinityUI/AffinityFontMap.asset";

        private const string MenuPath = "Assets/Affinity UI Exporter/Create TMP Font Asset and Map Entry";

        [MenuItem(MenuPath, true)]
        private static bool ValidateCreateFromSelection() => Selection.objects.OfType<Font>().Any();

        [MenuItem(MenuPath)]
        private static void CreateFromSelection()
        {
            var created = Selection.objects.OfType<Font>().Select(CreateFontAsset).Where(f => f != null).ToArray();
            ReimportBundles();
            if (created.Length > 0) Selection.objects = created.Cast<UnityEngine.Object>().ToArray();
        }

        /// <summary>Creates (or reuses) font assets and map entries for every font under <paramref name="folder"/>,
        /// then reimports all .affui files. Returns the number of fonts registered.</summary>
        public static int CreateFontAssetsIn(string folder)
        {
            int count = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:Font", new[] { folder }))
            {
                var font = AssetDatabase.LoadAssetAtPath<Font>(AssetDatabase.GUIDToAssetPath(guid));
                if (font != null && CreateFontAsset(font) != null) count++;
            }
            ReimportBundles();
            return count;
        }

        /// <summary>Creates a dynamic SDF font asset "&lt;PostScriptName&gt; SDF" next to the font (or reuses an
        /// existing one) and maps the PostScript name to it.</summary>
        public static TMP_FontAsset CreateFontAsset(Font font)
        {
            string fontPath = AssetDatabase.GetAssetPath(font);
            string ps = ReadPostScriptName(fontPath) ?? font.name;
            string dir = Path.GetDirectoryName(fontPath).Replace('\\', '/');
            string assetPath = $"{dir}/{ps} SDF.asset";

            var fontAsset = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath);
            if (fontAsset == null)
            {
                fontAsset = TMP_FontAsset.CreateFontAsset(font, 90, 9, GlyphRenderMode.SDFAA, 1024, 1024, AtlasPopulationMode.Dynamic, true);
                if (fontAsset == null)
                {
                    Debug.LogError($"[Affinity UI] TextMeshPro could not load font '{fontPath}'.");
                    return null;
                }
                fontAsset.name = ps + " SDF";
                AssetDatabase.CreateAsset(fontAsset, assetPath);
                var atlas = fontAsset.atlasTextures[0];
                atlas.name = ps + " SDF Atlas";
                AssetDatabase.AddObjectToAsset(atlas, fontAsset);
                var material = fontAsset.material;
                material.name = ps + " SDF Material";
                AssetDatabase.AddObjectToAsset(material, fontAsset);
                EditorUtility.SetDirty(fontAsset);
                AssetDatabase.SaveAssets();
                Debug.Log($"[Affinity UI] Created {assetPath}");
            }

            Register(ps, fontAsset);
            return fontAsset;
        }

        /// <summary>Adds or updates the entry for <paramref name="postScriptName"/> in the first Font Map
        /// of the project, creating <see cref="DefaultMapPath"/> when there is none.</summary>
        public static void Register(string postScriptName, TMP_FontAsset fontAsset)
        {
            var map = AssetDatabase.FindAssets("t:" + nameof(AffuiFontMap))
                .Select(g => AssetDatabase.LoadAssetAtPath<AffuiFontMap>(AssetDatabase.GUIDToAssetPath(g)))
                .FirstOrDefault(m => m != null);
            if (map == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DefaultMapPath));
                map = ScriptableObject.CreateInstance<AffuiFontMap>();
                AssetDatabase.CreateAsset(map, DefaultMapPath);
            }

            var entry = map.entries.FirstOrDefault(e => string.Equals(e.postScriptName, postScriptName, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                entry = new AffuiFontMap.Entry { postScriptName = postScriptName };
                map.entries.Add(entry);
            }
            if (entry.font == fontAsset) return;
            entry.font = fontAsset;
            EditorUtility.SetDirty(map);
            AssetDatabase.SaveAssets();
        }

        public static void ReimportBundles()
        {
            foreach (string path in AssetDatabase.GetAllAssetPaths().Where(p => p.EndsWith(".affui", StringComparison.OrdinalIgnoreCase)))
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }

        /// <summary>Reads the PostScript name (name ID 6) from a TrueType/OpenType file; null if unavailable.</summary>
        public static string ReadPostScriptName(string path)
        {
            try
            {
                byte[] b = File.ReadAllBytes(path);
                int U16(int o) => (b[o] << 8) | b[o + 1];
                int U32(int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];

                int tables = U16(4), name = -1;
                for (int i = 0; i < tables; i++)
                {
                    int rec = 12 + i * 16;
                    if (b[rec] == 'n' && b[rec + 1] == 'a' && b[rec + 2] == 'm' && b[rec + 3] == 'e') name = U32(rec + 8);
                }
                if (name < 0) return null;

                int count = U16(name + 2), strings = name + U16(name + 4);
                string mac = null;
                for (int i = 0; i < count; i++)
                {
                    int r = name + 6 + i * 12;
                    int platform = U16(r), nameId = U16(r + 6), len = U16(r + 8), off = strings + U16(r + 10);
                    if (nameId != 6) continue;
                    if (platform == 3 || platform == 0) return Encoding.BigEndianUnicode.GetString(b, off, len);
                    if (platform == 1) mac = Encoding.ASCII.GetString(b, off, len);
                }
                return mac;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
