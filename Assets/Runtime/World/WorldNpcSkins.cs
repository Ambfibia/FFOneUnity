using System;
using UnityEngine;

namespace FFOne.World
{
    /// <summary>Material choices for NPC types sharing this particular mesh and skeleton.</summary>
    [DisallowMultipleComponent]
    public sealed class WorldNpcSkins : MonoBehaviour
    {
        [Serializable]
        public sealed class Choice
        {
            public int[] Types;
            public Material Material;
        }

        [Serializable]
        public sealed class Surface
        {
            public Renderer Renderer;
            public int Slot;
            public Material Default;
            public Choice[] Choices;
        }

        [SerializeField] Surface[] surfaces;

        static readonly int FusionBoss = Shader.PropertyToID("_FusionBoss");
        static readonly int RadarMark = Shader.PropertyToID("_RadarMark");

        internal static void SetRadarMark(Renderer[] surfaces, bool marked)
        {
            var block = new MaterialPropertyBlock();
            foreach (var renderer in surfaces)
            {
                if (!renderer || renderer is not (SkinnedMeshRenderer or MeshRenderer)) continue;
                renderer.GetPropertyBlock(block);
                block.SetFloat(RadarMark, marked ? 1 : 0);
                renderer.SetPropertyBlock(block);
                // Animated faces may already have their own property blocks.
                int count = renderer.sharedMaterials.Length;
                for (int i = 0; i < count; i++)
                {
                    renderer.GetPropertyBlock(block, i);
                    if (block.isEmpty) continue;
                    block.SetFloat(RadarMark, marked ? 1 : 0);
                    renderer.SetPropertyBlock(block, i);
                }
            }
        }

        internal static WorldLightRange Apply(GameObject model, WorldNpcDefinition npc, Camera view = null)
        {
            Apply(model, npc.Type);
            if (!npc.IsFusionBoss) return null;
            var block = new MaterialPropertyBlock();
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer is not (SkinnedMeshRenderer or MeshRenderer)) continue;
                renderer.GetPropertyBlock(block);
                block.SetFloat(FusionBoss, 1);
                renderer.SetPropertyBlock(block);
            }
            return AddBossLight(model.transform, npc, view);
        }

        static WorldLightRange AddBossLight(Transform model, WorldNpcDefinition npc, Camera view)
        {
            if (!view || !view.TryGetComponent<WorldCameraProjection>(out var projection)) return null;
            // WorldLightRange scales the lamp with the rig. XDT height is already in world units.
            var lamp = new GameObject("Fusion boss light");
            lamp.SetActive(false);
            lamp.transform.SetParent(model, false);
            lamp.transform.localPosition = Vector3.up * (npc.Height * .5f / Mathf.Max(.01f, npc.Scale));
            var light = lamp.AddComponent<Light>();
            light.enabled = false;
            light.type = LightType.Point;
            light.color = new Color(.66f, 1, .16f);
            light.intensity = 1.25f;
            light.range = 4;
            light.cullingMask = view.cullingMask;
            var range = lamp.AddComponent<WorldLightRange>();
            range.CaveCamera = projection;
            lamp.SetActive(true);
            return range;
        }

        internal static void GetSurfaceProperties(Renderer renderer, int slot, MaterialPropertyBlock block)
        {
            // A per-material block replaces the entire renderer block, including the boss highlight.
            renderer.GetPropertyBlock(block, slot);
            if (block.isEmpty) renderer.GetPropertyBlock(block);
        }

        public static void Apply(GameObject model, int npcType)
        {
            if (model.TryGetComponent<WorldNpcSkins>(out var skins)) skins.Apply(npcType);
        }

        public void Apply(int npcType)
        {
            foreach (var surface in surfaces)
            {
                var selected = surface.Default;
                foreach (var choice in surface.Choices)
                {
                    if (Array.IndexOf(choice.Types, npcType) < 0) continue;
                    selected = choice.Material;
                    break;
                }
                var materials = surface.Renderer.sharedMaterials;
                if (materials[surface.Slot] == selected) continue;
                materials[surface.Slot] = selected;
                surface.Renderer.sharedMaterials = materials;
            }
        }
    }
}
