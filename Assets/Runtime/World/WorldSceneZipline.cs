using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldSceneZipline : WorldTrigger
    {
        public int ObjectId, CneId;
        public Vector3 From, To;
        public float Speed;

        internal Vector3 StartPoint => transform.TransformPoint(From);
        internal override Vector3 SelectionPoint => StartPoint;
        internal WorldZipline Route { get; private set; }

        void OnEnable()
        {
            var route = new WorldZipline(this);
            if (!route.Valid) throw new InvalidOperationException("Invalid zipline " + name);
            Route = route;
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            Route = null;
        }
    }
}
