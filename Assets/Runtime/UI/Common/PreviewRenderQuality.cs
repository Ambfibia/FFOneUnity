using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Player and Nano previews use the same physical-pixel render budget.</summary>
    public static class PreviewRenderQuality
    {
        internal static void Configure(Camera camera)
        {
            // Render at the requested texture size even with a temporal world upscaler.
            camera.cameraType = CameraType.Preview;
            camera.allowHDR = false;
            camera.allowMSAA = true;
            camera.allowDynamicResolution = false;
            var data = camera.GetUniversalAdditionalCameraData();
            data.renderShadows = false;
            data.renderPostProcessing = false;
            data.antialiasing = AntialiasingMode.None;
        }

        public static Vector2Int Resolution(VisualElement target) =>
            Resolution(target.worldBound.size, target.panel?.scaledPixelsPerPoint ?? 1);

        public static Vector2Int Resolution(Vector2 size, float pixelsPerPoint = 1)
        {
            if (!float.IsFinite(size.x) || !float.IsFinite(size.y) || size.x <= 0 || size.y <= 0)
                return Vector2Int.one;
            if (!float.IsFinite(pixelsPerPoint) || pixelsPerPoint <= 0) pixelsPerPoint = 1;
            // worldBound includes element transforms, but is still measured in panel points.
            // Render at twice the displayed pixel size so thin outlines survive downsampling.
            float scale = Mathf.Min(2 * pixelsPerPoint, 4096 / Mathf.Max(size.x, size.y));
            return new Vector2Int(Mathf.Max(1, Mathf.CeilToInt(size.x * scale)), Mathf.Max(1, Mathf.CeilToInt(size.y * scale)));
        }

        internal static int SupportedSamples(RenderTextureDescriptor descriptor)
        {
            descriptor.msaaSamples = 4;
            return Mathf.Max(1, SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor));
        }

        public static RenderTexture Create(Vector2Int size, string name)
        {
            // URP resolves the multisampled scene into this texture for UI Toolkit.
            // A multisampled destination would also require a second depth resolve in the editor.
            return new RenderTexture(size.x, size.y, 24, RenderTextureFormat.ARGB32)
            {
                name = name, filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp, useDynamicScale = false
            };
        }
    }
}
