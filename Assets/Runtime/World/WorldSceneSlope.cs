using System;
using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldSceneSlope : MonoBehaviour
    {
        public int ObjectId;
        [Min(0)] public float Speed;
        public Transform[] Waypoints = Array.Empty<Transform>();
        public Transform[] Models = Array.Empty<Transform>();

        WorldSlope slope;

        void OnEnable()
        {
            slope = new WorldSlope(this);
            WorldSlope.Loaded.Add(slope);
        }

        void OnDisable()
        {
            WorldSlope.Loaded.Remove(slope);
            slope = null;
        }
    }
}
