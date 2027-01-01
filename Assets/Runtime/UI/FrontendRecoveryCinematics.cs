#if UNITY_EDITOR || DEBUG
using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;
using UnityEngine.Rendering;
using UnityEngine.Timeline;

namespace FFOne.UI
{
    public sealed partial class FrontendRecoverySmoke
    {
        async Task VerifyGameplayInput(NetworkWorldController world)
        {
            var keyboard = InputSystem.AddDevice<Keyboard>();
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                var options = SettingsPreferences.Defaults();
                var forward = options["input"]["bindings"]["Up"];
                forward["primary"] = "<Keyboard>/t";
                forward["alternate"] = "";
                forward["pad"] = "<Gamepad>/dpad/up";
                options["input"]["bindings"]["WorldMap"]["pad"] = "";
                GameplayInput.Apply(options);
                InputSystem.QueueStateEvent(pad, new GamepadState().WithButton(GamepadButton.DpadUp));
                await Frames(3);
                Require(world.MoveDirection == 0, "A direction held while the gamepad connected moved the avatar.");

                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.W));
                await Frames(4);
                Require(world.MoveDirection == 0, "The original forward key still moved the avatar after rebinding.");
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.T));
                await Frames(4);
                Require(world.MoveDirection == WorldCoordinates.Direction(0, 1), "The rebound key did not move the avatar forward.");
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                await Frames(3);
                Require(world.MoveDirection == 0, "The forward action remained held after release.");

                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(3);
                InputSystem.QueueStateEvent(pad, new GamepadState().WithButton(GamepadButton.DpadUp));
                await Frames(4);
                Require(world.MoveDirection == WorldCoordinates.Direction(0, 1), "The rebound gamepad direction did not move the avatar.");
                InputSystem.RemoveDevice(pad);
                await Frames(3);
                Require(world.MoveDirection == 0, "Disconnecting a held gamepad left the avatar moving.");
                InputSystem.AddDevice(pad);
                InputSystem.QueueStateEvent(pad, new GamepadState().WithButton(GamepadButton.DpadUp));
                await Frames(3);
                Require(world.MoveDirection == 0, "The reconnected gamepad resumed a stale forward action.");
                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(3);
                InputSystem.QueueStateEvent(pad, new GamepadState().WithButton(GamepadButton.DpadUp));
                await Frames(4);
                Require(world.MoveDirection == WorldCoordinates.Direction(0, 1), "The reconnected gamepad did not accept a fresh forward action.");
                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(3);
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Home));
                await Frames(3);
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                await Frames(3);
                Require(world.MoveDirection == WorldCoordinates.Direction(0, 1), "Auto-run did not engage.");
                world.SetPlayerDead(true);
                try
                {
                    await Frames(4);
                    Require(world.MoveDirection == 0, "The incapacitated avatar kept auto-running.");
                }
                finally { world.SetPlayerDead(false); }
                await Frames(4);
                Require(world.MoveDirection == 0, "Revival restored the cancelled auto-run.");
                GameplayInput.Apply(SettingsPreferences.Defaults());
                await Frames(2);
                InputSystem.QueueStateEvent(pad, new GamepadState(GamepadButton.LeftShoulder, GamepadButton.LeftStick)
                    { leftStick = Vector2.up });
                await Frames(3);
                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(3);
                Require(world.MoveDirection == WorldCoordinates.Direction(0, 1),
                    "LB + L3 must keep auto-run active after releasing the forward stick.");
                InputSystem.QueueStateEvent(pad, new GamepadState(GamepadButton.LeftShoulder, GamepadButton.LeftStick));
                await Frames(2);
                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(3);
                Require(world.MoveDirection == 0, "A second LB + L3 must stop auto-run.");
                Debug.Log("NATIVE GAMEPLAY INPUT PASSED: rebound keyboard, gamepad hotplug, LB + L3 and auto-run cancellation on death.");
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
                if (pad.added) InputSystem.RemoveDevice(pad);
                GameplayInput.Apply(world.Preferences);
            }
        }

        async Task ValidateCinematics(TutorialController tutorial)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            var playback = (TutorialCinematics)type.GetField("cinematics", flags).GetValue(tutorial);
            float previousScale = Time.timeScale;
            bool audible = Environment.GetCommandLineArgs().Contains("--recovery-audio");
            TutorialAudioProbe probe = audible ? tutorial.ViewCamera.gameObject.AddComponent<TutorialAudioProbe>() : null;
            var backgrounds = new[]
            {
                (AudioSource)type.GetField("voice", flags).GetValue(tutorial),
                ((RetrobutionAudioChannel)type.GetField("music", flags).GetValue(tutorial)).Source,
                ((RetrobutionAudioChannel)type.GetField("ambient", flags).GetValue(tutorial)).Source
            };
            var previousMute = backgrounds.Select(source => source.mute).ToArray();
            // Isolate actor/scene SFX so background music cannot satisfy the
            // listener's non-silence check when animation audio is missing.
            if (audible) foreach (var source in backgrounds) source.mute = true;
            try
            {
                await ValidateTutorialOpening(tutorial, playback);
                tutorial.ExternalInputBlocked = true;
                tutorial.WarpPlayer(TutorialController.StartPosition);
                tutorial.FacePlayer(Quaternion.Euler(0, TutorialController.StartYaw, 0));
                type.GetField("pitch", flags).SetValue(tutorial, 12f);
                type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { 0, 1, false });
                Require(frontend.Root.Q("tutorial-overlay")?.pickingMode == PickingMode.Ignore,
                    "Tutorial presentation must leave gameplay and HUD pointer targets reachable.");
                await Frames(2);
                Require(frontend.Root.Q<Button>("tutorial-cinematic-skip")?.worldBound.width > 0,
                    "The native skip button has no layout.");
                tutorial.ExternalInputBlocked = false;
                Submit("tutorial-cinematic-skip");
                tutorial.ExternalInputBlocked = true;
                Require(playback.Finished, "The native skip button did not stop the scene.");
                Require(Mathf.Abs(tutorial.ViewCamera.fieldOfView - 45) < .01f && Mathf.Abs(tutorial.ViewCamera.nearClipPlane - .15f) < .001f,
                    "Tutorial camera does not match the source projection.");
                Require(tutorial.ViewCamera.projectionMatrix.m22 < -1.00001f,
                    "The tutorial retained the overworld's infinite raster projection.");
                var skyline = tutorial.Actor(2);
                Require(skyline && skyline.GetComponent<TutorialActor>().IsScenery &&
                    Vector3.Distance(skyline.transform.position, TutorialController.ToWorld(973, -124, 702)) < .01f &&
                    Mathf.Abs(Mathf.DeltaAngle(88, skyline.transform.eulerAngles.y)) < .1f,
                    "The tutorial skyline is missing or no longer embedded in the infected sea.");
                Require(tutorial.WorldStream.NeighborWaterVisuals > 0, "The actual tutorial did not admit surrounding infected water.");
                Require(Mathf.Abs(tutorial.ViewCamera.farClipPlane - 340) < .01f, "Tutorial camera lost the accepted native horizon.");
                Vector4 renderedFog = Vector4.zero;
                void ObserveFog(ScriptableRenderContext context, Camera view)
                {
                    if (view == tutorial.ViewCamera && view.TryGetComponent<WorldCameraProjection>(out var projection))
                        renderedFog = projection.RenderedFog;
                }
                RenderPipelineManager.endCameraRendering += ObserveFog;
                try { await Frames(3); }
                finally { RenderPipelineManager.endCameraRendering -= ObserveFog; }
                Require(renderedFog.w >= Mathf.Sqrt(-Mathf.Log(.02f)) / tutorial.ViewCamera.farClipPlane - .00001f,
                    "The actual tutorial world render has no distance fog.");
                Debug.Log($"TUTORIAL ENVIRONMENT PASSED: neighbor water={tutorial.WorldStream.NeighborWaterVisuals}; rendered fog={renderedFog}; far={tutorial.ViewCamera.farClipPlane}.");
                foreach (var point in new[] { TutorialController.ToWorld(907, 14, 685), TutorialController.ToWorld(908, 14, 682) })
                    Require(Physics.RaycastAll(point, Vector3.down, 4, ~0, QueryTriggerInteraction.Ignore)
                        .Any(hit => tutorial.WorldStream.Owns(hit.collider) && hit.normal.y > .9f && hit.point.y > 11),
                        "The actual tutorial bridge has no upward support beneath its NPC spawn: " + point);
                Debug.Log("TUTORIAL BRIDGE SUPPORT PASSED: both authored NPC spawn points.");
                Time.timeScale = 3;
                foreach (var scene in TutorialStages.All.Where(s => s.Scene != TutorialScene.None).OrderBy(s => s.Scene))
                {
                    // Match the ordinary progression's persistent actors at the
                    // entry to each finite scene. No server progression is mutated.
                    if (scene.Scene == TutorialScene.InfectionA)
                    {
                        tutorial.WarpPlayer(TutorialController.ToWorld(596, -82, 784));
                        type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                    }
                    if (scene.Scene == TutorialScene.InfectionB)
                    {
                        // This conversation follows walking up to Dexter and
                        // accepting his mission, rather than the initial warp.
                        tutorial.WarpPlayer(TutorialController.ToWorld(590, -133, 984));
                        type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                        tutorial.SpawnActor(3000, 2673, TutorialController.ToWorld(587, -133, 984), WorldCoordinates.FromServerHeading(262));
                        // Ordinary play has already grounded Dexter while the
                        // player walks to him and accepts the mission. Camera
                        // expressions capture that settled position once.
                        Physics.SyncTransforms();
                        for (int i = 0; i < 120; i++)
                            type.GetMethod("GroundActors", flags).Invoke(tutorial, new object[] { 1f / 60 });
                    }
                    if (scene.Scene == TutorialScene.InfectionC)
                    {
                        tutorial.SpawnActor(3000, 2902, TutorialController.ToWorld(562, -133, 967), 90);
                        tutorial.SpawnActor(4000, 2678, TutorialController.ToWorld(563, -133, 967), 270);
                    }
                    if (scene.Scene == TutorialScene.NanoPowerA)
                    {
                        // Exercise the ordinary warp/next-chapter path rather
                        // than hiding a stale camera by preparing the shot here.
                        type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { 4, 16, false });
                        type.GetField("warpTarget", flags).SetValue(tutorial, TutorialController.ToWorld(907.65f, 10.43f, 715.58f));
                        type.GetField("pendingWarp", flags).SetValue(tutorial, 1.5f);
                        type.GetMethod("Evaluate", flags).Invoke(tutorial, null);
                        Require((float)type.GetField("fade", flags).GetValue(tutorial) == 1 &&
                            Vector3.Distance(tutorial.ViewCamera.transform.position, tutorial.Player.position) < 12,
                            "Cave exit revealed an old camera before the bridge scene.");
                        await Frames(2); Capture("cinematic-bridge-warp-first-frame");
                        type.GetMethod("Evaluate", flags).Invoke(tutorial, null);
                    }
                    else type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { scene.Chapter, scene.Step, false });
                    Require(playback.Director && playback.Director.playableGraph.IsValid(), "The scene has no live PlayableDirector graph.");
                    Require(playback.Stage && playback.Director == playback.Stage.Director,
                        "The stage must play directly on its bound director.");
                    var cuts = playback.Stage.Timeline.GetOutputTracks().OfType<AnimationTrack>()
                        .Where(track => playback.Director.GetGenericBinding(track) == playback.Stage.Shot.GetComponentInParent<Animator>())
                        .SelectMany(track => track.GetClips()).Select(c => (float)c.start + .25f).Distinct().ToArray();
                    if (scene.Scene == TutorialScene.InfectionC)
                        cuts = cuts.Concat(new[] { 2.3f, 2.9f, 38f, 42f }).OrderBy(t => t).ToArray();
                    if (scene.Scene == TutorialScene.NanoPowerA)
                        cuts = cuts.Concat(new[] { 4.9f, 5.4f }).OrderBy(t => t).ToArray();
                    int capture = 0, shot = 0, frame = 0;
                    bool locationCaptured = false, voiceCaptionCaptured = false, panCaptured = false, cyberusArrivalCaptured = false;
                    bool holdCaptured = false, cutCaptured = false;
                    bool voiceExpected = playback.Stage.HasVoice;
                    while (!playback.Finished)
                    {
                        await Task.Yield();
                        Require(string.IsNullOrEmpty(tutorial.LastError), tutorial.LastError);
                        playback.Tick(Time.deltaTime);
                        if (scene.Scene == TutorialScene.BasicCombatC && !holdCaptured && playback.Elapsed is >= 37 and < 39)
                        {
                            Require(tutorial.PanPlayer.Active, "The panorama ended before the last line.");
                            Capture("cinematic-planet-hold");
                            holdCaptured = true;
                        }
                        if (scene.Scene == TutorialScene.BasicCombatC && !cutCaptured && playback.Elapsed >= 39)
                        {
                            Require(!tutorial.PanPlayer.Active, "The panorama covered the returning camera.");
                            await Frames(2);
                            Capture("cinematic-planet-cut");
                            cutCaptured = true;
                        }
                        type.GetMethod("GroundActors", flags).Invoke(tutorial, new object[] { Mathf.Min(Time.deltaTime, .1f) });
                        Require(Finite(tutorial.ViewCamera.transform.position) && Finite(tutorial.Player.position), "Nonfinite cinematic transform: " + scene.Scene);
                        foreach (var actor in FindObjectsByType<TutorialActor>())
                            Require(Finite(actor.transform.position) && actor.transform.position.y > -300, "Actor fell out of tutorial: " + actor.name);
                        if (scene.Scene == TutorialScene.BasicMove && !locationCaptured && playback.Elapsed >= 3.4f)
                        {
                            Require((bool)type.GetField("locationCaption", flags).GetValue(tutorial),
                                "The Tech Square title was routed to ordinary dialogue subtitles.");
                            await Frames(2);
                            Require(!string.IsNullOrEmpty(frontend.Root.Q<Label>(className: "tutorial-location")?.text),
                                "The native location label has no text.");
                            Capture("cinematic-location-caption"); locationCaptured = true;
                        }
                        if (!voiceCaptionCaptured && tutorial.VoiceSubtitleVisible)
                        {
                            string caption = tutorial.VoiceSubtitleText;
                            Require(caption.Contains(":"), "Voice subtitle has no speaker: " + scene.Scene);
                            Require(!caption.StartsWith("content."), "Voice subtitle is an unresolved localization key.");
                            if (tutorial.Russian) Require(caption.Any(c => c >= 'А' && c <= 'я'), "Russian voice subtitle is untranslated.");
                            await Frames(2);
                            var voice = frontend.Root.Q(className: "tutorial-voice");
                            var dialogue = voice?.Q<Label>(className: "tutorial-dialogue-body");
                            Require(dialogue != null && dialogue.parent.resolvedStyle.display == DisplayStyle.Flex &&
                                dialogue.worldBound.width > 0 && !string.IsNullOrEmpty(dialogue.text),
                                "Voice subtitle is absent from the native panel: " + scene.Scene);
                            Capture("cinematic-" + scene.Scene + "-voice-subtitle");
                            voiceCaptionCaptured = true;
                        }
                        if (!panCaptured && tutorial.PanPlayer.Active && tutorial.PanPlayer.ElapsedSeconds >= 1)
                        {
                            await Frames(2);
                            var pan = frontend.Root.Q("tutorial-pan");
                            Require(pan != null && pan.resolvedStyle.display == DisplayStyle.Flex &&
                                pan.style.overflow.value == Overflow.Hidden &&
                                pan.Children().OfType<Image>().Count(image => image.image) == TutorialPanPlayer.FrameCount,
                                "The Planet Fusion pan did not present its clipped native image strip.");
                            var panHost = pan.parent;
                            var presentation = panHost.parent;
                            var top = presentation.Q(className: "tutorial-top-bar");
                            var bottom = presentation.Q(className: "tutorial-bottom-bar");
                            Require(presentation.IndexOf(panHost) < presentation.IndexOf(top) &&
                                presentation.IndexOf(panHost) < presentation.IndexOf(bottom) &&
                                top.resolvedStyle.display == DisplayStyle.Flex && bottom.resolvedStyle.display == DisplayStyle.Flex &&
                                top.resolvedStyle.backgroundColor == Color.black && bottom.resolvedStyle.backgroundColor == Color.black,
                                "The Planet Fusion strip must render beneath both black cinematic bars.");
                            Capture("cinematic-planet-pan");
                            panCaptured = true;
                        }
                        if (!cyberusArrivalCaptured && scene.Scene == TutorialScene.BasicCombatB && playback.Elapsed is >= 33.45f and < 35.1f)
                        {
                            var cyberus = tutorial.Actor(1005).GetComponentInChildren<NativeNpcAnimator>();
                            Require(cyberus && PlayingMotion(playback, cyberus.Animator, "stand2"),
                                "Cyberus must advance its authored stand2 motion on arrival.");
                            Capture("cinematic-cyberus-arrival");
                            cyberusArrivalCaptured = true;
                        }
                        if (scene.Scene == TutorialScene.BasicMove && playback.Elapsed < 11.6f)
                            Require((tutorial.Actor(202) && tutorial.Actor(202).activeSelf) == (playback.Elapsed >= 8.15f),
                                "The fly-in should first appear at its camera-relative placement.");
                        if (scene.Scene == TutorialScene.NanoPowerA && playback.Elapsed is > 5 and < 14)
                        {
                            var scenery = tutorial.Actor(2).GetComponentInChildren<NativeNpcAnimator>();
                            Require(scenery && PlayingMotion(playback, scenery.Animator, "fall", true),
                                "Collapsing scenery must hold its final pose.");
                        }
                        if (scene.Scene == TutorialScene.NanoPowerA && playback.Elapsed < 2)
                            foreach (int id in new[] { 5100, 5101 })
                                Require(tutorial.Actor(id).transform.position.y >= 10.8f, "NPC fell through the tutorial bridge: " + id);
                        if (scene.Scene == TutorialScene.InfectionB)
                        {
                            var target = playback.Stage.Focus.position;
                            var eye = tutorial.ViewCamera.transform.position;
                            var offset = eye - target;
                            Require(!Physics.RaycastAll(target, offset.normalized, offset.magnitude, ~0, QueryTriggerInteraction.Ignore)
                                .Any(hit => tutorial.WorldStream.Owns(hit.collider)), "InfectionB camera is occluded by the authored world.");
                            if (playback.Elapsed > 2 && playback.Elapsed < 15)
                            {
                                var renderers = tutorial.Actor(3000).GetComponentsInChildren<Renderer>();
                                var bounds = renderers[0].bounds;
                                foreach (var renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
                                var center = tutorial.ViewCamera.WorldToViewportPoint(bounds.center);
                                Require(center.z > 0 && center.y > .2f && center.y < .8f,
                                    "The settled Dexter conversation is cropped out of its opening shot: " + center);
                            }
                        }
                        if (scene.Scene == TutorialScene.InfectionC && playback.Elapsed is > 2.75f and < 3.5f)
                            Require(tutorial.Actor(-1).activeInHierarchy, "The Nano is missing inside the burst.");
                        if (scene.Scene == TutorialScene.NanoPowerB && playback.Elapsed is > 16 and < 40)
                        {
                            Require(tutorial.DexterHologram, "Missing meeting hologram.");
                            for (int id = 6000; id <= 6003; id++)
                            {
                                var guest = tutorial.Actor(id).transform;
                                var aim = Vector3.ProjectOnPlane(tutorial.DexterHologram.position - guest.position, Vector3.up);
                                Require(Vector3.Angle(guest.forward, aim) < 1, "Guest is facing away from Dexter: " + id);
                            }
                        }
                        bool periodic = playback.Elapsed >= capture * 5 && capture < 10;
                        bool cut = shot < cuts.Length && playback.Elapsed >= cuts[shot];
                        if (periodic || cut)
                        {
                            await Frames(2);
                            Debug.Log($"TUTORIAL SHOT: {scene.Scene}; t={playback.Elapsed:F3}; camera={tutorial.ViewCamera.transform.position}; " +
                                string.Join("; ", FindObjectsByType<TutorialActor>()
                                    .Select(actor => actor.RuntimeId + "=" + actor.transform.position)));
                            if (periodic) Capture("cinematic-" + scene.Scene + "-" + capture++);
                            if (cut) Capture("cinematic-" + scene.Scene + "-shot-" + shot++);
                        }
                        if (++frame > 20000) throw new TimeoutException("Cinematic did not finish: " + scene.Scene);
                    }
                    if (scene.Scene == TutorialScene.NanoPowerA2)
                    {
                        var mob = tutorial.Actor(5000).GetComponent<TutorialActor>();
                        var temporary = tutorial.SpawnActor(5001, 2677,
                            mob.transform.position + TutorialScenery.Rotation * Vector3.right * 5).GetComponent<TutorialActor>();
                        var stun = type.GetMethod("StunEnemy", flags);
                        stun.Invoke(tutorial, new object[] { temporary, .5f });
                        stun.Invoke(tutorial, new object[] { mob, .5f });
                        Require(temporary.StunUntil > Time.time && float.IsFinite(temporary.StunUntil), "Ordinary stun has no expiry.");
                        Require(float.IsPositiveInfinity(mob.StunUntil), "The bridge lesson stun has an expiry.");
                        while (Time.time < temporary.StunUntil) await Task.Yield();
                        type.GetMethod("GroundActors", flags).Invoke(tutorial, new object[] { Time.deltaTime });
                        await Frames(2);
                        Require(temporary.StunUntil == 0 && temporary.Status.ActiveLoops.Count == 0 &&
                            temporary.AnimationPose == TutorialNpcPose.Rest, "Temporary stun did not expire.");
                        Require(float.IsPositiveInfinity(mob.StunUntil) && mob.AnimationPose == TutorialNpcPose.Forced,
                            "Tech Wing recovered while waiting for the conversation.");
                        tutorial.RemoveActor(5001);
                    }
                    Require(!voiceExpected || voiceCaptionCaptured, "No visible voice subtitles in cinematic: " + scene.Scene);
                    if (scene.Scene == TutorialScene.BasicCombatC) Require(panCaptured, "The Planet Fusion pan never appeared.");
                    if (scene.Scene == TutorialScene.BasicCombatB) Require(cyberusArrivalCaptured, "The Cyberus arrival never entered its authored pose.");
                    if (voiceExpected) Debug.Log("TUTORIAL VOICE SUBTITLES PASSED: " + scene.Scene);
                    Debug.Log("TUTORIAL CINEMATIC PASSED: " + scene.Scene + "; duration=" + playback.Duration);
                }
                await ValidateTutorialHud(tutorial);
                await ValidateTutorialMissionUi(tutorial);
                await ValidateTutorialMissionActors(tutorial);
                var effects = (TutorialCinematicEffects)type.GetField("effects", flags).GetValue(tutorial);
                Require(tutorial.AnimationSoundsPlayed > 0 && effects.RootAnimationEffectsPlayed > 0,
                    "The actual client did not dispatch animation sounds and root effects.");
                Require(effects.NativeProjectileTrailsSpawned > 0, "Tutorial combat did not create native wound projectile trails.");
                Debug.Log($"NATIVE WOUND TRAIL GAMEPLAY PASSED: {effects.NativeProjectileTrailsSpawned} source projectiles.");
                if (audible)
                {
                    Require(probe.Samples > 0 && probe.Peak > .0001f, "The actual listener produced no audible cinematic SFX.");
                    Debug.Log($"TUTORIAL AUDIBLE SFX PASSED: events={tutorial.AnimationSoundsPlayed}; rootEffects={effects.RootAnimationEffectsPlayed}; samples={probe.Samples}; peak={probe.Peak}.");
                }
                await ValidateTutorialMotion(tutorial);
                foreach (var actor in FindObjectsByType<TutorialActor>()) tutorial.RemoveActor(actor.RuntimeId);
                tutorial.WarpPlayer(TutorialController.StartPosition);
                tutorial.FacePlayer(Quaternion.Euler(0, TutorialController.StartYaw, 0));
                foreach (var renderer in tutorial.Player.GetComponentsInChildren<Renderer>(true)) renderer.enabled = true;
                type.GetField("nanoActive", flags).SetValue(tutorial, false);
                if (tutorial.NanoTransform) tutorial.NanoTransform.gameObject.SetActive(false);
                type.GetField("hiddenHud", flags).SetValue(tutorial, 0);
                type.GetField("eventScene", flags).SetValue(tutorial, false);
                type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { 0, 1, false });
                Debug.Log("TUTORIAL CINEMATIC SMOKE PASSED: all ten natural scenes.");
            }
            finally
            {
                for (int i = 0; i < backgrounds.Length; i++) if (backgrounds[i]) backgrounds[i].mute = previousMute[i];
                if (probe) Destroy(probe);
                tutorial.ExternalInputBlocked = false; Time.timeScale = previousScale;
            }
        }

        async Task ValidateTutorialMissionActors(TutorialController tutorial)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            void EnterMissionStep(int step)
            {
                type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { 3, step, false });
                type.GetMethod("MissionProgress", flags).Invoke(tutorial, null);
            }
            void LookAtActor(Vector3 playerPosition, float yaw)
            {
                tutorial.WarpPlayer(TutorialController.ToWorld(playerPosition));
                tutorial.FacePlayer(TutorialScenery.Rotation * Quaternion.Euler(0, yaw, 0));
                type.GetField("pitch", flags).SetValue(tutorial, 12f);
                type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
            }
            void AssertMarker(int id)
            {
                var marker = tutorial.Actor(id);
                Require(marker && marker.GetComponentsInChildren<Renderer>(true).Length == 0 &&
                    marker.GetComponentsInChildren<Collider>(true).Length == 0,
                    "A tutorial location marker must remain present without presenting a cube or intercepting targeting: " + id);
            }

            LookAtActor(new Vector3(691, -82, 794), 90);
            EnterMissionStep(102);
            AssertMarker(2000);
            var ogre = tutorial.Actor(1100);
            Require(ogre && Mathf.Abs(Mathf.DeltaAngle(90, ogre.transform.eulerAngles.y)) < .1f,
                "Oil Ogre's mission spawn does not apply the tutorial heading conversion.");
            await Frames(2);
            Capture("tutorial-oil-ogre-spawn");

            var effects = (TutorialCinematicEffects)type.GetField("effects", flags).GetValue(tutorial);
            var previousEffects = effects.transform.Cast<Transform>().ToArray();
            bool NewImpact() => effects.transform.Cast<Transform>().Any(child =>
                child.name == "Native combat ES653" && !previousEffects.Contains(child));
            type.GetField("nextEnemyAttack", flags).SetValue(tutorial, 0f);
            type.GetMethod("UpdateEnemies", flags).Invoke(tutorial, null);
            var motion = ogre.GetComponentInChildren<NativeNpcAnimator>();
            Require(motion && motion.CurrentClip is ("melee1" or "melee2"),
                "Oil Ogre did not start its melee animation.");
            // The strike resolves after the invisible projectile's wind-up.
            var npc = WorldNpcCatalog.Load().Find(ogre.GetComponent<TutorialActor>().NpcType);
            var bullet = WorldWeaponCatalog.Load().Bullet(npc.Effect);
            float deadline = Time.time + bullet.Lifetime + .5f;
            while (!NewImpact() && Time.time < deadline) await Task.Yield();
            Require(NewImpact(), "Oil Ogre did not produce ES653 after its melee wind-up.");
            await Frames(2);
            Capture("tutorial-oil-ogre-attack");

            LookAtActor(new Vector3(630, -82, 772), 270);
            EnterMissionStep(18);
            AssertMarker(1008);
            var buttercup = tutorial.Actor(1007);
            Require(buttercup && Mathf.Abs(Mathf.DeltaAngle(275, buttercup.transform.eulerAngles.y)) < .1f,
                "Buttercup's mission spawn does not apply the tutorial heading conversion.");
            await Frames(2);
            Capture("tutorial-buttercup-spawn");
            Debug.Log("TUTORIAL MISSION ACTORS PASSED: Oil Ogre and Buttercup headings, hidden waypoint roots, and ES653 melee impact.");
        }

        static bool PlayingMotion(TutorialCinematics playback, Animator animator, string name, bool hold = false)
        {
            return animator.isActiveAndEnabled && playback.Stage.Timeline.GetOutputTracks().OfType<AnimationTrack>()
                .Where(track => !track.mutedInHierarchy && playback.Director.GetGenericBinding(track) == animator)
                .SelectMany(track => track.GetClips()).Any(c => c.start < playback.Elapsed && c.end >= playback.Elapsed &&
                    c.animationClip && c.animationClip.name.Split(' ')[0] == name && (!hold || !c.animationClip.isLooping));
        }

        async Task ValidateTutorialOpening(TutorialController tutorial, TutorialCinematics playback)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            var animation = tutorial.Player.GetComponentInChildren<NativePlayerAnimator>();
            bool LyingDown() => animation && animation.Animator.GetCurrentAnimatorStateInfo(0).IsName("staying");
            Require(tutorial.IsCinematic && playback.Scene == TutorialScene.BasicMove && LyingDown(),
                "The loading screen opened onto a standing avatar rather than the prepared cinematic.");
            await Wait(() => playback.Elapsed >= .2f, "opening cinematic fade-in");
            Require(LyingDown() && (float)type.GetField("bars", flags).GetValue(tutorial) > 0,
                "The opening cinematic's first visible avatar must be lying down with the bars appearing.");
            await Frames(1);
            Capture("tutorial-opening-lying");

            Time.timeScale = 2;
            await Wait(() => playback.Elapsed >= 15.4f, "opening melee effect");
            RequireMotion(203, "melee1event");
            var effects = (TutorialCinematicEffects)type.GetField("effects", flags).GetValue(tutorial);
            Require(effects.RootAnimationEffectsPlayed > 0, "The opening melee motion did not dispatch its root effect.");
            Capture("tutorial-opening-melee-effect");
            await Wait(() => playback.Elapsed >= 18, "opening mob defeat");
            RequireMotion(314, "death");
            Capture("tutorial-opening-mob-defeat");
            await Wait(() => playback.Elapsed >= 18.95f, "opening mob defeat effect");
            RequireMotion(330, "standup");
            Require(playback.Stage.GetComponentsInChildren<TutorialEffectPlayback>().Any(fx => fx.Id == 372), "The scene did not spawn its authored mob defeat effect.");
            Capture("tutorial-opening-mob-effect");
            await Wait(() => playback.Elapsed >= 27.5f, "opening cast before departure");
            Vector3 playerStart = tutorial.Player.position;
            Vector3 firstStart = tutorial.Actor(100).transform.position, secondStart = tutorial.Actor(101).transform.position;
            await Wait(() => playback.Elapsed >= 29, "opening cast departure");
            Require(Vector3.Distance(firstStart, tutorial.Actor(100).transform.position) > 1 &&
                Vector3.Distance(secondStart, tutorial.Actor(101).transform.position) > 1, "The opening cast did not run ahead.");
            Require(Vector2.Distance(new Vector2(playerStart.x, playerStart.z), new Vector2(tutorial.Player.position.x, tutorial.Player.position.z)) < .1f,
                "The player was moved while the opening cast ran ahead.");
            Capture("tutorial-opening-cast-departure");
            Time.timeScale = 1;
            await Wait(() => tutorial.Stage.Chapter == 0 && tutorial.Stage.Step == 3, "natural camera lesson");
            Require(Vector2.Distance(new Vector2(TutorialController.StartPosition.x, TutorialController.StartPosition.z),
                new Vector2(tutorial.Player.position.x, tutorial.Player.position.z)) < .5f,
                "The player did not reach the first camera lesson at the opening location.");

            var mouse = InputSystem.AddDevice<Mouse>();
            try
            {
                for (int stage = 3; stage <= 6; stage++)
                {
                    tutorial.ExternalInputBlocked = true;
                    await Frames(2);
                    var panel = frontend.Root.Q("tutorial-overlay");
                    var hint = panel.Q<Image>(className: "tutorial-hint-image");
                    var arrow = panel.Q<Image>(className: "tutorial-hint-arrow");
                    Require(arrow.image && arrow.resolvedStyle.display == DisplayStyle.Flex && !arrow.worldBound.Overlaps(hint.worldBound),
                        "The camera lesson arrow must be visible outside the mouse illustration at step " + stage);
                    Capture("tutorial-camera-lesson-" + stage);
                    var marker = (Vector3)type.GetField("marker", flags).GetValue(tutorial);
                    var direction = marker - (tutorial.Player.position + Vector3.up * LegacyGameplayCameraInput.FocusHeight);
                    var aim = Quaternion.LookRotation(direction).eulerAngles;
                    float yaw = (float)type.GetField("yaw", flags).GetValue(tutorial);
                    float pitch = (float)type.GetField("pitch", flags).GetValue(tutorial);
                    float sensitivity = (float)type.GetField("mouseSensitivity", flags).GetValue(tutorial);
                    bool invert = (bool)type.GetField("invertMouseY", flags).GetValue(tutorial);
                    mouse.MakeCurrent();
                    InputState.Change(mouse.delta, new Vector2(Mathf.DeltaAngle(yaw, aim.y) / (.36f * sensitivity),
                        Mathf.DeltaAngle(pitch, aim.x) / (.18f * sensitivity * (invert ? 1 : -1))));
                    type.GetField("readCameraMotion", flags).SetValue(tutorial, true);
                    type.GetMethod("HandleInput", flags).Invoke(tutorial, new object[] { 1f / 60 });
                    InputState.Change(mouse.delta, Vector2.zero);
                    tutorial.ExternalInputBlocked = false;
                    await Wait(() => tutorial.Stage.Chapter == 0 && tutorial.Stage.Step == stage + 1, "camera lesson step " + stage);
                }
            }
            finally { InputSystem.RemoveDevice(mouse); }
            Debug.Log("TUTORIAL OPENING PASSED: loaded lying-down pose, cinematic bars, NPC-only departure, and all four camera directions.");
            Debug.Log("TUTORIAL OPENING ACTORS PASSED: melee effect, Spawn death, defeat effects, and Heavy Spawn standup.");

            void RequireMotion(int id, string name)
            {
                var motion = tutorial.Actor(id).GetComponentInChildren<NativeNpcAnimator>();
                Require(motion && PlayingMotion(playback, motion.Animator, name),
                    $"Opening actor {id} failed to advance {name}.");
            }
        }

        async Task ValidateTutorialHud(TutorialController tutorial)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            tutorial.SetFade(0); tutorial.SetBars(0); tutorial.Subtitle("");
            type.GetField("hiddenHud", flags).SetValue(tutorial, 0);
            type.GetField("eventScene", flags).SetValue(tutorial, false);
            type.GetField("picture", flags).SetValue(tutorial, null);
            foreach (var renderer in tutorial.Player.GetComponentsInChildren<Renderer>(true)) renderer.enabled = true;
            tutorial.ExternalInputBlocked = false;
            ((Action)type.GetField("MenuRequested", flags).GetValue(tutorial))();
            await Frames(2);
            Require(frontend.Root.Q("quit-dialog") != null && tutorial.ExternalInputBlocked,
                "The tutorial did not open the shared quit menu.");
            Capture("tutorial-pause");
            Submit("cancel");
            Require(frontend.Root.Q("quit-dialog") == null, "Cancel did not dismiss the quit menu.");
            tutorial.ExternalInputBlocked = true;
            tutorial.WarpPlayer(TutorialController.ToWorld(566, -100, 665));
            tutorial.FacePlayer(TutorialScenery.Rotation);
            type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
            void Stage(int chapter, int step) => type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { chapter, step, false });
            Stage(0, 3);
            await Frames(3);
            var hintArrow = frontend.Root.Q<Image>(className: "tutorial-hint-arrow");
            Require(hintArrow?.image && hintArrow.resolvedStyle.display == DisplayStyle.Flex, "The camera lesson must show its arrow.");
            Capture("tutorial-look-arrow");
            foreach (var lesson in new[] { (0, 7), (0, 11), (4, 5), (4, 9), (4, 15) })
            {
                Stage(lesson.Item1, lesson.Item2);
                if (lesson.Item1 == 0)
                {
                    var barrier = (GameObject)type.GetField("lessonBarrier", flags).GetValue(tutorial);
                    var panels = barrier ? barrier.GetComponentsInChildren<MeshRenderer>() : null;
                    Require(panels is { Length: > 0 } && panels.All(r => r.sharedMaterial &&
                        r.GetComponent<MeshFilter>().sharedMesh), "The movement boundary has no visible field.");
                    bool jump = lesson.Item2 == 11;
                    tutorial.WarpPlayer(jump ? TutorialController.ToWorld(555.82f, -105, 654.2f) : TutorialController.StartPosition);
                    tutorial.FacePlayer(TutorialScenery.Rotation * Quaternion.Euler(0, jump ? 42 : 90, 0));
                    type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                }
                if (lesson == (4, 9)) type.GetMethod("TickAuxiliary", flags).Invoke(tutorial, new object[] { 5.1f });
                await Frames(3);
                var instruction = frontend.Root.Q<Label>(className: "tutorial-instruction");
                Require(!string.IsNullOrWhiteSpace(instruction.text) && instruction.text.Any(char.IsLetter)
                    && instruction.text == instruction.text.ToUpperInvariant(), "The central instruction lost its source capitalization at " + lesson);
                Capture("tutorial-instruction-" + lesson.Item1 + "-" + lesson.Item2);
                if (lesson == (0, 7))
                {
                    tutorial.FacePlayer(TutorialScenery.Rotation);
                    type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                    await Frames(3);
                    Capture("tutorial-cliff-gap");
                }
            }
            Stage(0, 1);
            Require(tutorial.IsCinematic, "The gamepad skip check must start during a running cinematic.");
            var cutscenePad = InputSystem.AddDevice<Gamepad>();
            try
            {
                InputSystem.QueueStateEvent(cutscenePad, new GamepadState());
                await Frames(2);
                cutscenePad.MakeCurrent();
                tutorial.ExternalInputBlocked = false;
                InputSystem.QueueStateEvent(cutscenePad, new GamepadState().WithButton(GamepadButton.South));
                await Frames(3);
                Require(!tutorial.IsCinematic, "Gamepad A did not skip the active tutorial cinematic.");
            }
            finally { tutorial.ExternalInputBlocked = true; InputSystem.RemoveDevice(cutscenePad); }
            void Settle()
            {
                Physics.SyncTransforms();
                for (int i = 0; i < 120; i++) type.GetMethod("GroundActors", flags).Invoke(tutorial, new object[] { 1f / 60 });
            }

            var hostile = tutorial.SpawnActor(7000, 2674, tutorial.Player.position + TutorialScenery.Rotation * Vector3.forward * 4);
            Settle();
            var targetActor = hostile.GetComponent<TutorialActor>();
            Stage(1, 2); type.GetField("target", flags).SetValue(tutorial, targetActor);
            type.GetField("equipment", flags).SetValue(tutorial, TutorialPlayerEquipment.Equip(tutorial.Player));
            var equipment = tutorial.Player.GetComponent<TutorialPlayerEquipment>();
            var weapon = WorldWeaponCatalog.Load().Find(TutorialPlayerEquipment.ItemId);
            var muzzle = equipment.FindFireLink("Gtag01");
            Require(muzzle, "Training weapon did not expose the published muzzle link Gtag01.");
            type.GetMethod("Attack", flags).Invoke(tutorial, new object[] { targetActor });
            var combat = (GameObject)type.GetField("worldRoot", flags).GetValue(tutorial);
            var bullet = WorldWeaponCatalog.Load().Bullet(weapon.Effect);
            var boosted = WorldWeaponCatalog.Load().Bullet(weapon.BoostedEffect);
            var flash = combat.transform.Find("Native combat ES" + bullet.Fire) ?? combat.transform.Find("Native combat ES" + boosted.Fire);
            var flight = combat.transform.Find("Native combat ES" + bullet.Particle) ?? combat.transform.Find("Native combat ES" + boosted.Particle);
            Require(flash && flight && Vector3.Distance(flash.position, muzzle.position) < .01f,
                "Training weapon did not publish its flash and projectile from the muzzle.");
            Capture("tutorial-weapon-shot");
            var hostileAnimator = hostile.GetComponentInChildren<NativeNpcAnimator>(true);
            Require(hostileAnimator && hostileAnimator.CurrentMotion && !hostileAnimator.CurrentMotion.isLooping &&
                hostileAnimator.CurrentClip == (targetActor.Hp == 0 ? "death" : "wound"),
                "The actual tutorial attack did not select the native wound or death state.");
            await Frames(4);
            Require(muzzle.GetComponentsInParent<Transform>().Any(t => t.name == "Bip01 Rweapon01" && t.localScale == Vector3.one),
                "The animated tutorial hand rewrote the training weapon scale.");
            // The muzzle flash is immediate. The authored rifle sound fires at .25 s.
            var attackClips = weapon.AttackSounds.Concat(weapon.ChargedAttackSounds)
                .Select(NativeCombatEffect.CombatAudioAddress).Where(address => address != null).Distinct()
                .Select(ContentAssets.Gameplay.Load<AudioClip>).ToArray();
            await Wait(() => combat.GetComponentsInChildren<AudioSource>().Any(shot =>
                shot.isPlaying && shot.clip && attackClips.Contains(shot.clip) && shot.pitch >= .9f && shot.pitch <= 1.1f),
                "training weapon animation plays its authored attack cue within the original pitch range");
            Require(frontend.Root.Q("tutorial-gameplay-ui").enabledInHierarchy,
                "Input-only blocking applied the disabled tint to the rendered tutorial HUD.");
            var tutorialHud = frontend.Root.Q("tutorial-gameplay-ui");
            await Wait(() => tutorialHud.Q<Image>("tutorial-minimap-tile-0")?.image, "shared tutorial minimap tile");
            Require(tutorialHud.Q("tutorial-minimap")?.resolvedStyle.display == DisplayStyle.Flex &&
                tutorialHud.Q("nano-hud-root")?.resolvedStyle.display == DisplayStyle.Flex &&
                tutorialHud.Q("nano-slot-0")?.resolvedStyle.display == DisplayStyle.None,
                "The ordinary minimap and empty Nano belt must render during the early combat lesson.");
            Capture("hud-combat-target");
            Require(frontend.Root.Q("tutorial-target-info")?.resolvedStyle.display == DisplayStyle.Flex &&
                frontend.Root.Q<Image>("tutorial-target-portrait")?.image, "The actual hostile target HUD did not render its frame and portrait.");
            Require(frontend.Root.Q("tutorial-combat-frame")?.resolvedStyle.display == DisplayStyle.None &&
                frontend.Root.Q("tutorial-combat-danger")?.resolvedStyle.display == DisplayStyle.None,
                "The player's tutorial shot displayed an incoming damage warning.");
            type.GetMethod("ReceiveTutorialDamage", flags).Invoke(tutorial, new object[] { 1, AvatarDamage.Hit });
            await Frames(2);
            Require(frontend.Root.Q("tutorial-combat-frame")?.resolvedStyle.display == DisplayStyle.Flex &&
                frontend.Root.Q("tutorial-combat-danger")?.resolvedStyle.display == DisplayStyle.Flex,
                "Incoming tutorial damage did not activate the warning.");
            Capture("tutorial-combat-danger");

            tutorial.RemoveActor(7000);
            var friendly = tutorial.SpawnActor(7001, 2671, tutorial.Player.position + TutorialScenery.Rotation * Vector3.forward * 3);
            Settle();
            Stage(3, 1); type.GetField("target", flags).SetValue(tutorial, friendly.GetComponent<TutorialActor>());
            type.GetField("currentTask", flags).SetValue(tutorial, 2248);
            await Frames(4); Capture("hud-friendly-target-objective");
            Require(frontend.Root.Q("tutorial-current-objective")?.resolvedStyle.display == DisplayStyle.Flex,
                "The current tutorial mission did not render beneath NanoCom.");

            var creation = ContentAssets.Load<TutorialContent>("Tutorial/Content").Cinematics
                .Single(scene => scene.Scene == TutorialScene.InfectionC);
            Require(creation.NanoOnSkip, "Nano creation has no skip award.");
            Stage(4, 13);
            type.GetMethod("SkipScene", flags).Invoke(tutorial, null);
            Stage(4, 15);
            await Frames(4);
            Require(tutorialHud.Q("nano-slot-0")?.resolvedStyle.display == DisplayStyle.Flex,
                "The Nano creation skip did not keep the awarded slot at the cave exit.");
            Capture("hud-nano-after-skip-equip");
            Stage(5, 4); type.GetField("target", flags).SetValue(tutorial, null);
            type.GetMethod("ToggleNano", flags).Invoke(tutorial, null);
            var companion = tutorial.Player.GetComponent<WorldNanoCompanion>();
            await Wait(() => companion && companion.Model, "tutorial Nano summon");
            await Frames(4); Capture("hud-active-nano");
            Require(frontend.Root.Q("tutorial-active-nano-info")?.resolvedStyle.display == DisplayStyle.Flex,
                "The active Nano info did not render.");

            Stage(3, 11); type.GetField("journal", flags).SetValue(tutorial, true);
            await Frames(4); Capture("hud-journal");
            Require(type.GetField("tutorialWindowPanel", flags).GetValue(tutorial) is VisualElement panel && panel.parent != null,
                "The actual tutorial journal window did not render.");
            type.GetField("journal", flags).SetValue(tutorial, false);
            type.GetField("target", flags).SetValue(tutorial, null);
            Debug.Log("TUTORIAL HUD SMOKE PASSED: early minimap and Nano belt, hostile, friendly, objective, active Nano and journal.");
            Debug.Log("TUTORIAL NATIVE OVERLAY PASSED: skip, subtitles, location, pan and pause.");
        }
        async Task ValidateTutorialMissionUi(TutorialController tutorial)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            var hud = frontend.Root.Q("tutorial-gameplay-ui");
            void Field(string name, object value) => type.GetField(name, flags).SetValue(tutorial, value);
            T Read<T>(string name) => (T)type.GetField(name, flags).GetValue(tutorial);
            void Invoke(string name, params object[] values) => type.GetMethod(name, flags).Invoke(tutorial, values);
            void Stage(int step) => Invoke("SetStage", 3, step, false);
            void LookFrom(Vector3 point, float angle)
            {
                tutorial.WarpPlayer(TutorialController.ToWorld(point));
                tutorial.FacePlayer(TutorialScenery.Rotation * Quaternion.Euler(0, angle, 0));
                Field("pitch", 12f);
                Invoke("UpdateCamera");
            }
            void Choose(Button button)
            {
                Require(button != null && button.enabledInHierarchy, "The tutorial mission control is disabled.");
                tutorial.ExternalInputBlocked = false;
                try
                {
                    button.Focus();
                    using var evt = NavigationSubmitEvent.GetPooled();
                    evt.target = button;
                    button.SendEvent(evt);
                }
                finally { tutorial.ExternalInputBlocked = true; }
            }

            int previousTask = Read<int>("currentTask");
            Field("currentTask", 0);
            var numbuhTwo = tutorial.SpawnActor(1005, 2671, TutorialController.ToWorld(651, -82, 739));
            LookFrom(new Vector3(647, -82, 739), 90);
            Stage(1);
            await Frames(3);
            var symbol = Read<GameObject>("missionSymbol");
            Require(symbol && symbol.transform.IsChildOf(numbuhTwo.transform) && symbol.GetComponentInChildren<Renderer>(),
                "The available tutorial task did not bind its 3D symbol to Numbuh Two.");
            Capture("tutorial-mission-available-symbol");

            Field("interacting", 1005);
            Invoke("MissionProgress");
            await Frames(4);
            var menu = FFView.RequireClass<VisualElement>(hud, "npc-mission-panel");
            var row = FFView.RequireClass<Button>(menu, "npc-mission-option");
            Require(FFView.RequireClass<VisualElement>(menu, "npc-mission-offers").Contains(row) &&
                FFView.RequireClass<Label>(menu, "npc-mission-active-heading").resolvedStyle.display == DisplayStyle.None,
                "A new tutorial mission must appear only under available missions.");
            Require(FFView.RequireClass<Image>(row, "npc-mission-option-icon").image,
                "The tutorial offer list was missing its icon.");
            var close = FFView.RequireClass<Button>(menu, "npc-mission-close");
            Require(Mathf.Abs(menu.layout.width - 332) < 1 && Mathf.Abs(menu.layout.height - 183) < 1 &&
                Mathf.Abs(row.layout.width - 312) < 1 && Mathf.Abs(row.layout.height - 27) < 1 &&
                Mathf.Abs(close.layout.width - 212) < 1 && Mathf.Abs(close.worldBound.center.x - menu.worldBound.center.x) < 1,
                $"Unexpected single mission layout. Panel {menu.layout}, row {row.layout}, close {close.layout}.");
            Capture("tutorial-mission-symbol-hint");
            // The fixture blocks player input and the normal tutorial clock.
            await Wait(() =>
            {
                Invoke("TickAuxiliary", Time.deltaTime);
                return Read<TutorialPointerAnchor>("auxiliaryPointerAnchor") == TutorialPointerAnchor.Mission;
            }, "the tutorial cursor moves from the NPC symbol to the mission");
            await Frames(3);
            var pointer = FFView.RequireClass<Image>(frontend.Root, "tutorial-auxiliary-pointer");
            Require(pointer.image && pointer.worldBound.center.x < row.worldBound.xMin &&
                pointer.worldBound.center.y > row.worldBound.yMin && pointer.worldBound.center.y < row.worldBound.yMax,
                "The mission cursor must point to the selectable row.");
            Capture("tutorial-mission-offers");
            Choose(close);
            await Frames(3);
            Require(tutorial.Stage.Step == 1 && Read<int>("interacting") == 0 && Read<int>("currentTask") == 0,
                "Closing an unaccepted offer must restore the talk step without advancing the lesson.");
            Field("interacting", 1005);
            Invoke("MissionProgress");
            await Frames(4);
            Choose(FFView.RequireClass<Button>(hud, "npc-mission-option"));
            Invoke("MissionProgress");
            await Frames(4);
            Require(tutorial.Stage.Step == 100 && FFView.RequireClass<Image>(hud, "ff-mission-detail-icon").image &&
                FFView.RequireClass<Image>(hud, "mission-contact-portrait").image,
                "Selecting the tutorial offer did not show journal details and contact artwork.");
            Capture("tutorial-mission-journal-offer");

            Stage(101);
            await Frames(3);
            Choose(FFView.RequireClass<Button>(hud, "mission-primary"));
            Invoke("MissionProgress");
            await Frames(3);
            Require(Read<int>("currentTask") == 2248 && tutorial.Stage.Step == 102, "The tutorial offer did not advance after Accept.");
            Capture("tutorial-mission-journal-accepted");
            Choose(FFView.RequireClass<Button>(hud, "npc-service-close"));
            Invoke("MissionProgress");
            LookFrom(new Vector3(691, -82, 794), 90);
            await Frames(4);
            var goal = Read<GameObject>("missionGoal");
            Require(goal && goal.transform.parent == tutorial.Actor(2000).transform && goal.GetComponentInChildren<Renderer>() &&
                Mathf.Approximately(goal.transform.lossyScale.x, 2) &&
                hud.Q(className: "ff-journal-window") == null, "Closing the mission offer did not reveal its authored ground objective.");
            Capture("tutorial-mission-goal");

            Field("currentTask", 2249);
            LookFrom(new Vector3(647, -82, 739), 90);
            Stage(13);
            await Frames(3);
            symbol = Read<GameObject>("missionSymbol");
            Require(symbol && symbol.transform.IsChildOf(numbuhTwo.transform) && Read<int>("missionSymbolEffect") == 865,
                "The return-to-NPC stage did not switch its 3D mission symbol.");
            Capture("tutorial-mission-return-symbol");

            Stage(14);
            Field("interacting", 1005);
            Invoke("MissionProgress");
            await Frames(4);
            var active = FFView.RequireClass<VisualElement>(hud, "npc-mission-active");
            Require(active.Q<Button>(className: "npc-mission-option") != null &&
                FFView.RequireClass<Label>(hud, "npc-mission-offer-heading").resolvedStyle.display == DisplayStyle.None,
                "A returning tutorial mission must appear only under active missions.");
            Capture("tutorial-mission-active");
            Field("interacting", 0);
            Stage(18);
            Invoke("MissionProgress");
            await Wait(() => Read<float>("missionCallAge") >= .5f &&
                hud.Q(className: "nanocom-message-frame-nano")?.resolvedStyle.display == DisplayStyle.Flex,
                "new tutorial Nano mission notification");
            await Frames(5);
            var notification = FFView.RequireClass<Label>(hud, "nanocom-message-heading");
            Require(notification.text == FFStyle.Caption(LocalizationCatalog.Lookup("ui.nanocom.nano_mission.title", tutorial.Language)) &&
                FFView.RequireClass<Image>(hud, "nanocom-message-icon").image &&
                ContentAssets.Load<AudioClip>("audio/sfx/ui/comm_slidein"), "The Nano mission notification lost its localized title, icon or arrival cue.");
            var attendant = tutorial.Actor(1009);
            Require(attendant && attendant.activeInHierarchy && attendant.GetComponentInChildren<Renderer>(),
                "The gate attendant must already be present when Buttercup calls.");
            Capture("tutorial-new-nano-mission");
            LookFrom(new Vector3(604, -82, 781), 291);
            await Frames(3);
            Capture("tutorial-nano-mission-gate");
            Field("missionCallAge", GameplayNanoComMessage.NpcLifetime);
            await Frames(3);
            Require(hud.Q(className: "nanocom-message-frame-nano") == null, "The Nano mission notification did not dismiss.");
            Field("currentTask", previousTask);
            tutorial.RemoveActor(1005);
            Debug.Log("TUTORIAL MISSION UI PASSED: available/return symbols, shared offer list, journal accept/close, ground goal and Nano mission notification.");
        }

        static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

        async Task ValidateTutorialMotion(TutorialController tutorial)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            // Diagnostic events must survive window focus changes and cannot share
            // state with OS devices. The production input handler and motor still consume them.
            InputSystem.RegisterLayout("{\"name\":\"RecoveryKeyboard\",\"extend\":\"Keyboard\",\"canRunInBackground\":true}");
            InputSystem.RegisterLayout("{\"name\":\"RecoveryMouse\",\"extend\":\"Mouse\",\"canRunInBackground\":true}");
            var keyboard = (Keyboard)InputSystem.AddDevice("RecoveryKeyboard");
            var mouse = (Mouse)InputSystem.AddDevice("RecoveryMouse");
            type.GetMethod("SetStage", flags).Invoke(tutorial, new object[] { 0, 11, false });
            tutorial.WarpPlayer(TutorialController.StartPosition);
            tutorial.FacePlayer(Quaternion.Euler(0, TutorialController.StartYaw, 0));
            var motor = tutorial.Player.GetComponent<CharacterController>();
            bool Grounded() => (bool)type.GetMethod("IsPlayerGrounded", flags).Invoke(tutorial, null);
            Time.timeScale = 1;
            try
            {
                // Exercise the production look handler with neither mouse
                // button held, after the introductory look-only steps. The
                // validation bypasses OS focus, as the keyboard drive below
                // does, while retaining real InputSystem deltas and movement.
                keyboard.MakeCurrent(); mouse.MakeCurrent();
                InputState.Change(mouse.delta, new Vector2(100, 0));
                float beforeYaw = (float)type.GetField("yaw", flags).GetValue(tutorial);
                type.GetField("readCameraMotion", flags).SetValue(tutorial, true);
                type.GetMethod("HandleInput", flags).Invoke(tutorial, new object[] { 1f / 60 });
                float afterYaw = (float)type.GetField("yaw", flags).GetValue(tutorial);
                Require(Mathf.Abs(Mathf.DeltaAngle(beforeYaw, afterYaw)) > 30,
                    "Mouse steering without a held button failed after the look tutorial.");
                type.GetField("readCameraMotion", flags).SetValue(tutorial, false);
                InputState.Change(mouse.delta, Vector2.zero);
                tutorial.FacePlayer(Quaternion.Euler(0, TutorialController.StartYaw, 0));
                await Drive(60);
                Require(Grounded(), "The actual tutorial player could not settle on the authored floor.");
                var start = tutorial.Player.position;
                await Drive(30, Key.W); Capture("motion-run");
                Require(Vector3.Dot(tutorial.Player.position - start, Vector3.left) > 1,
                    $"Forward input did not move the tutorial player west. enabled={keyboard.enabled}; W={keyboard.wKey.isPressed}; " +
                    $"forwardAllowed={tutorial.Stage.Allows(0)}; from={start}; to={tutorial.Player.position}; " +
                    $"menu={type.GetField("mainMenu", flags).GetValue(tutorial)}; journal={type.GetField("journal", flags).GetValue(tutorial)}; " +
                    $"interacting={type.GetField("interacting", flags).GetValue(tutorial)}; eventScene={type.GetField("eventScene", flags).GetValue(tutorial)}; HUD={tutorial.HudConsumedInput}");
                await Drive(20, Key.S); Capture("motion-backward");
                await Drive(30, Key.W, Key.D, Key.RightArrow); Capture("motion-turn-strafe");
                Require(Mathf.Abs(Mathf.DeltaAngle(TutorialController.StartYaw, tutorial.Player.eulerAngles.y)) > 30,
                    "Turning input did not turn the actual tutorial player.");
                // Return to the known flat start floor for the jump check;
                // the steering sample can leave it on a sloped ledge.
                tutorial.WarpPlayer(TutorialController.StartPosition);
                await Drive(60);
                Require(Grounded(), "The jump check did not begin on the authored floor.");
                float tap = await JumpPeak(3);
                float held = await JumpPeak(60);
                Require(Mathf.Abs(tap - 1.66f) <= .06f && Mathf.Abs(held - 1.66f) <= .06f,
                    $"Tutorial jump peaks differ from Retro at 60 Hz: tap={tap:F3}, held={held:F3}.");
                Require(Mathf.Abs(held - tap) < .01f, $"Space hold changed actual jump height: tap={tap:F3}, held={held:F3}.");
                Require(Grounded() && Vector3.Angle(tutorial.Player.up, Vector3.up) < .01f,
                    "The actual tutorial player did not land upright.");
                Capture("motion-held-jump-landed");
                Debug.Log($"TUTORIAL RETRO JUMP PASSED: tap={tap:F3}m; held={held:F3}m.");
                Debug.Log("TUTORIAL MOTION SMOKE PASSED: run, backward, strafe, turn, jump and landing.");
            }
            finally
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                InputSystem.RemoveDevice(keyboard);
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveLayout("RecoveryKeyboard");
                InputSystem.RemoveLayout("RecoveryMouse");
            }

            async Task<float> JumpPeak(int holdFrames)
            {
                tutorial.WarpPlayer(TutorialController.StartPosition);
                await Drive(60);
                float floor = tutorial.Player.position.y, peak = floor;
                for (int frame = 0; frame < 150; frame++)
                {
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState(frame < holdFrames ? new[] { Key.Space } : Array.Empty<Key>()));
                    await Task.Yield();
                    keyboard.MakeCurrent(); mouse.MakeCurrent();
                    type.GetMethod("HandleInput", flags).Invoke(tutorial, new object[] { 1f / 60 });
                    type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                    peak = Mathf.Max(peak, tutorial.Player.position.y);
                    if (frame == 25) Capture(holdFrames > 3 ? "motion-held-jump" : "motion-tap-jump");
                }
                Require(Grounded() && Mathf.Abs(tutorial.Player.position.y - floor) < .1f, "Jump did not return to its floor.");
                return peak - floor;
            }

            async Task Drive(int frames, params Key[] keys)
            {
                for (int frame = 0; frame < frames; frame++)
                {
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
                    // Let the ordinary input update consume the event. A second
                    // manual update can clear wasPressedThisFrame before Jump.
                    await Task.Yield();
                    keyboard.MakeCurrent(); mouse.MakeCurrent();
                    if (keys.Contains(Key.Space)) Debug.Log($"TUTORIAL MOTION JUMP INPUT: grounded={Grounded()}; nativeBelow={motor.isGrounded}; down={keyboard.spaceKey.wasPressedThisFrame}; pressed={keyboard.spaceKey.isPressed}; y={tutorial.Player.position.y}");
                    type.GetMethod("HandleInput", flags).Invoke(tutorial, new object[] { 1f / 60 });
                    type.GetMethod("UpdateCamera", flags).Invoke(tutorial, null);
                }
                await Frames(2);
            }
        }
    }
}
#endif
