using System.Linq;
using UnityEngine;
using UnityEngine.AMD;
using UnityEngine.NVIDIA;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    // URP exposes registered IDs even when the vendor plug-in cannot run on this GPU.
    internal sealed class WorldUpscaling
    {
        static readonly string[] Ids = { "unity.auto", "amd.fsr1", "amd.fsr3", "nvidia.dlss4" };
        static readonly float[] Scales = { 1, 2f / 3, 1f / 1.7f, .5f, 1f / 3 };
        static readonly DLSSQuality[] NvidiaModes =
        {
            DLSSQuality.DLAA, DLSSQuality.MaximumQuality, DLSSQuality.Balanced,
            DLSSQuality.MaximumPerformance, DLSSQuality.UltraPerformance
        };
        static readonly FSR3Quality[] AmdModes =
        {
            FSR3Quality.NativeAA, FSR3Quality.Quality, FSR3Quality.Balanced,
            FSR3Quality.Performance, FSR3Quality.UltraPerformance
        };
        UniversalRenderPipeline pipeline;
        int choice, preset, activeMode;
        Vector2Int display;
        int framesUntilValidation;
        bool validResolution;
        bool supported;

        // URP constructs every registered upscaler, even those absent from the quality profile.
#if UNITY_EDITOR_WIN
        // Entering Play Mode registers the plug-ins again just before scene load.
        [UnityEditor.InitializeOnLoadMethod]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
#endif
        internal static void ConfigurePlayerUpscalers()
        {
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            var registered = UpscalerRegistry.s_RegisteredUpscalers;
            var device = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 && FSRUtils.CheckPluginAvailable()
                ? UnityEngine.AMD.GraphicsDevice.device : null;
            if (device == null || !device.IsFeatureAvailable(UnityEngine.AMD.GraphicsDeviceFeature.FSRUpscale4))
                registered.Remove("amd.fsr4");
#if UNITY_EDITOR
            // Keep the project's FSR3 and DLSS profiles editable on other development GPUs.
            if (!Application.isBatchMode) return;
#endif
            if (device == null || !device.IsFeatureAvailable(UnityEngine.AMD.GraphicsDeviceFeature.FSRUpscale3))
                registered.Remove(Ids[2]);
            if (SystemInfo.graphicsDeviceVendorID != 0x10de)
                registered.Remove(Ids[3]);
#endif
        }

        internal static bool Available(int mode)
        {
            if (mode == 0) return true;
            // The settings panel can open before URP has drawn its first camera.
            // The registry and the quality asset are already available at that point.
            if ((uint)mode >= Ids.Length || GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset ||
                !UpscalerRegistry.s_RegisteredUpscalers.ContainsKey(Ids[mode])) return false;
            if (RenderPipelineManager.currentPipeline is UniversalRenderPipeline urp &&
                !urp.availableUpscalerIds.Contains(Ids[mode])) return false;
            if (mode == 1) return FSRUtils.IsSupported();
            if (!asset.GetUpscalerOptions(Ids[mode])) return false;
            // URP already instantiated the registered upscalers. Creating another
            // DLSSIUpscaler here resets the native slot allocator in the Editor:
            // cleanup of the old camera then destroys the newly allocated feature.
            if (mode == 2)
                return SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 &&
                    UnityEngine.AMD.GraphicsDevice.device?.IsFeatureAvailable(UnityEngine.AMD.GraphicsDeviceFeature.FSRUpscale3) == true;
            if (SystemInfo.graphicsDeviceVendorID != 0x10de || !NVUnityPlugin.IsLoaded()) return false;
            var device = UnityEngine.NVIDIA.GraphicsDevice.device ?? UnityEngine.NVIDIA.GraphicsDevice.CreateGraphicsDevice();
            // A second, synthetic NGX context can fail during a graphics reload
            // and invalidate the live camera. Validate the selected mode in CanRender.
            return device != null && device.IsFeatureAvailable(UnityEngine.NVIDIA.GraphicsDeviceFeature.DLSS);
        }

        internal void Configure(int mode, int quality)
        {
            if (choice == mode && preset == quality) return;
            choice = (uint)mode < Ids.Length ? mode : 0;
            preset = Mathf.Clamp(quality, 0, Scales.Length - 1);
            pipeline = null;
        }

        bool CanRender(Camera view)
        {
            var size = new Vector2Int(view.pixelWidth, view.pixelHeight);
            if (size.x <= 0 || size.y <= 0 || view.allowDynamicResolution) return false;
            if (choice != 3) return true;
            if (size == display)
            {
                if (validResolution && framesUntilValidation > 0 && --framesUntilValidation == 0)
                    validResolution = ValidateDlss();
                return validResolution;
            }
            framesUntilValidation = 5;
            display = size;
            // URP falls back to display resolution when this query fails. NGX cannot
            // evaluate an out-of-range input and leaves the output texture unwritten.
            var device = UnityEngine.NVIDIA.GraphicsDevice.device;
            validResolution = device != null && device.GetOptimalSettings((uint)size.x, (uint)size.y,
                NvidiaModes[preset], out var optimal) && optimal.outRenderWidth > 0 && optimal.outRenderHeight > 0;
            if (!validResolution) Debug.LogWarning($"DLSS cannot render {size} at {NvidiaModes[preset]}. Using native resolution.");
            return validResolution;
        }

        // NGX runs on the render thread. Inspect its actual execution status once
        // after warm-up, without reading screen pixels or polling every frame.
        bool ValidateDlss()
        {
            var device = UnityEngine.NVIDIA.GraphicsDevice.device;
            if (device == null) return false;
            var snapshot = device.CreateDebugView();
            if (snapshot == null) return true;
            try
            {
                device.UpdateDebugView(snapshot);
                // URP can omit debug records after a preset change and retain
                // records for other cameras. Only a matching failure is actionable.
                bool matched = false;
                foreach (var feature in snapshot.dlssFeatureInfosSpan)
                {
                    var config = feature.initData;
                    if (config.outputRTWidth != display.x || config.outputRTHeight != display.y ||
                        config.quality != NvidiaModes[preset]) continue;
                    matched = true;
                    // A feature can initialize successfully without evaluating a single frame.
                    if (feature.validFeature && feature.execData.subrectWidth > 0 && feature.execData.subrectHeight > 0)
                        return true;
                }
                if (!matched) return true;
                Debug.LogWarning($"DLSS failed at {display} ({NvidiaModes[preset]}). Using native resolution.");
                return false;
            }
            finally { device.DeleteDebugView(snapshot); }
        }

        // URP owns one upscaler per pipeline. Preview cameras use their native
        // target size, so the selected mode can stay active across camera cuts.
        internal int Apply(Camera view, UniversalRenderPipelineAsset profile, UniversalRenderPipelineAsset source)
        {
            if (GraphicsSettings.currentRenderPipeline != profile ||
                RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp) return 0;
            if (pipeline != urp)
            {
                pipeline = urp;
                supported = choice != 0 && Available(choice);
                display = default;
                activeMode = -1;
            }
            int mode = supported && CanRender(view) ? choice : 0;
            if (mode == activeMode) return mode;
            if (!urp.SetUpscaler(Ids[mode]))
            {
                supported = false;
                mode = 0;
                urp.SetUpscaler(Ids[0]);
            }
            if (mode == 3 && profile.GetUpscalerOptions(Ids[3]) is DLSSOptions dlss)
                dlss.dlssQualityMode = NvidiaModes[preset];
            if (mode == 2 && profile.GetUpscalerOptions(Ids[2]) is FSR3Options fsr)
                fsr.fsr3QualityMode = AmdModes[preset];
            // FSR3 writes a linear UAV. Eight linear bits lose most of the night
            // palette. Keep the floating point intermediate on the world clone.
            profile.supportsHDR = mode == 2 || source.supportsHDR;
            // Use RGBA16F for HDR writes from both native upscalers.
            profile.hdrColorBufferPrecision = mode is 2 or 3 ? HDRColorBufferPrecision._64Bits : source.hdrColorBufferPrecision;
            profile.renderScale = mode == 0 ? source.renderScale : Scales[preset];
            activeMode = mode;
            return mode;
        }
    }
}
