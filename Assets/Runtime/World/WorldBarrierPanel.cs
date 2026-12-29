using System;
using UnityEngine;
using UnityEngine.Pool;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldBarrierPanel : MonoBehaviour
    {
        public Transform Generator;
        public Transform Glow;
        public Transform Marker;
        public Transform Surface;
        public Transform[] Waves = Array.Empty<Transform>();

        MeshRenderer surface;
        WorldBarrierField.Panel source;
        internal bool Ready { get; private set; }

        void Awake()
        {
            if (!Generator || !Glow || !Marker || !Surface)
                throw new InvalidOperationException("Incomplete barrier in " + gameObject.scene.path);

            // All panels measure their authored planes before Start fits any of them.
            var range = Surface.GetComponentInParent<WorldObjectRange>();
            if (range)
            {
                range.ShareBounds(Surface, Generator);
                range.ShareBounds(Surface, Glow);
                range.ShareBounds(Surface, Marker);
                foreach (var wave in Waves) range.ShareBounds(Surface, wave);
            }
            surface = RendererFor(Surface);
            source = WorldBarrierField.Measure(surface);
            // The fitted field replaces the marker and all overlapping wave planes.
            // Keep the generator and its glow exactly as authored.
            RendererFor(Marker).enabled = false;
            foreach (var wave in Waves)
                RendererFor(wave).enabled = false;
            surface.enabled = false;
        }

        void Start()
        {
            using var members = ListPool<WorldBarrierPanel>.Get(out var panels);
            using var anchors = ListPool<WorldBarrierField.Panel>.Get(out var neighbours);
            var group = transform.parent ? transform.parent : transform;
            group.GetComponentsInChildren(false, panels);
            foreach (var panel in panels)
                if (panel != this && panel.isActiveAndEnabled) neighbours.Add(panel.source);
            WorldBarrierField.Fit(surface, source, neighbours);
            Ready = true;
        }

        void OnEnable()
        {
            if (Ready) surface.enabled = true;
        }

        void OnDisable()
        {
            if (surface) surface.enabled = false;
        }

        MeshRenderer RendererFor(Transform part)
        {
            var renderer = part ? part.GetComponentInChildren<MeshRenderer>(true) : null;
            if (!renderer)
                throw new InvalidOperationException("Missing barrier mesh in " + gameObject.scene.path);
            return renderer;
        }
    }
}
