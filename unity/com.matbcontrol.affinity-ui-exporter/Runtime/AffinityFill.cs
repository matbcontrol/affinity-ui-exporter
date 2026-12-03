using UnityEngine;
using UnityEngine.UI;

namespace AffinityUIExporter
{
    /// <summary>A bar or a timer from a layer with a [fill:...] tag. Set <see cref="value"/> from 0 to 1. It is the part of the
    /// shape that is visible: the sprite is larger when the bar has a glow or a shadow, so <c>Image.fillAmount</c> would be
    /// a little off.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Image))]
    public sealed class AffinityFill : MonoBehaviour
    {
        [Tooltip("How full the bar is.")]
        [SerializeField, Range(0f, 1f)] private float _value = 1f;

        [Tooltip("Where the shape starts and ends in the sprite, as fill amounts.")]
        [SerializeField] private Vector2 _shape = new Vector2(0f, 1f);

        private Image _image;

        public float value
        {
            get => _value;
            set
            {
                _value = Mathf.Clamp01(value);
                Apply();
            }
        }

        /// <summary>Called by the importer. start, end: the edges of the shape in the sprite, as fill amounts.</summary>
        public void SetShape(float start, float end, float initialValue)
        {
            _shape = new Vector2(start, end);
            value = initialValue;
        }

        private void OnEnable() => Apply();

        private void OnValidate() => Apply();

        private void OnDidApplyAnimationProperties() => Apply(); // an animation clip changes the field, not the property

        private void Apply()
        {
            if (_image == null && !TryGetComponent(out _image)) return;
            // empty and full also hide and show what reaches beyond the shape
            _image.fillAmount = _value <= 0f ? 0f : _value >= 1f ? 1f : Mathf.Lerp(_shape.x, _shape.y, _value);
        }
    }
}
