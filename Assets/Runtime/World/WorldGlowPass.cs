using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    // Only the world camera carries the legacy glow mask. HUD and portrait
    // cameras must never share its intermediate textures or its color filter.
    internal sealed class WorldGlowPass : ScriptableRenderPass, IDisposable
    {
        static readonly int Glow = Shader.PropertyToID("_FFGlowTexture");
        static readonly int Tint = Shader.PropertyToID("_FFWorldTint");
        readonly Camera view;
        readonly Material material;
        bool glowEnabled;

        internal WorldGlowPass(Camera camera)
        {
            view = camera;
            material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("WorldGlow"));
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            requiresIntermediateTexture = true;
            RenderPipelineManager.beginCameraRendering += Enqueue;
        }

        internal void Configure(bool glow, Color tint)
        {
            glowEnabled = glow;
            if (material) material.SetVector(Tint, tint);
        }

        void Enqueue(ScriptableRenderContext context, Camera camera)
        {
            if (camera == view && material)
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        sealed class Composite
        {
            internal Material Material;
            internal TextureHandle Scene, GlowTexture;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer) return;
            var scene = resources.activeColorTexture;
            var desc = graph.GetTextureDesc(scene);
            desc.name = "FF world composite";
            desc.clearBuffer = false;
            var result = graph.CreateTexture(desc);
            if (!glowEnabled)
            {
                graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(scene, result, material, 6), "FF world tint");
                resources.cameraColor = result;
                return;
            }
            desc.width = Mathf.Max(1, desc.width / 4);
            desc.height = Mathf.Max(1, desc.height / 4);
            desc.msaaSamples = MSAASamples.None;
            desc.filterMode = FilterMode.Bilinear;
            var source = scene;
            for (int i = 0; i < 5; i++)
            {
                desc.name = i == 0 ? "FF glow mask" : "FF glow blur";
                var next = graph.CreateTexture(desc);
                graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(source, next, material, i), desc.name);
                source = next;
            }
            using (var builder = graph.AddRasterRenderPass<Composite>("FF glow compose", out var data))
            {
                data.Material = material;
                data.Scene = scene;
                data.GlowTexture = source;
                builder.UseTexture(scene);
                builder.UseTexture(source);
                builder.SetRenderAttachment(result, 0);
                builder.SetRenderFunc(static (Composite pass, RasterGraphContext context) =>
                {
                    pass.Material.SetTexture(Glow, pass.GlowTexture);
                    Blitter.BlitTexture(context.cmd, pass.Scene, new Vector4(1, 1, 0, 0), pass.Material, 5);
                });
            }
            resources.cameraColor = result;
        }

        public void Dispose()
        {
            RenderPipelineManager.beginCameraRendering -= Enqueue;
            CoreUtils.Destroy(material);
        }
    }
}
