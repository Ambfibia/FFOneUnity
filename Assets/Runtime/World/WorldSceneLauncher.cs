using System;
using UnityEngine;

namespace FFOne.World
{
    // ES461 creates its renderers in WorldSceneEffect.OnEnable.
    [DefaultExecutionOrder(100), DisallowMultipleComponent]
    public sealed class WorldSceneLauncher : MonoBehaviour
    {
        public int ObjectId;
        public Vector3 Center;
        [Min(0)] public float Radius;
        public Vector3 InitialRotation;
        public Vector2 AimLimits;
        public float MinimumPower, MaximumPower;
        public Transform[] Models = Array.Empty<Transform>();

        internal WorldLauncher Launcher { get; private set; }

        void OnEnable()
        {
            Launcher = new WorldLauncher(this, WorldStreamer.ViewFor(gameObject.scene));
            WorldLauncher.Loaded.Add(Launcher);
        }

        void OnDisable()
        {
            WorldLauncher.Loaded.Remove(Launcher);
            Launcher = null;
        }
    }
}
