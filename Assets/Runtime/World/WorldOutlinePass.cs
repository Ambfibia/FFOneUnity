using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using UnityEngine.Rendering.Universal.Internal;

namespace FFOne.World
{
    internal sealed class WorldOutlinePass : ScriptableRenderPass, IDisposable
    {
        readonly Material material;
        readonly CopyDepthPass copyDepth;
        static readonly int OutlineMask = Shader.PropertyToID("_OutlineMask");
        static readonly int OutlineRef = Shader.PropertyToID("_OutlineRef");
        static readonly int OutlineCompare = Shader.PropertyToID("_OutlineCompare");

        // NativeWorld and Ground write the low two user stencil bits in their
        // visible surface passes. NativeToon clears them for characters.
        internal static int Mask(bool objects, bool ground) => (objects ? 1 : 0) | (ground ? 2 : 0);

        internal WorldOutlinePass()
        {
            // The published depth-writing props use queues 2900–3002. The
            // regular opaque depth copy still shows the terrain behind them.
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            var shaders = GraphicsSettings.GetRenderPipelineSettings<UniversalRendererResources>();
            copyDepth = new CopyDepthPass(renderPassEvent, shaders.copyDepthPS, customPassName: "FF outline depth");
            try { material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("WorldOutline")); }
            catch
            {
                copyDepth.Dispose();
                throw;
            }
            // The desktop swapchain can have a depth-only attachment when
            // post-processing is disabled. The selection mask needs stencil.
            requiresIntermediateTexture = true;
        }

        internal void Enqueue(ScriptableRenderer renderer, int mask)
        {
            // NativeWorld sets bit 0 without clearing any previously drawn ground.
            // Bit 1 identifies visible ground only when bit 0 is clear.
            bool groundOnly = mask == 2;
            material.SetInt(OutlineMask, groundOnly ? 3 : mask);
            material.SetInt(OutlineRef, groundOnly ? 2 : 0);
            material.SetInt(OutlineCompare, (int)(groundOnly ? CompareFunction.Equal : CompareFunction.NotEqual));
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
            var depth = resources.activeDepthTexture;
            if (!depth.IsValid()) return;

            // Resolve the current depth for sampling while keeping the original
            // multisampled stencil attached for the surface selection.
            var desc = graph.GetTextureDesc(depth);
            desc.name = "FF outline depth";
            desc.format = GraphicsFormat.R32_SFloat;
            desc.msaaSamples = MSAASamples.None;
            desc.bindTextureMS = false;
            desc.clearBuffer = false;
            var resolved = graph.CreateTexture(desc);
            copyDepth.Render(graph, frame, resolved, depth, passName: desc.name);

            using var builder = graph.AddRasterRenderPass<PassData>("FF world outlines", out var data);
            data.Material = material;
            data.Depth = resolved;
            builder.UseTexture(data.Depth);
            builder.SetRenderAttachmentDepth(depth, AccessFlags.Read);
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, pass.Depth, new Vector4(1, 1, 0, 0), pass.Material, 0));
        }

        public void Dispose()
        {
            copyDepth.Dispose();
            CoreUtils.Destroy(material);
        }
    }
}
