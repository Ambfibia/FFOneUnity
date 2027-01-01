using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Content
{
    public static class NativeAvatarMaterials
    {
        internal sealed class WaistLayers
        {
            static readonly int Waist = Shader.PropertyToID("_GarmentWaist");
            readonly Transform pelvis;
            readonly List<(Material material, int queue)> tops = new();
            readonly List<Material> bottoms = new();

            internal WaistLayers(IReadOnlyDictionary<string, Transform> bones, string actorRoot)
            {
                bones.TryGetValue(actorRoot + "/Bip01/Bip01 NonAccum/Bip01 Pelvis", out pelvis);
            }

            internal void Add(Material material, string category)
            {
                if (category is not ("shirt" or "pants") || !material.HasProperty(Waist) ||
                    material.GetFloat("_ZWrite") == 0) return;
                if (category == "shirt")
                {
                    if (material.name.Contains("sub", StringComparison.OrdinalIgnoreCase)) return;
                    tops.Add((material, material.rawRenderQueue));
                }
                else bottoms.Add(material);
            }

            internal WaistLayers Bind()
            {
                if (!pelvis || tops.Count == 0 || bottoms.Count == 0) return null;
                // Establish opaque shirt coverage before the waistband, independently
                // of how transparent sorting ranks the two skinned bounds.
                foreach (var (material, _) in tops) material.renderQueue = 2899;
                return this;
            }

            // Either garment may outlive its partner when one slot changes.
            internal void Unbind()
            {
                foreach (var (material, queue) in tops)
                {
                    material.renderQueue = queue;
                    material.SetVector(Waist, Vector4.zero);
                }
                foreach (var material in bottoms) material.SetVector(Waist, Vector4.zero);
            }

            internal void Apply()
            {
                var p = pelvis.position;
                var waist = new Vector4(p.x, p.y, p.z, Mathf.Abs(pelvis.lossyScale.x));
                foreach (var (material, _) in tops) material.SetVector(Waist, waist);
                waist.w = -waist.w;
                foreach (var material in bottoms) material.SetVector(Waist, waist);
            }
        }

        internal static Color? Bind(Material material, string category, Texture2D primary,
            Texture2D secondary, Texture2D skin, Color skinTint, Color hairTint)
        {
            bool bodyPart = category is "face" or "hair" or "shirt" or "pants" or "shoes";
            string name = material.name;
            if (name.Contains("sub", StringComparison.OrdinalIgnoreCase))
            {
                var texture = bodyPart ? skin : secondary;
                if (texture) material.SetTexture("_MainTex", texture);
                if (bodyPart) Tint(material, skinTint, material.GetColor("_Emission"));
            }
            else if (primary && !name.Contains("override", StringComparison.OrdinalIgnoreCase) &&
                (bodyPart || name.Contains("main", StringComparison.OrdinalIgnoreCase)))
            {
                material.SetTexture("_MainTex", primary);
            }
            Configure(material, category);
            if (!name.Contains("hair", StringComparison.OrdinalIgnoreCase)) return null;
            var emission = material.GetColor("_Emission");
            Tint(material, hairTint, emission);
            return emission;
        }

        internal static void Tint(Material material, Color tint, Color emission)
        {
            material.SetColor("_Color", new Color(tint.r * .5f, tint.g * .5f, tint.b * .5f, 1));
            material.SetColor("_Emission", emission * tint);
        }

        public static void Configure(Material material, string category)
        {
            if (!material || material.shader.name != "FFOne/NativeToon") return;
            // Avatar materials retain their authored toon ramps. The native comic
            // palette is a separate rendering style used by imported world content.
            material.SetFloat("_Comic", 0);
            material.SetFloat("_InkRim", 0);
            if (category != "face") return;

            // The skin and eye decal are separate skinned renderers. At one queue
            // Unity sorts them by different bounds, which changes as the head turns.
            // Draw the authored decal after its skin without changing its blend/depth.
            bool skin = material.name.Contains("sub", StringComparison.OrdinalIgnoreCase);
            material.renderQueue = skin ? 2900 : 2901;
            // The face decal colors the opaque skin underneath. Preserve the skin's
            // coverage in the preview RenderTexture when a decal pixel is translucent.
            if (!skin) material.SetFloat("_ColorMask", (float)(UnityEngine.Rendering.ColorWriteMask.Red |
                UnityEngine.Rendering.ColorWriteMask.Green | UnityEngine.Rendering.ColorWriteMask.Blue));
        }
    }
}
