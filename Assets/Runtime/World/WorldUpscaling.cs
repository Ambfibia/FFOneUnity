using System;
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
        UniversalRenderPipelineAsset active;
        UniversalRenderPipeline pipeline;
        float previousScale;
        bool previousMsaa;
        int choice, preset;
        Vector2Int display;
        HDRColorBufferPrecision previousPrecision;
        FSR3Options fsr;
        DLSSOptions dlss;
        DLSSQuality previousDlss;
        FSR3Quality previousFsr;
        int framesUntilValidation;
        bool validResolution;
        bool supported;

        internal static bool Available(int mode)
        {
            if (mode == 0) return true;
            if ((uint)mode >= Ids.Length || RenderPipelineManager.currentPipeline is not UniversalRenderPipeline urp ||
                !urp.availableUpscalerIds.Contains(Ids[mode])) return false;
            if (mode == 1) return FSRUtils.IsSupported();
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset ||
                !asset.GetUpscalerOptions(Ids[mode])) return false;
            // The Windows URP FSR 3 plug-in is only built for Direct3D 12.
            if (mode == 2 && SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12) return false;
            if (mode == 3 && SystemInfo.graphicsDeviceVendorID != 0x10de) return false;
            if (!UpscalerRegistry.s_RegisteredUpscalers.TryGetValue(Ids[mode], out var entry) ||
                Activator.CreateInstance(entry.UpscalerType) is not IUpscaler implementation ||
                !implementation.isSupportedOnDevice) return false;
            if (mode != 3) return true;
            var device = UnityEngine.NVIDIA.GraphicsDevice.device;
            if (device == null) return false;
            if (checkedDevice != device)
            {
                checkedDevice = device;
#if UNITY_EDITOR
                // Reloading scripts recreates the managed wrapper, but the exhausted
                // native DLSS command pool survives until this editor session ends.
                const string failedKey = "FFOne.DLSS.OutputFailed";
                if (UnityEditor.SessionState.GetBool(failedKey, false)) return dlssOperational = false;
#endif
                dlssOperational = CheckDlssOutput(device);
                if (!dlssOperational)
                {
#if UNITY_EDITOR
                    UnityEditor.SessionState.SetBool(failedKey, true);
#endif
                    Debug.LogWarning("DLSS failed its render check. Keeping native rendering.");
                }
            }
            return dlssOperational;
        }

        // After a graphics reload NGX can report a valid feature yet leave its UAV
        // unwritten. Verify a known color once per device, never sample the game.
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
                var context = device.CreateFeature(cmd, init);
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
                device.DestroyFeature(cmd, context);
                Graphics.ExecuteCommandBuffer(cmd);
                RenderTexture.active = output;
                sample.ReadPixels(new Rect(width / 2, height / 2, 1, 1), 0, 0, false);
                return sample.GetPixel(0, 0).g > .25f;
            }
            finally
            {
                RenderTexture.active = previous;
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
            choice = mode;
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
                foreach (var feature in snapshot.dlssFeatureInfosSpan)
                {
                    var config = feature.initData;
                    if (config.outputRTWidth != display.x || config.outputRTHeight != display.y ||
                        config.quality != NvidiaModes[preset]) continue;
                    // A feature can initialize successfully without evaluating a single frame.
                    if (feature.validFeature && feature.execData.subrectWidth > 0 && feature.execData.subrectHeight > 0)
                        continue;
                    Debug.LogWarning($"DLSS failed at {display} ({config.quality}). Using native resolution.");
                    return false;
                }
                return true;
            }
            finally { device.DeleteDebugView(snapshot); }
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
                display = default;
                dlss = supported && choice == 3 ? asset.GetUpscalerOptions(Ids[3]) as DLSSOptions : null;
                fsr = supported && choice == 2 ? asset.GetUpscalerOptions(Ids[2]) as FSR3Options : null;
            }
            if (!supported || !CanRender(view) || !urp.SetUpscaler(Ids[choice])) return false;
            active = asset;
            previousMsaa = view.allowMSAA;
            previousScale = asset.renderScale;
            if (choice >= 2) view.allowMSAA = false;
            previousPrecision = asset.hdrColorBufferPrecision;
            if (dlss)
            {
                previousDlss = dlss.dlssQualityMode;
                dlss.dlssQualityMode = NvidiaModes[preset];
                // NGX writes a UAV. Avoid the packed R11G11B10 HDR screen path.
                asset.hdrColorBufferPrecision = HDRColorBufferPrecision._64Bits;
            }
            if (fsr)
            {
                previousFsr = fsr.fsr3QualityMode;
                fsr.fsr3QualityMode = AmdModes[preset];
            }
            asset.renderScale = Scales[preset];
            return true;
        }

        internal void End(Camera view)
        {
            if (!active) return;
            active.renderScale = previousScale;
            active.hdrColorBufferPrecision = previousPrecision;
            if (dlss) dlss.dlssQualityMode = previousDlss;
            if (fsr) fsr.fsr3QualityMode = previousFsr;
            view.allowMSAA = previousMsaa;
            if (pipeline == RenderPipelineManager.currentPipeline) pipeline.SetUpscaler(Ids[0]);
            active = null;
        }
    }
}
