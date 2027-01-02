using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace FFOne.Editor
{
    [Serializable]
    internal struct IconFrame
    {
        public float Yaw, Pitch, Zoom, ShiftX, ShiftY;
        public int Outline;
        public Color Ink;

        internal static IconFrame Default(bool nano) => new()
        {
            Pitch = 5, Zoom = 1, Outline = nano ? 2 : 0, Ink = new Color32(17, 12, 24, 255)
        };
    }

    internal static class IconGenerator
    {
        internal const int Size = 128;
        const int Samples = 4;
        const int Resolution = Size * Samples;
        const string NanoRoot = "Assets/Characters/Nanos";

        internal static bool IsNano(GameObject prefab) =>
            prefab && AssetDatabase.GetAssetPath(prefab).StartsWith(NanoRoot + "/", StringComparison.Ordinal);

        internal static string[] NanoPaths() => AssetDatabase.FindAssets("t:Prefab", new[] { NanoRoot })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(path => path == $"{NanoRoot}/{Path.GetFileNameWithoutExtension(path)}/Prefabs/{Path.GetFileName(path)}")
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();

        internal static Texture2D Render(GameObject prefab, IconFrame frame) =>
            Render(prefab, frame, new IconEquipment().For(prefab).FirstOrDefault());

        internal static Texture2D Render(GameObject prefab, IconFrame frame, IconEquipment.Variant variant, JToken appearance = null)
        {
            if (appearance == null && (!prefab || !AssetDatabase.Contains(prefab)))
                throw new InvalidOperationException("Выберите префаб или модель в Project.");
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Для генерации иконок остановите Play Mode.");
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                throw new InvalidOperationException("Для рендера иконок требуется графическое устройство.");

            var materials = new List<Material>();
            var scene = EditorSceneManager.NewPreviewScene();
            var previous = RenderTexture.active;
            RenderTexture target = null;
            Texture2D readback = null;
            Camera camera = null;
            try
            {
                var root = new GameObject("Icon studio") { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(root, scene);
                var model = root;
                if (appearance != null) NpcPreview.ApplyAppearance(root, appearance);
                else model = Object.Instantiate(IconEquipment.Resolve(prefab), root.transform, false);
                variant?.Apply(model, materials);
                model.SetActive(true);
                foreach (var light in model.GetComponentsInChildren<Light>()) light.enabled = false;
                foreach (var view in model.GetComponentsInChildren<Camera>()) view.enabled = false;
                foreach (var particle in model.GetComponentsInChildren<ParticleSystemRenderer>()) particle.enabled = false;
                if (appearance == null) SamplePose(model);
                camera = new GameObject("Icon camera").AddComponent<Camera>();
                camera.transform.SetParent(root.transform, false);
                camera.enabled = false;
                camera.scene = scene;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.allowHDR = false;
                camera.allowMSAA = false;
                camera.orthographic = true;
                camera.aspect = 1;
                var pipeline = camera.GetUniversalAdditionalCameraData();
                pipeline.renderPostProcessing = false;
                pipeline.renderShadows = false;
                Position(camera, model, frame);
                var key = new GameObject("Key light").AddComponent<Light>();
                key.transform.SetParent(root.transform, false);
                key.type = LightType.Directional;
                key.intensity = 1.1f;
                key.transform.rotation = camera.transform.rotation * Quaternion.Euler(28, 22, 0);

                target = RenderTexture.GetTemporary(Resolution, Resolution, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                camera.targetTexture = target;
                readback = new Texture2D(Resolution, Resolution, TextureFormat.RGBA32, false, true);
                Color32[] Capture(Color background)
                {
                    camera.backgroundColor = background;
                    var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                    if (RenderPipeline.SupportsRenderRequest(camera, request))
                        RenderPipeline.SubmitRenderRequest(camera, request);
                    else camera.Render();
                    RenderTexture.active = target;
                    readback.ReadPixels(new Rect(0, 0, Resolution, Resolution), 0, 0, false);
                    RenderTexture.active = previous;
                    return readback.GetPixels32();
                }

                // Several game materials write RGB only. Two solid backgrounds let us
                // recover actual coverage, independent of the pipeline's output alpha.
                var pixels = Composite(Capture(Color.black), Capture(Color.white));
                if (!pixels.Any(pixel => pixel.a > 0))
                    throw new InvalidOperationException("Модель вне кадра. Проверьте сдвиг и масштаб.");
                if (frame.Outline > 0) Outline(pixels, frame.Outline, frame.Ink);
                var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
                try
                {
                    texture.name = appearance == null ? prefab.name : $"HNPC_{appearance["index"]}";
                    texture.hideFlags = HideFlags.HideAndDontSave;
                    texture.wrapMode = TextureWrapMode.Clamp;
                    texture.SetPixels32(pixels);
                    texture.Apply();
                    return texture;
                }
                catch
                {
                    Object.DestroyImmediate(texture);
                    throw;
                }
            }
            finally
            {
                RenderTexture.active = previous;
                if (camera) camera.targetTexture = null;
                if (target) RenderTexture.ReleaseTemporary(target);
                if (readback) Object.DestroyImmediate(readback);
                EditorSceneManager.ClosePreviewScene(scene);
                foreach (var material in materials) Object.DestroyImmediate(material);
            }
        }

        static void SamplePose(GameObject model)
        {
            foreach (var animation in model.GetComponentsInChildren<Animation>())
            {
                var stand = animation.Cast<AnimationState>().FirstOrDefault(state =>
                    string.Equals(state.name, "stand1", StringComparison.OrdinalIgnoreCase));
                var clip = stand != null ? stand.clip : null;
                if (!clip) clip = animation.clip;
                if (clip) clip.SampleAnimation(animation.gameObject, 0);
                animation.enabled = false;
            }
            foreach (var animator in model.GetComponentsInChildren<Animator>())
            {
                var clips = NpcPreview.Motions(animator);
                var clip = clips.FirstOrDefault(c => c.name.StartsWith("stand1", StringComparison.OrdinalIgnoreCase));
                if (!clip) clip = clips.FirstOrDefault(c => c.name.StartsWith("idle", StringComparison.OrdinalIgnoreCase));
                animator.fireEvents = false;
                animator.enabled = false;
                if (clip) clip.SampleAnimation(animator.gameObject, 0);
            }
        }

        static void Position(Camera camera, GameObject model, IconFrame frame)
        {
            var rotation = Quaternion.Euler(frame.Pitch, 180 + frame.Yaw, 0);
            var toCamera = Matrix4x4.Rotate(Quaternion.Inverse(rotation));
            var bounds = new Bounds();
            bool started = false;
            void Include(Vector3 point)
            {
                if (started) bounds.Encapsulate(point);
                else { bounds = new Bounds(point, Vector3.zero); started = true; }
            }

            // Animated renderer bounds also include attacks and other poses. Fit
            // the selected frame in camera space so rotated models stay centred.
            var baked = new Mesh();
            var vertices = new List<Vector3>();
            try
            {
                foreach (var renderer in model.GetComponentsInChildren<Renderer>())
                {
                    if (!renderer.enabled || renderer.forceRenderingOff) continue;
                    var transform = toCamera * renderer.localToWorldMatrix;
                    if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
                    {
                        skin.updateWhenOffscreen = true;
                        skin.BakeMesh(baked);
                        baked.GetVertices(vertices);
                        foreach (var vertex in vertices) Include(transform.MultiplyPoint3x4(vertex));
                    }
                    else if (renderer is MeshRenderer or SpriteRenderer)
                    {
                        var box = renderer.localBounds;
                        for (int i = 0; i < 8; ++i)
                            Include(transform.MultiplyPoint3x4(new Vector3(
                                (i & 1) == 0 ? box.min.x : box.max.x,
                                (i & 2) == 0 ? box.min.y : box.max.y,
                                (i & 4) == 0 ? box.min.z : box.max.z)));
                    }
                }
            }
            finally { Object.DestroyImmediate(baked); }
            if (!started || bounds.size.sqrMagnitude < 1e-10f)
                throw new InvalidOperationException("У модели нет видимых мешей.");
            float radius = Mathf.Max(bounds.extents.x, bounds.extents.y);
            camera.orthographicSize = Mathf.Max(.0001f, 1.17f * radius / frame.Zoom);
            float distance = bounds.extents.magnitude * 2 + 1;
            camera.nearClipPlane = .01f;
            camera.farClipPlane = distance * 3;
            var shift = new Vector3(frame.ShiftX, frame.ShiftY, 0) * (camera.orthographicSize * 2 / Size);
            camera.transform.SetPositionAndRotation(rotation * (bounds.center - shift + Vector3.back * distance), rotation);
        }

        static Color32[] Composite(Color32[] black, Color32[] white)
        {
            var pixels = new Color32[Size * Size];
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            for (int y = 0; y < Size; ++y)
            for (int x = 0; x < Size; ++x)
            {
                int alpha = 0, r = 0, g = 0, b = 0;
                for (int j = 0; j < Samples; ++j)
                for (int i = 0; i < Samples; ++i)
                {
                    int k = (y * Samples + j) * Resolution + x * Samples + i;
                    var dark = black[k];
                    var light = white[k];
                    alpha += 255 - Mathf.Clamp((light.r - dark.r + light.g - dark.g + light.b - dark.b) / 3, 0, 255);
                    r += dark.r;
                    g += dark.g;
                    b += dark.b;
                }
                if (alpha == 0) continue;
                var color = new Color((float)r / alpha, (float)g / alpha, (float)b / alpha, alpha / (255f * Samples * Samples));
                pixels[y * Size + x] = linear ? color.gamma : color;
            }
            return pixels;
        }

        internal static void Outline(Color32[] pixels, int width, Color ink)
        {
            // Expand the original silhouette only. Do not feed the newly drawn
            // pixels back into the mask or replace details inside the character.
            var mask = Array.ConvertAll(pixels, color => color.a / 255f);
            var brush = new List<(int x, int y, float weight)>();
            for (int y = -width; y <= width; ++y)
            for (int x = -width; x <= width; ++x)
            {
                float weight = Mathf.Clamp01(width + .5f - Mathf.Sqrt(x * x + y * y));
                if (weight > 0) brush.Add((x, y, weight));
            }
            for (int i = 0; i < pixels.Length; ++i)
            {
                float alpha = mask[i];
                if (alpha >= 1) continue;
                float stroke = 0;
                foreach (var point in brush)
                {
                    int x = i % Size + point.x, y = i / Size + point.y;
                    if (x >= 0 && x < Size && y >= 0 && y < Size)
                        stroke = Mathf.Max(stroke, mask[y * Size + x] * point.weight);
                }
                if (stroke <= 0) continue;
                float extra = stroke * (1 - alpha);
                Color blended = Color.Lerp(pixels[i], ink, extra / (alpha + extra));
                blended.a = alpha + extra;
                pixels[i] = blended;
            }
        }
    }
}
