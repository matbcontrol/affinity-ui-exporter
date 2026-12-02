using UnityEngine;

namespace AffinityUIExporter.Editor
{
    /// <summary>Main object of an imported .affui file. The usable result is the prefab next to it
    /// (<see cref="prefabPath"/>), which <see cref="AffuiPrefabSync"/> creates and keeps in sync with the design.
    /// The .affui also holds the sprites, materials and the generated layout ("template") the prefab uses.</summary>
    public sealed class AffuiScreen : ScriptableObject
    {
        public string screenName;
        public Vector2 size;
        public string prefabPath;
    }
}
