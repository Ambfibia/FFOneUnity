using System;
using UnityEngine;

namespace FFOne.Content
{
    public sealed class EmbeddedAnimationCatalog : ScriptableObject
    {
        public const string Catalog = "NativeEditable/EmbeddedAnimations";

        [Serializable]
        public struct Binding
        {
            public string Address;
            // Direct clip references would load every model when Addressables starts.
            public string ModelGuid;
            public string ClipName;
        }

        public Binding[] Bindings = Array.Empty<Binding>();
    }
}
