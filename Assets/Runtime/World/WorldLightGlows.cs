using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    // Visible bulbs share one depth-tested draw, even when the real lights are
    // outside their budget. Only the world camera receives these instances.
    internal sealed class WorldLightGlows : ScriptableRenderPass, IDisposable
    {
        static readonly int Instances = Shader.PropertyToID("_FFLightGlows");
        readonly List<Bulb> bulbs = new();
        readonly MaterialPropertyBlock properties = new();
        Material material;
        GraphicsBuffer instances;

        struct Bulb
        {
            public Vector4 PositionRadius;
            public Color Color;
        }

        internal int Count => bulbs.Count;

        internal WorldLightGlows()
        {
            // Some scenery writes depth during the transparent pass.
            renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
        }

        internal void Clear() => bulbs.Clear();

        internal void Add(Vector3 position, float radius, Color color)
        {
            bulbs.Add(new Bulb
            {
                PositionRadius = new Vector4(position.x, position.y, position.z, radius),
                Color = color
            });
        }

        sealed class PassData
        {
            internal Material Material;
            internal MaterialPropertyBlock Properties;
            internal int Count;
            internal BufferHandle Buffer;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (bulbs.Count == 0 || !resources.activeDepthTexture.IsValid()) return;
            if (!material) material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("WorldLightGlows"));
            if (!material || !material.shader.isSupported) return;

            // D3D12 forbids an upload inside a native raster pass. Grow the
            // camera's instance buffer only when the previous peak is exceeded.
            if (instances == null || instances.count < bulbs.Count)
            {
                instances?.Dispose();
                instances = null;
                instances = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    Mathf.NextPowerOfTwo(bulbs.Count), 8 * sizeof(float));
            }
            instances.SetData(bulbs);
            var buffer = graph.ImportBuffer(instances);
            using var builder = graph.AddRasterRenderPass<PassData>("FF light glows", out var data);
            data.Material = material;
            data.Properties = properties;
            data.Count = bulbs.Count;
            data.Buffer = buffer;
            builder.UseBuffer(buffer, AccessFlags.Read);
            builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
            builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
            builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
            {
                pass.Properties.SetBuffer(Instances, (GraphicsBuffer)pass.Buffer);
                try
                {
                    context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, 0, MeshTopology.Triangles,
                        6, pass.Count, pass.Properties);
                }
                finally { pass.Properties.Clear(); }
            });
        }

        public void Dispose()
        {
            Clear();
            properties.Clear();
            instances?.Dispose();
            instances = null;
            CoreUtils.Destroy(material);
            material = null;
        }
    }
}
