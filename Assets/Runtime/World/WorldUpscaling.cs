using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    // URP exposes registered IDs even when the vendor plug-in cannot run on this GPU.
    internal sealed class WorldUpscaling
    {
        static readonly string[] Ids = { "unity.auto", "amd.fsr1", "amd.fsr3", "nvidia.dlss4" };
        UniversalRenderPipelineAsset active;
        UniversalRenderPipeline pipeline;
        float previousScale;
        bool previousMsaa;
        int choice;
        bool supported;

        internal static bool Available(int mode)
        {
            if (mode == 0) return true;
            if ((uint)mode >= Ids.Length || RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp ||
                !urp.availableUpscalerIds.Contains(Ids[mode])) return false;
            if (mode == 1) return FSRUtils.IsSupported();
            // The Windows URP FSR 3 plug-in is only built for Direct3D 12.
            if (mode == 2 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return false;
            if (mode == 3 && SystemInfo.graphicsDeviceVendorID != 0x10de) return false;
            return UpscalerRegistry.s_RegisteredUpscalers.TryGetValue(Ids[mode], out var entry) &&
                Activator.CreateInstance(entry.UpscalerType) is IUpscaler implementation && implementation.isSupportedOnDevice;
        }

        internal void Configure(int mode)
        {
            if (choice == mode) return;
            choice = mode;
            pipeline = null;
        }

        // Restrict reduced resolution and temporal history to the main game camera.
        internal bool Begin(Camera view)
        {
            if (choice == 0 || GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset ||
                RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp) return false;
            if (pipeline != urp)
            {
                pipeline = urp;
                supported = Available(choice);
            }
            if (!supported || !urp.SetUpscaler(Ids[choice])) return false;
            active = asset;
            previousMsaa = view.allowMSAA;
            previousScale = asset.renderScale;
            if (choice >= 2) view.allowMSAA = false;
            asset.renderScale = 2f / 3;
            return true;
        }

        internal void End(Camera view)
        {
            if (!active) return;
            active.renderScale = previousScale;
            view.allowMSAA = previousMsaa;
            if (pipeline == RenderPipelineManager.currentPipeline) pipeline.SetUpscaler(Ids[0]);
            active = null;
        }
    }
}
