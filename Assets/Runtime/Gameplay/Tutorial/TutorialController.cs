using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using UnityEngine;
using UnityEngine.InputSystem;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController : MonoBehaviour
    {
        public static readonly Vector3 StartPosition = ToWorld(547, -105.4f, 655);
        internal static float StartYaw => WorldCoordinates.FromServerHeading(270) + TutorialScenery.Yaw;
        public bool IsReady { get; private set; }
        public string LastError { get; private set; }
        public Transform Player { get; private set; }
        public Camera ViewCamera { get; private set; }
        public Vector3 PlayerUnityPosition => Player ? Player.position : StartPosition;
        public event Action<Vector3, float> Moved;
        public event Action MenuRequested;
        public TutorialStage Stage { get; private set; }
        public TutorialPanPlayer PanPlayer { get; private set; }
        internal Transform DexterHologram
        {
            get
            {
                var stage = cinematics?.Stage;
                return stage ? stage.DexterHologram : null;
            }
        }
        public Transform NanoTransform => companion && companion.Model ? companion.Model.transform : nano ? nano.transform : null;
        public bool IsCinematic => Stage.Scene != TutorialScene.None && cinematics != null && !cinematics.Finished;
        public bool Russian { get; private set; }
        public bool VoiceRussian { get; private set; }
        bool externalInputBlocked;
        NanoSummonGuard nanoSummonGuard;
        public bool ExternalInputBlocked
        {
            get => externalInputBlocked;
            set
            {
                externalInputBlocked = value;
                if (projection) projection.SuspendFrameGeneration = value;
            }
        }
        public string Language => Russian ? "ru" : "en";
        readonly Dictionary<int, TutorialActor> actors = new();
        readonly List<AudioSource> loops = new();
        OneShotAudio animationSounds;
        internal readonly MobSoundCooldown MobSounds = new();
        TutorialContent content;
        TutorialCinematics cinematics;
        TutorialCinematicEffects effects;
        CharacterController motor;
        readonly FFOne.World.LegacyGameplayCameraInput cameraInput = new();
        bool readCameraMotion;
        float mouseSensitivity = 1;
        bool invertMouseY, invertPadY;
        float padSensitivity = 5;
        NativeAvatarPreview avatar;
        NativePlayerAnimator PlayerAnimation => avatar ? avatar.PlayerAnimation : null;
        Transform PlayerModel
        {
            get
            {
                var animation = PlayerAnimation;
                return animation ? animation.transform : null;
            }
        }
        TutorialPlayerEquipment equipment;
        WorldWeaponDefinition tutorialWeapon;
        GameObject worldRoot, playerRoot, cameraRoot, playbackRoot, nano;
        internal Transform PlaybackRoot => playbackRoot ? playbackRoot.transform : transform;
        readonly List<AudioSource> pausedAudio = new();
        bool suspended, resumeCamera;
        AudioSource voice, sound;
        RetrobutionAudioChannel ambient, music;
        float ambientGain = .35f, musicGain = 1;

        void SetAmbient(AudioClip clip) => ambient?.SelectClip(clip);
        Action completed, cancelled;
        float cameraDistance = LegacyGameplayCameraInput.InitialDistance;
        TutorialActor focusedEnemy;
        bool forcedFocus, cameraConfigured, autoRun;

        readonly IsometricCamera isometric = new();
        // The opening lesson requires pitching the view and walking along a prescribed axis.
        internal bool SecretCamera => cameraInput.Secret && Stage.Chapter > 0 && !IsCinematic;
        internal bool StaticDialogue => cameraInput.Dialogue == DialogueCameraMode.Stationary;
        internal void ConfigureCamera(SettingsPreferences options, int? userLevel = null)
        {
            bool wasSecret = cameraInput.Secret;
            float distance = cameraInput.Configure(options, userLevel);
            if (wasSecret != cameraInput.Secret)
            {
                ClearCameraFocus();
                isometric.Reset();
                cameraInput.Release();
                if (projection) projection.SetSilhouette(cameraInput.Secret ? PlayerModel : null);
            }
            tutorialWindow?.EnableInClassList("npc-dialogue-fullscreen", cameraInput.Dialogue != DialogueCameraMode.Normal);
            if (!cameraConfigured) cameraDistance = distance;
            cameraConfigured = true;
        }

        void ClearCameraFocus()
        {
            focusedEnemy = null;
            forcedFocus = false;
            cameraInput.ResetStickTimer();
        }

        bool ValidFocus(TutorialActor actor) =>
            CanTarget(actor) && actor.Hostile && actor.isActiveAndEnabled && Player &&
            LegacyGameplayCameraInput.InFocusRange(Player.position, actor.transform.position);

        void SelectCameraFocus(int direction, bool cycle = false)
        {
            var current = focusedEnemy ? focusedEnemy.transform.position + Vector3.up * (.5f * focusedEnemy.Height) : default;
            var search = new LegacyGameplayCameraInput.FocusSearch(ViewCamera, Player, targetHits, direction, current, cycle);
            foreach (var actor in actors.Values)
                if (ValidFocus(actor) &&
                    search.Consider(actor.transform, actor.Height, actor.Radius))
                    focusedEnemy = actor;
        }

        float yaw = StartYaw, pitch = LegacyGameplayCameraInput.DefaultPitch, vertical, stageTime, nextAttack, nextEnemyAttack;
        float attackAnimationEnd, jumpAge;
        float weaponDrawnUntil;
        bool CombatReady => Time.time < attackAnimationEnd ||
            TutorialCombatHudPresentation.IsActive(tutorialLastCombatResult, Time.realtimeSinceStartup);
        float avatarVoiceGain = 1;
        internal float AnimationVoiceGain => avatarVoiceGain;
        NativePlayerMotor.JumpInput jumpInput;
        NativePlayerMotor.WallRun wallRun;
        string AvatarVoiceLocale => VoiceRussian ? "ru" : "en";
        WorldNanoCompanion companion;
        WorldSkillDefinition nanoSkill;
        int nanoMaxStamina, nanoStamina;
        float nanoReadyAt, nanoRestoreAt;
        AudioClip outdoorLoop, lairLoop;
        public event Action<WorldNpcDefinition, string, Transform> ServiceVoiceRequested;
        float bars, fade, subtitleOpacity = 1, stageOriginYaw;
        Vector3 stageOrigin;
        string subtitle = "";
        readonly TutorialVoiceSubtitles voiceSubtitles = new();
        public string VoiceSubtitleText => voiceSubtitles.Text;
        public float VoiceSubtitleRemaining => voiceSubtitles.Remaining;
        public bool VoiceSubtitleVisible => IsCinematic && cinematicScreen && bars > .9f &&
            !string.IsNullOrEmpty(VoiceSubtitleText);
        public void TickVoiceSubtitles(float delta) => voiceSubtitles.Tick(delta);
        int subtitleCharacters = int.MaxValue;
        int deaths, damageNpc, damageUser;
        int interacting, currentTask;
        int playerHp = 1000, hiddenHud, tutorialEarnedFusionMatter;
        string picture;
        string spatialAudioTarget = "Camera";
        bool eventScene, cinematicScreen;
        bool jumped, nanoEquipped, nanoActive, nanoPowerUsed, ending;
        bool mainMenu, journal, missionSelected, accepted, rewardClaimed, warped;
        TutorialActor target;
        Vector3? targetContact;
        readonly WorldCastBuffer targetHits = new();
        Color oldAmbient;
        bool ambientCaptured;

        public async void Begin(WorldStreamer stream, CharacterInfo character, bool russian, Action onCompleted,
            Action onCancelled, bool? voiceRussian = null, Camera lobbyCamera = null, AudioListener lobbyListener = null)
        {
            try
            {
                await BeginAsync(stream, character, russian, onCompleted, onCancelled, voiceRussian,
                    lobbyCamera: lobbyCamera, lobbyListener: lobbyListener);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* BeginAsync records the failure for legacy callers. */ }
        }

        void OnDisable()
        {
            // FrontendWorldFlow disables the controller before BeginAsync to prepare the first frame.
            if (starting) { Stop(); return; }
            if (!IsReady || ending) return;

            suspended = true;
            StopAllCoroutines();
            cameraInput.Flush();
            cameraInput.Release();
            jumpInput.CancelPress();
            autoRun = false;
            cinematics?.SetSuspended(true);
            if (playbackRoot)
            {
                playbackRoot.GetComponentsInChildren(false, pausedAudio);
                for (int i = pausedAudio.Count - 1; i >= 0; i--)
                {
                    if (pausedAudio[i].isPlaying) pausedAudio[i].Pause();
                    else pausedAudio.RemoveAt(i);
                }
            }
            resumeCamera = cameraRoot && cameraRoot.activeInHierarchy;
            if (resumeCamera) cameraRoot.SetActive(false);
            if (worldRoot) worldRoot.SetActive(false);
            if (playerRoot) playerRoot.SetActive(false);
            if (tutorialHudRoot != null) tutorialHudRoot.style.display = UnityEngine.UIElements.DisplayStyle.None;
            tutorialOverlay?.Refresh();
        }

        void OnEnable()
        {
            if (!suspended) return;
            suspended = false;
            if (worldRoot) worldRoot.SetActive(true);
            if (playerRoot) playerRoot.SetActive(true);
            if (resumeCamera && cameraRoot) cameraRoot.SetActive(true);
            if (nanoActive && companion) companion.SetNano(1);
            cinematics?.SetSuspended(false);
            foreach (var source in pausedAudio)
                if (source && source.isActiveAndEnabled) source.UnPause();
            pausedAudio.Clear();
        }

        void Update()
        {
            try
            {
                UpdateTutorial();
                UpdateHeadTracking();
            }
            catch (Exception error) { LastError = error.Message; Debug.LogException(error, this); Cleanup(); }
        }
        internal bool TrySkipTutorial(bool pressed)
        {
            if (!pressed || !IsReady || suspended || ending || ExternalInputBlocked) return false;
            Finish();
            return true;
        }

        bool CanReadTutorialInput => IsReady && !ending && !ExternalInputBlocked &&
            !mainMenu && !journal && interacting == 0 && !eventScene && !IsCinematic;

        void UpdateHeadTracking()
        {
            if (!avatar) return;
            if (interacting != 0 && !IsCinematic && actors.TryGetValue(interacting, out var speaker) &&
                speaker && speaker.isActiveAndEnabled && speaker.Hp > 0)
            {
                float eyeHeight = speaker.HeadBone ? speaker.HeadBone.position.y : speaker.transform.position.y + .8f * speaker.Height;
                conversationCamera.TrackSpeaker(avatar, speaker.transform, speaker.HeadBone, eyeHeight,
                    cameraInput.NpcDialogueLook, speaker.Definition?.HorizontalLook ?? speaker.IsFusionPortal);
                return;
            }
            conversationCamera.StopSpeakerLook();
            if (mainMenu && !SecretCamera && (headTracking || npcHeadTracking))
            {
                avatar.HoldLookTarget();
                return;
            }
            if (SecretCamera || (!headTracking && !npcHeadTracking) || !CanReadTutorialInput || CombatReady ||
                focusedEnemy || GameplayInput.Held(GameplayAction.FreeCamera))
            {
                avatar.SetLookTarget(null);
                return;
            }
            TutorialActor nearest = null;
            if (npcHeadTracking)
            {
                var search = new NativeAvatarPreview.NpcLookSearch(Player);
                int talkNpc = currentTask > 0 ? WorldMissionCatalog.Load().Find(currentTask)?.TalkNpc ?? 0 : 0;
                foreach (var actor in actors.Values)
                {
                    if (!actor || !actor.isActiveAndEnabled || actor.Hp <= 0 || actor.Hostile || actor.IsScenery ||
                        (actor.HiddenMarker && actor.NpcType != talkNpc)) continue;
                    if (search.Consider(actor.transform.position)) nearest = actor;
                }
            }
            if (nearest) avatar.SetLookTarget(nearest.transform, nearest.transform.position.y + .8f * nearest.Height,
                nearest.Definition?.HorizontalLook ?? nearest.IsFusionPortal);
            else avatar.SetLookTarget(headTracking && ViewCamera ? ViewCamera.transform : null);
        }

        void UpdateTutorial()
        {
            var keyboard = Keyboard.current;
            // The physical Ё key also belongs to the shared Escape action.
            if (TrySkipTutorial(keyboard?.backquoteKey.wasPressedThisFrame == true)) return;
            TickHud();
            nanoSummonGuard.Observe(ExternalInputBlocked || mainMenu || journal || interacting != 0 || TutorialServiceOpen,
                Time.unscaledTimeAsDouble);
            bool canInput = CanReadTutorialInput;
            readCameraMotion = cameraInput.Capture(canInput && !SecretCamera);
            if (!canInput || !SecretCamera) autoRun = false;
            if (!canInput || !Application.isFocused) cameraInput.ResetStickTimer();
            if (!canInput || HudConsumedInput) jumpInput.CancelPress();
            if (!IsReady || ending) return;
            music.Tick(Time.unscaledDeltaTime, musicGain);
            // Both location loops already contain a full musical score.
            ambient.Tick(Time.unscaledDeltaTime, music.Source.isPlaying && musicGain > 0 ? 0 : ambientGain);
            if (worldStream && Player) worldStream.Anchor = Player.position;
            if (GameplayInput.Pressed(GameplayAction.Escape))
            {
                if (ExternalInputBlocked) MenuRequested?.Invoke();
                else if (IsCinematic) return;
                else if (TutorialServiceOpen) CloseTutorialService();
                else if (interacting != 0)
                {
                    if (TutorialMissionSelect || TutorialMissionAccept || TutorialMissionReward)
                        TutorialUiAction(CloseTutorialMission);
                }
                else if (journal)
                {
                    if (TutorialWindowCanClose) journal = false;
                }
                else if (mainMenu) mainMenu = false;
                else MenuRequested?.Invoke();
                return;
            }
            if (ExternalInputBlocked) return;
            if (IsCinematic && (keyboard?.spaceKey.wasPressedThisFrame == true ||
                Gamepad.current?.buttonSouth.wasPressedThisFrame == true)) { SkipScene(); return; }
            float delta = Mathf.Min(Time.deltaTime, .1f);
            stageTime += delta;
            if (IsCinematic)
            {
                if (projection) projection.SetSpeedBlur(0);
                cinematics.Tick(Time.deltaTime);
                if (cinematics.Finished) yaw = Player.eulerAngles.y;
            }
            else
            {
                TickVoiceSubtitles(Time.deltaTime);
                surface = NativePlayerMotor.Contact(motor, worldStream);
                Vector3 before = Player.position;
                HandleInput(delta);
                Vector3 movement = Player.position - before;
                movement.y = 0;
                speedClass = delta > 0 && movement.sqrMagnitude < 100 ? SpeedEffects.SpeedClass(movement / delta) : 0;
                UpdateCamera();
                UpdateTarget();
                HandleTargetInput();
                UpdateEnemies();
                TickTutorialHealth(delta);
            }
            GroundActors(delta);
            Evaluate();
            TickAuxiliary(Time.deltaTime);
            if (nanoStamina < nanoMaxStamina && Time.time >= nanoRestoreAt) nanoStamina = nanoMaxStamina;
        }

        internal void HandleInput(float delta)
        {
            bool journalPressed = !journalNotice.DismissPressed() && GameplayInput.Pressed(GameplayAction.Journal);
            bool close = Gamepad.current?.buttonEast.wasPressedThisFrame == true;
            if (journal || mainMenu)
            {
                // Menu input bypasses the motor. The animator still needs the released axes.
                UpdatePlayerLocomotion(0, 0, IsPlayerGrounded(), false, delta);
                if (journal)
                {
                    if (TutorialWindowCanClose && (journalPressed || close)) journal = false;
                }
                else if (journalPressed && Stage.Allows(11)) { journal = true; mainMenu = false; }
                else if (close || GameplayInput.Pressed(GameplayAction.Menu)) mainMenu = false;
                return;
            }
            if (TutorialServiceOpen && close) { CloseTutorialService(); return; }
            if (interacting != 0)
            {
                if (close && (TutorialMissionSelect || TutorialMissionAccept || TutorialMissionReward))
                {
                    TutorialUiAction(CloseTutorialMission);
                    return;
                }
                StepCinematicPlayer(delta);
                return;
            }
            if (eventScene || HudConsumedInput) return;
            if (Stage.Chapter == 3 && Stage.Step >= 8 && Stage.Step <= 12 && journalPressed)
            {
                journal = true;
                return;
            }
            float turn = Stage.Allows(3) ? ((GameplayInput.Held(GameplayAction.RightTurn) ? 1 : 0) -
                (GameplayInput.Held(GameplayAction.LeftTurn) ? 1 : 0)) * 100 * delta : 0;
            if (forcedFocus && !ValidFocus(focusedEnemy)) ClearCameraFocus();
            bool cameraAllowed = Stage.Allows(17) && Application.isFocused;
            int wheel = forcedFocus && cameraAllowed && !cameraInput.AdminCursor ? GameplayInput.FocusWheelStep() : 0;
            if (wheel != 0) SelectCameraFocus(wheel, cycle: true);
            // The first conversation usually locks movement at five metres.
            // Allow the final few steps if secret mode was enabled in that lesson.
            bool approach = SecretCamera && Stage.Chapter == 3 && Stage.Step == 1;
            var (side, forward, stick) = GameplayInput.Movement(approach || Stage.Allows(0),
                approach || Stage.Allows(1), approach || Stage.Allows(2), isometric: SecretCamera);
            if (SecretCamera)
            {
                if (cameraAllowed)
                    isometric.ReadInput(ViewCamera, Player, delta, true, !cameraInput.AdminCursor, forcedFocus,
                        new Vector2(side, forward));
            }
            else if (Stage.Allows(17))
            {
                var (look, pad) = GameplayInput.Look(readCameraMotion, delta, mouseSensitivity, invertMouseY,
                    padSensitivity, invertPadY, out float horizontal);
                if (forcedFocus)
                {
                    int step = cameraInput.FocusStep(horizontal);
                    if (wheel == 0 && step != 0) SelectCameraFocus(step);
                }
                cameraDistance = cameraInput.UpdateDistance(cameraDistance, delta,
                    acceptInput: cameraAllowed, focusLocked: forcedFocus);
                Vector3? direction = ValidFocus(focusedEnemy)
                    ? focusedEnemy.transform.position + Vector3.up * (.5f * focusedEnemy.Height) - ViewCamera.transform.position
                    : null;
                if (!cameraInput.UpdateAngles(ref yaw, ref pitch, direction, forcedFocus, look, pad, turn, delta, Time.unscaledDeltaTime))
                    ClearCameraFocus();
            }
            else
            {
                ClearCameraFocus();
                yaw += turn;
            }
            autoRun = SecretCamera && Stage.Allows(0) && cameraInput.UpdateAutoRun(autoRun,
                GameplayInput.Pressed(GameplayAction.AutoRun), side != 0 || forward != 0, Player.eulerAngles.y);
            if (autoRun) { side = 0; forward = 1; }
            var viewAngles = SecretCamera ? new Vector2(isometric.Yaw, 0) : new Vector2(yaw, pitch);
            if (wallRun.SuppressForward(side, forward, Stage.Allows(1) && GameplayInput.Pressed(GameplayAction.Down), viewAngles))
            {
                side = forward = 0;
                autoRun = false;
            }
            bool moving = forward != 0 || side != 0;
            bool freeCamera = !SecretCamera && GameplayInput.Held(GameplayAction.FreeCamera) &&
                !(Stage.Allows(3) && (GameplayInput.Held(GameplayAction.LeftTurn) || GameplayInput.Held(GameplayAction.RightTurn)));
            bool onFoot = !NativePlayerMotor.IsWater(surface);
            bool ready = CombatReady;
            var (walking, runBlend, walkScale) = onFoot
                ? NativePlayerMotor.Gait(side, forward, !stick && Keyboard.current?.altKey.isPressed == true)
                : (false, 1f, 1f);
            bool runningForward = onFoot && !walking && NativePlayerMotor.WallRun.ForwardOnly(side, forward);
            cameraInput.Follow(ref yaw, side, forward, delta, Stage.Allows(17) && onFoot && !ready && !walking && !freeCamera && !focusedEnemy, stick);
            float heading = SecretCamera ? autoRun ? cameraInput.RunYaw : isometric.Yaw :
                freeCamera ? Player.eulerAngles.y : yaw;
            if (!SecretCamera && onFoot && !ready && !forcedFocus && faceMovement && !freeCamera)
                heading = NativePlayerMotor.FaceMovement(heading, ref side, ref forward);
            float speed = NativePlayerMotor.GroundSpeed(SecretCamera ? 1 : forward, runBlend, walkSpeed) * walkScale;
            Vector3 displacement = Quaternion.Euler(0, heading, 0) * new Vector3(side, 0, forward).normalized * speed;
            displacement = LessonVelocity(displacement, delta);
            bool grounded = IsPlayerGrounded();
            if (grounded && vertical < 0) vertical = 0;
            // Reserve the gamepad jump on the step into conversation range, then
            // check the actual position after the capsule has finished moving.
            bool talk = GameplayInput.PressedOnGamepad(GameplayAction.Jump) &&
                GamepadSpeaker(Player.position + displacement * delta);
            bool launched = jumpInput.TryLaunch(Stage.Allows(4) && !talk, GameplayInput.Pressed(GameplayAction.Jump),
                grounded, vertical, Time.time);
            if (launched)
            {
                vertical = NativePlayerMotor.JumpSpeed; jumpAge = 0; jumped = true;
            }
            var before = Player.position;
            var collision = NativePlayerMotor.Step(motor, displacement, ref vertical, ref jumpAge, delta,
                false, launched);
            if (wallRun.Check(runningForward && grounded && !launched, collision, displacement * delta,
                Player.position - before, delta, viewAngles))
            {
                autoRun = moving = false;
                side = forward = 0;
            }
            if ((collision & CollisionFlags.Above) != 0 && vertical > 0 || (collision & CollisionFlags.Below) != 0 && vertical < 0) vertical = 0;
            if (!grounded && vertical <= 0 && (collision & CollisionFlags.Below) != 0 &&
                NativePlayerMotor.ProbeGround(motor, motor.skinWidth + .08f, out var landing) &&
                landing.collider.gameObject.layer == WorldNpcDefinition.BodyLayer &&
                landing.collider.GetComponentInParent<TutorialActor>() is { } actor && actor.Body == landing.collider)
            {
                string text = actor.Definition.HeadReply(Language);
                if (tutorialBalloons && tutorialHudRoot != null && !string.IsNullOrWhiteSpace(text))
                    ShowTutorialBubble(actor, text);
            }
            grounded = !launched && IsPlayerGrounded();
            if (SecretCamera)
            {
                var motion = Quaternion.Euler(0, heading - Player.eulerAngles.y, 0) * new Vector3(side, 0, forward);
                side = motion.x;
                forward = motion.z;
            }
            else if (moving || launched || !grounded || Stage.Allows(3) && (GameplayInput.Held(GameplayAction.RightTurn) || GameplayInput.Held(GameplayAction.LeftTurn)))
                Player.rotation = Quaternion.Euler(0, heading, 0);
            UpdatePlayerLocomotion(side, forward, grounded, launched, delta, walking);
            if (moving || Mathf.Abs(vertical) > 2) Moved?.Invoke(Player.position, Player.eulerAngles.y);
            if (Player.position.y < -285) WarpPlayer(stageOrigin);
            if (Stage.Allows(8) && GameplayInput.Pressed(GameplayAction.Menu)) mainMenu = true;
            if (Stage.Allows(11) && journalPressed) { journal = true; if (Stage.Chapter == 3 && Stage.Step == 6) mainMenu = true; }
            if (Stage.Allows(18) && GameplayInput.NanoPressed(GameplayAction.Nano1, nanoSummonGuard, nanoActive)) ToggleNano();
        }

        void UpdatePlayerLocomotion(float side, float forward, bool grounded, bool launched, float delta, bool walking = false)
        {
            bool ready = CombatReady && interacting == 0;
            bool holstered = hideIdleWeapon && !ready && (interacting != 0 || Time.time >= weaponDrawnUntil);
            if (equipment) equipment.SetVisible(!holstered);
            string prefix = equipment && !holstered ? "rifle" : "";
            if (avatar && avatar.PlayerAnimation)
            {
                avatar.PlayerAnimation.UpdateLocomotion(side, forward, grounded, launched, prefix, ready, delta, vertical,
                    NativePlayerMotor.IsWater(surface), walking);
            }
            else if (launched) Animate(Player.gameObject, prefix + "jumpstart");
            else if (grounded && Time.time >= attackAnimationEnd)
                Animate(Player.gameObject, walking && !ready ? "walk" : prefix + (forward < 0 ? "runback" : forward != 0 || side != 0 ? "run" : "stand1"));
        }

        internal void ToggleNano()
        {
            nanoActive = !nanoActive;
            companion.SetNano(nanoActive ? 1 : 0);
        }

        const float TalkRange = 10;
        const float FirstMissionApproachRange = 5;

        internal TutorialActor GamepadSpeaker(Vector3 position)
        {
            bool approaching = Stage.Chapter == 3 && Stage.Step == 0;
            if (!approaching && !Stage.Allows(5)) return null;
            if (!actors.TryGetValue(ObjectiveNpc, out var speaker) || !CanTarget(speaker) || speaker.Hostile) return null;
            float distance = Vector3.Distance(position, speaker.transform.position);
            if (SecretCamera) return distance <= IsometricCamera.TalkDistance ? speaker : null;
            return (approaching ? distance <= FirstMissionApproachRange : distance < TalkRange) ? speaker : null;
        }

        void HandleTargetInput()
        {
            if (interacting != 0 || eventScene || mainMenu || journal || HudConsumedInput) return;
            if (Stage.Allows(17) && GameplayInput.Pressed(GameplayAction.CameraFocus))
            {
                if (forcedFocus) ClearCameraFocus();
                else
                {
                    if (ValidFocus(target)) focusedEnemy = target;
                    else if (!SecretCamera) SelectCameraFocus(0);
                    forcedFocus = ValidFocus(focusedEnemy);
                    cameraInput.ResetStickTimer();
                }
            }
            // Only the first conversation teaches Fire1 as a click. Leave later aimed attacks alone.
            bool firstConversation = Stage.Chapter == 3 && Stage.Step is 0 or 1;
            if (GameplayInput.PressedOnGamepad(GameplayAction.Jump) ||
                firstConversation && GameplayInput.PressedOnGamepad(GameplayAction.Fire1))
            {
                var speaker = GamepadSpeaker(Player.position);
                if (speaker)
                {
                    StartConversation(speaker);
                    return;
                }
            }
            if (!CanTarget(target)) return;
            if (GameplayInput.Pressed(GameplayAction.Fire2) && CanStun(target))
            {
                UseNanoPower(target);
                return;
            }
            if (!Stage.Allows(5)) return;
            if (target.Hostile)
            {
                if (!equipment || Stage.Chapter == 1 && Stage.Step == 2) return;
                if (GameplayInput.Held(GameplayAction.Fire1) && Time.time >= nextAttack && InAttackRange(target))
                    Attack(target);
                return;
            }
            if (GameplayInput.Pressed(GameplayAction.Fire1) && Vector3.Distance(Player.position, target.transform.position) < TalkRange)
                StartConversation(target);
        }

        void StartConversation(TutorialActor speaker)
        {
            if (speaker.Definition != null && motor)
            {
                bool onHead = speaker.Body && vertical <= 0 && NativePlayerMotor.ProbeGround(motor,
                    motor.skinWidth + .08f, out var hit) && hit.collider == speaker.Body;
                if (!speaker.Definition.AllowsConversation(!IsPlayerGrounded(), onHead)) return;
            }
            interacting = speaker.RuntimeId;
            target = null;
            targetContact = null;
            tutorialTargetHud?.Hide();
            if (missionGoal || missionSymbol) TickTutorialMissionMarkers(true);
            if (TutorialWarpOpen) PlayServiceVoice("Greeting");
            Player.rotation = Heading(Player.position, speaker.transform.position, Player.rotation);
            if (!TutorialWarpOpen && !StaticDialogue)
                speaker.transform.rotation = Heading(speaker.transform.position, Player.position, speaker.transform.rotation);
            StopPlayerAction();
        }

        void EndTutorialConversation()
        {
            if (bubbleSpeaker && bubbleSpeaker.RuntimeId == interacting) DismissTutorialBubble();
            interacting = 0;
            conversationCamera.Restore();
        }

        void StopPlayerAction()
        {
            attackAnimationEnd = 0;
            if (hideIdleWeapon) weaponDrawnUntil = 0;
            if (equipment) equipment.SetVisible(!hideIdleWeapon);
            jumpInput = default;
            var animation = PlayerAnimation;
            if (!animation) return;
            animation.ResetLocomotion();
            animation.CancelUpperMotion();
            animation.Play(equipment && !hideIdleWeapon ? "riflestand1" : "stand1", true);
        }

        internal bool CanStun(TutorialActor actor) =>
            Stage.Allows(6) && nanoActive && actor && actor.Hostile && actor.Hp > 0 &&
            actor.Invulnerable && nanoSkill != null && Time.time >= nanoReadyAt &&
            Vector3.Distance(Player.position, actor.transform.position) <= nanoSkill.Range + actor.Radius;

        // Only the avatar turns towards the hit; scripted FacePlayer also turns the camera.
        void FaceCombatTarget(TutorialActor actor)
        {
            if (SecretCamera) return;
            Player.rotation = Heading(Player.position, actor.transform.position, Player.rotation);
        }

        void UseNanoPower(TutorialActor actor)
        {
            // The local virtual server consumes 20 stamina with a 50-point floor.
            nanoStamina = Mathf.Max(50, nanoStamina - 20);
            nanoRestoreAt = Time.time + 5;
            nanoReadyAt = Time.time + nanoSkill.Cooldown;
            FaceCombatTarget(actor);
            companion.ShowSkill(1, nanoSkill.Id);
            StunEnemy(actor, nanoSkill.Duration);
            nanoPowerUsed = true;
        }

        internal void StunEnemy(TutorialActor actor, float duration)
        {
            const int stunCondition = 1 << 9;
            // The lesson ends when the player talks to the guide. No second cast is required.
            actor.StunUntil = Stage.Chapter == 5 && actor.RuntimeId == 5000
                ? float.PositiveInfinity : Time.time + duration;
            if (!actor.Status && !actor.TryGetComponent(out actor.Status))
                actor.Status = actor.gameObject.AddComponent<NativeBuffPresentation>();
            actor.Status.SetCondition(stunCondition, ViewCamera, actor.Radius * 2);
            foreach (var receiver in actor.Animations)
                if (receiver.PlayNpc("stun", TutorialAnimationEffectReceiver.Completion.Loop, .15f) ||
                    receiver.PlayNpc("stand1", TutorialAnimationEffectReceiver.Completion.Loop, .15f)) break;
        }

        void ExpireStun(TutorialActor actor)
        {
            if (actor.StunUntil <= 0 || actor.StunUntil > Time.time && actor.Hp > 0) return;
            actor.StunUntil = 0;
            if (actor.Status) actor.Status.SetCondition(0, ViewCamera);
            if (actor.Hp <= 0) return;
            foreach (var receiver in actor.Animations)
                if (receiver.PlayNpc("ready", TutorialAnimationEffectReceiver.Completion.Loop, .15f, TutorialNpcPose.Rest) ||
                    receiver.PlayNpc("stand1", TutorialAnimationEffectReceiver.Completion.Loop, .15f, TutorialNpcPose.Rest)) break;
        }

        void PlayServiceVoice(string cue)
        {
            if (!actors.TryGetValue(interacting, out var speaker) || !speaker) return;
            RequestTutorialVoice(speaker.NpcType, cue, speaker.transform);
        }

        bool InAttackRange(TutorialActor actor) => tutorialWeapon != null &&
            Vector3.Distance(Player.position, actor.transform.position) <= tutorialWeapon.Range + Mathf.Max(actor.Radius, actor.Height * .5f);

        internal bool IsPlayerGrounded()
        {
            return motor && NativePlayerMotor.IsGrounded(motor, vertical);
        }

        internal void StepCinematicPlayer(float delta)
        {
            if (!motor || !motor.enabled || delta <= 0) return;
            // Event scenes take over input and the pose, while the capsule
            // continues to settle under the same gravity as gameplay.
            NativePlayerMotor.Step(motor, Vector3.zero, ref vertical, ref jumpAge,
                Mathf.Min(delta, .1f), false, false);
        }

        readonly ConversationCamera conversationCamera = new();
        readonly SpeedEffects speedEffects = new();
        float speedClass;

        internal void UpdateCamera()
        {
            var (fov, blur) = speedEffects.Evaluate(SecretCamera || interacting != 0 ? 0 : speedClass, cameraInput.Fov);
            if (projection) projection.SetSpeedBlur(blur);
            if (ViewCamera) IsometricCamera.SetProjection(ViewCamera, SecretCamera);
            if (SecretCamera && ViewCamera && Player)
            {
                if (interacting != 0 && actors.TryGetValue(interacting, out var speaker) && speaker)
                    conversationCamera.Frame(ViewCamera, Player, speaker.transform, speaker.Height, speaker.Radius,
                        turnSpeaker: false, shot: DialogueCameraMode.Stationary);
                else conversationCamera.Restore();
                isometric.Frame(ViewCamera, Player, interacting != 0, Time.unscaledDeltaTime);
                return;
            }
            if (ViewCamera && (interacting == 0 || !StaticDialogue))
                ViewCamera.fieldOfView = interacting == 0 ? fov : 45;
            PositionCamera(LegacyGameplayCameraInput.FocusAtDistance(cameraDistance),
                LegacyGameplayCameraInput.OffsetAtDistance(ViewCamera, cameraDistance) + cameraInput.Shift(cameraDistance));
        }

        void PositionCamera(float focusHeight, Vector3 localOffset)
        {
            if (!ViewCamera || !Player) return;
            if (interacting != 0 && actors.TryGetValue(interacting, out var speaker) && speaker &&
                (!TutorialWarpOpen || speaker.IsFusionPortal && cameraInput.Dialogue == DialogueCameraMode.Shoulder))
            {
                conversationCamera.Frame(ViewCamera, Player, speaker.transform, speaker.Height, speaker.Radius,
                    turnSpeaker: false, shot: cameraInput.Dialogue, model: PlayerModel,
                    shoulder: cameraInput.Shoulder, distanceScale: speaker.DialogueDistanceScale, fusionPortal: speaker.IsFusionPortal,
                    waist: speaker.Definition?.IsNanoStation == true && avatar ? avatar.Waist : null);
                return;
            }
            Vector3 focus = Player.position + Vector3.up * focusHeight;
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0);
            Vector3 offset = rotation * localOffset;
            conversationCamera.FollowPlayer(ViewCamera, Player, focus, offset, rotation);
        }
        // Outside the current objective a friendly NPC has no dialogue transition or close action.
        internal bool CanTarget(TutorialActor actor) =>
            actor && actor.Hp > 0 && (actor.Hostile || actor.RuntimeId == ObjectiveNpc);

        void UpdateTarget()
        {
            target = null;
            targetContact = null;
            if (interacting != 0 || mainMenu || journal || eventScene) return;
            if (SecretCamera)
            {
                bool locked = forcedFocus && ValidFocus(focusedEnemy);
                if (!locked) target = GamepadSpeaker(Player.position);
                if (target) return;
                var search = new IsometricCamera.TargetSearch(ViewCamera, Player,
                    isometric.UsesCursor ? Mouse.current.position.ReadValue() : null, tutorialWeapon, 25);
                foreach (var actor in actors.Values)
                {
                    if (!CanTarget(actor) || !actor.isActiveAndEnabled || !actor.Hostile || locked && focusedEnemy != actor ||
                        !search.Consider(actor.transform.position, actor.Height, actor.Radius, actor.Height, locked)) continue;
                    target = actor;
                    targetContact = actor.transform.position + Vector3.up * (.5f * actor.Height);
                }
                return;
            }
            bool centered = Cursor.lockState == CursorLockMode.Locked || Mouse.current == null;
            var ray = centered
                ? ViewCamera.ViewportPointToRay(new Vector3(.5f, .5f))
                : ViewCamera.ScreenPointToRay(Mouse.current.position.ReadValue());
            foreach (var hit in targetHits.Ray(ray, 25 + Vector3.Distance(ViewCamera.transform.position, Player.position),
                QueryTriggerInteraction.Collide, sorted: true))
            {
                if (hit.collider == motor || hit.collider.gameObject.layer == WorldNpcDefinition.BodyLayer) continue;
                if (hit.collider.TryGetComponent<TutorialActor>(out var actor) && CanTarget(actor))
                {
                    target = actor;
                    targetContact = hit.point + hit.normal * .025f;
                    break;
                }
                if (!hit.collider.isTrigger) break;
            }
            if (!centered || tutorialWeapon == null || !target || !target.Hostile) return;
            var cone = new WeaponTargetCone(Player.position, ray.direction, tutorialWeapon);
            if (!cone.CanSee(target.transform.position, target.Height, target.Radius))
            {
                target = null;
                targetContact = null;
            }
        }
        internal void Attack(TutorialActor actor)
        {
            weaponDrawnUntil = Time.time + 5;
            if (equipment) equipment.SetVisible(true);
            nextAttack = Time.time + tutorialWeapon.Delay;
            if (cameraInput.CombatFocus && !forcedFocus) focusedEnemy = ValidFocus(actor) ? actor : null;
            RecordTutorialCombatResult();
            actor.Damaged = true; damageNpc++;
            actor.Hp = Mathf.Max(0, actor.Hp - VirtualDamage(nanoActive ? 1 : -1, actor.Style, actor.Invulnerable));
            FaceCombatTarget(actor);
            var playerAnimation = PlayerAnimation;
            if (playerAnimation) playerAnimation.Play("rifleattack1upper", true);
            else Animate(Player.gameObject, "rifleattack1");
            attackAnimationEnd = Time.time + (playerAnimation ? playerAnimation.Duration("rifleattack1upper") : 1);
            if (actor.Hp == 0)
                PlayCombatAnimation(actor, "death", actor.NpcType is 2674 or 2676 or 2897
                    ? TutorialAnimationEffectReceiver.Completion.Despawn : TutorialAnimationEffectReceiver.Completion.Hold);
            else if (actor.StunUntil <= Time.time && !actor.Animations.Any(receiver => receiver.Attacking))
                PlayCombatAnimation(actor, "wound", TutorialAnimationEffectReceiver.Completion.Ready);
            if (worldRoot)
            {
                var weapon = tutorialWeapon;
                bool charged = (tutorialHudEntry?.WeaponBattery ?? 0) > 0;
                var bullet = weapon.Bullet(charged);
                var muzzle = equipment ? equipment.FindFireLink(bullet?.FireLink) : null;
                try
                {
                    NativeCombatEffect.PresentLocalAttack(avatar, worldRoot.transform, weapon, charged, bullet,
                        muzzle, Player.position + Vector3.up * .8f, actor.transform,
                        targetContact ?? actor.transform.position + Vector3.up * (actor.Height * .5f),
                        ViewCamera, sound ? sound.volume : 1);
                }
                catch (Exception error) { Debug.LogWarning("Tutorial weapon presentation: " + error.Message, this); }
            }
            if (actor.Hp == 0)
            {
                deaths++;
                if (actor.RuntimeId == 4000) RequestTutorialVoice(actor.NpcType, "Death", null);
                // The tutorial shows the pickup in the world and on the minimap.
                // Credit it even if the next cutscene interrupts the flight.
                tutorialEarnedFusionMatter = Mathf.Min(220, tutorialEarnedFusionMatter + 30);
                if (actor.RuntimeId == 1100) AdvanceTutorialTask(2249);
            }
        }
        internal void UpdateEnemies()
        {
            if (Time.time < nextEnemyAttack || interacting != 0) return;
            int id = Stage.Chapter switch {
                1 when Stage.Step == 6 || Stage.Step == 7 => 1005,
                3 when Stage.Step == 4 && Near(1100, 30) => 1100,
                4 when Stage.Step == 11 => 4000,
                5 when Stage.Step == 2 || Stage.Step == 4 || Stage.Step == 6 || Stage.Step == 7 => 5000,
                _ => 0
            };
            if (!actors.TryGetValue(id, out var actor) || !actor || actor.Hp <= 0 || actor.StunUntil > Time.time) return;
            if (actor.AttackRange <= 0 || Vector3.Distance(Player.position, actor.transform.position) > actor.AttackRange) return;
            nextEnemyAttack = Time.time + actor.AttackDelay;
            actor.transform.rotation = Heading(actor.transform.position, Player.position, actor.transform.rotation);
            TutorialAnimationEffectReceiver.PlayMeleeAttack(actor);
            var bullet = WorldWeaponCatalog.Load().Bullet(WorldNpcCatalog.Load().Find(actor.NpcType)?.Effect ?? 0);
            StartCoroutine(ResolveMobAttack(actor, bullet));
        }

        System.Collections.IEnumerator ResolveMobAttack(TutorialActor actor, WorldBulletDefinition bullet)
        {
            // Melee uses an invisible timed projectile. Resolve the impact socket after
            // the wind-up so the sound, hit reaction and FX follow the moving player.
            if (bullet != null && bullet.NpcWindUp > 0)
                yield return new WaitForSeconds(bullet.NpcWindUp);
            if (!this || !isActiveAndEnabled || !actor || actor.Hp <= 0 || !Player || !IsReady || ending || IsCinematic ||
                actor.StunUntil > Time.time || Actor(actor.RuntimeId) != actor.gameObject) yield break;
            damageUser++;
            ReceiveTutorialDamage(50);
            if (effects) effects.PresentMobAttack(actor, Player, bullet, NativeNpcAnimator.MobSoundGain * (sound ? sound.volume : 1));
        }
        // Spawn positions are already in the world. The script's headings, including
        // its default facing, are relative to the authored stage like the Timeline cast.
        public GameObject SpawnActor(int runtimeId, int npcType, Vector3 unityPosition, float yaw = 0)
        {
            RemoveActor(runtimeId);
            var go = new GameObject();
            go.transform.SetParent(worldRoot.transform, false);
            var actor = ConfigureActor(runtimeId, npcType, go, null);
            // The authored surface under the skyline sits below the original datum.
            if (actor.IsScenery) unityPosition.y = -124;
            else if (actor.Class < 100) unityPosition.y += 1;
            go.transform.SetPositionAndRotation(unityPosition, TutorialScenery.Rotation * Quaternion.Euler(0, yaw, 0));
            actors[runtimeId] = actor;
            Animate(go, "stand1");
            return go;
        }

        internal void PrepareCast(TutorialCastMember member)
        {
            if (member.ActorId == -1) return;
            // A finishing shot replaces the combat model on the same frame as the lethal hit.
            bool defeated = actors.TryGetValue(member.ActorId, out var previous) && previous &&
                previous.NpcType == member.NpcType && previous.Hp <= 0;
            RemoveActor(member.ActorId);
            var actor = ConfigureActor(member.ActorId, member.NpcType, member.Mark.gameObject, member.Model);
            if (defeated) actor.Hp = 0;
            actor.ForceUpdate = true;
            actor.AnimationPose = TutorialNpcPose.Forced;
            member.Actor = actor;
        }

        internal void UpdateCast(TutorialCastMember member)
        {
            // Different costumes can occupy the same role at different points
            // in the shot. Timeline's Activation tracks select the live one.
            bool active = member.Mark.gameObject.activeSelf;
            if (member.ActorId == -1) nano = active ? member.Mark.gameObject : null;
            else if (active) actors[member.ActorId] = member.Actor;
            else if (actors.GetValueOrDefault(member.ActorId) == member.Actor) actors.Remove(member.ActorId);
        }

        internal void ReleaseCast(TutorialCastMember member, bool skipped, bool resume)
        {
            if (member.ActorId == -1)
            {
                nano = null;
                nanoActive = false;
                return;
            }
            var actor = member.Actor;
            if (!actor) return;
            if (actors.GetValueOrDefault(member.ActorId) == actor) actors.Remove(member.ActorId);
            if (!resume || !(skipped ? member.SkipMark != null : member.KeepOnExit)) return;
            member.Mark.SetParent(worldRoot.transform, true);
            member.Mark.SetPositionAndRotation(member.ExitPose.position, member.ExitPose.rotation);
            member.Mark.gameObject.SetActive(true);
            actors[member.ActorId] = actor;
            actor.ForceUpdate = false;
            if (!actor.Hostile && !actor.HiddenMarker && !actor.IsScenery && !actor.Body)
            {
                actor.Body = actor.Definition?.CreateBody(actor.transform, actor.HeadBone);
                if (actor.Definition?.Team == 1)
                {
                    var bones = actor.GetComponentsInChildren<Transform>(true);
                    foreach (var rig in actor.GetComponentsInChildren<NativeNpcAnimator>(true))
                        rig.BindLegs(actor.transform, bones);
                }
            }
            actor.AnimationPose = TutorialNpcPose.Rest;
            string clip = skipped ? member.SkipMotion : member.ExitMotion;
            Animate(actor.gameObject, string.IsNullOrEmpty(clip) ? "stand1" : clip);
        }

        TutorialActor ConfigureActor(int runtimeId, int npcType, GameObject go, GameObject stagedModel)
        {
            var definition = content.Actors.SingleOrDefault(a => a.NpcType == npcType);
            if (definition == null || !definition.Model) throw new InvalidOperationException("Tutorial actor is not imported: " + npcType);
            var npc = WorldNpcCatalog.Load().Find(npcType);
            bool hiddenMarker = definition.Class >= 100 && npc?.HiddenMarker == true;
            if (!stagedModel) go.name = "Tutorial NPC " + runtimeId + " " + definition.Name;
            Transform missionIconAnchor = null, headBone = null;
            float distanceScale = 1;
            if (!hiddenMarker)
            {
                var model = stagedModel ? stagedModel : Instantiate(NativeModelAssets.Resolve(definition.Model), go.transform);
                if (!stagedModel) model.transform.localScale = Vector3.one * definition.Scale;
                var bones = model.GetComponentsInChildren<Transform>(true);
                missionIconAnchor = Array.Find(bones, node => node.name == "GameIcon");
                headBone = NpcDialogueLook.FindHead(bones);
                if (npc != null) WorldNpcSkins.Apply(model, npc, ViewCamera);
                else WorldNpcSkins.Apply(model, npcType);
                foreach (var animation in model.GetComponentsInChildren<NativeNpcAnimator>(true))
                {
                    distanceScale = Mathf.Max(distanceScale, animation.DialogueDistanceScale(npcType));
                    if (!stagedModel && !definition.Hostile && npc?.Team == 1) animation.BindLegs(go.transform, bones);
                    animation.gameObject.AddComponent<TutorialAnimationEffectReceiver>().Initialize(this, definition, effects);
                    if (stagedModel) animation.GetMotions();
                }
            }
            var actor = go.AddComponent<TutorialActor>(); actor.RuntimeId = runtimeId; actor.NpcType = npcType;
            actor.HiddenMarker = hiddenMarker;
            actor.Definition = npc;
            actor.DialogueDistanceScale = distanceScale;
            actor.IsFusionPortal = npc?.IsFusionPortal == true;
            actor.MissionIconAnchor = missionIconAnchor;
            actor.HeadBone = headBone;
            actor.Radius = definition.Radius;
            actor.AttackDelay = npc?.AttackDelay ?? 1;
            if (actor.AttackDelay <= 0) actor.AttackDelay = 1;
            actor.Animations = go.GetComponentsInChildren<TutorialAnimationEffectReceiver>(true);
            actor.Hp = actor.MaxHp = Mathf.Max(1, definition.MaxHp); actor.DisplayName = definition.Name;
            actor.Style = definition.Style; actor.Class = definition.Class; actor.AttackRange = definition.AttackRange; actor.Height = definition.Height;
            actor.Hostile = definition.Hostile;
            if (!hiddenMarker && definition.CompanionNanoId > 0)
                go.AddComponent<WorldNanoCompanion>().InitializeResident(ViewCamera, definition.CompanionNanoId,
                    message => Debug.LogError(message, this));
            if (!hiddenMarker && !actor.IsScenery)
            {
                actor.ContactShadow = go.AddComponent<Characters.PlayerContactShadow>();
                actor.ContactShadow.enabled = useContactShadows;
                var capsule = go.AddComponent<CapsuleCollider>(); capsule.height = Mathf.Max(.01f, definition.Height); capsule.radius = Mathf.Max(.01f, definition.Radius);
                capsule.center = Vector3.up * (definition.Height * .5f);
                capsule.isTrigger = true;
                if (!stagedModel && !actor.Hostile) actor.Body = npc?.CreateBody(go.transform, headBone);
            }
            actor.Invulnerable = Stage.Chapter == 5 && actor.Hostile;
            return actor;
        }
        public GameObject Actor(int runtimeId) => runtimeId == -1 ? nano : actors.TryGetValue(runtimeId, out var actor) && actor ? actor.gameObject : null;
        internal void GroundActors(float delta)
        {
            foreach (var actor in actors.Values)
            {
                if (!actor) continue;
                ExpireStun(actor);
                if (actor.Hp <= 0 || actor.ForceUpdate || actor.Class >= 100 || actor.IsScenery) continue;
                Vector3 position = actor.transform.position;
                float? floor = worldStream ? worldStream.NpcFloor(position, actor.Height) : null;
                // Keep the authored height until a streamed collider can support the actor.
                // Once below the surface, a downward probe cannot recover it.
                if (worldStream && !floor.HasValue) continue;
                var result = AdvanceGrounding(position.y, floor, actor.VerticalVelocity, delta);
                position.y = result.y; actor.VerticalVelocity = result.velocity; actor.transform.position = position;
            }
        }
        public static (float y, float velocity) AdvanceGrounding(float y, float? floor, float velocity, float delta)
        {
            if (!float.IsFinite(y) || !float.IsFinite(velocity) || !float.IsFinite(delta) || delta <= 0) return (y, velocity);
            if (floor.HasValue && floor.Value >= y) return (floor.Value, 0);
            velocity = Mathf.Max(-10, velocity - 10 * delta);
            float next = y + velocity * delta;
            return floor.HasValue && next <= floor.Value ? (floor.Value, 0) : (next, velocity);
        }
        public void RemoveActor(int runtimeId)
        {
            if (runtimeId == -1) { if (nano) nano.SetActive(false); return; }
            if (!actors.Remove(runtimeId, out var actor) || !actor) return;
            actor.gameObject.SetActive(false);
            if (Application.isPlaying) Destroy(actor.gameObject);
            else DestroyImmediate(actor.gameObject);
        }
        public void WarpPlayer(Vector3 unityPosition)
        {
            if (!Player) return;
            wallRun = default;
            if (motor) NativePlayerMotor.Teleport(motor, unityPosition);
            else Player.position = unityPosition;
            vertical = 0; jumpAge = 0;
            jumpInput = default;
            surface = NativePlayerMotor.Surface.Other;
            var animation = PlayerAnimation;
            if (animation) animation.ResetLocomotion();
            infectionTime = 0;
            Moved?.Invoke(unityPosition, yaw);
        }
        public void FacePlayer(Quaternion rotation) { Player.rotation = rotation; yaw = rotation.eulerAngles.y; }
        internal void SkipScene()
        {
            cinematics.Skip();
            yaw = Player.eulerAngles.y;
            // A menu or another input block can postpone the next stage.
            if (projection) projection.SetResidentHorizon(WorldObjectRange.DefaultHorizon);
        }
        public static int VirtualDamage(int attackerStyle, int defenderStyle, bool dontKill)
        {
            if (dontKill || attackerStyle < -1 || attackerStyle > 2 || defenderStyle < -1 || defenderStyle > 2) return 0;
            // cnVirtualServer's four-by-four style matrix; no server combat mutation.
            int[,] damage = { {200,100,100,100}, {300,200,100,300}, {300,300,200,100}, {300,100,300,200} };
            return damage[attackerStyle + 1, defenderStyle + 1];
        }
        public static void Animate(GameObject actor, string clip)
        {
            if (!actor) return;
            var player = actor.GetComponentInChildren<NativePlayerAnimator>();
            if (player) { player.Play(clip); return; }
            var npc = actor.GetComponentInChildren<TutorialAnimationEffectReceiver>(true);
            if (npc)
            {
                npc.PlayNpc(clip, TutorialAnimationEffectReceiver.Completion.Loop, .15f,
                    clip == "stand1" ? TutorialNpcPose.Rest : TutorialNpcPose.Forced);
                return;
            }
            var animation = actor.GetComponentInChildren<Animation>();
            if (!animation || !animation.GetClip(clip)) return;
            if (!animation.IsPlaying(clip)) animation.CrossFade(clip, .15f);
        }

        void PlayCombatAnimation(TutorialActor actor, string clip, TutorialAnimationEffectReceiver.Completion completion)
        {
            foreach (var receiver in actor.Animations)
                if (receiver.PlayNpc(clip, completion, .15f)) return;
            if (completion == TutorialAnimationEffectReceiver.Completion.Despawn)
            {
                PresentSpawnDeath(actor);
                RemoveActor(actor.RuntimeId);
            }
        }

        const string FusionMatterCue = "audio/sfx/world_events/fusionmatter";

        internal void PresentSpawnDeath(TutorialActor actor) =>
            effects.PresentSpawnDeath(actor, Player, PlayFusionMatterPickup);

        void PlayFusionMatterPickup()
        {
            var cue = ContentAssets.Load<AudioClip>(FusionMatterCue);
            if (sound && cue) sound.PlayOneShot(cue);
        }

        bool voiceIsInstruction;
        bool GuidancePlaying => voice && voice.isPlaying && voice.volume > 0 && AudioListener.volume > 0;
        internal bool GuidanceVoiceFinished => pendingGuidance.cue == null && !GuidancePlaying;
        internal float GuidanceSecondsLeft => GuidancePlaying && voice.clip ? Mathf.Max(0, voice.clip.length - voice.time) : 0;

        TutorialAudioDefinition FindAudio(string cue) => content
            ? content.Audio.FirstOrDefault(a => string.Equals(a.Cue, cue, StringComparison.OrdinalIgnoreCase))
            : null;

        public void PlayVoice(string cue) => PlayVoiceClip(cue, FindAudio(cue));

        internal void PlayVoiceClip(string cue, TutorialAudioDefinition row, AudioClip fallback = null)
        {
            if (suspended) return;
            bool localizedVoice = VoiceRussian && row != null && row.Russian && row.Russian != row.English;
            var clip = localizedVoice ? row.Russian : row?.English;
            if (!clip) clip = fallback;
            voiceSubtitles.Play(cue, Russian, Localized, localizedVoice ? clip.length : 0);
            bool computress = cue?.StartsWith("Computress_", StringComparison.OrdinalIgnoreCase) == true;
            if (computress) AppendComputressGuidance();
            if (!clip || !voice) { Debug.LogWarning("Missing tutorial voice " + cue); return; }
            voice.Stop();
            voiceIsInstruction = computress && Stage.Scene == TutorialScene.None;
            voice.clip = clip; voice.Play();
        }
        public void PlaySound(string cue, bool loop = false)
        {
            if (suspended) return;
            var definition = FindAudio(cue);
            var clip = definition?.English;
            if (!clip) return;
            // The archive stores the scripted BGM stings in the SFX bank.
            if (definition.Category == "music" || cue.EndsWith("_Sting", StringComparison.OrdinalIgnoreCase))
            {
                music.SelectClip(clip);
                return;
            }
            if (!loop) { sound.PlayOneShot(clip); return; }
            PlayLoop(clip);
        }

        internal void PlayLoop(AudioClip clip)
        {
            if (suspended || !playbackRoot || !playbackRoot.activeInHierarchy || !sound || !clip) return;
            GameAudio.PlayLoop(playbackRoot, loops, clip, sound.volume, unique: true);
        }

        public void StopLoops()
        {
            foreach (var source in loops) GameAudio.StopLoop(source);
        }
        public void PlaySpatialSound(string cue, Vector3 position)
        {
            var clip = FindAudio(cue)?.English;
            if (!clip) return;
            PlayAnimationSound(clip, position);
        }
        public int AnimationSoundsPlayed { get; private set; }
        public void PlayAnimationSound(AudioClip clip, Vector3 position, float gain = 1, int mobType = 0)
        {
            if (!worldRoot || !worldRoot.activeInHierarchy || !sound || !clip || !ViewCamera) return;
            bool playerFocus = spatialAudioTarget == "Player";
            Vector3 focus = playerFocus ? Player.position : ViewCamera.transform.position;
            int active = animationSounds ? animationSounds.ActiveCount : 0;
            float range = playerFocus ? active < 6 ? 18 : 16 : active < 6 ? 40 : 30;
            if (Vector3.Distance(position, focus) > range || sound.volume * gain <= 0 ||
                !MobSounds.TryPlay(mobType, Time.unscaledTimeAsDouble)) return;
            if (!animationSounds)
            {
                // Only animation cues count towards the tutorial's shorter audible range.
                var root = new GameObject("Tutorial animation audio");
                root.transform.SetParent(worldRoot.transform, false);
                animationSounds = root.AddComponent<OneShotAudio>();
            }
            var source = animationSounds.Acquire(clip, position, sound.volume * gain);
            float offset = playerFocus ? Vector3.Distance(focus, ViewCamera.transform.position) : 0;
            TutorialAnimationSound.ConfigureSpatialAudio(source, range, offset);
            source.Play();
            AnimationSoundsPlayed++;
        }
        public void Subtitle(string key)
        {
            subtitle = Localized(key);
            locationCaption = key is "tutorial.cinematic.tech_square_future" or "content.tutorial.scene.1.1";
            subtitleOpacity = 1; subtitleCharacters = int.MaxValue;
        }
        internal void SetSubtitleProgress(float progress) => subtitleCharacters = Mathf.RoundToInt(progress * subtitle.Length);
        public void SetFade(float value) => fade = Mathf.Clamp01(value);
        public void SetBars(float value) => bars = Mathf.Clamp01(value);

        public void SetSubtitleOpacity(float value) => subtitleOpacity = Mathf.Clamp01(value);
        string Localized(string key) => string.IsNullOrEmpty(key) ? "" : LocalizationCatalog.Lookup(key, Language);

        internal void EnterCinematicStage()
        {
            eventScene = true;
            cinematicScreen = true;
            hiddenHud = 1;
        }

        internal void PresentCinematicOverlay(TutorialCinematicStage stage)
        {
            hiddenHud = stage.ShowHud ? 0 : 1;
            cinematicScreen = !stage.ShowHud;
            picture = stage.ShowPointer ? stage.Pointer : null;
            SetFade(stage.Fade);
            SetBars(stage.Bars);
        }

        internal void LeaveCinematicStage(bool opaque)
        {
            eventScene = cinematicScreen = false;
            hiddenHud = 0;
            picture = null;
            SetBars(0);
            SetFade(opaque ? 1 : 0);
        }

        internal void EquipCinematicWeapon()
        {
            equipment = TutorialPlayerEquipment.Equip(Player);
            weaponDrawnUntil = Time.time + 5;
        }

        internal void EquipCinematicNano() => nanoEquipped = true;

        internal void DismissCinematicNano()
        {
            nanoActive = false;
            if (companion) companion.Clear();
        }

        internal static Quaternion Heading(Vector3 origin, Vector3 target, Quaternion fallback)
        {
            var direction = Vector3.ProjectOnPlane(target - origin, Vector3.up);
            return direction.sqrMagnitude > .000001f ? Quaternion.LookRotation(direction) : fallback;
        }

        public void Cancel()
        {
            if (ending) return; ending = true; Cleanup(); cancelled?.Invoke();
        }
        void Finish()
        {
            if (ending) return; ending = true; Cleanup(); completed?.Invoke();
        }
        public void Stop() { ending = true; Cleanup(); }
        void Cleanup()
        {
            StopAllCoroutines();
            suspended = false;
            pausedAudio.Clear();
            pendingGuidance = default;
            pendingWarp = -1;
            MobSounds.Clear();
            conversationCamera.Restore();
            cameraInput.Flush();
            cameraInput.Release();
            DetachHud();
            StopWorld();
            IsReady = false; StopAuxiliary(); StopLoops(); cinematics?.Dispose(); cinematics = null; PanPlayer?.Dispose(); PanPlayer = null;
            loops.Clear();
            animationSounds = null;
            if (worldRoot) Destroy(worldRoot); if (playerRoot) Destroy(playerRoot); if (cameraRoot) Destroy(cameraRoot);
            if (playbackRoot) { playbackRoot.SetActive(false); Destroy(playbackRoot); }
            actors.Clear();
            if (ambientCaptured) { RenderSettings.ambientLight = oldAmbient; ambientCaptured = false; }
        }
        void OnDestroy() => Cleanup();
    }
}
