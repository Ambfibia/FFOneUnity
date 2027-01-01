using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldSceneJumpPad : WorldTrigger
    {
        public int ObjectId;
        [Min(0)] public float Power;
        public Transform[] Models = Array.Empty<Transform>();

        internal WorldJumpPad Pad { get; private set; }

        void OnEnable()
        {
            var pad = new WorldJumpPad(this);
            if (!pad.Valid) throw new InvalidOperationException("Invalid jump pad " + name);
            Pad = pad;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Pad = null;
        }
    }
}
