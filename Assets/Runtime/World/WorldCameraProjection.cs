using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace FFOne.World
{
    // Keep an admitted terrain tile intact even when its far edge extends
    // beyond the camera's visibility setting.
    [DefaultExecutionOrder(10000)]
    [RequireComponent(typeof(Camera), typeof(Skybox))]
    public sealed class WorldCameraProjection : MonoBehaviour
    {
        static readonly int FogId = Shader.PropertyToID("_FFWorldFog");
        static readonly int ImmersionId = Shader.PropertyToID("_FFWorldImmersion");
        static readonly int LightId = Shader.PropertyToID("_FFWorldAmbienceLight");
        static readonly int TintId = Shader.PropertyToID("_Tint");
        readonly Dictionary<EntityId, (Vector4 fog, Vector4 light, float immersion)> cameraRestore = new();
        readonly Dictionary<Vector2Int, (float density, Color fog, Color sky, Color light, Scene owner, Material material)> lighting = new();
        [SerializeField] WorldStreamer stream;
        Camera view;
        UniversalAdditionalCameraData pipeline;
        CameraOverrideOption previousDepth;
        Skybox skybox;
        Material previousSky, skySource, sky;
        Scene skyOwner;
        CameraClearFlags previousClearFlags;
        WorldGlowPass glow;
        WorldUnderwaterPass underwater;
        float gameplayHorizon = WorldObjectRange.DefaultHorizon;
        float requestedHorizon = WorldObjectRange.DefaultHorizon;
        bool tutorial, hasAtmosphere, glowEnabled;
        Vector4 fog, light, previousShaderFog, previousShaderLight;
        bool previousFog;
        FogMode previousMode;
        float previousDensity;
        Color previousColor, previousBackground;

        void Awake()
        {
            view = GetComponent<Camera>();
            skybox = GetComponent<Skybox>();
        }

        internal void Configure(WorldStreamer source, bool tutorial)
        {
            if (!view) view = GetComponent<Camera>();
            if (stream != source || this.tutorial != tutorial)
            {
                RestoreAtmosphere();
                lighting.Clear();
            }
            stream = source;
            this.tutorial = tutorial;
            if (isActiveAndEnabled && stream)
                foreach (var scene in stream.PresentedScenes) CacheLighting(scene);
            // The tutorial's finite horizon clips the distant infected water.
            if (tutorial)
            {
                view.ResetProjectionMatrix();
                view.ResetCullingMatrix();
            }
        }

        internal void ApplyGraphics(Newtonsoft.Json.Linq.JToken graphics)
        {
            if (graphics == null) return;
            gameplayHorizon = GameplayHorizon((float?)graphics["visibility"] ?? 5);
            ApplyHorizon();
            glowEnabled = (bool?)graphics["glow"] ?? true;
            UpdateGlow();
        }

        void UpdateGlow()
        {
            if (glowEnabled && isActiveAndEnabled)
                glow ??= new WorldGlowPass(view);
            else
            {
                glow?.Dispose();
                glow = null;
            }
        }

        internal static float GameplayHorizon(float value) =>
            WorldObjectRange.DefaultHorizon * Mathf.Clamp(.5f + value * .1f, .5f, 1);

        internal void SetResidentHorizon(float distance)
        {
            if (requestedHorizon == distance) return;
            requestedHorizon = distance;
            ApplyHorizon();
        }

        void ApplyHorizon()
        {
            if (!view) view = GetComponent<Camera>();
            // Cinematics can request a longer view without losing the player's setting.
            view.farClipPlane = requestedHorizon > WorldObjectRange.DefaultHorizon ? requestedHorizon : gameplayHorizon;
        }

        void OnEnable()
        {
            // Shore foam uses the opaque scene depth only on the world camera.
            if (!view) view = GetComponent<Camera>();
            pipeline = view.GetUniversalAdditionalCameraData();
            previousDepth = pipeline.requiresDepthOption;
            pipeline.requiresDepthOption = CameraOverrideOption.On;
            UpdateGlow();
            SceneManager.sceneLoaded += SceneLoaded;
            SceneManager.sceneUnloaded += SceneUnloaded;
            // A disabled camera may have missed an additive load.
            if (stream)
                foreach (var scene in stream.PresentedScenes) CacheLighting(scene);
            RenderPipelineManager.beginCameraRendering += BeforeRender;
            RenderPipelineManager.endCameraRendering += AfterRender;
        }

        // Portals, reward shots and manual camera renders can change pose after LateUpdate.
        // Build the frustum from the same view matrix that will draw this frame.
        void BeforeRender(ScriptableRenderContext context, Camera camera)
        {
            if (!view || !view.isActiveAndEnabled) return;
            Immersion immersion = default;
            if (camera == view)
            {
                if (!tutorial) Apply(view);
                // A corner of the near plane can touch the liquid before the lens does.
                var eye = view.transform.position;
                var corner = view.ViewportToWorldPoint(new Vector3(1, 1, view.nearClipPlane));
                immersion = Immersion.Sample(view.gameObject.scene.GetPhysicsScene(), eye, Vector3.Distance(eye, corner));
                if (immersion.HasSurface)
                    (underwater ??= new WorldUnderwaterPass()).Enqueue(view, immersion);
            }
            if (!hasAtmosphere && immersion.Strength <= 0) return;
            // Portraits use the same shaders as the world. Scope their neutral
            // lighting to their own render, including a render before LateUpdate.
            if (camera != view && camera.TryGetComponent<WorldCameraProjection>(out var other) && other.isActiveAndEnabled)
                return;
            var oldFog = Shader.GetGlobalVector(FogId);
            var oldLight = Shader.GetGlobalVector(LightId);
            float oldImmersion = Shader.GetGlobalFloat(ImmersionId);
            if (camera != view && oldFog.w == 0 && oldLight == Vector4.one && oldImmersion == 0) return;
            cameraRestore[camera.GetEntityId()] = (oldFog, oldLight, oldImmersion);
            Shader.SetGlobalFloat(ImmersionId, immersion.Strength);
            Shader.SetGlobalVector(FogId, camera == view ? immersion.Fog(hasAtmosphere ? fog : oldFog) : Vector4.zero);
            Shader.SetGlobalVector(LightId, camera == view && hasAtmosphere ? light : Vector4.one);
        }

        void AfterRender(ScriptableRenderContext context, Camera camera)
        {
            if (!cameraRestore.Remove(camera.GetEntityId(), out var previous)) return;
            Shader.SetGlobalFloat(ImmersionId, previous.immersion);
            Shader.SetGlobalVector(FogId, previous.fog);
            Shader.SetGlobalVector(LightId, previous.light);
        }

        void LateUpdate()
        {
            if (!view || !view.isActiveAndEnabled) return;
            if (!tutorial) Apply(view);
            if (!stream || lighting.Count == 0) return;
            if (!hasAtmosphere) CaptureAtmosphere();
            UpdateSky();
            SampleAtmosphere(view.transform.position);
        }

        void CaptureAtmosphere()
        {
            previousFog = RenderSettings.fog;
            previousMode = RenderSettings.fogMode;
            previousColor = RenderSettings.fogColor;
            previousDensity = RenderSettings.fogDensity;
            previousShaderFog = Shader.GetGlobalVector(FogId);
            previousShaderLight = Shader.GetGlobalVector(LightId);
            previousBackground = view.backgroundColor;
            previousSky = skybox.material;
            previousClearFlags = view.clearFlags;
            hasAtmosphere = true;
        }

        void UpdateSky()
        {
            // The player selects the era. A cinematic camera may sample fog
            // across a border without changing the sky above the player.
            lighting.TryGetValue(WorldTileReference.Grid(stream.Anchor), out var entry);
            var source = tutorial ? previousSky : entry.material;
            if (!source)
            {
                ReleaseSky();
                return;
            }
            skyOwner = tutorial ? default : entry.owner;
            if (sky && skySource == source) return;
            if (sky && sky.shader == source.shader) sky.CopyPropertiesFromMaterial(source);
            else
            {
                if (sky) CoreUtils.Destroy(sky);
                sky = new Material(source);
            }
            skySource = source;
            skybox.material = sky;
            view.clearFlags = CameraClearFlags.Skybox;
        }

        void ReleaseSky()
        {
            if (sky)
            {
                if (skybox) skybox.material = previousSky;
                if (view) view.clearFlags = previousClearFlags;
                CoreUtils.Destroy(sky);
            }
            sky = skySource = null;
            skyOwner = default;
        }

        void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (stream && WorldStreamer.ForScene(scene) == stream) CacheLighting(scene);
        }

        void SceneUnloaded(Scene scene)
        {
            if (scene == skyOwner) ReleaseSky();
            // Addressables can release all textures of this scene's material.
            // Keep the numeric samples for pans near a recently unloaded border.
            foreach (var pair in lighting)
            {
                var sample = pair.Value;
                if (sample.owner != scene) continue;
                sample.owner = default;
                sample.material = null;
                lighting[pair.Key] = sample;
                break;
            }
        }

        internal void CacheLighting(Scene scene)
        {
            if (WorldTileReference.TryParse(scene.name, out var grid)) lighting[grid] = ReadLighting(scene);
        }

        // Unity exposes only the active scene's RenderSettings. Read each additive
        // scene once and restore the active scene before returning to the caller.
        static (float density, Color fog, Color sky, Color light, Scene owner, Material material) ReadLighting(Scene scene)
        {
            var previous = SceneManager.GetActiveScene();
            if (previous != scene && !SceneManager.SetActiveScene(scene))
                throw new System.InvalidOperationException("Cannot read lighting for " + scene.name);
            try
            {
                return (RenderSettings.fog ? RenderSettings.fogDensity : 0, RenderSettings.fogColor,
                    RenderSettings.ambientSkyColor, RenderSettings.ambientEquatorColor, scene, RenderSettings.skybox);
            }
            finally
            {
                if (previous != scene) SceneManager.SetActiveScene(previous);
            }
        }

        void SampleAtmosphere(Vector3 position)
        {
            float x = position.x / WorldTileReference.Size - .5f, z = position.z / WorldTileReference.Size - .5f;
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            float tx = Mathf.Clamp01((x - ix - .25f) * 2), tz = Mathf.Clamp01((z - iz - .25f) * 2);
            float total = 0, density = 0;
            Color color = Color.clear, background = Color.clear, illumination = Color.clear;
            for (int dx = 0; dx < 2; dx++)
            for (int dz = 0; dz < 2; dz++)
            {
                float weight = (dx == 0 ? 1 - tx : tx) * (dz == 0 ? 1 - tz : tz);
                if (weight == 0 || !lighting.TryGetValue(new Vector2Int(ix + dx, iz + dz), out var entry)) continue;
                total += weight;
                density += entry.density * weight;
                color += entry.fog * weight;
                background += entry.sky * weight;
                illumination += entry.light * weight;
            }
            if (total > 0)
            {
                density /= total;
                color /= total;
                background /= total;
                illumination /= total;
            }
            else background = illumination = Color.white;

            // Disabled fog must bypass the horizon density floor.
            density = density > 0 ? Mathf.Max(density, Mathf.Sqrt(-Mathf.Log(.02f)) / view.farClipPlane) : 0;
            fog = new Vector4(color.r, color.g, color.b, density);
            light = illumination * .6f + Color.white * .4f;
            Shader.SetGlobalVector(FogId, fog);
            Shader.SetGlobalVector(LightId, light);
            RenderSettings.fog = density > 0;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = color;
            RenderSettings.fogDensity = density;
            view.backgroundColor = background;
            if (sky && sky.HasProperty(TintId))
            {
                // Only the tutorial sky receives the additional white blend.
                Color tint = tutorial ? color * .5f + Color.white * .5f : color;
                tint.a = .85f;
                sky.SetColor(TintId, tint);
            }
        }

        public static void Apply(Camera camera)
        {
            if (!camera || camera.orthographic) return;
            // URP needs a finite far plane to reconstruct the frustum corners.
            // Extend rasterization past a tile diagonal, keeping normal culling.
            var frustum = Matrix4x4.Perspective(camera.fieldOfView, camera.aspect, camera.nearClipPlane, camera.farClipPlane);
            camera.projectionMatrix = Matrix4x4.Perspective(camera.fieldOfView, camera.aspect,
                camera.nearClipPlane, camera.farClipPlane + 2 * WorldTileReference.Size);
            camera.cullingMatrix = frustum * camera.worldToCameraMatrix;
        }

        void OnDisable()
        {
            if (pipeline) pipeline.requiresDepthOption = previousDepth;
            pipeline = null;
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            RenderPipelineManager.beginCameraRendering -= BeforeRender;
            RenderPipelineManager.endCameraRendering -= AfterRender;
            if (view) AfterRender(default, view);
            cameraRestore.Clear();
            lighting.Clear();
            underwater?.Dispose();
            underwater = null;
            glow?.Dispose();
            glow = null;
            RestoreAtmosphere();
            if (!view) return;
            view.ResetProjectionMatrix();
            view.ResetCullingMatrix();
        }

        void RestoreAtmosphere()
        {
            if (!hasAtmosphere) return;
            ReleaseSky();
            previousSky = null;
            RenderSettings.fog = previousFog;
            RenderSettings.fogMode = previousMode;
            RenderSettings.fogColor = previousColor;
            RenderSettings.fogDensity = previousDensity;
            Shader.SetGlobalVector(FogId, previousShaderFog);
            Shader.SetGlobalVector(LightId, previousShaderLight);
            if (view) view.backgroundColor = previousBackground;
            hasAtmosphere = false;
        }

        void OnDestroy()
        {
            glow?.Dispose();
            ReleaseSky();
        }
    }
}
