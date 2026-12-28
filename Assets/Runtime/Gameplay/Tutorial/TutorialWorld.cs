using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using FFOne.Runtime.World;
using FFOne.World;
using UnityEngine;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        public const string WorldTileId = "map_01_01";
        public WorldStreamer WorldStream => worldStream;
        WorldStreamer worldStream;
        WorldCatalog tutorialCatalog;
        const string TutorialAttributes = "NativeBinary/map/tiles/" + WorldTileId + "/terrain/gameplay/attributes.bin";
        byte[] terrainAttributes;
        NativePlayerMotor.Surface surface;
        float regenerationTime, infectionTime;
        AudioClip warpSound, poisonSound;
        CancellationTokenSource loadingCancellation;
        Material tutorialSkybox;
        bool starting, environmentCaptured;
        public Vector3 ConstrainCinematicCamera(Vector3 eye, Vector3 target, float radius)
        {
            if (radius <= 0 || !worldStream || !worldStream.IsReady) return eye;
            var offset = eye - target;
            float distance = offset.magnitude;
            if (distance <= radius) return eye;
            var direction = offset / distance;
            float clear = distance;
            foreach (var hit in Physics.SphereCastAll(target, radius, direction, distance, ~0, QueryTriggerInteraction.Ignore))
                if (worldStream.Owns(hit.collider)) clear = Mathf.Min(clear, Mathf.Max(0, hit.distance - .02f));
            return target + direction * clear;
        }
        bool previousFog, previousTutorialScope;
        float previousFogDensity;
        FogMode previousFogMode;
        Color previousFogColor;
        Vector4 previousWorldFog, previousWorldLight;
        Camera previousEnvironmentCamera;
        Transform previousEnvironmentTarget;

        public static async Task PreloadResourcesAsync(CharacterInfo character, CancellationToken cancellation = default)
        {
            var contentRequest = ContentAssets.GetAsync<TutorialContent>("Tutorial/Content", cancellation);
            var minimap = new[] { "fusionmeter/regular", "fusionmeter/regular_right", "fusionmatter_us",
                "map_icon_02", "camera", "map_icon_00", "line_minimap" }
                .Select(image => ContentAssets.GetAsync<Texture2D>(TutorialMinimapArt + image, cancellation));
            await Task.WhenAll(contentRequest,
                Task.WhenAll(minimap),
                UI.GameplayMinimap.PreloadTilesAsync(StartPosition, cancellation),
                ContentAssets.GetAsync<Shader>("Tutorial/Particle", cancellation),
                ContentAssets.GetAsync<TextAsset>(TutorialAttributes, cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/sfx/world_events/dexbot_warp", cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/sfx/world_events/sfx_poisondamage", cancellation),
                TutorialEffectAssets.PreloadAsync(TutorialEffectPlayback.WarpEffect, cancellation),
                TutorialEffectAssets.PreloadAsync(385, cancellation),
                TutorialEffectAssets.PreloadAsync(767, cancellation),
                TutorialEffectAssets.PreloadAsync(750, cancellation),
                TutorialCinematicEffects.PreloadAllAsync(cancellation),
                ContentAssets.GetAsync<WorldCatalog>("World/Catalog", cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/ambient/tutorialmain_wambient_loop", cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/ambient/buttercuplair_wambient_loop", cancellation),
                ContentAssets.GetAsync<Texture2D>(GameplayTargetHud.Art + "nano_skill_target", cancellation),
                NativeAvatarPreview.PreloadAsync(character, cancellation),
                ContentAssets.GetAsync<NativeModelCatalog>(NativeModelAssets.EditableRoot + "/Index", cancellation),
                ContentAssets.GetAsync<TextAsset>(NpcAnimationCues.Catalog, cancellation),
                NativeModelAssets.PreloadAsync("characters/nanos/nano_buttercup/nano_buttercup", cancellation),
                NativeModelAssets.PreloadAsync("characters/player/items/weapon/rifle_electricgun/models/rifle_electricgun/model", cancellation),
                ContentAssets.GetAsync<Texture2D>("characters/player/items/weapon/rifle_electricgun/textures/rifle_electricgun", cancellation),
                ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource("data/tutorial/cinematics"), cancellation));
            if (!contentRequest.Result) throw new InvalidOperationException("Import tutorial content with FFOne → Import Tutorial Content.");
            await Task.WhenAll(PreloadTutorialHudAsync(contentRequest.Result, cancellation),
                PreloadTutorialWeaponPresentationAsync(contentRequest.Result, cancellation),
                Task.WhenAll(Enumerable.Range(1, TutorialPanPlayer.FrameCount).Select(i =>
                    ContentAssets.GetAsync<Texture2D>("ui/en/gameplay/intro/tutorialpan_0" + i, cancellation))),
                ContentAssets.GetAsync<UnityEngine.TextCore.Text.FontAsset>("fonts/jeffe-sdf", cancellation),
                ContentAssets.GetAsync<UnityEngine.TextCore.Text.FontAsset>("fonts/chaletbook-regular-sdf", cancellation),
                LocalizationCatalog.PreloadAsync("en", cancellation), LocalizationCatalog.PreloadAsync("ru", cancellation));
            var animationClips = contentRequest.Result.Actors.SelectMany(actor => actor.AnimationSounds)
                .SelectMany(cue => (cue.Variants ?? Array.Empty<AudioClip>()).Concat(cue.RussianVariants ?? Array.Empty<AudioClip>()));
            foreach (var clip in contentRequest.Result.Audio.SelectMany(a => new[] { a.English, a.Russian })
                .Concat(animationClips).Where(c => c).Distinct())
                await PrepareAudioAsync(clip, cancellation);
#if UNITY_EDITOR
            // The editor may have authored model overrides in addition to the shipped assets.
            foreach (var actor in contentRequest.Result.Actors)
            {
                string path = ContentPaths.Legacy(UnityEditor.AssetDatabase.GetAssetPath(actor.Model));
                const string prefix = "Assets/Resources/";
                if (path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                    await NativeModelAssets.PreloadAsync(path.Substring(prefix.Length), cancellation);
            }
#endif
        }

        static async Task PreloadTutorialWeaponPresentationAsync(TutorialContent content, CancellationToken token)
        {
            await Task.WhenAll(
                ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource("data/tables/xdt"), token),
                ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource("map/shared/projectiles/catalog"), token));
            var catalog = WorldWeaponCatalog.Load();
            var weapon = catalog.Find(TutorialPlayerEquipment.ItemId);
            var npcs = WorldNpcCatalog.Load();
            var bullets = content.Actors.Where(actor => actor.Class == 0)
                .Select(actor => npcs.Find(actor.NpcType)?.Effect ?? 0)
                .Append(weapon.Effect).Append(weapon.BoostedEffect)
                .Where(id => id > 0).Distinct().Select(catalog.Bullet)
                .Append(NativeCombatEffect.IdleSplash).ToArray();
            var visuals = bullets.Where(b => b != null).SelectMany(b => new[] { (b.Fire, false), (b.Particle, true), (b.Impact, false) })
                .Where(route => route.Item1 > 0).Distinct().Select(route =>
                    (Task)ContentAssets.GetAsync<NativeEffectDefinition>(NativeEffectDefinition.Resource(route.Item1, route.Item2), token));
            var audio = weapon.AttackSounds.Concat(weapon.ChargedAttackSounds).Concat(bullets.Where(b => b != null).Select(b => b.ImpactSound))
                .Select(NativeCombatEffect.CombatAudioAddress).Where(address => address != null).Append(FusionMatterCue).Distinct()
                .Select(async address =>
                {
                    var clip = await ContentAssets.GetAsync<AudioClip>(address, token);
                    if (clip) await PrepareAudioAsync(clip, token);
                });
            await Task.WhenAll(visuals.Concat(audio));
        }

        // Asset handles may complete before background audio decoding.
        static async Task PrepareAudioAsync(AudioClip clip, CancellationToken cancellation)
        {
            if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
            float deadline = Time.realtimeSinceStartup + 30;
            while (clip.loadState == AudioDataLoadState.Loading)
            {
                cancellation.ThrowIfCancellationRequested();
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("Tutorial audio is not ready: " + clip.name);
                await Task.Yield();
            }
            if (clip.loadState != AudioDataLoadState.Loaded) throw new InvalidOperationException("Tutorial audio failed: " + clip.name);
        }

        static async Task PrepareActorAnimationsAsync(TutorialContent content, CancellationToken token)
        {
            // Prefab loading can leave controllers and their embedded clips unresolved
            // until Instantiate wakes an actor in the middle of a camera shot.
            var controllers = new HashSet<RuntimeAnimatorController>();
            foreach (var actor in content.Actors)
            {
                token.ThrowIfCancellationRequested();
                var model = NativeModelAssets.Resolve(actor.Model);
                if (!model) continue;
                foreach (var animator in model.GetComponentsInChildren<Animator>(true))
                {
                    var controller = animator.runtimeAnimatorController;
                    if (!controller || !controllers.Add(controller)) continue;
                    _ = controller.animationClips;
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                }
            }
        }

        public async Task BeginAsync(CharacterInfo character, bool russian, Action onCompleted, Action onCancelled,
            bool? voiceRussian = null, CancellationToken cancellation = default)
        {
            if (IsReady || worldRoot || starting) throw new InvalidOperationException("Tutorial is already running.");
            starting = true; ending = false; LastError = null;
            loadingCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            var token = loadingCancellation.Token;
            Russian = russian; VoiceRussian = voiceRussian ?? russian;
            completed = onCompleted; cancelled = onCancelled;
            try
            {
                await PreloadResourcesAsync(character, token);
                content = await ContentAssets.GetAsync<TutorialContent>("Tutorial/Content", token);
                if (!content) throw new InvalidOperationException("Import tutorial content with FFOne → Import Tutorial Content.");
                var catalog = await ContentAssets.GetAsync<WorldCatalog>("World/Catalog", token);
                tutorialCatalog = CreateWorldCatalog(catalog);
                terrainAttributes = ContentAssets.Load<TextAsset>(TutorialAttributes).bytes;
                warpSound = ContentAssets.Load<AudioClip>("audio/sfx/world_events/dexbot_warp");
                poisonSound = ContentAssets.Load<AudioClip>("audio/sfx/world_events/sfx_poisondamage");
                tutorialWeapon = WorldWeaponCatalog.Load().Find(TutorialPlayerEquipment.ItemId);
                playerHp = 1000;
                infectionTime = regenerationTime = 0;
                outdoorLoop = await ContentAssets.GetAsync<AudioClip>("audio/ambient/tutorialmain_wambient_loop", token);
                lairLoop = await ContentAssets.GetAsync<AudioClip>("audio/ambient/buttercuplair_wambient_loop", token);
                token.ThrowIfCancellationRequested();

                oldAmbient = RenderSettings.ambientLight; ambientCaptured = true;
                CaptureEnvironment();
                worldRoot = new GameObject("Tutorial world");
                foreach (var camera in FindObjectsByType<Camera>())
                    if (camera.enabled) { previousCameras.Add(camera); camera.enabled = false; }
                foreach (var listener in FindObjectsByType<AudioListener>())
                    if (listener.enabled) { previousListeners.Add(listener); listener.enabled = false; }
                cameraRoot = new GameObject("Tutorial camera"); cameraRoot.tag = "MainCamera";
                ViewCamera = cameraRoot.AddComponent<Camera>(); cameraRoot.AddComponent<AudioListener>();
                ViewCamera.nearClipPlane = .15f;
                ViewCamera.farClipPlane = WorldObjectRange.DefaultHorizon;
                ViewCamera.fieldOfView = 45;
                ViewCamera.backgroundColor = new Color(.34f, .42f, .42f);
                if (content.Skybox)
                {
                    tutorialSkybox = new Material(content.Skybox);
                    cameraRoot.AddComponent<Skybox>().material = tutorialSkybox;
                    ViewCamera.clearFlags = CameraClearFlags.Skybox;
                }
                else ViewCamera.clearFlags = CameraClearFlags.SolidColor;

                playerRoot = new GameObject("Tutorial player"); Player = playerRoot.transform;
                yaw = WorldCoordinates.FromServerHeading(270); pitch = LegacyGameplayCameraInput.DefaultPitch;
                Player.SetPositionAndRotation(StartPosition, Quaternion.Euler(0, yaw, 0));
                WorldTerrainEnvironment.SamplingTarget = Player;
                WorldTerrainEnvironment.ViewOverride = ViewCamera;
                WorldTerrainEnvironment.TutorialScope = true;
                worldStream = worldRoot.AddComponent<WorldStreamer>();
                worldStream.View = ViewCamera; worldStream.Anchor = StartPosition; worldStream.CatalogOverride = tutorialCatalog;
                // Keep all tutorial collision geometry resident through camera cuts and warps.
                float worldDeadline = Time.realtimeSinceStartup + 120;
                while (!worldStream.IsReady)
                {
                    token.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(worldStream.LastError)) throw new InvalidOperationException(worldStream.LastError);
                    if (Time.realtimeSinceStartup > worldDeadline) throw new TimeoutException("Timed out loading the authored tutorial world.");
                    await Task.Yield();
                    if (!worldStream) throw new OperationCanceledException(token);
                }
                if (worldStream.ColliderCount == 0) throw new InvalidOperationException("Tutorial scenery has no collision geometry.");
                // The source tutorial camera clips rasterized geometry at its
                // horizon. The overworld's infinite projection exposes distant
                // poison-water triangles as a noisy strip beneath these shots.
                var projection = ViewCamera.GetComponent<WorldCameraProjection>();
                if (projection) { projection.enabled = false; Destroy(projection); }
                token.ThrowIfCancellationRequested(); Physics.SyncTransforms();
                motor = playerRoot.AddComponent<CharacterController>();
                playerRoot.AddComponent<FFOne.Characters.PlayerContactShadow>();
                NativePlayerMotor.Configure(motor);
                avatar = playerRoot.AddComponent<NativeAvatarPreview>(); avatar.Apply(character);
                avatar.MotionVoiceSettings = () => (AvatarVoiceLocale, avatarVoiceGain, sound.volume);
                if (!avatar.IsReady) throw new InvalidOperationException(avatar.LastError);
                if (content.ButtercupNano)
                {
                    nano = Instantiate(NativeModelAssets.Resolve(content.ButtercupNano), worldRoot.transform);
                    FFOne.World.NativeNanoFaceTrack.Attach(nano, FFOne.World.NanoPresentationCatalog.Find("nano_buttercup"));
                    nano.name = "Buttercup Nano"; nano.SetActive(false);
                }
                companion = playerRoot.AddComponent<WorldNanoCompanion>();
                companion.Initialize(ViewCamera, false, message => Debug.LogError(message, this), () => Player,
                    () => AvatarVoiceLocale, isVoice => isVoice ? avatarVoiceGain : sound.volume);
                nanoSkill = WorldSkillCatalog.Load().Find(1);
                nanoMaxStamina = GameplayUiCatalog.Load().Nano(1)?.NanoMaxStamina ?? 150;
                nanoStamina = nanoMaxStamina;
                voice = cameraRoot.AddComponent<AudioSource>(); sound = cameraRoot.AddComponent<AudioSource>();
                ambient = new RetrobutionAudioChannel(cameraRoot.AddComponent<AudioSource>(), true, token);
                music = new RetrobutionAudioChannel(cameraRoot.AddComponent<AudioSource>(), false, token);
                IndexInstructions();
                SetAmbient(outdoorLoop);
                RenderSettings.ambientLight = new Color(.65f, .65f, .7f);
                PanPlayer = new TutorialPanPlayer(); cinematics = new TutorialCinematics(this);
                effects = worldRoot.AddComponent<TutorialCinematicEffects>();
                effects.Initialize(id => Actor(id)?.transform, expression => cinematics.ResolvePosition(expression), ViewCamera);
                await effects.PrepareAllAsync(token);
                await PrepareActorAnimationsAsync(content, token);
                // InitStartChapter's persistent set piece precedes every
                // finite scene. Its bounds and height must survive grounding.
                SpawnActor(2, 2968, new Vector3(973, -76, 702), 268);
                // The first Timeline shot holds this camera while the player is lying down.
                // Keep both the floor and the standing pose within the cinematic bars.
                PositionCamera(.65f, new Vector3(0, .2f, -4.5f));
                // Prepare the opening Timeline pose and blackout behind the loading screen.
                SetStage(0, 1);
                IsReady = true;
            }
            catch (OperationCanceledException) { Cleanup(); throw; }
            catch (Exception error) { LastError = error.Message; Debug.LogException(error, this); Cleanup(); throw; }
            finally { starting = false; }
        }

        void ReceiveTutorialDamage(int amount, AvatarDamage damage = AvatarDamage.Hit)
        {
            RecordTutorialCombatResult();
            if (amount > 0) tutorialLastDamage = tutorialLastCombatResult;
            regenerationTime = 0;
            // Keep the tutorial's existing non-lethal health floor.
            int previous = playerHp;
            playerHp = Mathf.Max(100, playerHp - amount);
            if (playerHp >= previous) return;
            avatar?.PlayerAnimation?.Play("woundupper", true);
            avatar?.PlayDamageVoice(damage, AvatarVoiceLocale, sound.volume);
        }

        void TickTutorialHealth(float delta)
        {
            bool poisoned = NativePlayerMotor.IsPoisoned(surface, terrainAttributes, Player.position, Vector2Int.one);
            bool combat = TutorialCombatHudPresentation.IsActive(tutorialLastCombatResult, Time.realtimeSinceStartup);
            tutorialHud?.ShowConditions(poisoned ? GameplayHudController.Infection : 0);
            int change = HealthTick(poisoned, combat, delta, ref infectionTime, ref regenerationTime);
            if (change < 0)
            {
                ReceiveTutorialDamage(-change, AvatarDamage.Infection);
                NativeCombatEffect.Spawn(Player, 385, 1, false, ViewCamera, 1.6f);
                if (sound && poisonSound) sound.PlayOneShot(poisonSound);
            }
            else playerHp = Mathf.Min(1000, playerHp + change);
        }

        internal static int HealthTick(bool poisoned, bool combat, float delta, ref float infection, ref float regeneration)
        {
            if (poisoned)
            {
                regeneration = 0;
                infection += delta;
                if (infection < 2) return 0;
                infection -= 2;
                return -150;
            }
            infection = 0;
            // Combat can defer one heal, never a burst of missed ticks.
            regeneration = Mathf.Min(4, regeneration + delta);
            if (combat || regeneration < 4) return 0;
            regeneration = 0;
            return 200;
        }

        public static WorldCatalog CreateWorldCatalog(WorldCatalog source)
        {
            if (!source) throw new InvalidOperationException("World catalog is missing.");
            WorldTileReference RequireTile(string id)
            {
                var tile = source.Tiles.SingleOrDefault(t => t.Id == id);
                if (tile == null || string.IsNullOrEmpty(tile.SceneAddress))
                    throw new InvalidOperationException("The authored tutorial cell is missing from the world catalog: " + id);
                return tile;
            }
            // The bridge flyover looks east past the animated towers into the sunken apartments.
            var tiles = new[] { RequireTile(WorldTileId), RequireTile("map_02_01") };
            var result = ScriptableObject.CreateInstance<WorldCatalog>();
            result.name = "Tutorial authored world";
            result.Tiles = tiles;
            result.Atmospheres = source.Atmospheres;
            // WorldNeighborWater retires each placeholder as soon as its scene is presented.
            result.NeighborWater = source.NeighborWater.Where(t => t.Id != WorldTileId).ToArray();
            return result;
        }

        void CaptureEnvironment()
        {
            previousFog = RenderSettings.fog; previousFogMode = RenderSettings.fogMode;
            previousFogDensity = RenderSettings.fogDensity; previousFogColor = RenderSettings.fogColor;
            previousWorldFog = Shader.GetGlobalVector("_FFWorldFog");
            previousWorldLight = Shader.GetGlobalVector("_FFWorldAmbienceLight");
            previousEnvironmentCamera = WorldTerrainEnvironment.ViewOverride;
            previousEnvironmentTarget = WorldTerrainEnvironment.SamplingTarget;
            previousTutorialScope = WorldTerrainEnvironment.TutorialScope;
            environmentCaptured = true;
        }

        void StopWorld()
        {
            loadingCancellation?.Cancel(); loadingCancellation?.Dispose(); loadingCancellation = null;
            if (worldRoot) worldRoot.SetActive(false);
            if (worldStream) Destroy(worldStream); worldStream = null;
            if (tutorialCatalog) Destroy(tutorialCatalog); tutorialCatalog = null;
            if (tutorialSkybox) Destroy(tutorialSkybox); tutorialSkybox = null;
            if (!environmentCaptured) return;
            RenderSettings.fog = previousFog; RenderSettings.fogMode = previousFogMode;
            RenderSettings.fogDensity = previousFogDensity; RenderSettings.fogColor = previousFogColor;
            Shader.SetGlobalVector("_FFWorldFog", previousWorldFog);
            Shader.SetGlobalVector("_FFWorldAmbienceLight", previousWorldLight);
            WorldTerrainEnvironment.ViewOverride = previousEnvironmentCamera;
            WorldTerrainEnvironment.SamplingTarget = previousEnvironmentTarget;
            WorldTerrainEnvironment.TutorialScope = previousTutorialScope;
            environmentCaptured = false;
        }
    }
}
