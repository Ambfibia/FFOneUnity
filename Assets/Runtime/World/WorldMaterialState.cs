using FFOne.Content;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    public static class WorldMaterialState
    {
        // Published fixed-function masks encode R/G/B/A as 1/2/4/8;
        // Unity render state encodes them as 8/4/2/1.
        public static int UnityColorMask(int source) => ((source & 1) << 3) | ((source & 2) << 1) | ((source & 4) >> 1) | ((source & 8) >> 3);

        // A crown and a trunk may share one atlas and source material. Keep the
        // wind variant local to the cell and share texture references across cells.
        internal sealed class CellMaterials
        {
            readonly Dictionary<(Material Source, bool Crown), Material> materials = new();
            readonly GeneratedRenderResources resources;

            internal CellMaterials(GeneratedRenderResources resources = null) => this.resources = resources;

            internal Material Filter(Material source, bool crown = false)
            {
                if (materials.TryGetValue((source, crown), out var cached)) return cached;
                // NativeWorld discards the entire first pass for holograms and
                // the entire late pass for solids. Cutout surfaces need both.
                // A queue offset only sorts draws within the same pass. Energy
                // fences use One/One with RGB writes and must follow the soft
                // cutout edges in the late pass, just like the holograms.
                bool additiveOverlay = source.renderQueue > (int)UnityEngine.Rendering.RenderQueue.Transparent &&
                    source.GetFloat("_ZWrite") == 0 && source.GetFloat("_ColorMask") is 14 or 7 &&
                    source.GetFloat("_SrcBlend") == 1 && source.GetFloat("_DstBlend") == 1;
                bool glow = additiveOverlay || source.GetFloat("_LateDstBlend") == 1;
                bool solid = !glow && source.GetFloat("_DepthCutout") < .5f;
                bool fixMask = source.GetFloat("_ColorMask") == 7;
                if (!glow && !solid && !fixMask && !crown) return source;

                var material = new Material(source) { name = source.name };
                if (resources) resources.Own(material);
                if (crown) material.SetFloat("_FoliageWind", 1);
                if (additiveOverlay) material.SetFloat("_LateDstBlend", 1);
                if (glow) material.SetShaderPassEnabled("UniversalForwardOnly", false);
                if (solid) material.SetShaderPassEnabled("FFCharacterOutline", false);
                if (fixMask) material.SetFloat("_ColorMask", 14);
                materials.Add((source, crown), material);
                return material;
            }

            internal void Release()
            {
                foreach (var material in materials.Values) CoreUtils.Destroy(material);
                materials.Clear();
            }
        }

        public static void Prepare(GameObject instance, WorldStreamer stream = null) =>
            Prepare(instance.GetComponentsInChildren<Renderer>(true), null, stream);

        // Inspect the same material slots for the range contract while preparing them.
        internal static bool Prepare(Renderer[] renderers, CellMaterials materials, WorldStreamer stream = null)
        {
            bool supportsRange = true;
            using var pooled = UnityEngine.Pool.ListPool<Material>.Get(out var slots);
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                if (renderer is SkinnedMeshRenderer) supportsRange = false;
                renderer.GetSharedMaterials(slots);
                // The complete-tree prefab contract reserves Foliage for the
                // separate, non-colliding child mesh. Shrubs opt in per material.
                bool crown = renderers.Length > 1 && renderer.name == "Foliage";
                bool changed = false;
                for (int i = 0; i < slots.Count; i++)
                {
                    var material = slots[i];
                    string shader = material ? material.shader.name : null;
                    if (shader != "FFOne/NativeWorld") supportsRange = false;
                    else
                    {
                        if (materials != null)
                        {
                            slots[i] = materials.Filter(material, crown);
                            changed |= material != slots[i];
                        }
                        else if (material.GetFloat("_ColorMask") == 7) material.SetFloat("_ColorMask", 14);
                    }
                    if (shader == "FFOne/NativeWater" && material.GetFloat("_InfectionPulse") > 0)
                    {
                        // Streamed scenes and temporary neighbour surfaces share the overworld material.
                        if (!stream) stream = WorldStreamer.ForScene(renderer.gameObject.scene);
                        if (!stream || !stream.Tutorial) continue;
                        var block = new MaterialPropertyBlock();
                        renderer.GetPropertyBlock(block);
                        block.SetVector("_AerialTint", new Vector4(.012f, .115f, .025f, 1));
                        renderer.SetPropertyBlock(block);
                    }
                }
                if (changed) renderer.SetSharedMaterials(slots);
            }
            return supportsRange;
        }
    }
}
