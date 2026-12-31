using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.Rendering;

namespace FFOne.Content
{
    // NVAPI low latency is independent of the selected URP upscaler.
    internal sealed class NvidiaLatency
    {
        const string Library = "FFOneNvidiaLatency";
        [DllImport(Library)] static extern int LatencyAvailable();
        [DllImport(Library)] static extern int SetLatency(int mode);
        [DllImport(Library)] static extern int BeforeInput();
        int mode, lastFrame = -1;

        internal static bool Available
        {
            get
            {
                if (Application.platform != RuntimePlatform.WindowsPlayer || IntPtr.Size != 8 ||
                    SystemInfo.graphicsDeviceVendorID != 0x10de ||
                    SystemInfo.graphicsDeviceType is not (GraphicsDeviceType.Direct3D11 or GraphicsDeviceType.Direct3D12) ||
                    InputSystem.settings.updateMode != InputSettings.UpdateMode.ProcessEventsInDynamicUpdate)
                    return false;
                try { return LatencyAvailable() != 0; }
                catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
                {
                    Debug.LogWarning("NVIDIA latency plugin unavailable: " + error.Message);
                    return false;
                }
            }
        }

        internal void Apply(int desired)
        {
            if (desired == mode) return;
            if (desired != 0 && !Available)
            {
                if (mode == 0) return;
                desired = 0;
            }
            if (mode != 0) InputSystem.onBeforeUpdate -= PaceInput;
            mode = 0;
            if (SetLatency(desired) == 0)
            {
                Debug.LogWarning("The NVIDIA driver did not accept the requested low latency mode.");
                return;
            }
            mode = desired;
            if (mode != 0) InputSystem.onBeforeUpdate += PaceInput;
        }

        void PaceInput()
        {
            // BeforeRender and XR can trigger additional input updates within one frame.
            if (InputState.currentUpdateType != InputUpdateType.Dynamic || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            if (BeforeInput() != 0) return;
            Apply(0);
            Debug.LogWarning("NVIDIA low latency disabled after a driver error.");
        }
    }
}
