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

        /// <summary>Name of the prefab this group is an instance of, from a [prefab] tag in the design.</summary>
        [HideInInspector] public string component;

        /// <summary>This group is the one that defines the prefab.</summary>
        [HideInInspector] public bool definesComponent;

        /// <summary>On the prefab of a component: the screen that defines it.</summary>
        [HideInInspector] public string definedIn;

        /// <summary>Size of the group in the design.</summary>
        [HideInInspector] public Vector2 designSize;
    }
}
