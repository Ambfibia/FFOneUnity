using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    // Every camera supplies a complete set of FF shader inputs, including cameras
    // drawing into a RenderTexture before the first world frame.
    public sealed class WorldRenderFeature : ScriptableRendererFeature
    {
        const int PreviewLayers = CameraLayers.PreviewMask | (1 << CameraLayers.Ship);
        const int MultisampledLayers = (1 << CameraLayers.Avatar) | (1 << CameraLayers.Nano);
        [SerializeField] internal RenderObjects[] characterOutlines = System.Array.Empty<RenderObjects>();
        RenderObjectsPass[] previewOutlines;
        WorldLightingPass neutral, preview;

        public override void Create()
        {
            neutral = new WorldLightingPass();
            preview = new WorldLightingPass { requiresIntermediateTexture = true };
            // URP skips RenderObjects on preview cameras. Reuse the authored ink
            // passes so portraits and the ship keep the same queues and timing.
            previewOutlines = new RenderObjectsPass[characterOutlines.Length];
            for (int i = 0; i < characterOutlines.Length; i++)
            {
                if (!characterOutlines[i]) continue;
                var settings = characterOutlines[i].settings;
                var filter = settings.filterSettings;
                previewOutlines[i] = new RenderObjectsPass(settings.passTag, settings.Event, filter.PassNames,
                    filter.RenderQueueType, filter.LayerMask & PreviewLayers, settings.cameraSettings);
            }
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var camera = renderingData.cameraData.camera;
            bool isPreview = renderingData.cameraData.cameraType == CameraType.Preview &&
                camera.cullingMask != 0 && (camera.cullingMask & ~PreviewLayers) == 0;
            if (camera.TryGetComponent<WorldCameraProjection>(out var world) && world.CanRender)
                world.EnqueuePasses(renderer);
            else if (isPreview && (camera.cullingMask & MultisampledLayers) != 0 && camera.targetTexture && camera.allowMSAA)
            {
                // This descriptor controls the intermediate color and depth attachments.
                // The camera's output texture is the resolved image consumed by UI Toolkit.
                ref var descriptor = ref renderingData.cameraData.cameraTargetDescriptor;
                descriptor.msaaSamples = UI.PreviewRenderQuality.SupportedSamples(descriptor);
                renderer.EnqueuePass(preview);
            }
            else
                renderer.EnqueuePass(neutral);

            if (!isPreview) return;
            for (int i = 0; i < previewOutlines.Length; i++)
                if (characterOutlines[i] && characterOutlines[i].isActive)
                    renderer.EnqueuePass(previewOutlines[i]);
        }
    }

    internal sealed class WorldLightingPass : ScriptableRenderPass
    {
        static readonly int FogId = Shader.PropertyToID("_FFWorldFog");
        static readonly int ImmersionId = Shader.PropertyToID("_FFWorldImmersion");
        static readonly int LightId = Shader.PropertyToID("_FFWorldAmbienceLight");
        static readonly int DarknessId = Shader.PropertyToID("_FFWorldDarkness");
        static readonly int OverheadDimmingId = Shader.PropertyToID("_FFOverheadDimming");
        static readonly int GrassContactId = Shader.PropertyToID("_FFGrassContact");
        static readonly int NpcContactsId = Shader.PropertyToID("_FFGrassNpcs");
        static readonly int NpcCountId = Shader.PropertyToID("_FFGrassNpcCount");
        static readonly int WindId = Shader.PropertyToID("_FFGrassWind");
        static readonly int FoliageWindId = Shader.PropertyToID("_FFFoliageWind");

        internal struct Lighting
        {
            internal Vector4 Fog, Light, Darkness, Contact, Wind, FoliageWind;
            internal float Immersion, OverheadDimming;
            internal Vector4[] Contacts;
            internal int ContactCount;
        }

        sealed class PassData
        {
            internal Lighting Values;
        }

        internal Lighting Values = new() { Light = Vector4.one };

        internal WorldLightingPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRendering;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            using var builder = graph.AddRasterRenderPass<PassData>("FF camera lighting", out var pass);
            pass.Values = Values;
            builder.AllowGlobalStateModification(true);
            builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
            {
                var lighting = data.Values;
                var cmd = context.cmd;
                cmd.SetGlobalVector(FogId, lighting.Fog);
                cmd.SetGlobalVector(LightId, lighting.Light);
                cmd.SetGlobalVector(DarknessId, lighting.Darkness);
                cmd.SetGlobalFloat(OverheadDimmingId, lighting.OverheadDimming);
                cmd.SetGlobalFloat(ImmersionId, lighting.Immersion);
                cmd.SetGlobalVector(GrassContactId, lighting.Contact);
                cmd.SetGlobalVector(WindId, lighting.Wind);
                cmd.SetGlobalVector(FoliageWindId, lighting.FoliageWind);
                if (lighting.ContactCount > 0) cmd.SetGlobalVectorArray(NpcContactsId, lighting.Contacts);
                cmd.SetGlobalFloat(NpcCountId, lighting.ContactCount);
            });
        }
    }
}
