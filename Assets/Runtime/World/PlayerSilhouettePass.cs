using System;
using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    internal sealed class PlayerSilhouettePass : ScriptableRenderPass, IDisposable
    {
        readonly Material material;
        readonly List<(Renderer renderer, int count)> parts = new();

        internal PlayerSilhouettePass()
        {
            material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("PlayerSilhouette"));
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing + 2;
            requiresIntermediateTexture = true;
        }

        internal void Bind(Transform rig)
        {
            parts.Clear();
            if (!rig) return;
            // Mounts and temporary effects also attach to bones. Only the avatar's
            // equipped parts should enter the mask, regardless of when we bind it.
            var avatar = rig.GetComponentInParent<NativeAvatarPreview>();
            if (avatar)
            {
                foreach (var part in avatar.DisplayedParts) AddPart(part);
            }
            else AddPart(rig.gameObject);
        }

        void AddPart(GameObject part)
        {
            foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer is not (SkinnedMeshRenderer or MeshRenderer)) continue;
                parts.Add((renderer, renderer.sharedMaterials.Length));
            }
        }

        sealed class MaskData
        {
            internal Material Material;
            internal List<(Renderer renderer, int count)> Parts;
        }

        sealed class CompositeData
        {
            internal Material Material;
            internal TextureHandle Mask;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (!material || parts.Count == 0 || !resources.activeDepthTexture.IsValid()) return;
            // The opaque depth copy misses late depth writers such as cutout foliage.
            // Test against the final attachment, matching its MSAA coverage sample for sample.
            var desc = graph.GetTextureDesc(resources.activeDepthTexture);
            desc.name = "FF avatar visibility";
            desc.bindTextureMS = false;
            desc.format = GraphicsFormat.R8G8_UNorm;
            desc.clearBuffer = true;
            desc.clearColor = Color.clear;
            var mask = graph.CreateTexture(desc);
            using (var builder = graph.AddRasterRenderPass<MaskData>(desc.name, out var data))
            {
                data.Material = material;
                data.Parts = parts;
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.SetRenderAttachment(mask, 0);
                builder.SetRenderFunc(static (MaskData pass, RasterGraphContext context) =>
                {
                    for (int channel = 0; channel < 2; ++channel)
                    foreach (var (renderer, count) in pass.Parts)
                    {
                        if (!renderer || !renderer.enabled || renderer.forceRenderingOff ||
                            !renderer.gameObject.activeInHierarchy) continue;
                        for (int submesh = 0; submesh < count; ++submesh)
                            context.cmd.DrawRenderer(renderer, pass.Material, submesh, channel);
                    }
                });
            }
            using (var builder = graph.AddRasterRenderPass<CompositeData>("FF occluded avatar", out var data))
            {
                data.Material = material;
                data.Mask = mask;
                builder.UseTexture(mask);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (CompositeData pass, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, pass.Mask, new Vector4(1, 1, 0, 0), pass.Material, 2));
            }
        }

        public void Dispose() => CoreUtils.Destroy(material);
    }
}
