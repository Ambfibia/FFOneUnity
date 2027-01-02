using System.Collections.Generic;
using FFOne.Content;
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
        static readonly int SkySunId = Shader.PropertyToID("_CycleSun");
        static readonly int CloudMotionId = Shader.PropertyToID("_CloudMotion");
        static readonly int NightId = Shader.PropertyToID("_Night");
        static readonly int FlareId = Shader.PropertyToID("_Flare");
        internal NetworkWorldEntities Replicas { get; set; }
        internal Network.WorldEntry Entry { get; set; }
        readonly Vector4[] contacts = new Vector4[24];
        readonly float[] distances = new float[24];
        bool grassNpcs;
        int shadowRefresh = 7;
        float flare;
        Quaternion cameraRotation;
        float cloudYaw;
        Vector3 cloudTilt;
        WorldDaylight daylight;
        static readonly int TintId = Shader.PropertyToID("_Tint");
        readonly WorldLightingPass lightingPass = new();
        internal Vector4 RenderedFog => lightingPass.Values.Fog;
        internal bool CanRender => isActiveAndEnabled && view && pipeline;
        readonly Dictionary<Vector2Int, LightingSample> lighting = new();
        [SerializeField] WorldStreamer stream;
        Camera view;
        UniversalAdditionalCameraData pipeline;
        Volume cameraVolume;
        VolumeProfile cameraProfile;
        GeneratedRenderResources cameraResources;
        LayerMask previousVolumeMask;
        WorldFrameGeneration frameGeneration;
        int generationMode;
        internal bool SuspendFrameGeneration { get; set; }
        MotionBlur speedBlur;
        bool previousPostProcessing, previousMsaa;
        int upscaleMode;

        internal void SetSpeedBlur(float intensity)
        {
            if (!speedBlur && intensity <= 0) return;
            EnsureCameraVolume();
            if (!speedBlur)
            {
                speedBlur = cameraResources.Own(cameraProfile.Add<MotionBlur>(true));
                speedBlur.mode.value = MotionBlurMode.CameraOnly;
                speedBlur.quality.value = MotionBlurQuality.Medium;
            }
            speedBlur.intensity.value = intensity;
            speedBlur.active = intensity > 0;
            UpdatePostProcessing();
        }

        void EnsureResourceOwner()
        {
            if (cameraResources) return;
            // A preview can be removed in Edit Mode without running this camera's callbacks.
            cameraResources = GeneratedRenderResources.For(gameObject);
            cameraResources.Destroyed += ReleaseRenderResources;
        }

        void EnsureCameraVolume()
        {
            if (cameraVolume) return;
            var owner = new GameObject("World camera effects") { layer = LayerMask.NameToLayer("WorldVolumes") };
            owner.transform.SetParent(transform, false);
            cameraVolume = owner.AddComponent<Volume>();
            // The child can be unloaded first. Its runtime profile belongs to this projection.
            if (!cameraProfile)
            {
                EnsureResourceOwner();
                cameraProfile = cameraResources.Own(cameraVolume.profile);
            }
            else cameraVolume.profile = cameraProfile;
            cameraVolume.isGlobal = true;
            cameraVolume.enabled = isActiveAndEnabled;
            if (pipeline) pipeline.volumeLayerMask |= 1 << owner.layer;
        }

        ScreenSpaceAmbientOcclusionVolumeOverride occlusion;
        CameraOverrideOption previousDepth;
        Skybox skybox;
        Material previousSky, skySource, sky;
        Scene skyOwner;
        CameraClearFlags previousClearFlags;
        WorldGlowPass glow;
        internal WorldLightGlows LightGlows { get; private set; }
        internal float LightHorizonSquared { get; private set; }
        Color atmosphereTint = Color.white;
        WorldUnderwaterPass underwater;
        PlayerSilhouettePass silhouette;
        WorldOutlinePass outlines;
        int outlineMask;
        Transform silhouetteRig;

        internal void SetSilhouette(Transform rig)
        {
            silhouetteRig = rig;
            if (rig && isActiveAndEnabled)
            {
                EnsureResourceOwner();
                (silhouette ??= new PlayerSilhouettePass()).Bind(rig);
            }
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
        internal bool StreetLampsOn { get; private set; }
        internal event System.Action<bool> StreetLampsChanged;
        internal float NanoLightStrength { get; private set; }
        LightShadows ShadowMode => stream ? stream.ShadowMode : LightShadows.Soft;
        Light pointShadow;
        Light previousPointShadow;
        float pointShadowDistanceSquared;
        bool pointShadowReachesPlayer;
        int pointShadowFrame;
        bool previousCameraShadows;
        Vector4 fog, light;
        Color previousBackground;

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
                if (stream) stream.ReleaseSun(view);
                RestoreAtmosphere();
                lighting.Clear();
            }
            stream = source;
            this.tutorial = tutorial;
            if (pipeline) pipeline.renderShadows = ShadowMode != LightShadows.None;
            UpdateUpscaling();
            UpdateSun();
            if (isActiveAndEnabled && stream)
                foreach (var scene in stream.PresentedScenes) CacheLighting(scene);
        }

        internal void ApplyGraphics(Newtonsoft.Json.Linq.JToken graphics)
        {
            if (graphics == null) return;
            generationMode = (int?)graphics["frame_generation"] ?? 0;
            if (isActiveAndEnabled) ConfigureFrameGeneration();
            gameplayHorizon = GameplayHorizon((float?)graphics["visibility"] ?? 5);
            ApplyHorizon();
            glowEnabled = (bool?)graphics["glow"] ?? true;
            grassNpcs = (bool?)graphics["grass_npcs"] == true;
            shadowRefresh = Mathf.Clamp((int?)graphics["shadow_refresh"] ?? 7, 0, 7);
            outlineMask = WorldOutlinePass.Mask((bool?)graphics["outline_objects"] == true,
                (bool?)graphics["outline_ground"] == true);
            if (pipeline) pipeline.renderShadows = ShadowMode != LightShadows.None;
            if (pointShadow) pointShadow.shadows = ShadowMode;
            UpdateUpscaling();
            UpdateSun();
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
                occlusion = cameraResources.Own(Instantiate(defaults));
                // Native rendering has no temporal filter to average a different
                // blue-noise pattern each frame. Keep contacts steady at rest.
                occlusion.method = ScreenSpaceAmbientOcclusionNoiseMethod.InterleavedGradient;
                cameraProfile.components.Add(occlusion);
            }
            else if (!cameraVolume) EnsureCameraVolume();
            occlusion.intensity = enabled ? 1f : 0f;
        }

        void UpdateGlow()
        {
            if ((glowEnabled || atmosphereTint != Color.white) && isActiveAndEnabled)
            {
                EnsureResourceOwner();
                glow ??= new WorldGlowPass();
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
            EnsureResourceOwner();
            ConfigureFrameGeneration();
            previousDepth = pipeline.requiresDepthOption;
            pipeline.requiresDepthOption = CameraOverrideOption.On;
            previousCameraShadows = pipeline.renderShadows;
            pipeline.renderShadows = ShadowMode != LightShadows.None;
            previousMsaa = view.allowMSAA;
            previousPostProcessing = pipeline.renderPostProcessing;
            UpdatePostProcessing();
            previousVolumeMask = pipeline.volumeLayerMask;
            if (cameraVolume)
            {
                pipeline.volumeLayerMask |= 1 << cameraVolume.gameObject.layer;
                cameraVolume.enabled = true;
            }
            UpdateSun();
            if (silhouetteRig) SetSilhouette(silhouetteRig);
            UpdateGlow();
            SceneManager.sceneLoaded += SceneLoaded;
            SceneManager.sceneUnloaded += SceneUnloaded;
            // A disabled camera may have missed an additive load.
            if (stream)
                foreach (var scene in stream.PresentedScenes) CacheLighting(scene);
            RenderPipelineManager.activeRenderPipelineCreated += UpdateUpscaling;
            RenderPipelineManager.beginCameraRendering += BeforeRender;
            UpdateUpscaling();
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
            if (camera == view) ApplyProjection();
        }

        void UpdateUpscaling()
        {
            if (!CanRender) return;
            int mode = stream ? stream.ApplyUpscaling(view) : 0;
            if (upscaleMode == mode) return;
            upscaleMode = mode;
            view.allowMSAA = previousMsaa && mode < 2;
            UpdatePostProcessing();
        }

        void UpdatePostProcessing()
        {
            if (pipeline)
                pipeline.renderPostProcessing = previousPostProcessing || upscaleMode != 0 || speedBlur && speedBlur.active;
        }

        internal void EnqueuePasses(ScriptableRenderer renderer)
        {
            // A corner of the near plane can touch the liquid before the lens does.
            var eye = view.transform.position;
            var corner = view.ViewportToWorldPoint(new Vector3(1, 1, view.nearClipPlane));
            var immersion = Immersion.Sample(view.gameObject.scene.GetPhysicsScene(), eye, Vector3.Distance(eye, corner));
            lightingPass.Values = CameraLighting(immersion);
            renderer.EnqueuePass(lightingPass);
            if (frameGeneration != null)
            {
                frameGeneration.Suspended = SuspendFrameGeneration;
                frameGeneration.Enqueue(view, renderer);
            }
            if (outlineMask != 0)
                (outlines ??= new WorldOutlinePass()).Enqueue(renderer, outlineMask);
            if (LightGlows is { Count: > 0 }) renderer.EnqueuePass(LightGlows);
            if (view.orthographic && silhouette != null)
                renderer.EnqueuePass(silhouette);
            glow?.Enqueue(renderer);
            if (immersion.HasSurface)
                (underwater ??= new WorldUnderwaterPass()).Enqueue(renderer, view, immersion);
        }

        internal WorldLightingPass.Lighting CameraLighting(Immersion immersion = default)
        {
            var velocity = WorldWind.Velocity;
            var feet = stream ? stream.Anchor : Vector3.zero;
            return new WorldLightingPass.Lighting
            {
                Fog = immersion.Fog(fog),
                Light = hasAtmosphere ? light : Vector4.one,
                Darkness = new Vector4(caveExposure, Darkness, pointShadow ? 1 : 0, daylight.Dimming),
                OverheadDimming = StreetLampsOn ? WorldDaylight.OverheadDimming : 0,
                Immersion = immersion.Strength,
                Contact = new Vector4(feet.x, feet.y, feet.z, stream ? 1 : 0),
                Wind = new Vector4(velocity.x, velocity.z, WorldWind.Enabled ? 1 : 0, 0),
                FoliageWind = WorldWind.FoliageVelocity,
                Contacts = contacts,
                ContactCount = CollectGrassContacts()
            };
        }

        int CollectGrassContacts()
        {
            int count = 0;
            if (grassNpcs && Replicas && stream)
            {
                // Bound the vertex cost even when a crowded district is loaded.
                // Only nearby modelled actors can reach the visible grass.
                foreach (var actor in Replicas.Actors)
                {
                    if (!actor || !actor.isActiveAndEnabled || !actor.IsNpc || actor.Entity.Hidden ||
                        actor.Entity.Hp <= 0 || actor.Definition is not { HiddenMarker: false, Height: > 0 }) continue;
                    var position = actor.transform.position;
                    float distance = (position - stream.ViewAnchor).sqrMagnitude;
                    if (distance > 60 * 60 || count == contacts.Length && distance >= distances[count - 1]) continue;
                    int slot = Mathf.Min(count, contacts.Length - 1);
                    while (slot > 0 && distance < distances[slot - 1])
                    {
                        distances[slot] = distances[slot - 1];
                        contacts[slot] = contacts[slot - 1];
                        slot--;
                    }
                    distances[slot] = distance;
                    contacts[slot] = new Vector4(position.x, position.y, position.z, Mathf.Clamp(actor.Definition.Height * .5f, .5f, 2));
                    count = Mathf.Min(count + 1, contacts.Length);
                }
            }
            return count;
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
            if (pointShadowFrame != Time.frameCount) previousPointShadow = pointShadow;
            // A companion in orbit and a street lamp can alternately win by
            // millimetres. Keep the current shadow until another source is
            // about five percent closer, unless only one reaches the player.
            if (lamp == previousPointShadow) squared *= .9f;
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

        void UpdateSun()
        {
            if (stream && isActiveAndEnabled && view && view.isActiveAndEnabled)
                stream.SetSun(view, daylight, InCave ? LightShadows.None : ShadowMode);
        }

        void LateUpdate()
        {
            LightGlows?.Clear();
            LightHorizonSquared = 0;
            if (!view || !view.isActiveAndEnabled)
            {
                if (stream) stream.ReleaseSun(view);
                return;
            }
            ApplyProjection();
            LightGlows ??= new WorldLightGlows();
            LightHorizonSquared = view.farClipPlane * view.farClipPlane;
            // Revalidate the selected upscaler on a resize or a failed vendor warm-up.
            UpdateUpscaling();
            if (!stream) return;
            if (lighting.Count == 0)
            {
                UpdateSun();
                return;
            }
            if (!hasAtmosphere) CaptureAtmosphere();
            var rooms = LightingAt(tutorial ? stream.Anchor : stream.ViewAnchor, out var local);
            caveExposure = rooms?.Exposure(local) ?? 0;
            float hour = Entry?.Clock?.Hour ?? (float)System.DateTime.Now.TimeOfDay.TotalHours;
            SetStreetLamps(!tutorial && WorldDaylight.LampsOn(hour));
            daylight = tutorial || InCave ? default : new WorldDaylight(hour, shadowRefresh);
            UpdateSun();
            UpdateSky();
            SampleAtmosphere(view.transform.position, rooms);
            UpdateCelestials();
        }

        void SetStreetLamps(bool lit)
        {
            if (StreetLampsOn == lit) return;
            StreetLampsOn = lit;
            StreetLampsChanged?.Invoke(lit);
        }

        void UpdateCelestials()
        {
            if (!sky || !sky.HasProperty(SkySunId)) return;
            sky.SetVector(SkySunId, new Vector4(daylight.Sun.x, daylight.Sun.y, daylight.Sun.z, daylight.Active ? 1 : 0));
            sky.SetFloat(NightId, daylight.Night);
            float delta = Time.unscaledDeltaTime;
            float speed = Quaternion.Angle(cameraRotation, view.transform.rotation) / Mathf.Max(.001f, delta);
            cameraRotation = view.transform.rotation;
            flare = Mathf.Lerp(flare, Mathf.Clamp01(speed / 75), 1 - Mathf.Exp(-8 * delta));
            sky.SetFloat(FlareId, flare);
            if (!WorldWind.Enabled)
            {
                sky.SetVector(CloudMotionId, Vector4.zero);
                cloudYaw = 0;
                cloudTilt = Vector3.zero;
                return;
            }
            Vector3 wind = WorldWind.Velocity;
            if (wind.sqrMagnitude > .0001f)
            {
                // Integrate the lateral component along the painted horizon.
                // Limit the tilt so a sustained gust cannot roll the bottom
                // face of the skybox into the daylight sky.
                cloudYaw = Mathf.Repeat(cloudYaw + Vector3.Dot(view.transform.right, wind) * .15f * Time.deltaTime, 360);
                cloudTilt = Vector3.MoveTowards(cloudTilt, Vector3.Cross(Vector3.up, wind), Time.deltaTime * .15f);
            }
            var cloudRotation = Quaternion.Euler(cloudTilt) * Quaternion.Euler(0, cloudYaw, 0);
            sky.SetVector(CloudMotionId, new Vector4(cloudRotation.x, cloudRotation.y, cloudRotation.z, cloudRotation.w));
        }

        void CaptureAtmosphere()
        {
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
            var source = tutorial ? previousSky : entry.Material;
            if (!source)
            {
                ReleaseSky();
                view.clearFlags = previousClearFlags;
                return;
            }
            skyOwner = tutorial ? default : entry.Owner;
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
                if (sample.Owner != scene) continue;
                sample.Owner = default;
                sample.Material = null;
                lighting[pair.Key] = sample;
                break;
            }
        }

        internal struct LightingSample
        {
            internal float Density;
            internal Color Fog, Sky, Light;
            internal Scene Owner;
            internal Material Material;
            internal WorldCellLighting.Settings Settings;
        }

        internal void CacheLighting(Scene scene)
        {
            if (!WorldTileReference.TryParse(scene.name, out var grid)) return;
            if (tutorial) grid = FFOne.Tutorial.TutorialScenery.WorldGrid(grid);
            CacheLighting(grid, ReadLighting(scene));
        }

        internal void CacheLighting(Vector2Int grid, LightingSample sample) => lighting[grid] = sample;

        // Unity exposes only the active scene's RenderSettings. Read each additive
        // scene once and restore the active scene before returning to the caller.
        static LightingSample ReadLighting(Scene scene)
        {
            var previous = SceneManager.GetActiveScene();
            if (previous != scene && !SceneManager.SetActiveScene(scene))
                throw new System.InvalidOperationException("Cannot read lighting for " + scene.name);
            try
            {
                return new LightingSample
                {
                    Density = RenderSettings.fog ? RenderSettings.fogDensity : 0,
                    Fog = RenderSettings.fogColor,
                    Sky = RenderSettings.ambientSkyColor,
                    Light = RenderSettings.ambientEquatorColor,
                    Owner = scene,
                    Material = RenderSettings.skybox,
                    Settings = WorldCellLighting.Read(scene)
                };
            }
            finally
            {
                if (previous != scene) SceneManager.SetActiveScene(previous);
            }
        }

        void SampleAtmosphere(Vector3 position, WorldCellLighting.Settings rooms)
        {
            float x = position.x / WorldTileReference.Size - .5f, z = position.z / WorldTileReference.Size - .5f;
            int ix = Mathf.FloorToInt(x), iz = Mathf.FloorToInt(z);
            float tx = Mathf.Clamp01((x - ix - .25f) * 2), tz = Mathf.Clamp01((z - iz - .25f) * 2);
            float total = 0, density = 0, night = 0;
            Color color = Color.clear, background = Color.clear, illumination = Color.clear, filter = Color.clear;
            for (int dx = 0; dx < 2; dx++)
            for (int dz = 0; dz < 2; dz++)
            {
                float weight = (dx == 0 ? 1 - tx : tx) * (dz == 0 ? 1 - tz : tz);
                var cell = new Vector2Int(ix + dx, iz + dz);
                if (weight == 0 || !lighting.TryGetValue(cell, out var entry)) continue;
                total += weight;
                night += (entry.Settings?.night ?? 0) * weight;
                filter += (entry.Settings?.districtTint ?? Color.white) * weight;
                density += entry.Density * weight;
                color += entry.Fog * weight;
                background += entry.Sky * weight;
                illumination += entry.Light * weight;
            }
            if (total > 0)
            {
                density /= total;
                color /= total;
                background /= total;
                illumination /= total;
                filter /= total;
            }
            else background = illumination = filter = Color.white;

            float nightWeight = total > 0 ? night / total : 0;
            Darkness = InCave ? 1 : tutorial ? 0 : Mathf.Max(nightWeight, Mathf.InverseLerp(.45f, .1f, illumination.grayscale));
            float districtDarkness = Darkness;
            Darkness = Mathf.Max(Darkness, daylight.Dimming);
            NanoLightStrength = CompanionLighting(stream.Anchor);
            var skyTint = color;
            if (daylight.Active)
            {
                var dusk = Color.Lerp(Color.white, new Color(.09f, .16f, .34f), daylight.Dimming);
                color *= dusk;
                background *= dusk;
            }
            if (InCave)
            {
                color = background = rooms.roomFog;
                density = rooms.roomDensity;
            }
            var districtTint = tutorial || InCave ? Color.white : AtmosphereTint(stream.MapNumber, filter);
            if (districtTint != atmosphereTint)
            {
                atmosphereTint = districtTint;
                UpdateGlow();
            }

            // Disabled fog must bypass the horizon density floor.
            float fogHorizon = stream.View == view ? stream.FogHorizon : view.farClipPlane;
            density = density > 0 ? Mathf.Max(density, Mathf.Sqrt(-Mathf.Log(.02f)) / fogHorizon) : 0;
            fog = new Vector4(color.r, color.g, color.b, density);
            light = illumination * .6f + Color.white * .4f;
            if (daylight.Active)
                light = Vector4.Scale(light, Color.Lerp(Color.white, new Color(.06f, .13f, .25f), daylight.Dimming));
            view.backgroundColor = background;
            if (sky && sky.HasProperty(TintId))
            {
                // Only the tutorial sky receives the additional white blend.
                Color tint = tutorial ? color * .5f + Color.white * .5f : skyTint;
                tint.a = .85f;
                sky.SetColor(TintId, tint);
                if (sky.HasProperty(SkySunId)) sky.SetFloat("_DistrictNight", districtDarkness);
            }
        }

        float CompanionLighting(Vector3 player)
        {
            if (tutorial) return InCave ? 1f : 0f;
            // Photo mode can move the camera into a different room or district.
            float strength = StreetLampsOn ? Mathf.Max(.35f, daylight.Dimming) : 0;
            if (!lighting.TryGetValue(WorldTileReference.Grid(player), out var cell)) return strength;
            if (IsCave(player)) return 1;
            float district = Mathf.Max(cell.Settings?.night ?? 0, Mathf.InverseLerp(.45f, .1f, cell.Light.grayscale));
            return Mathf.Max(strength, district);
        }

        internal bool IsCave(Vector3 position) => LightingAt(position, out var local)?.Exposure(local) > 0;

        internal bool AllowsWind(int map, Vector3 position, bool outdoors) =>
            LightingAt(position, out var local)?.AllowsWind(map, local, outdoors) ?? outdoors;

        WorldCellLighting.Settings LightingAt(Vector3 position, out Vector3 local)
        {
            // The tutorial rotates its authored cells into a different part of the world.
            if (tutorial) position = FFOne.Tutorial.TutorialController.ToAuthored(position);
            var grid = WorldTileReference.Grid(position);
            local = position - new Vector3(grid.x, 0, grid.y) * WorldTileReference.Size;
            if (tutorial) grid = FFOne.Tutorial.TutorialScenery.WorldGrid(grid);
            return lighting.TryGetValue(grid, out var entry) ? entry.Settings : null;
        }

        Color AtmosphereTint(int map, Color district)
        {
            if (map <= 0 || !WorldTravelCatalog.Load().Maps.TryGetValue(map, out var cell) ||
                !lighting.TryGetValue(new Vector2Int(cell.X, cell.Z), out var entry)) return district;
            var settings = entry.Settings;
            return settings != null && settings.instanceTint != Color.white && settings.AppliesTo(map)
                ? settings.instanceTint : district;
        }

        // The camera's own far clip stays the range for scenery groups and lights.
        void ApplyProjection() =>
            Apply(view, stream && stream.View == view ? stream.TerrainHorizon : view.farClipPlane, tutorial);

        public static void Apply(Camera camera)
        {
            if (camera) Apply(camera, camera.farClipPlane, false);
        }

        static void Apply(Camera camera, float horizon, bool tutorial)
        {
            if (camera.orthographic) return;
            // URP needs a finite far plane to reconstruct the frustum corners.
            // Keep the tutorial's infected sea clipped at the visible horizon.
            var frustum = Matrix4x4.Perspective(camera.fieldOfView, camera.aspect, camera.nearClipPlane, horizon);
            camera.projectionMatrix = tutorial ? frustum : Matrix4x4.Perspective(camera.fieldOfView, camera.aspect,
                camera.nearClipPlane, horizon + 2 * WorldTileReference.Size);
            camera.cullingMatrix = frustum * camera.worldToCameraMatrix;
        }

        void ReleaseRenderResources()
        {
            LightGlows?.Dispose();
            LightGlows = null;
            outlines?.Dispose();
            outlines = null;
            underwater?.Dispose();
            underwater = null;
            silhouette?.Dispose();
            silhouette = null;
            glow?.Dispose();
            glow = null;
            ReleaseSky();
            frameGeneration?.Dispose();
            frameGeneration = null;
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            RenderPipelineManager.activeRenderPipelineCreated -= UpdateUpscaling;
            RenderPipelineManager.beginCameraRendering -= BeforeRender;
        }

        void OnDisable()
        {
            ReleaseRenderResources();
            LightHorizonSquared = 0;
            ReleasePointShadow(pointShadow);
            previousPointShadow = null;
            if (view && upscaleMode != 0) view.allowMSAA = previousMsaa;
            upscaleMode = 0;
            if (pipeline)
            {
                pipeline.requiresDepthOption = previousDepth;
                pipeline.renderShadows = previousCameraShadows;
                pipeline.renderPostProcessing = previousPostProcessing;
                pipeline.volumeLayerMask = previousVolumeMask;
            }
            pipeline = null;
            lightingPass.Values = new WorldLightingPass.Lighting { Light = Vector4.one };
            if (cameraVolume) cameraVolume.enabled = false;
            if (stream) stream.ReleaseSun(view);
            lighting.Clear();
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
            daylight = default;
            Darkness = 0;
            NanoLightStrength = 0;
            SetStreetLamps(false);
            previousSky = null;
            fog = light = default;
            if (view) view.backgroundColor = previousBackground;
            hasAtmosphere = false;
            atmosphereTint = Color.white;
            if (glow != null) UpdateGlow();
        }

        void OnDestroy()
        {
            ReleaseRenderResources();
            if (cameraVolume) CoreUtils.Destroy(cameraVolume.gameObject);
            if (cameraResources)
            {
                cameraResources.Destroyed -= ReleaseRenderResources;
                cameraResources.Release(cameraProfile);
                cameraResources.Release(occlusion);
                cameraResources.Release(speedBlur);
            }
        }
    }
}
