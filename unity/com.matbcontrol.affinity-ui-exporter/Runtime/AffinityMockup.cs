using UnityEngine;
using UnityEngine.UI;

namespace AffinityUIExporter
{
    /// <summary>Shows the mock-up background from Affinity in the editor, for alignment checks. It only knows the name of the
    /// picture: a reference would pull the full-screen texture into every build that contains the prefab (the EditorOnly
    /// tag only removes objects from scenes). In a build it draws nothing.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class AffinityMockup : MaskableGraphic
    {
        [Tooltip("GUID of the .affui file that contains the picture.")]
        [SerializeField] private string assetGuid;

        [SerializeField] private string textureName;

        public void SetPicture(string guid, string texture)
        {
            assetGuid = guid;
            textureName = texture;
            SetAllDirty();
        }

#if UNITY_EDITOR
        private Texture _texture;

        public override Texture mainTexture
        {
            get
            {
                if (_texture == null && !string.IsNullOrEmpty(assetGuid))
                    foreach (var asset in UnityEditor.AssetDatabase.LoadAllAssetsAtPath(UnityEditor.AssetDatabase.GUIDToAssetPath(assetGuid)))
                        if (asset is Texture texture && texture.name == textureName) _texture = texture;
                return _texture != null ? _texture : s_WhiteTexture;
            }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            if (mainTexture == s_WhiteTexture) vh.Clear();
            else base.OnPopulateMesh(vh);
        }
#else
        protected override void OnPopulateMesh(VertexHelper vh) => vh.Clear();
#endif
    }
}
