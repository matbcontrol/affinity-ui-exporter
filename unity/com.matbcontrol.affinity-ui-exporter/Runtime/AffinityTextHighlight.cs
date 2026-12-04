using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace AffinityUIExporter
{
    /// <summary>Draws the highlights of a TextMeshPro text (its mark tags) behind the letters, as Affinity does. TextMeshPro
    /// itself draws them on top of the letters and half transparent. Works for texts from code as well, and puts underlines and
    /// strikethroughs behind the letters, too.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Text))]
    public sealed class AffinityTextHighlight : MonoBehaviour
    {
        private TMP_Text _text;
        private readonly List<int> _triangles = new List<int>();

        private void OnEnable()
        {
            _text = GetComponent<TMP_Text>();
            _text.OnPreRenderText += DrawLettersLast;
            _text.SetVerticesDirty();
        }

        private void OnDisable()
        {
            if (_text == null) return;
            _text.OnPreRenderText -= DrawLettersLast;
            // TextMeshPro only writes triangles when a mesh gets another size
            if (_text.textInfo != null)
                foreach (var mesh in _text.textInfo.meshInfo)
                    if (mesh.mesh != null && mesh.triangles != null) mesh.mesh.triangles = mesh.triangles;
            _text.SetVerticesDirty();
        }

        // The quads of the letters come first in a mesh, those of highlights and lines after them. Only the order in which they
        // are drawn changes, so characterInfo[i].vertexIndex stays right for other scripts.
        private void DrawLettersLast(TMP_TextInfo info)
        {
            for (int m = 0; m < info.materialCount && m < info.meshInfo.Length; m++)
            {
                var mesh = info.meshInfo[m];
                if (mesh.mesh == null || mesh.triangles == null) continue;
                int letters = 0; // triangle indices of the letters
                for (int i = 0; i < info.characterCount; i++)
                {
                    var character = info.characterInfo[i];
                    if (character.isVisible && character.materialReferenceIndex == m) letters = Mathf.Max(letters, (character.vertexIndex / 4 + 1) * 6);
                }
                if (letters >= mesh.triangles.Length) continue;
                // TextMeshPro gives highlights no scale for the distance field, so the shader draws them with half of their opacity
                for (int v = letters / 6 * 4; v < mesh.uvs0.Length; v++) if (mesh.uvs0[v].w == 0f) mesh.uvs0[v].w = 1f;
                _triangles.Clear();
                for (int i = letters; i < mesh.triangles.Length; i++) _triangles.Add(mesh.triangles[i]);
                for (int i = 0; i < letters; i++) _triangles.Add(mesh.triangles[i]);
                mesh.mesh.SetTriangles(_triangles, 0, false);
            }
        }
    }
}
