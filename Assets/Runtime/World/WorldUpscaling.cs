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
        static UnityEngine.NVIDIA.GraphicsDevice checkedDevice;
        static bool dlssOperational;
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
            if ((uint)mode >= Ids.Length || RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp ||
                !urp.availableUpscalerIds.Contains(Ids[mode])) return false;
            if (mode == 1) return FSRUtils.IsSupported();
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset ||
                !asset.GetUpscalerOptions(Ids[mode])) return false;
            // URP already instantiated the registered upscalers. Creating another
            // DLSSIUpscaler here resets the native slot allocator in the Editor:
            // cleanup of the old camera then destroys the newly allocated feature.
            if (mode == 2)
                return SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 &&
                    UnityEngine.AMD.GraphicsDevice.device?.IsFeatureAvailable(UnityEngine.AMD.GraphicsDeviceFeature.FSRUpscale3) == true;
            if (SystemInfo.graphicsDeviceVendorID != 0x10de) return false;
            var device = UnityEngine.NVIDIA.GraphicsDevice.device;
            if (device == null || !device.IsFeatureAvailable(UnityEngine.NVIDIA.GraphicsDeviceFeature.DLSS)) return false;
            if (checkedDevice != device)
            {
                checkedDevice = device;
                dlssOperational = CheckDlssOutput(device);
                if (!dlssOperational) Debug.LogWarning("DLSS failed its render check. Keeping native rendering.");
            }
            return dlssOperational;
        }

        // After a graphics reload NGX can report a valid feature yet leave its UAV
        // unwritten. Verify a known color outside of the scene render targets.
        static bool CheckDlssOutput(UnityEngine.NVIDIA.GraphicsDevice device)
        {
            const int width = 1280, height = 720;
            const DLSSQuality quality = DLSSQuality.MaximumQuality;
            if (!device.GetOptimalSettings(width, height, quality, out var settings) ||
                settings.outRenderWidth == 0 || settings.outRenderHeight == 0) return false;
            int w = (int)settings.outRenderWidth, h = (int)settings.outRenderHeight;
            var color = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
            var depth = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RFloat);
            var motion = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.RGHalf);
            var output = RenderTexture.GetTemporary(new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGBHalf, 0)
                { enableRandomWrite = true });
            var sample = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
            var previous = RenderTexture.active;
            using var cmd = new CommandBuffer { name = "Check DLSS output" };
            DLSSContext context = null;
            try
            {
                var init = new DLSSCommandInitializationData
                {
                    inputRTWidth = (uint)w, inputRTHeight = (uint)h,
                    outputRTWidth = width, outputRTHeight = height, quality = quality
                };
                init.SetFlag(DLSSFeatureFlags.IsHDR, true);
                init.SetFlag(DLSSFeatureFlags.MVLowRes, true);
                init.SetFlag(DLSSFeatureFlags.DepthInverted, SystemInfo.usesReversedZBuffer);
                context = device.CreateFeature(cmd, init);
                if (context == null) return false;
                context.executeData = new DLSSCommandExecutionData
                {
                    subrectWidth = (uint)w, subrectHeight = (uint)h, preExposure = 1,
                    mvScaleX = -w, mvScaleY = -h, reset = 1
                };
                var textures = new DLSSTextureTable { colorInput = color, depth = depth, motionVectors = motion, colorOutput = output };
                cmd.SetRenderTarget(color);
                cmd.ClearRenderTarget(false, true, Color.green);
                cmd.SetRenderTarget(depth);
                cmd.ClearRenderTarget(false, true, Color.gray);
                cmd.SetRenderTarget(motion);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(output);
                cmd.ClearRenderTarget(false, true, Color.clear);
                cmd.SetRenderTarget(BuiltinRenderTextureType.None);
                device.ExecuteDLSS(cmd, context, textures);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = output;
                sample.ReadPixels(new Rect(width / 2, height / 2, 1, 1), 0, 0, false);
                return sample.GetPixel(0, 0).g > .25f;
            }
            finally
            {
                RenderTexture.active = previous;
                // ReadPixels waits for the recorded evaluation. Release the feature
                // separately so its native slot stays alive until that work completes.
                if (context != null)
                {
                    cmd.Clear();
                    device.DestroyFeature(cmd, context);
                    Graphics.ExecuteCommandBuffer(cmd);
                }
                CoreUtils.Destroy(sample);
                RenderTexture.ReleaseTemporary(output);
                RenderTexture.ReleaseTemporary(color);
                RenderTexture.ReleaseTemporary(depth);
                RenderTexture.ReleaseTemporary(motion);
            }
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
            // NGX writes a UAV. Avoid the packed R11G11B10 HDR screen path.
            profile.hdrColorBufferPrecision = mode == 3 ? HDRColorBufferPrecision._64Bits : source.hdrColorBufferPrecision;
            profile.renderScale = mode == 0 ? source.renderScale : Scales[preset];
            activeMode = mode;
            return mode;
        }
    }
}
