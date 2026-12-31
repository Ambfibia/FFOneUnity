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
        static readonly int DarknessId = Shader.PropertyToID("_FFWorldDarkness");
        static readonly int GrassContactId = Shader.PropertyToID("_FFGrassContact");
        static readonly int TintId = Shader.PropertyToID("_Tint");
        readonly Dictionary<EntityId, (Vector4 fog, Vector4 light, float immersion, Vector4 darkness, Vector4 contact)> cameraRestore = new();
        readonly Dictionary<Vector2Int, (float density, Color fog, Color sky, Color light, Scene owner, Material material)> lighting = new();
        [SerializeField] WorldStreamer stream;
        Camera view;
        UniversalAdditionalCameraData pipeline;
        Volume occlusionVolume;
        readonly WorldUpscaling upscaling = new();
        WorldFrameGeneration frameGeneration;
        int generationMode;
        internal bool SuspendFrameGeneration { get; set; }
        MotionBlur speedBlur;
        bool restorePostProcessing;

        internal void SetSpeedBlur(float intensity)
        {
            if (!speedBlur && intensity <= 0) return;
            if (!speedBlur)
            {
                EnsureCameraVolume();
                speedBlur = occlusionVolume.profile.Add<MotionBlur>(true);
                speedBlur.mode.value = MotionBlurMode.CameraOnly;
                speedBlur.quality.value = MotionBlurQuality.Medium;
            }
            speedBlur.intensity.value = intensity;
            speedBlur.active = intensity > 0;
        }

        void EnsureCameraVolume()
        {
            if (occlusionVolume) return;
            occlusionVolume = gameObject.AddComponent<Volume>();
            occlusionVolume.isGlobal = true;
            occlusionVolume.weight = 0;
        }

        ScreenSpaceAmbientOcclusionVolumeOverride occlusion;
        CameraOverrideOption previousDepth;
        Skybox skybox;
        Material previousSky, skySource, sky;
        Scene skyOwner;
        CameraClearFlags previousClearFlags;
        WorldGlowPass glow;
        Color atmosphereTint = Color.white;
        WorldUnderwaterPass underwater;
        PlayerSilhouettePass silhouette;
        WorldOutlinePass outlines;
        int outlineMask;
        Transform silhouetteRig;

        internal void SetSilhouette(Transform rig)
        {
            silhouetteRig = rig;
            if (rig && isActiveAndEnabled) (silhouette ??= new PlayerSilhouettePass()).Bind(rig);
            else
            {
                silhouette?.Dispose();
                silhouette = null;
            }
        }
        float gameplayHorizon = WorldObjectRange.DefaultHorizon;
        float requestedHorizon = WorldObjectRange.DefaultHorizon;
        bool tutorial, hasAtmosphere, glowEnabled;
        float caveExposure;
        internal bool InCave => caveExposure > 0;
        internal float Darkness { get; private set; }
        int shadowQuality = 2;
        internal LightShadows ShadowMode => shadowQuality switch
        {
            0 => LightShadows.None,
            1 => LightShadows.Hard,
            _ => LightShadows.Soft
        };
        UniversalRenderPipelineAsset shadowPipeline;
        (int resolution, int cascades, float distance) previousQuality;
        Light shadowLight;
        LightShadows previousShadows;
        Light pointShadow;
        float pointShadowDistanceSquared;
        bool pointShadowReachesPlayer;
        int pointShadowFrame;
        bool restoreCameraShadows;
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
            upscaling.Configure((int?)graphics["upscaler"] ?? 0, (int?)graphics["upscale_preset"] ?? 1);
            generationMode = (int?)graphics["frame_generation"] ?? 0;
            if (isActiveAndEnabled) ConfigureFrameGeneration();
            gameplayHorizon = GameplayHorizon((float?)graphics["visibility"] ?? 5);
            ApplyHorizon();
            glowEnabled = (bool?)graphics["glow"] ?? true;
            outlineMask = WorldOutlinePass.Mask((bool?)graphics["outline_objects"] == true,
                (bool?)graphics["outline_ground"] == true);
            shadowQuality = (int?)graphics["shadow"] ?? 2;
            if (pointShadow) pointShadow.shadows = ShadowMode;
            ConfigureOcclusion((bool?)graphics["ambient_occlusion"] ?? true);
            UpdateGlow();
        }

        void ConfigureOcclusion(bool enabled)
        {
            if (!occlusion)
            {
                if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset ||
                    !asset.volumeProfile || !asset.volumeProfile.TryGet<ScreenSpaceAmbientOcclusionVolumeOverride>(out var defaults))
                    return;
                // Preserve the project's after-opaque pass for the unlit materials.
                // Portrait and creation cameras keep their own volume settings.
                EnsureCameraVolume();
                occlusion = Instantiate(defaults);
                occlusionVolume.profile.components.Add(occlusion);
            }
            occlusion.intensity = enabled ? 1f : 0f;
        }

        void UpdateGlow()
        {
            if ((glowEnabled || atmosphereTint != Color.white) && isActiveAndEnabled)
            {
                glow ??= new WorldGlowPass(view);
                glow.Configure(glowEnabled, atmosphereTint);
            }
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
            ConfigureFrameGeneration();
            previousDepth = pipeline.requiresDepthOption;
            pipeline.requiresDepthOption = CameraOverrideOption.On;
            if (silhouetteRig) SetSilhouette(silhouetteRig);
            UpdateGlow();
            SceneManager.sceneLoaded += SceneLoaded;
            SceneManager.sceneUnloaded += SceneUnloaded;
            // A disabled camera may have missed an additive load.
            if (stream)
                foreach (var scene in stream.PresentedScenes) CacheLighting(scene);
            RenderPipelineManager.beginCameraRendering += BeforeRender;
            RenderPipelineManager.endCameraRendering += AfterRender;
        }

        void ConfigureFrameGeneration()
        {
            if (frameGeneration?.Mode == generationMode) return;
            frameGeneration?.Dispose();
            frameGeneration = generationMode != 0 && WorldFrameGeneration.Available(generationMode)
                ? new WorldFrameGeneration(generationMode) : null;
        }

        // Portals, reward shots and manual camera renders can change pose after LateUpdate.
        // Build the frustum from the same view matrix that will draw this frame.
        void BeforeRender(ScriptableRenderContext context, Camera camera)
        {
            if (!view || !view.isActiveAndEnabled) return;
            Immersion immersion = default;
            if (camera == view)
            {
                if (occlusionVolume) occlusionVolume.weight = 1;
                if ((upscaling.Begin(view) || speedBlur && speedBlur.active) && !pipeline.renderPostProcessing)
                {
                    pipeline.renderPostProcessing = true;
                    restorePostProcessing = true;
                }
                BeginWorldShadows();
                if (!tutorial) Apply(view);
                if (frameGeneration != null)
                {
                    frameGeneration.Suspended = SuspendFrameGeneration;
                    frameGeneration.Enqueue(view, pipeline.scriptableRenderer);
                }
                if (outlineMask != 0)
                    (outlines ??= new WorldOutlinePass()).Enqueue(pipeline.scriptableRenderer, outlineMask);
                if (view.orthographic && silhouette != null)
                    pipeline.scriptableRenderer.EnqueuePass(silhouette);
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
            var oldDarkness = Shader.GetGlobalVector(DarknessId);
            var oldContact = Shader.GetGlobalVector(GrassContactId);
            float oldImmersion = Shader.GetGlobalFloat(ImmersionId);
            if (camera != view && oldFog.w == 0 && oldLight == Vector4.one && oldImmersion == 0 &&
                oldDarkness == Vector4.zero && oldContact.w == 0) return;
            cameraRestore[camera.GetEntityId()] = (oldFog, oldLight, oldImmersion, oldDarkness, oldContact);
            // Both the tutorial and network world stream from the player's feet.
            Vector4 contact = Vector4.zero;
            if (camera == view && stream)
            {
                var feet = stream.Anchor;
                contact = new Vector4(feet.x, feet.y, feet.z, 1);
            }
            Shader.SetGlobalVector(GrassContactId, contact);
            // Daylight districts also contain pulsing spores. Enabling local
            // illumination must not change the sky or switch on Nano lights.
            Shader.SetGlobalVector(DarknessId, camera == view
                ? new Vector4(caveExposure, Darkness, pointShadow ? 1 : 0, 0) : Vector4.zero);
            Shader.SetGlobalFloat(ImmersionId, immersion.Strength);
            Shader.SetGlobalVector(FogId, camera == view ? immersion.Fog(hasAtmosphere ? fog : oldFog) : Vector4.zero);
            Shader.SetGlobalVector(LightId, camera == view && hasAtmosphere ? light : Vector4.one);
        }

        // A point shadow occupies six atlas faces. Active lamps compete for one
        // set each frame, using the player's feet even during a camera cut.
        internal void OfferPointShadow(Light lamp)
        {
            if (!isActiveAndEnabled || !stream || !lamp.isActiveAndEnabled || lamp.intensity <= 0)
            {
                ReleasePointShadow(lamp);
                return;
            }
            float squared = (lamp.transform.position - stream.Anchor).sqrMagnitude;
            float range = lamp.range;
            bool reachesPlayer = squared < range * range;
            if (pointShadow && pointShadowFrame == Time.frameCount)
            {
                // A short-range lamp outside the player's reach cannot replace
                // a larger one that still illuminates them.
                if (reachesPlayer != pointShadowReachesPlayer ? !reachesPlayer : squared >= pointShadowDistanceSquared)
                    return;
            }
            if (pointShadow && pointShadow != lamp) pointShadow.shadows = LightShadows.None;
            pointShadow = lamp;
            pointShadowDistanceSquared = squared;
            pointShadowReachesPlayer = reachesPlayer;
            pointShadowFrame = Time.frameCount;
            if (lamp.shadows != ShadowMode) lamp.shadows = ShadowMode;
        }

        internal void ReleasePointShadow(Light lamp)
        {
            if (lamp && lamp.shadows != LightShadows.None) lamp.shadows = LightShadows.None;
            if (pointShadow == lamp) pointShadow = null;
        }

        // The world shares its light and pipeline with portraits and the character creator.
        // Scope both to this render, including the early exit when the camera is disabled.
        void BeginWorldShadows()
        {
            // Indoor point lights can cast shadows even with the sun disabled.
            if (shadowQuality == 0 && pipeline.renderShadows)
            {
                pipeline.renderShadows = false;
                restoreCameraShadows = true;
            }
            if (!stream || !stream.sun || shadowLight) return;
            shadowLight = stream.sun;
            previousShadows = shadowLight.shadows;
            shadowLight.shadows = InCave ? LightShadows.None : ShadowMode;
            if (InCave || shadowQuality == 0 || GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset asset)
                return;
            shadowPipeline = asset;
            previousQuality = (asset.mainLightShadowmapResolution, asset.shadowCascadeCount, asset.shadowDistance);
            (int resolution, int cascades, float distance) = shadowQuality switch
            {
                1 => (1024, 2, 30f),
                3 => (4096, 4, 80f),
                _ => (2048, 4, 50f)
            };
            asset.mainLightShadowmapResolution = resolution;
            asset.shadowCascadeCount = cascades;
            asset.shadowDistance = distance;
        }

        void AfterRender(ScriptableRenderContext context, Camera camera)
        {
            if (camera == view)
            {
                upscaling.End(view);
                if (occlusionVolume) occlusionVolume.weight = 0;
                if (restorePostProcessing && pipeline) pipeline.renderPostProcessing = false;
                restorePostProcessing = false;
                if (restoreCameraShadows && pipeline) pipeline.renderShadows = true;
                restoreCameraShadows = false;
                if (shadowLight) shadowLight.shadows = previousShadows;
                shadowLight = null;
                if (shadowPipeline)
                {
                    shadowPipeline.mainLightShadowmapResolution = previousQuality.resolution;
                    shadowPipeline.shadowCascadeCount = previousQuality.cascades;
                    shadowPipeline.shadowDistance = previousQuality.distance;
                    shadowPipeline = null;
                }
            }
            if (!cameraRestore.Remove(camera.GetEntityId(), out var previous)) return;
            Shader.SetGlobalFloat(ImmersionId, previous.immersion);
            Shader.SetGlobalVector(FogId, previous.fog);
            Shader.SetGlobalVector(LightId, previous.light);
            Shader.SetGlobalVector(DarknessId, previous.darkness);
            Shader.SetGlobalVector(GrassContactId, previous.contact);
        }

        void LateUpdate()
        {
            if (!view || !view.isActiveAndEnabled) return;
            if (!tutorial) Apply(view);
            if (!stream || lighting.Count == 0) return;
            if (!hasAtmosphere) CaptureAtmosphere();
            caveExposure = CaveExposure(tutorial ? FFOne.Tutorial.TutorialController.ToAuthored(stream.Anchor) : stream.ViewAnchor);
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
            lighting.TryGetValue(WorldTileReference.Grid(stream.ViewAnchor), out var entry);
            if (InCave)
            {
                ReleaseSky();
                view.clearFlags = CameraClearFlags.SolidColor;
                return;
            }
            var source = tutorial ? previousSky : entry.material;
            if (!source)
            {
                ReleaseSky();
                view.clearFlags = previousClearFlags;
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
            if (!WorldTileReference.TryParse(scene.name, out var grid)) return;
            if (tutorial) grid = FFOne.Tutorial.TutorialScenery.WorldGrid(grid);
            lighting[grid] = ReadLighting(scene);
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
            float total = 0, density = 0, night = 0;
            Color color = Color.clear, background = Color.clear, illumination = Color.clear;
            for (int dx = 0; dx < 2; dx++)
            for (int dz = 0; dz < 2; dz++)
            {
                float weight = (dx == 0 ? 1 - tx : tx) * (dz == 0 ? 1 - tz : tz);
                var cell = new Vector2Int(ix + dx, iz + dz);
                if (weight == 0 || !lighting.TryGetValue(cell, out var entry)) continue;
                total += weight;
                // Endsville, the Nuclear Plant and both cemetery cells share a
                // night sky. Blend their filter at the same border as the fog.
                if (cell.x is 4 or 5 && cell.y is 6 or 7) night += weight;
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

            float nightWeight = total > 0 ? night / total : 0;
            Darkness = InCave ? 1 : tutorial ? 0 : Mathf.Max(nightWeight, Mathf.InverseLerp(.45f, .1f, illumination.grayscale));
            if (InCave)
            {
                color = background = new Color(.035f, .045f, .08f);
                density = .014f;
            }
            var districtTint = tutorial || InCave ? Color.white : AtmosphereTint(stream.MapNumber, nightWeight);
            if (districtTint != atmosphereTint)
            {
                atmosphereTint = districtTint;
                UpdateGlow();
            }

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

        internal static bool IsCave(Vector3 position) => CaveExposure(position) > 0;

        static float CaveExposure(Vector3 position)
        {
            // Indoor tiles reuse two floor plans. Select the room under the player,
            // so turning a conversation camera cannot switch the lighting.
            var cell = WorldTileReference.Grid(position);
            // Buttercup's lair is below the north end of the tutorial tile.
            if (cell.x == 1 && cell.y == 1) return position.z > 900 && position.y < -115 ? 1 : 0;
            if (cell.x is < 12 or > 15 || cell.y is < 12 or > 15) return 0;
            float x = position.x - cell.x * WorldTileReference.Size;
            float z = position.z - cell.y * WorldTileReference.Size;
            return (cell.x, cell.y) switch
            {
                // The lamp-lit time lab straddles the boundary between the
                // northern caves and the southern rooms. Include its full height.
                (12, 14) or (13, 14 or 15) or (14, 12 or 14) when
                    x is >= 248 and <= 271 && z is >= 247 and <= 280 && position.y is >= -52 and <= -34 => 1.86f,
                (12, 14) or (13, 14 or 15) or (14, 12 or 14) when position.y <= -40 && z > 256 => 1,
                // A network of caves with a control centre in the north-west.
                (_, 13) or (14, 15) or (15, _) when position.y <= -40 && (x > 144 || z < 336) => 1,
                _ => 0
            };
        }

        internal static Color AtmosphereTint(int map, float night)
        {
            if (map > 0)
            {
                // The indoor block also contains caves and control centres
                // without "lair" in their names. Outdoor race instances share
                // the lighting of their overworld cell.
                var travel = WorldTravelCatalog.Load();
                if (travel.LairMaps.Contains(map) ||
                    travel.Maps.TryGetValue(map, out var cell) && cell.X >= 12 && cell.Z >= 12)
                    return new Color(.68f, .78f, .82f);
            }
            return Color.Lerp(Color.white, new Color(.75f, .81f, .9f), night);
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
            ReleasePointShadow(pointShadow);
            frameGeneration?.Dispose();
            frameGeneration = null;
            if (pipeline) pipeline.requiresDepthOption = previousDepth;
            if (restorePostProcessing && pipeline) pipeline.renderPostProcessing = false;
            pipeline = null;
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            RenderPipelineManager.beginCameraRendering -= BeforeRender;
            RenderPipelineManager.endCameraRendering -= AfterRender;
            if (view) AfterRender(default, view);
            cameraRestore.Clear();
            lighting.Clear();
            outlines?.Dispose();
            outlines = null;
            underwater?.Dispose();
            silhouette?.Dispose();
            silhouette = null;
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
            if (view) view.clearFlags = previousClearFlags;
            caveExposure = 0;
            Darkness = 0;
            previousSky = null;
            RenderSettings.fog = previousFog;
            RenderSettings.fogMode = previousMode;
            RenderSettings.fogColor = previousColor;
            RenderSettings.fogDensity = previousDensity;
            Shader.SetGlobalVector(FogId, previousShaderFog);
            Shader.SetGlobalVector(LightId, previousShaderLight);
            if (view) view.backgroundColor = previousBackground;
            hasAtmosphere = false;
            atmosphereTint = Color.white;
            if (glow != null) UpdateGlow();
        }

        void OnDestroy()
        {
            if (occlusionVolume)
            {
                CoreUtils.Destroy(occlusionVolume.profile);
                CoreUtils.Destroy(occlusionVolume);
            }
            CoreUtils.Destroy(occlusion);
            CoreUtils.Destroy(speedBlur);
            glow?.Dispose();
            ReleaseSky();
        }
    }
}
