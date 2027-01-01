using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    internal sealed class WorldOutlinePass : ScriptableRenderPass, IDisposable
    {
        readonly Material material;
        static readonly int OutlineMask = Shader.PropertyToID("_OutlineMask");

        // NativeWorld and Ground write the low two user stencil bits in their
        // visible surface passes. NativeToon clears them for characters.
        internal static int Mask(bool objects, bool ground) => (objects ? 1 : 0) | (ground ? 2 : 0);

        internal WorldOutlinePass()
        {
            material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("WorldOutline"));
            renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
            // The desktop swapchain can have a depth-only attachment when
            // post-processing is disabled. The selection mask needs stencil.
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        internal void Enqueue(ScriptableRenderer renderer, int mask)
        {
            material.SetInt(OutlineMask, mask);
            renderer.EnqueuePass(this);
        }

        sealed class PassData
        {
            internal Material Material;
            internal TextureHandle Depth;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (!resources.cameraDepthTexture.IsValid()) return;

            using var builder = graph.AddRasterRenderPass<PassData>("FF world outlines", out var data);
            data.Material = material;
            data.Depth = resources.cameraDepthTexture;
            builder.UseTexture(data.Depth);
            builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, pass.Depth, new Vector4(1, 1, 0, 0), pass.Material, 0));
        }

        public void Dispose() => CoreUtils.Destroy(material);
    }
}
