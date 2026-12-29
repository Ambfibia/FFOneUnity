using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldSceneZipline : MonoBehaviour
    {
        public enum VolumeShape { Sphere, Box, Capsule }
        public enum CapsuleAxis { X, Y, Z }

        public int ObjectId, CneId;
        public Vector3 From, To;
        public float Speed;
        public VolumeShape Shape;
        public Vector3 Center;
        [Min(0)] public float Radius;
        public Vector3 Size;
        public float Height;
        public CapsuleAxis Direction = CapsuleAxis.Y;

        internal WorldZipline Route { get; private set; }

        void OnEnable()
        {
            var route = new WorldZipline(this, WorldStreamer.ViewFor(gameObject.scene));
            if (!route.Valid) throw new InvalidOperationException("Invalid zipline " + name);
            Route = route;
            WorldZipline.Loaded.Add(route);
        }

        void OnDisable()
        {
            WorldZipline.Loaded.Remove(Route);
            Route = null;
        }
    }
}
