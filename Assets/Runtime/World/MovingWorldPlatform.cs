using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-120)]
    public sealed class MovingWorldPlatform : MonoBehaviour
    {
        [Range(0, 10)] public int Mode;
        public float Velocity;
        public AnimationClip Clip;
        public Transform[] Models = Array.Empty<Transform>();

        Vector3 startPosition;
        Quaternion startRotation;
        Transform sample;
        internal bool Ready => sample;

        void Awake()
        {
            if (!Clip || Mode < 0 || Mode > 10)
                throw new InvalidOperationException("Invalid movement on " + name);
            startPosition = transform.position;
            startRotation = transform.rotation;
            foreach (var model in Models)
            {
                if (!model) throw new InvalidOperationException("Missing platform model on " + name);
                WorldObjectRange.MarkDynamic(model);
                if (model != transform && !transform.IsChildOf(model)) model.SetParent(transform, true);
            }
            WorldObjectRange.MarkDynamic(transform);
            // Sampling directly on the platform would also move its colliders through
            // the origin before applying the world-space offset and rotation.
            sample = new GameObject("Motion sample").transform;
            sample.SetParent(transform, false);
        }

        void Update()
        {
            if (!sample || !Clip || Mathf.Abs(Velocity) < .000001f) return;
            bool followsPath = Mode >= 8;
            sample.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            float phase = Mathf.Repeat(WorldSimulationClock.Seconds * Mathf.Abs(Velocity), followsPath ? 1 : 2);
            Clip.SampleAnimation(sample.gameObject, phase);
            float scale = Mode >= 1 && Mode <= 3 || followsPath ? transform.localScale.x : 1;
            transform.SetPositionAndRotation(startPosition + startRotation * (sample.localPosition * scale),
                startRotation * sample.localRotation);
        }

        void OnDestroy()
        {
            if (sample) CoreUtils.Destroy(sample.gameObject);
        }
    }
}
