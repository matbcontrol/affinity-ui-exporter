using UnityEngine;

namespace AffinityUIExporter
{
    /// <summary>Keeps a background covering its parent when the parent has other proportions than the design: the element
    /// is scaled uniformly around the parent's centre, as little as needed to leave no gaps, and what sticks out is cut
    /// off by the screen. At the design size (or the same proportions) the layout is the one from Affinity. Several
    /// covering layers of one parent stay aligned with each other.</summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public sealed class AffinityCover : MonoBehaviour
    {
        [Tooltip("Size of the parent in the design.")]
        [SerializeField] private Vector2 designParentSize;

        [Tooltip("This element in the design, from the parent's top-left corner, Y down.")]
        [SerializeField] private Rect designRect;

        private DrivenRectTransformTracker _tracker;
        private bool _fitting;

        public void SetDesign(Vector2 parentSize, Rect rect)
        {
            designParentSize = parentSize;
            designRect = rect;
            Fit();
        }

        private void OnEnable()
        {
            Fit();
        }

        private void Start()
        {
            Fit();
        }

        private void OnDisable()
        {
            _tracker.Clear();
        }

        private void OnTransformParentChanged()
        {
            Fit();
        }

        // the anchors stretch, so this also comes when the parent changes its size
        private void OnRectTransformDimensionsChange()
        {
            Fit();
        }

        private void Fit()
        {
            if (_fitting || !isActiveAndEnabled || designParentSize.x <= 0f || designParentSize.y <= 0f) return;
            var rt = (RectTransform)transform;
            if (!(rt.parent is RectTransform parent)) return;
            var size = parent.rect.size;
            if (size.x <= 0f || size.y <= 0f) return; // not laid out yet, or opened without a canvas

            _fitting = true;
            _tracker.Clear();
            _tracker.Add(this, rt, DrivenTransformProperties.Anchors | DrivenTransformProperties.AnchoredPosition | DrivenTransformProperties.SizeDelta | DrivenTransformProperties.Pivot);
            float scale = Mathf.Max(size.x / designParentSize.x, size.y / designParentSize.y);
            var offset = (designRect.center - designParentSize * 0.5f) * scale;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(offset.x, -offset.y);
            rt.sizeDelta = designRect.size * scale - size;
            _fitting = false;
        }
    }
}
