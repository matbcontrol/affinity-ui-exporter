using UnityEngine;

namespace AffinityUIExporter
{
    /// <summary>Marks a GameObject generated from an Affinity layer. <see cref="id"/> is the persistent
    /// "unity.id" tag stored in the Affinity document, so code can find elements independent of names.</summary>
    [DisallowMultipleComponent]
    public sealed class AffinityNode : MonoBehaviour
    {
        public string id;
        public string kind;
        [TextArea] public string source;

        /// <summary>The Button on this object comes from a [button] tag in the design.</summary>
        [HideInInspector] public bool button;
    }
}
