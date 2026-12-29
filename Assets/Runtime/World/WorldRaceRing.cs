using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    public sealed class WorldRaceRing : MonoBehaviour
    {
        public string Key;
        public Vector3 Center;
        [Min(0)] public float Radius;
        public Transform[] Models = Array.Empty<Transform>();

        internal static readonly List<WorldRaceRing> Loaded = new();
        internal string UniqueKey { get; private set; }
        internal Vector3 WorldCenter { get; private set; }
        internal Renderer[] Renderers { get; private set; }
        bool? visible;

        void Awake()
        {
            Renderers = WorldObjectRange.RenderersOf(Models).Where(renderer => renderer.enabled).ToArray();
            Show(false);
        }

        void OnEnable()
        {
            UniqueKey = gameObject.scene.name + "/" + Key;
            WorldCenter = transform.TransformPoint(Center);
            foreach (var renderer in Renderers)
            {
                var source = renderer.sharedMaterial;
                if (!source || source.shader.name != "FFOne/NativeWorld" ||
                    source.GetFloat("_DstBlend") != (float)BlendMode.One) continue;

                // The authored glow plane faces +Z, away from the billboard's viewer.
                var glow = WorldRendererMaterials.For(renderer)[0];
                glow.SetFloat("_Cull", (float)CullMode.Off);
                // Keep a cyan base under the pulse even during the clip's black keyframes.
                glow.SetFloat("_AmbientEnabled", 1);
                glow.SetVector("_AmbColor", new Vector4(.30f, 4.5f, 2.7f, 1));
            }
            Loaded.Add(this);
        }

        void OnDisable()
        {
            Loaded.Remove(this);
            Show(false);
        }

        internal void Show(bool value)
        {
            if (visible == value) return;
            visible = value;
            // Distance culling owns forceRenderingOff independently of race visibility.
            foreach (var renderer in Renderers)
                if (renderer) renderer.enabled = value;
        }
    }
}
