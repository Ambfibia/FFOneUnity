using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldSceneJumpPad : MonoBehaviour
    {
        public int ObjectId;
        public Vector3 Center;
        [Min(0)] public float Radius;
        [Min(0)] public float Power;
        public Transform[] Models = Array.Empty<Transform>();

        internal WorldJumpPad Pad { get; private set; }

        void OnEnable()
        {
            var pad = new WorldJumpPad(this);
            if (!pad.Valid) throw new InvalidOperationException("Invalid jump pad " + name);
            Pad = pad;
            WorldJumpPad.Loaded.Add(pad);
        }

        void OnDisable()
        {
            WorldJumpPad.Loaded.Remove(Pad);
            Pad = null;
        }
    }
}
