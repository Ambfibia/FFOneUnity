using System;
using UnityEngine;

namespace FFOne.World
{
    [SelectionBase]
    public sealed class EnvironmentCompound : MonoBehaviour
    {
        [Serializable] public sealed class Part
        {
            public string Role;
            public Transform Target;
        }
        public string Key;
        public Part[] Parts = Array.Empty<Part>();
    }
}
