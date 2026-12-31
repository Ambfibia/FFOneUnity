using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using UnityEngine;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        public const string WorldTileId = "map_01_01";
        internal static Vector3 ToWorld(Vector3 authored) => TutorialScenery.TransformPoint(authored);
        internal static Vector3 ToWorld(float x, float y, float z) => ToWorld(new Vector3(x, y, z));
        internal static Vector3 ToAuthored(Vector3 world) => TutorialScenery.TransformPoint(world);

        public WorldStreamer WorldStream => worldStream;
        WorldStreamer worldStream;
        PlayerDamagePulse damagePulse;
        NativePlayerMotor.Surface surface;
        float regenerationTime, infectionTime;
        AudioClip warpSound, poisonSound;
        CancellationTokenSource loadingCancellation;
        WorldCameraProjection projection;
        bool starting;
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
                ContentAssets.GetAsync<AudioClip>("audio/sfx/world_events/dexbot_warp", cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/sfx/world_events/sfx_poisondamage", cancellation),
                TutorialEffectAssets.PreloadAsync(TutorialEffectPlayback.WarpEffect, cancellation),
                TutorialEffectAssets.PreloadAsync(385, cancellation),
                TutorialEffectAssets.PreloadAsync(767, cancellation),
                TutorialEffectAssets.PreloadAsync(750, cancellation),
                TutorialCinematicEffects.PreloadAllAsync(cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/ambient/tutorialmain_wambient_loop", cancellation),
                ContentAssets.GetAsync<AudioClip>("audio/ambient/buttercuplair_wambient_loop", cancellation),
                ContentAssets.GetAsync<Texture2D>(GameplayTargetHud.Art + "nano_skill_target", cancellation),
                NativeAvatarPreview.PreloadAsync(character, cancellation),
                ContentAssets.GetAsync<NativeModelCatalog>(NativeModelAssets.EditableRoot + "/Index", cancellation),
                ContentAssets.GetAsync<NpcAnimationCues>(NpcAnimationCues.Catalog, cancellation),
                NativeModelAssets.PreloadAsync("characters/nanos/nano_buttercup/nano_buttercup", cancellation),
                NativeModelAssets.PreloadAsync("characters/player/items/weapon/rifle_electricgun/models/rifle_electricgun/model", cancellation),
                ContentAssets.GetAsync<Texture2D>("characters/player/items/weapon/rifle_electricgun/textures/rifle_electricgun", cancellation));
            if (!contentRequest.Result) throw new InvalidOperationException("Import tutorial content with FFOne → Import Tutorial Content.");
            var companions = contentRequest.Result.Actors.Select(actor => actor.CompanionNanoId)
                .Where(id => id > 0).Distinct()
                .Select(id => NativeModelAssets.PreloadAsync(GameplayUiCatalog.Load().Nano(id).NanoModelResource, cancellation));
            await Task.WhenAll(PreloadTutorialHudAsync(contentRequest.Result, cancellation),
                Task.WhenAll(companions),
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
                    (Task)EffectPrefabs.GetAsync(EffectPrefabs.Resource(route.Item1, route.Item2), token));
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

        public async Task BeginAsync(WorldStreamer stream, CharacterInfo character, bool russian, Action onCompleted, Action onCancelled,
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
                warpSound = ContentAssets.Load<AudioClip>("audio/sfx/world_events/dexbot_warp");
                poisonSound = ContentAssets.Load<AudioClip>("audio/sfx/world_events/sfx_poisondamage");
                tutorialWeapon = WorldWeaponCatalog.Load().Find(TutorialPlayerEquipment.ItemId);
                playerHp = 1000;
                infectionTime = regenerationTime = 0;
                outdoorLoop = await ContentAssets.GetAsync<AudioClip>("audio/ambient/tutorialmain_wambient_loop", token);
                lairLoop = await ContentAssets.GetAsync<AudioClip>("audio/ambient/buttercuplair_wambient_loop", token);
                token.ThrowIfCancellationRequested();

                oldAmbient = RenderSettings.ambientLight; ambientCaptured = true;
                worldRoot = new GameObject("Tutorial world");
                foreach (var camera in FindObjectsByType<Camera>())
                    if (camera.enabled) { previousCameras.Add(camera); camera.enabled = false; }
                foreach (var listener in FindObjectsByType<AudioListener>())
                    if (listener.enabled) { previousListeners.Add(listener); listener.enabled = false; }
                cameraRoot = new GameObject("Tutorial camera"); cameraRoot.tag = "MainCamera";
                ViewCamera = cameraRoot.AddComponent<Camera>(); cameraRoot.AddComponent<AudioListener>();
                damagePulse = PlayerDamagePulse.Attach(ViewCamera);
                ViewCamera.nearClipPlane = .15f;
                ViewCamera.farClipPlane = WorldObjectRange.DefaultHorizon;
                ViewCamera.fieldOfView = 45;
                ViewCamera.backgroundColor = new Color(.34f, .42f, .42f);
                if (content.Skybox)
                {
                    cameraRoot.AddComponent<Skybox>().material = content.Skybox;
                    ViewCamera.clearFlags = CameraClearFlags.Skybox;
                }
                else ViewCamera.clearFlags = CameraClearFlags.SolidColor;

                playerRoot = new GameObject("Tutorial player"); Player = playerRoot.transform;
                yaw = StartYaw; pitch = LegacyGameplayCameraInput.DefaultPitch;
                Player.SetPositionAndRotation(StartPosition, Quaternion.Euler(0, yaw, 0));
                if (!stream || stream.gameObject.activeSelf)
                    throw new InvalidOperationException("Tutorial requires the inactive scene streamer.");
                worldStream = stream;
                SelectTutorialScenes(worldStream);
                worldStream.MapNumber = 0;
                worldStream.View = ViewCamera;
                worldStream.Anchor = StartPosition;
                projection = cameraRoot.AddComponent<WorldCameraProjection>();
                projection.Configure(worldStream, true);
                worldStream.gameObject.SetActive(true);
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
                token.ThrowIfCancellationRequested(); Physics.SyncTransforms();
                motor = playerRoot.AddComponent<CharacterController>();
                playerShadow = playerRoot.AddComponent<Characters.PlayerContactShadow>();
                playerShadow.enabled = useContactShadows;
                NativePlayerMotor.Configure(motor);
                avatar = playerRoot.AddComponent<NativeAvatarPreview>(); avatar.Apply(character);
                avatar.MotionVoiceSettings = () => (AvatarVoiceLocale, avatarVoiceGain, sound.volume);
                if (!avatar.IsReady) throw new InvalidOperationException(avatar.LastError);
                if (cameraInput.Secret) projection.SetSilhouette(avatar.PlayerAnimation.transform);
                companion = playerRoot.AddComponent<WorldNanoCompanion>();
                companion.Initialize(ViewCamera, false, message => Debug.LogError(message, this), () => Player,
                    () => AvatarVoiceLocale, isVoice => isVoice ? avatarVoiceGain : sound.volume);
                companion.SetSummonedScale(summonedNanoScale);
                nanoSkill = WorldSkillCatalog.Load().Find(1);
                nanoMaxStamina = GameplayUiCatalog.Load().Nano(1)?.NanoMaxStamina ?? 150;
                nanoStamina = nanoMaxStamina;
                voice = GameAudio.AddSource(cameraRoot, AudioBus.Voice);
                sound = GameAudio.AddSource(cameraRoot);
                ambient = new RetrobutionAudioChannel(GameAudio.AddSource(cameraRoot, AudioBus.Ambience), true, token);
                music = new RetrobutionAudioChannel(GameAudio.AddSource(cameraRoot, AudioBus.Music), false, token);
                SetAmbient(outdoorLoop);
                RenderSettings.ambientLight = new Color(.65f, .65f, .7f);
                PanPlayer = new TutorialPanPlayer(); cinematics = new TutorialCinematics(this);
                effects = worldRoot.AddComponent<TutorialCinematicEffects>();
                effects.Initialize(ViewCamera);
                await effects.PrepareAllAsync(token);
                await PrepareActorAnimationsAsync(content, token);
                // InitStartChapter's persistent set piece precedes every
                // finite scene. Its bounds and height must survive grounding.
                SpawnActor(2, 2968, ToWorld(973, -76, 702), 268);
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
            if (damagePulse) damagePulse.Play(damage);
            avatar?.PlayerAnimation?.Play("woundupper", true);
            avatar?.PlayDamageVoice(damage, AvatarVoiceLocale, sound.volume);
        }

        void TickTutorialHealth(float delta)
        {
            bool poisoned = NativePlayerMotor.IsPoisoned(surface, Player.position, worldStream);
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

        internal static void SelectTutorialScenes(WorldStreamer stream)
        {
            // The opening looks east past the spawn. The bridge looks west and north towards the Grove.
            if (!WorldTileReference.Published(0, 1) || !WorldTileReference.Published(1, 1) ||
                !WorldTileReference.Published(2, 1) ||
                !WorldTileReference.Published(TutorialScenery.SquareX, TutorialScenery.SquareZ + 1))
                throw new InvalidOperationException("Missing Tech Square, its neighbouring scenery or Genius Grove scene.");
            stream.Tutorial = true;
        }

        void StopWorld()
        {
            loadingCancellation?.Cancel(); loadingCancellation?.Dispose(); loadingCancellation = null;
            if (worldRoot) worldRoot.SetActive(false);
            if (cameraRoot) cameraRoot.SetActive(false);
            if (worldStream)
            {
                worldStream.gameObject.SetActive(false);
                worldStream.View = null;
                worldStream.Tutorial = false;
                worldStream = null;
            }
            projection = null;
        }
    }
}
