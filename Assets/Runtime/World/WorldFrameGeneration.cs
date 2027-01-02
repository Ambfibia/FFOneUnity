using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    // Only the world camera publishes inputs. The native presenter needs the final
    // back buffer (including UI Toolkit), which is not yet available in this pass.
    internal sealed class WorldFrameGeneration : ScriptableRenderPass, IDisposable
    {
        const string Library = "GfxPluginFFOneFrameGeneration";
        [DllImport(Library)] static extern int GeneratorAvailable(int mode);
        [DllImport(Library)] static extern IntPtr GetFrameCallback(out int eventId);
        [DllImport(Library)] static extern IntPtr QueueFrame(in Frame data);
        [DllImport(Library)] static extern void BeforeInput(ulong frameId);
        [DllImport(Library)] static extern void BeforeRender(ulong frameId, int mode);

        [StructLayout(LayoutKind.Sequential)]
        struct Frame
        {
            public IntPtr Depth, Motion, Hudless;
            public int Width, Height, RenderWidth, RenderHeight;
            public float Near, Far, FovY, DeltaMs;
            public Vector2 Jitter;
            public Matrix4x4 Projection, View;
            public int Reset, Mode;
            public ulong Id;
        }

        sealed class FramePass
        {
            internal Frame Data;
            internal IntPtr Callback;
            internal int EventId;
        }

        internal int Mode { get; }
        readonly Material copy;
        readonly IntPtr callback;
        readonly int eventId;
        RTHandle depth, motion, hudless;
        IntPtr depthPtr, motionPtr, hudlessPtr;
        int previous = -1;
        int lastInput = -1;
        internal bool Suspended { get; set; }

        internal static bool Available(int mode)
        {
            if (mode == 0) return true;
            if (mode is not (1 or 2) || Application.platform != RuntimePlatform.WindowsPlayer ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12 || IntPtr.Size != 8 ||
                mode == 2 && SystemInfo.graphicsDeviceVendorID != 0x10de) return false;
            try { return GeneratorAvailable(mode) != 0; }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                Debug.LogWarning("Frame generation unavailable: " + e.Message);
                return false;
            }
        }

        internal WorldFrameGeneration(int mode)
        {
            Mode = mode;
            callback = GetFrameCallback(out eventId);
            copy = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("FrameGeneration"));
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion);
            if (mode == 2) InputSystem.onBeforeUpdate += PaceInput;
        }

        bool CanPresent => !Suspended && Application.isFocused && Screen.fullScreenMode != FullScreenMode.ExclusiveFullScreen
            && Time.timeScale > 0 && callback != IntPtr.Zero;

        void PaceInput()
        {
            if (!CanPresent || InputState.currentUpdateType != InputUpdateType.Dynamic || lastInput == Time.frameCount) return;
            lastInput = Time.frameCount;
            BeforeInput((ulong)lastInput);
        }

        internal void Enqueue(Camera camera, ScriptableRenderer renderer)
        {
            // A manual re-render in the same frame has no corresponding Present.
            // Sending it twice would disable the native presenter for the session.
            if (previous == Time.frameCount || !CanPresent || camera.targetTexture || camera.targetDisplay != 0 || !copy ||
                camera.pixelWidth != Screen.width || camera.pixelHeight != Screen.height) return;
            if (Mode == 2 && lastInput != Time.frameCount) return;
            BeforeRender((ulong)Time.frameCount, Mode);
            renderer.EnqueuePass(this);
        }

        static bool Allocate(ref RTHandle handle, ref IntPtr pointer, int width, int height, GraphicsFormat format, string name)
        {
            if (handle != null && handle.rt && handle.rt.IsCreated() &&
                handle.rt.width == width && handle.rt.height == height) return false;
            Release(ref handle, ref pointer);
            var next = RTHandles.Alloc(width, height, colorFormat: format, name: name);
            try
            {
                pointer = next.rt.GetNativeTexturePtr();
                handle = next;
                return true;
            }
            catch
            {
                next.Release();
                throw;
            }
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer context)
        {
            var resources = context.Get<UniversalResourceData>();
            var cameraData = context.Get<UniversalCameraData>();
            var camera = cameraData.camera;
            if (resources.isActiveTargetBackBuffer || !resources.cameraDepthTexture.IsValid() ||
                !resources.motionVectorColor.IsValid()) return;

            var source = graph.GetTextureDesc(resources.motionVectorColor);
            int w = source.width, h = source.height;
            int width = camera.pixelWidth, height = camera.pixelHeight;
            // Minimized windows and a pending resize can expose mismatched inputs.
            // Both native providers allocate at most the display resolution.
            if (w <= 0 || h <= 0 || w > width || h > height) return;
            bool reset = Allocate(ref depth, ref depthPtr, w, h, GraphicsFormat.R32_SFloat, "FG depth");
            reset |= Allocate(ref motion, ref motionPtr, w, h, GraphicsFormat.R16G16_SFloat, "FG velocity");
            reset |= Allocate(ref hudless, ref hudlessPtr, width, height, GraphicsFormat.R8G8B8A8_UNorm, "FG scene");
            var depthOut = graph.ImportTexture(depth);
            var motionOut = graph.ImportTexture(motion);
            var colorOut = graph.ImportTexture(hudless);
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(resources.cameraDepthTexture, depthOut, copy, 0), "FG depth");
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(resources.motionVectorColor, motionOut, copy, 1), "FG velocity");
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(resources.activeColorTexture, colorOut, copy, 2), "FG scene");

            using var builder = graph.AddUnsafePass<FramePass>("FF frame generation", out var pass);
            builder.UseTexture(depthOut);
            builder.UseTexture(motionOut);
            builder.UseTexture(colorOut);
            builder.AllowPassCulling(false);
            pass.Callback = callback;
            pass.EventId = eventId;
            var projection = camera.projectionMatrix;
            pass.Data = new Frame
            {
                Depth = depthPtr, Motion = motionPtr, Hudless = hudlessPtr,
                Width = width, Height = height, RenderWidth = w, RenderHeight = h,
                Near = camera.nearClipPlane, Far = projection.decomposeProjection.zFar,
                FovY = Mathf.Deg2Rad * camera.fieldOfView, DeltaMs = Time.unscaledDeltaTime * 1000f,
                Jitter = context.Contains<UpscalingIO>() ? context.Get<UpscalingIO>().subpixelJitter : Vector2.zero,
                Projection = GL.GetGPUProjectionMatrix(projection, false), View = cameraData.GetViewMatrix(),
                Reset = reset || previous != Time.frameCount - 1 ? 1 : 0, Mode = Mode, Id = (ulong)Time.frameCount
            };
            previous = Time.frameCount;
            builder.SetRenderFunc(static (FramePass data, UnsafeGraphContext ctx) =>
            {
                var packet = QueueFrame(in data.Data);
                if (packet == IntPtr.Zero) return;
                var commands = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                // Unity separates command-list recording and graphics-queue access on D3D12.
                commands.IssuePluginEventAndData(data.Callback, data.EventId, packet);
                commands.IssuePluginEventAndData(data.Callback, data.EventId + 1, packet);
            });
        }

        static void Release(ref RTHandle handle, ref IntPtr pointer)
        {
            handle?.Release();
            handle = null;
            pointer = IntPtr.Zero;
        }

        public void Dispose()
        {
            if (Mode == 2) InputSystem.onBeforeUpdate -= PaceInput;
            Release(ref depth, ref depthPtr);
            Release(ref motion, ref motionPtr);
            Release(ref hudless, ref hudlessPtr);
            CoreUtils.Destroy(copy);
        }
    }
}
