using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    internal sealed class WorldUnderwaterPass : ScriptableRenderPass, IDisposable
    {
        static readonly int Parameters = Shader.PropertyToID("_Immersion");
        static readonly int Waterline = Shader.PropertyToID("_Waterline");
        readonly Material material;
        readonly Vector3[] corners = new Vector3[4];

        internal WorldUnderwaterPass()
        {
            material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("WorldUnderwater"));
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing + 1;
            requiresIntermediateTexture = true;
        }

        internal void Enqueue(Camera camera, Immersion sample)
        {
            if (!material) return;
            // Signed distances to the water plane are affine over the near plane.
            // Pass the lower-left value and two gradients to the full-screen shader.
            camera.CalculateFrustumCorners(new Rect(0, 0, 1, 1), camera.nearClipPlane, Camera.MonoOrStereoscopicEye.Mono, corners);
            var normal = camera.transform.InverseTransformDirection(sample.Normal);
            float start = sample.Depth - Vector3.Dot(corners[0], normal);
            float dx = Vector3.Dot(corners[0] - corners[3], normal);
            float dy = Vector3.Dot(corners[0] - corners[1], normal);
            if (start + Mathf.Max(0, dx) + Mathf.Max(0, dy) <= 0) return;
            material.SetVector(Waterline, new Vector4(start, dx, dy, camera.nearClipPlane));
            material.SetVector(Parameters, new Vector4(sample.Strength, sample.Infected ? 1 : 0,
                Mathf.Clamp01(sample.Depth / sample.Visibility), sample.Distortion));
            camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (resources.isActiveTargetBackBuffer) return;
            var scene = resources.activeColorTexture;
            var desc = graph.GetTextureDesc(scene);
            desc.name = "FF underwater";
            desc.clearBuffer = false;
            var result = graph.CreateTexture(desc);
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(scene, result, material, 0), desc.name);
            resources.cameraColor = result;
        }

        public void Dispose() => CoreUtils.Destroy(material);
    }
}
