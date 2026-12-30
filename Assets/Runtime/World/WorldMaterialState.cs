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

        // Older published samplers contain only level zero, including trilinear
        // foliage. Build the missing chain once per resident texture on the GPU.
        // Never modify the shared Addressables material or read pixels back.
        internal sealed class CellTextures
        {
            readonly Dictionary<Texture2D, RenderTexture> textures = new();
            readonly Dictionary<Material, Material> materials = new();

            internal Material Filter(Material source)
            {
                if (materials.TryGetValue(source, out var cached)) return cached;
                // NativeWorld discards the entire first pass for holograms and
                // the entire late pass for solids. Only cutout foliage needs both.
                // A queue offset only sorts draws within the same pass. Energy
                // fences use One/One with RGB writes and must follow the soft
                // cutout edges in the late pass, just like the holograms.
                bool additiveOverlay = source.renderQueue > (int)UnityEngine.Rendering.RenderQueue.Transparent &&
                    source.GetFloat("_ZWrite") == 0 && source.GetFloat("_ColorMask") is 14 or 7 &&
                    source.GetFloat("_SrcBlend") == 1 && source.GetFloat("_DstBlend") == 1;
                bool glow = additiveOverlay || source.GetFloat("_LateDstBlend") == 1;
                bool solid = !glow && source.GetFloat("_DepthCutout") < .5f;
                bool fixMask = source.GetFloat("_ColorMask") == 7;
                var filtered = FilterTexture(source.mainTexture as Texture2D);
                if (!filtered && !glow && !solid && !fixMask) return source;

                var material = new Material(source) { name = source.name };
                if (filtered) material.mainTexture = filtered;
                if (additiveOverlay) material.SetFloat("_LateDstBlend", 1);
                if (glow) material.SetShaderPassEnabled("UniversalForwardOnly", false);
                if (solid) material.SetShaderPassEnabled("FFCharacterOutline", false);
                if (fixMask) material.SetFloat("_ColorMask", 14);
                materials.Add(source, material);
                return material;
            }

            RenderTexture FilterTexture(Texture2D image)
            {
                if (!image || image.mipmapCount > 1 || image.filterMode == FilterMode.Point ||
                    Mathf.Max(image.width, image.height) < 32 ||
                    SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                    return null;
                if (!textures.TryGetValue(image, out var filtered))
                {
                    filtered = new RenderTexture(image.width, image.height, 0, RenderTextureFormat.ARGB32,
                        image.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear)
                    {
                        name = image.name + " (filtered)", useMipMap = true, autoGenerateMips = false,
                        filterMode = FilterMode.Trilinear, anisoLevel = image.anisoLevel,
                        wrapModeU = image.wrapModeU, wrapModeV = image.wrapModeV, mipMapBias = image.mipMapBias
                    };
                    var previous = RenderTexture.active;
                    try
                    {
                        Graphics.Blit(image, filtered);
                        filtered.GenerateMips();
                        textures.Add(image, filtered);
                    }
                    finally { RenderTexture.active = previous; }
                }
                return filtered;
            }

            internal void Release()
            {
                foreach (var material in materials.Values) CoreUtils.Destroy(material);
                foreach (var texture in textures.Values) CoreUtils.Destroy(texture);
                materials.Clear();
                textures.Clear();
            }
        }

        public static void Prepare(GameObject instance, WorldStreamer stream = null) =>
            Prepare(instance.GetComponentsInChildren<Renderer>(true), null, stream);

        // Inspect the same material slots for the range contract while preparing them.
        internal static bool Prepare(Renderer[] renderers, CellTextures textures, WorldStreamer stream = null)
        {
            bool supportsRange = true;
            using var pooled = UnityEngine.Pool.ListPool<Material>.Get(out var slots);
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                if (renderer is SkinnedMeshRenderer) supportsRange = false;
                renderer.GetSharedMaterials(slots);
                bool changed = false;
                for (int i = 0; i < slots.Count; i++)
                {
                    var material = slots[i];
                    string shader = material ? material.shader.name : null;
                    if (shader != "FFOne/NativeWorld") supportsRange = false;
                    else
                    {
                        if (textures != null)
                        {
                            slots[i] = textures.Filter(material);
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
