using TMPro;
using UnityEngine;

namespace AffinityUIExporter
{
    /// <summary>Draws a TextMeshPro text with a gradient from Affinity. The colours are in the text's material (a ramp
    /// texture of the "Affinity UI Exporter/TMP SDF" shader); this component tells the shader where on the ramp every
    /// vertex lies. The gradient belongs to the RectTransform, so it stays in place when code changes the text.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(TMP_Text))]
    public sealed class AffinityTextGradient : MonoBehaviour
    {
        [Tooltip("Where the gradient starts, from the rect's top-left corner, Y down.")]
        public Vector2 from;

        [Tooltip("Where the gradient ends, from the rect's top-left corner, Y down.")]
        public Vector2 to = new Vector2(0f, 100f);

        private TMP_Text _text;

        private void OnEnable()
        {
            _text = GetComponent<TMP_Text>();
            _text.OnPreRenderText += WriteRampPositions;
            _text.SetVerticesDirty();
        }

        private void OnDisable()
        {
            if (_text == null) return;
            _text.OnPreRenderText -= WriteRampPositions;
            _text.SetVerticesDirty();
        }

        // after changes from code or in the Inspector
        public void SetDirty()
        {
            if (_text != null) _text.SetVerticesDirty();
        }

        private void OnValidate() => SetDirty();

        private void WriteRampPositions(TMP_TextInfo info)
        {
            var rect = _text.rectTransform.rect;
            var start = new Vector2(rect.xMin + from.x, rect.yMax - from.y);
            var axis = new Vector2(to.x - from.x, from.y - to.y);
            float length = axis.sqrMagnitude;
            axis = length > 1e-6f ? axis / length : Vector2.zero;

            for (int i = 0; i < info.characterCount; i++)
            {
                var character = info.characterInfo[i];
                if (!character.isVisible) continue;
                var mesh = info.meshInfo[character.materialReferenceIndex];
                for (int v = character.vertexIndex; v < character.vertexIndex + 4; v++)
                    mesh.uvs2[v] = new Vector2(Vector2.Dot((Vector2)mesh.vertices[v] - start, axis), 0f);
            }
        }
    }
}
