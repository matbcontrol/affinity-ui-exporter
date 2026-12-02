using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace AffinityUIExporter.Editor
{
    /// <summary>Maps Affinity font PostScript names (e.g. "PTSans-NarrowBold") to TextMeshPro font assets.
    /// Any number of maps may exist in the project; the importer reads all of them.</summary>
    [CreateAssetMenu(menuName = "Affinity UI Exporter/Font Map", fileName = "AffinityFontMap")]
    public sealed class AffuiFontMap : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public string postScriptName;
            public TMP_FontAsset font;
        }

        public List<Entry> entries = new List<Entry>();
        [Tooltip("Used when a font is not mapped and no TMP font asset with a matching name exists.")]
        public TMP_FontAsset fallback;
    }
}
