using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.World
{
    // Owns the loaded overworld and local avatar; interest-set replicas have a separate lifetime owner.
    public sealed partial class NetworkWorldController : MonoBehaviour
    {
        public WorldStreamer Stream { get; private set; }
        internal WorldCliffWind Wind { get; private set; }
        internal readonly MobSoundCooldown MobSounds = new();
        public Transform Player { get; private set; }
        public Camera View { get; private set; }
        PlayerDamagePulse damagePulse;
        WorldCameraProjection projection;
        internal bool StreetLampsOn => projection && projection.StreetLampsOn;
        public NetworkWorldEntities Replicas { get; private set; }
        // Entry waits for the scenery. Once admitted, only the cells used by
        // the current action need to be present, including its collision queries.
        public bool IsReady => Stream && Stream.IsReady && string.IsNullOrEmpty(LastError);
        internal bool LocalReady => Player && Stream && string.IsNullOrEmpty(error) && Stream.CanMove;
        internal const float TargetRange = 50;
        internal bool AimReady => Player && Stream && string.IsNullOrEmpty(error) && Stream.CollisionAreaReady(TargetRange);
        public string LastError => error ?? (Stream ? Stream.LastError : null);
        bool inputBlocked;
        int hudInputFrame = -1;
        internal bool HudConsumedInput => hudInputFrame == Time.frameCount;
        public bool InputBlocked
        {
            get => inputBlocked || HudConsumedInput;
            set
            {
                inputBlocked = value;
                if (projection) projection.SuspendFrameGeneration = value;
            }
        }

        internal void ConsumeHudInput()
        {
            hudInputFrame = Time.frameCount;
            jumpInput.CancelPress();
        }

        public bool MovementEnabled { get; set; }
        public int MapNumber { get; private set; }
        public bool Riding { get; private set; }
        Vector3 flightFrom, flightTo;
        float flightAt, flightDuration = 1;
        public float MouseSensitivity { get; set; } = 1;
        public bool InvertMouseY { get; set; }
        public JObject Preferences { get; set; } = SettingsPreferences.Defaults();
        internal float WalkSpeed { get; set; } = NativePlayerMotor.WalkSpeed;
        Characters.PlayerContactShadow playerShadow;
        internal bool UseContactShadows => (int?)Preferences?["graphics"]?["shadow"] == 0;
        internal bool UseFootIk => cameraInput.Admin && (bool?)Preferences?["display"]?["foot_ik"] == true;
        internal bool UseMovingFootIk => cameraInput.Admin && (bool?)Preferences?["display"]?["moving_foot_ik"] == true;
        internal bool UseNpcFootIk => cameraInput.Admin && (bool?)Preferences?["display"]?["npc_foot_ik"] == true;

        internal void ConfigureAvatarPose(NativeAvatarPreview model, WorldNpcDefinition npc = null)
        {
            if (!model) return;
            model.AdaptFeet = npc == null ? UseFootIk : npc.Team == 1 && UseNpcFootIk;
            model.AdaptMovingFeet = npc == null ? UseMovingFootIk : model.AdaptFeet;
            model.FixSkirt = cameraInput.Admin && (bool?)Preferences?["display"]?["skirt_fix"] == true;
        }

        readonly SpeedEffects speedEffects = new();

        internal void ApplyGraphics()
        {
            speedEffects.Configure(Preferences);
            var graphics = Preferences?["graphics"];
            if (Stream)
            {
                Stream.ApplyGraphics(graphics);
                Stream.WindEnabled = cameraInput.Admin && (bool?)graphics?["wind"] == true;
            }
            if (projection) projection.ApplyGraphics(graphics);
            if (playerShadow) playerShadow.enabled = UseContactShadows;
            ConfigureAvatarPose(avatar);
            float nanoScale = SettingsPreferences.NanoScale(Preferences);
            if (LocalNano) LocalNano.SetSummonedScale(nanoScale);
            if (Replicas)
                foreach (var actor in Replicas.Actors)
                {
                    actor.SetContactShadow(UseContactShadows, Replicas);
                    ConfigureAvatarPose(actor.Avatar, actor.Definition);
                }
        }
        public byte MoveDirection { get; private set; }
        public Vector3 Velocity { get; private set; }
        internal MeshCollider WalkingSurface { get; private set; }
        public float Heading => yaw;
        public bool Jumping { get; private set; }
        public float JumpLaunchVelocity { get; private set; }
        internal event Action<Vector3, Vector3, float> JumpPadLaunched;
        JumpPadContact jumpPadContact;
        float jumpPadPower;
        bool jumpPadFlight;
        public uint JumpKey { get; private set; } = 1073741823;
        public event Action<Vector3, float> Moved;
        GameObject ownedRoot;
        CharacterController motor;
        PlayerWorldContacts contacts;

        internal bool Touching(WorldTrigger trigger) => contacts && contacts.Touching(trigger);

        NativeAvatarPreview avatar;
        internal WorldNanoCompanion LocalNano { get; private set; }
        long characterUid;
        int weaponEquipType, equippedWeaponId;
        internal WorldCombatState Combat { get; set; }
        float playerAttackUntil;
        float weaponDrawnUntil;
        string LocomotionPrefix => avatar && avatar.WeaponHolstered ? "" : WorldWeaponCatalog.AnimationPrefix(weaponEquipType);
        bool HideIdleWeapon => (bool?)Preferences?["display"]?["hide_idle_weapon"] == true;
        bool UnarmedConversation => ConversationNpcId.HasValue && HideIdleWeapon;

        bool TryGetPlayerAnimation(out NativePlayerAnimator animation)
        {
            animation = avatar ? avatar.PlayerAnimation : null;
            return animation;
        }

        Transform PlayerRig => TryGetPlayerAnimation(out var animation) ? animation.transform : null;

        void DrawWeapon()
        {
            bool talking = UnarmedConversation;
            weaponDrawnUntil = talking ? 0 : Time.time + 5;
            if (avatar) avatar.SetWeaponHolstered(talking && equippedWeaponId > 0);
        }
        string error;
        float yaw, pitch = LegacyGameplayCameraInput.DefaultPitch, vertical, jumpAge;
        NativePlayerMotor.JumpInput jumpInput;
        NativePlayerMotor.WallRun wallRun;
        Vector3 windRemainder;
        readonly LegacyGameplayCameraInput cameraInput = new();
        bool freeCamera;
        float cameraDistance = LegacyGameplayCameraInput.InitialDistance;
        bool autoRun, playerDead;
        internal bool InventoryOpen => avatar && avatar.ComputerId != 0;
        internal bool MenuAutoRun { get; set; }
        internal bool NanoComOpen { get; set; }
        float MovementYaw => SecretCamera ? autoRun ? cameraInput.RunYaw : isometric.Yaw :
            freeCamera && Player ? Player.eulerAngles.y : yaw;
        readonly IsometricCamera isometric = new();
        internal bool SecretCamera => cameraInput.Secret;
        internal DialogueCameraMode DialogueMode => cameraInput.Dialogue;
        internal bool StaticDialogue => DialogueMode == DialogueCameraMode.Stationary;
        bool forcedFocus;
        NetworkEntityView focusedEnemy;

        internal void ConfigureCamera(SettingsPreferences options, int? userLevel = null)
        {
            bool first = !View;
            bool wasSecret = SecretCamera;
            float distance = cameraInput.Configure(options, userLevel);
            if (wasSecret != SecretCamera)
            {
                ClearCameraFocus();
                isometric.Reset();
                if (projection) projection.SetSilhouette(SecretCamera ? PlayerRig : null);
                autoRun = false;
                cameraInput.Release();
            }
            if (first) cameraDistance = distance;
            if (!cameraInput.CombatFocus && !forcedFocus) ClearCameraFocus();
            if (View) cameraPending = true;
        }

        internal void FocusAttack(NetworkEntityView enemy)
        {
            if (!forcedFocus && cameraInput.CombatFocus) focusedEnemy = ValidFocus(enemy) ? enemy : null;
        }

        bool ValidFocus(NetworkEntityView enemy) =>
            enemy && enemy.isActiveAndEnabled && enemy.Hostile && enemy.Entity is { Hidden: false, Hp: > 0 } &&
            Player && LegacyGameplayCameraInput.InFocusRange(Player.position, enemy.transform.position);

        void ClearCameraFocus()
        {
            focusedEnemy = null;
            forcedFocus = false;
            cameraInput.ResetStickTimer();
        }

        internal void ToggleCameraFocus(NetworkEntityView aim)
        {
            if (forcedFocus)
            {
                ClearCameraFocus();
                return;
            }
            if (ValidFocus(aim)) focusedEnemy = aim;
            else if (SecretCamera) return;
            else if (!ValidFocus(focusedEnemy)) SelectCameraFocus(0);
            if (!ValidFocus(focusedEnemy)) return;
            forcedFocus = true;
            cameraInput.ResetStickTimer();
        }

        void SelectCameraFocus(int direction, bool cycle = false)
        {
            if (!View || !Player || !Replicas) return;
            var current = focusedEnemy ? focusedEnemy.transform.position + Vector3.up * (.5f * focusedEnemy.TargetHeight) : default;
            var search = new LegacyGameplayCameraInput.FocusSearch(View, Player, worldHits, direction, current, cycle);
            foreach (var actor in Replicas.Actors)
                if (ValidFocus(actor) && search.Consider(actor.transform, actor.TargetHeight, actor.Definition.Radius))
                    focusedEnemy = actor;
        }

        public static bool HasCoverage(int mapNumber, Vector3 position)
        {
            if (!float.IsFinite(position.x) || !float.IsFinite(position.z)) return false;
            var grid = WorldTileReference.Grid(position);
            if (mapNumber == 0 && WorldTileReference.IsTutorialOnly(grid.x, grid.y)) return false;
            if (mapNumber != 0 && (!WorldTravelCatalog.Load().Maps.TryGetValue(mapNumber, out var cell) ||
                cell.X != grid.x || cell.Z != grid.y)) return false;
            return WorldTileReference.Published(grid.x, grid.y);
        }

        // A neighbouring tile can keep the stream ready even when the tile
        // under the capsule does not exist. Check only actual cell crossings.
        bool RevertUncoveredStep(Vector3 before)
        {
            var after = motor.transform.position;
            if (WorldTileReference.Grid(before) == WorldTileReference.Grid(after) || HasCoverage(MapNumber, after))
                return false;

            NativePlayerMotor.Teleport(motor, before);
            return true;
        }

        // Only a published cell can finish loading. Let RevertUncoveredStep
        // terminate a route at the actual edge of the map instead of waiting there.
        bool CanAdvanceRoute(Vector3 next) => Stream.CanMoveTo(next) ||
            WorldTileReference.Grid(Player.position) != WorldTileReference.Grid(next) && !HasCoverage(MapNumber, next);

        public void Begin(CharacterInfo character, WorldEntry entry, WorldStreamer stream,
            Camera lobbyCamera = null, AudioListener lobbyListener = null)
        {
            if (ownedRoot) throw new InvalidOperationException("World is already running.");
            if (!stream || stream.gameObject.activeSelf)
                throw new InvalidOperationException("World entry requires the inactive scene streamer.");
            Vector3 spawn = WorldCoordinates.FromServer(entry.X, entry.Y, entry.Z);
            if (!HasCoverage(entry.MapNumber, spawn))
                throw new InvalidOperationException($"No imported world for map {entry.MapNumber} at {entry.X}, {entry.Y}, {entry.Z}.");
            try
            {
                ownedRoot = new GameObject("Network overworld");
                ownedRoot.transform.SetParent(transform, false);
                View = WorldCameraHandoff.Create("World Camera", ownedRoot.transform, lobbyCamera, lobbyListener, this);
                damagePulse = PlayerDamagePulse.Attach(View);
                View.fieldOfView = cameraInput.Fov; View.nearClipPlane = .1f; View.farClipPlane = 340;
                var playerObject = new GameObject("Local player " + entry.PlayerId);
                playerObject.transform.SetParent(ownedRoot.transform, false); Player = playerObject.transform;
                yaw = WorldCoordinates.FromServerHeading(entry.Angle);
                Player.SetPositionAndRotation(spawn, Quaternion.Euler(0, yaw, 0));
                avatar = playerObject.AddComponent<NativeAvatarPreview>(); avatar.Apply(character);
                ConfigureAvatarPose(avatar);
                avatar.MotionVoiceSettings = MotionVoiceSettings;
                avatar.MotionSound = PlayAnimationSound;
                if (!avatar.IsReady) throw new InvalidOperationException(avatar.LastError);
                ApplyMotionProfiles(ChatCommandCatalog.HasAdminAccess(entry.UserLevel) ? MotionProfiles.Load() : new MotionProfiles());
                characterUid = character.Uid;
                weaponEquipType = WorldWeaponCatalog.AnimationEquipType(character);
                equippedWeaponId = character.Equipment[0].ItemId;
                DrawWeapon();
                if (weaponEquipType != 0 && TryGetPlayerAnimation(out var animation))
                    animation.Play(WorldWeaponCatalog.AnimationPrefix(weaponEquipType) + "stand1", true);
                playerAttackUntil = 0;
                motor = playerObject.AddComponent<CharacterController>();
                contacts = playerObject.AddComponent<PlayerWorldContacts>();
                playerObject.AddComponent<SliderGroundContact>().Owner = this;
                playerShadow = playerObject.AddComponent<Characters.PlayerContactShadow>();
                playerShadow.enabled = UseContactShadows;
                NativePlayerMotor.Configure(motor);
                UpdateCamera();
                MapNumber = entry.MapNumber;
                Stream = stream;
                Wind = stream.GetComponent<WorldCliffWind>();
                Stream.View = View;
                Stream.Anchor = spawn;
                Stream.MapNumber = MapNumber;
                Stream.Tutorial = false;
                projection = View.gameObject.AddComponent<WorldCameraProjection>();
                projection.Configure(Stream, false);
                projection.Entry = entry;
                if (SecretCamera) projection.SetSilhouette(PlayerRig);
                Stream.gameObject.SetActive(true);
                MovementEnabled = false;
            }
            catch (Exception failure) { error = failure.Message; Stop(); throw; }
        }

        bool CanReadWorldInput => Stream && Player && MovementEnabled && !DetachedCameraActive && !InputBlocked && string.IsNullOrEmpty(LastError);

        void Update()
        {
            AdvanceGameplay();
            WalkingSurface = null;
            if (DetachedCameraActive && TickDetachedCamera()) return;
            if (chatFlight && !CanFly) SetChatFlight(false);
            if (routePreview != null && !CanFly) routePreview = null;
            MeshCollider ground = null;
            surface = !Player || !Stream || Riding || PersonalVehicleMounted || carrier ? NativePlayerMotor.Surface.Other
                : NativePlayerMotor.Contact(motor, Stream, out ground);
            UpdateComputer();
            UpdatePoisonContact();
            bool ridingRoute = Riding || Ziplining || launcherFlight;
            bool canLook = CanReadWorldInput && (Stream.CanMove || ridingRoute);
            bool readMouse = !DetachedCameraActive && cameraInput.Capture(canLook && !SecretCamera);
            if (forcedFocus && !ValidFocus(focusedEnemy)) ClearCameraFocus();
            if (!canLook || playerDead || !Application.isFocused) cameraInput.ResetStickTimer();
            if (!SecretCamera)
                cameraDistance = cameraInput.UpdateDistance(cameraDistance, Mathf.Min(Time.deltaTime, .1f), PersonalVehicleMounted,
                    canLook && !playerDead && !BuffMovementBlocked && Application.isFocused, forcedFocus);
            // Route movement returns before the ground motor handles camera input.
            if (ridingRoute && canLook && !playerDead && Application.isFocused)
                UpdateLook(readMouse, Mathf.Min(Time.deltaTime, .1f), Vector2.zero);
            if (Riding && Player && Stream)
            {
                Player.SetPositionAndRotation(
                    Vector3.Lerp(flightFrom, flightTo, (Time.unscaledTime - flightAt) / flightDuration),
                    SkywayRotation(Player.rotation, flightTo - flightFrom, Time.unscaledDeltaTime));
                Stream.Anchor = Player.position; cameraPending = true; return;
            }
            if (!Stream || !Player || !MovementEnabled || !string.IsNullOrEmpty(LastError))
            {
                StopLauncher();
                return;
            }
            var keys = Keyboard.current;
            if (TickLauncher()) return;
            if (TickZipline()) return;
            // Never step into a tile before its authored colliders have arrived.
            CarrySlider();
            if (!Stream.CanMove) return;
            float delta = Mathf.Min(Time.deltaTime, .1f);
            // Losing window focus suppresses new input without cancelling autorun.
            bool canMove = !playerDead && !BuffMovementBlocked;
            bool canInput = canMove && !DetachedCameraActive && !InputBlocked && Application.isFocused;
            freeCamera = !SecretCamera && canInput && GameplayInput.Held(GameplayAction.FreeCamera) &&
                !GameplayInput.Held(GameplayAction.RightTurn) && !GameplayInput.Held(GameplayAction.LeftTurn);
            var (side, forward, stick) = canInput
                ? GameplayInput.Movement(vehicle: PersonalVehicleMounted, isometric: SecretCamera) : default;
            if (canInput && !ridingRoute) UpdateLook(readMouse, delta, new Vector2(side, forward));
            bool steering = forward != 0 || side != 0;
            if (TickAdminRoute(steering, delta)) return;
            if (!canMove || InputBlocked && !DetachedCameraActive && !MenuAutoRun) autoRun = false;
            else autoRun = cameraInput.UpdateWorldAutoRun(autoRun, canInput && GameplayInput.Pressed(GameplayAction.AutoRun),
                Player.eulerAngles.y, PersonalVehicleMounted && vehicleProfile.Wheeled, ref side, ref forward);
            var viewAngles = SecretCamera ? new Vector2(isometric.Yaw, 0) : new Vector2(yaw, pitch);
            if (PersonalVehicleMounted || chatFlight || playerDead) wallRun = default;
            else if (wallRun.SuppressForward(side, forward, canInput && GameplayInput.Pressed(GameplayAction.Down), viewAngles))
            {
                side = forward = 0;
                autoRun = false;
            }
            bool wasJumping = Jumping;
            bool jumpPressed = !chatFlight && canInput && GameplayInput.Pressed(GameplayAction.Jump);
            bool grounded = !chatFlight && (support || NativePlayerMotor.IsGrounded(motor, vertical));
            if (!chatFlight && TickSlope(side, autoRun ? 0 : forward, delta, grounded, jumpPressed))
            {
                wallRun = default;
                return;
            }
            if (playerDead) ResetJumpPad();
            else if (!chatFlight)
            {
                var pad = contacts.Nearest<WorldSceneJumpPad>(Stream);
                jumpPadContact.Update(pad ? pad.Pad : null, Time.time);
            }
            bool bouncing = jumpPadPower > 0;
            if (bouncing || nanoJumpFresh) jumpInput = default;
            bool launched = bouncing || !chatFlight && !nanoJumpFresh &&
                jumpInput.TryLaunch(canInput && (!PersonalVehicleMounted || vehicleProfile.Get(MotionField.CanJump, 1) > 0),
                    jumpPressed, grounded, vertical, Time.time);
            if (bouncing)
            {
                nanoJumpFresh = false;
                nanoDashTime = 0;
                LaunchJump();
                jumpPadFlight = true;
                vertical = JumpLaunchVelocity = jumpPadPower;
                jumpPadPower = 0;
            }
            else if (launched)
            {
                LaunchJump();
            }
            launched |= nanoJumpFresh;
            nanoJumpFresh = false;
            bool talking = UnarmedConversation;
            if (talking)
            {
                if (!avatar.WeaponHolstered && equippedWeaponId > 0 && TryGetPlayerAnimation(out var animation))
                    animation.CancelUpperMotion();
                weaponDrawnUntil = playerAttackUntil = 0;
            }
            bool ready = !talking && (Time.time < playerAttackUntil || Combat?.Active == true);
            bool onFoot = !PersonalVehicleMounted && !chatFlight && !NativePlayerMotor.IsWater(surface);
            bool faceMovement = !SecretCamera && onFoot && !freeCamera && !forcedFocus && !ready && !InventoryOpen &&
                ((bool?)Preferences?["display"]?["face_movement"] ?? true);
            var (walking, runBlend, walkScale) = onFoot
                ? NativePlayerMotor.Gait(side, forward, canInput && !stick && keys?.altKey.isPressed == true)
                : (false, 1f, 1f);
            bool allowFollow = canInput && !ready && !walking && !chatFlight && !freeCamera && !focusedEnemy;
            cameraInput.Follow(ref yaw, side, forward, delta, allowFollow, stick, PersonalVehicleMounted);
            avatar.SetWeaponHolstered(equippedWeaponId > 0 && HideIdleWeapon && !ready && Time.time >= weaponDrawnUntil);
            bool slopeAdjusted = false;
            Vector3 horizontal = playerDead ? Vector3.zero :
                HorizontalMovement(side, forward, delta, out slopeAdjusted, grounded, runBlend, faceMovement) * walkScale;
            var before = Player.position;
            bool dashing = nanoDashTime > 0 && !playerDead && !BuffMovementBlocked;
            if (dashing)
            {
                if (!SecretCamera) Player.rotation = Quaternion.Euler(0, yaw, 0);
                horizontal = Player.forward * nanoDashSpeed;
                nanoDashTime -= delta;
                nanoDashSpeed = Mathf.Max(0, nanoDashSpeed - 60 * delta);
            }
            else nanoDashTime = 0;
            var drift = canMove && !chatFlight && !PersonalVehicleMounted && Wind ? Wind.PlayerDrift : Vector3.zero;
            bool drifting = drift != Vector3.zero;
            horizontal += drift;
            if (!drifting) windRemainder = default;
            var sweep = drifting ? NativePlayerMotor.DriftSweep(before, horizontal, delta, ref windRemainder) : horizontal;
            bool restingOnSupport = support && !launched && horizontal.sqrMagnitude == 0;
            bool jumpHeld = canInput && GameplayInput.Held(GameplayAction.Jump);
            var vehicleBody = VehicleBody();
            var flags = chatFlight
                ? StepChatFlight(horizontal, canInput || autoRun, jumpHeld,
                    canInput && keys?.shiftKey.isPressed == true, delta)
                : restingOnSupport ? CollisionFlags.Below : NativePlayerMotor.Step(motor, sweep, ref vertical, ref jumpAge, delta,
                    jumpHeld, launched, jumpPadFlight && !PersonalVehicleMounted,
                    PersonalVehicleMounted ? vehicleProfile.Get(MotionField.FallAcceleration, 0) * .01f : 0, vehicleBody);
            if (!chatFlight && RevertUncoveredStep(before))
            {
                flags = CollisionFlags.Sides;
                autoRun = false;
                nanoDashTime = 0;
            }
            else if (PersonalVehicleMounted && ResolveVehicleImpact(flags))
            {
                horizontal = vehicleMotion.Momentum;
                side = forward = 0;
            }
            // A descending sweep can settle via the ground probe before Unity
            // sends a collider callback. Bind the actual landing surface too.
            if (wasJumping && !support && vertical <= 0 && (flags & CollisionFlags.Below) != 0 &&
                NativePlayerMotor.ProbeGround(motor, motor.skinWidth + .08f, out var landing))
            {
                AttachSupport(landing.collider);
                if (landing.collider.gameObject.layer == WorldNpcDefinition.BodyLayer &&
                    landing.collider.GetComponentInParent<NetworkEntityView>() is { } actor && actor.Body == landing.collider)
                    LandedOnNpc?.Invoke(actor);
            }
            if (support && !restingOnSupport) UpdatePassengerFooting();
            Velocity = delta > 0 ? (Player.position - before) / delta : Vector3.zero;
            // Report the sub-millimetre fraction carried into the next sweep to the speedometer.
            if (drifting && (flags & CollisionFlags.Sides) == 0) Velocity += horizontal - sweep;
            bool runningForward = onFoot && grounded && !launched && !dashing && !walking &&
                NativePlayerMotor.WallRun.ForwardOnly(side, forward);
            if (wallRun.Check(runningForward, flags, horizontal * delta, Player.position - before, delta, viewAngles))
            {
                autoRun = false;
                side = forward = 0;
            }
            float facing = faceMovement && !dashing ? NativePlayerMotor.FaceMovement(MovementYaw, ref side, ref forward) : MovementYaw;
            if (SecretCamera && !PersonalVehicleMounted)
            {
                facing = Player.eulerAngles.y;
                var local = Quaternion.Euler(0, MovementYaw - facing, 0) * new Vector3(side, 0, forward);
                side = local.x;
                forward = local.z;
            }
            bool turnedInPlace = false;
            if (PersonalVehicleMounted)
            {
                facing = vehicleMotion.Facing(Player.eulerAngles.y, vehicleProfile, delta, vehicleBody != null ? motor : null);
                turnedInPlace = Mathf.Abs(Mathf.DeltaAngle(Player.eulerAngles.y, facing)) > .001f;
                if (allowFollow && vehicleProfile.Wheeled && (turnedInPlace || horizontal.sqrMagnitude > 0))
                    cameraInput.FollowVehicle(ref yaw, facing, delta);
                // Play runback only once the vehicle actually reverses.
                side = 0;
                forward = horizontal.sqrMagnitude > .0001f ? vehicleMotion.Travel : 0;
            }
            MoveDirection = WorldCoordinates.Direction(side, forward);
            if ((PersonalVehicleMounted || MoveDirection != 0) && !dashing) Player.rotation = Quaternion.Euler(0, facing, 0);
            bool movedOnFoot = onFoot && grounded && !launched && !dashing && MoveDirection != 0 &&
                Velocity.x * Velocity.x + Velocity.z * Velocity.z > .001f;
            if ((flags & CollisionFlags.Below) != 0 && vertical <= 0)
            {
                vertical = 0; Jumping = false; jumpPadFlight = false;
                if (movedOnFoot && ground) WalkingSurface = ground;
            }
            if ((flags & CollisionFlags.Above) != 0 && vertical > 0) vertical = 0;
            bool canAnimate = !playerDead && !NativeBuffPresentation.OverridesLocomotion(Buffs.Condition, PersonalVehicleMounted);
            if (canAnimate && PersonalVehicleMounted)
            {
                // ProcessMovementInput chooses the rider's pose before UpdateVehicleCoasting.
                // Let the same movement graph handle takeoff, ledges and both landing poses.
                bool supported = !launched && !Jumping && (flags & CollisionFlags.Below) != 0;
                if (InventoryOpen) avatar.PlayLocomotion("inven");
                else
                {
                    avatar.UpdateVehicleTravel(side, forward, supported, launched, delta,
                        Jumping ? float.NegativeInfinity : vertical);
                    bool airborne = Jumping || !supported && vertical < -NativePlayerMotor.Gravity * .5f;
                    var normal = airborne ? Vector3.up : vehicleMotion.GroundNormal;
                    avatar.UpdateVehicleTilt(normal, vehicleMotion.Momentum, airborne, delta);
                }
            }
            if (canAnimate && !dashing && !PersonalVehicleMounted)
            {
                if (MoveDirection != 0 || launched || chatFlight && vertical != 0) avatar.CancelEmote();
                if (InventoryOpen)
                    avatar.PlayLocomotion("inven");
                else if (!avatar.HasActiveEmote && TryGetPlayerAnimation(out var animation))
                {
                    animation.UpdateLocomotion(side, forward, chatFlight || !launched && NativePlayerMotor.IsGrounded(motor, vertical), launched,
                        LocomotionPrefix, ready, delta, vertical, !chatFlight && NativePlayerMotor.IsWater(surface), walking,
                        slopeAdjusted && movedOnFoot);
                }
            }
            if (bouncing)
                JumpPadLaunched?.Invoke(before, horizontal + Vector3.up * JumpLaunchVelocity, Player.eulerAngles.y);
            else if (MoveDirection != 0 || turnedInPlace || Jumping || wasJumping ||
                (Player.position - before).sqrMagnitude > (drifting ? 0 : .000001f))
                Moved?.Invoke(Player.position, Player.eulerAngles.y);
            Stream.Anchor = Player.position;
            cameraPending = true;
        }

        readonly WorldCastBuffer worldHits = new();
        bool cameraPending;

        void LateUpdate()
        {
            if (!avatar) return;
            var speaker = ConversationSpeaker;
            if (speaker)
            {
                conversationCamera.TrackSpeaker(avatar, speaker.transform, speaker.HeadBone,
                    speaker.NpcLookHeight, cameraInput.NpcDialogueLook, speaker.Definition?.HorizontalLook == true);
                return;
            }
            conversationCamera.StopSpeakerLook();
            var display = Preferences?["display"];
            bool followCamera = !SecretCamera && View && (bool?)display?["head_tracking"] == true;
            bool followNpc = !SecretCamera && Replicas && (bool?)display?["npc_head_tracking"] == true;
            if (NanoComOpen && (followCamera || followNpc))
            {
                avatar.HoldLookTarget();
                return;
            }
            if ((!followCamera && !followNpc) || !CanReadWorldInput || !Stream.CanMove ||
                Riding || PersonalVehicleMounted || carrier || Ziplining ||
                UsingLauncher || Sliding || playerDead || BuffMovementBlocked || InventoryOpen || focusedEnemy ||
                Time.time < playerAttackUntil || Combat?.Active == true || GameplayInput.Held(GameplayAction.FreeCamera))
            {
                avatar.SetLookTarget(null);
                return;
            }

            var npc = followNpc ? Replicas.NearestLookNpc(Player, Missions?.TrackedTalkNpc() ?? 0) : null;
            if (npc) avatar.SetLookTarget(npc.transform, npc.NpcLookHeight, npc.Definition.HorizontalLook);
            else avatar.SetLookTarget(followCamera ? View.transform : null);
        }

        internal void ResolveCameraFrame()
        {
            if (!cameraPending) return;
            cameraPending = false;
            if (Player && View && !AimingLauncher) UpdateCamera();
        }

        float nanoDashTime, nanoDashSpeed;
        bool nanoJumpFresh;
        internal bool LaunchNanoMovement(WorldSkillDefinition skill, int slot)
        {
            if (!LocalReady || !motor || playerDead || BuffMovementBlocked || PersonalVehicleMounted || Riding || UsingLauncher || slot < 0 || slot > 2) return false;
            int tier = Buffs.Value(21 + slot);
            if (skill.MovementPower == null || tier < 0 || tier >= skill.MovementPower.Length) return false;
            bool airborne = !NativePlayerMotor.IsGrounded(motor, vertical);
            SetChatFlight(false);
            LaunchJump();
            nanoJumpFresh = true;
            vertical = JumpLaunchVelocity = NativePlayerMotor.JumpSpeed + skill.MovementPower[tier] * .01f;
            PresentSkill(skill.Id, WorldEntityKind.Player, projectilePlayerId,
                new[] { new NanoSkillEffect { Kind = WorldEntityKind.Player, Id = projectilePlayerId } });
            if (skill.Type != 40) return true;
            nanoDashTime = .5555555f;
            nanoDashSpeed = 35;
            string profile = LocomotionPrefix;
            string clip = airborne ? "rocketsomersault" : profile == "rifle" ? "rifledash" : profile == "pistol" ? "rifletumbling" : "stickdash";
            if (TryGetPlayerAnimation(out var animation))
            {
                animation.Play(clip, true);
                if (airborne && profile != "bomb")
                    animation.Play(profile == "rifle" ? "rifledodgeupper" : "stickdodgeupper", true);
            }
            return true;
        }

        void LaunchJump()
        {
            StopSlope();
            jumpPadFlight = false;
            vertical = JumpLaunchVelocity = BuffJumpVelocity;
            Jumping = true; jumpAge = 0;
            LeaveSlider(); JumpKey = JumpKey == uint.MaxValue ? 1073741823 : JumpKey + 1;
        }

        void ResetJumpPad()
        {
            jumpInput = default;
            jumpPadContact = default;
            jumpPadPower = 0;
            jumpPadFlight = false;
        }

        public void SetPlayerDead(bool dead)
        {
            if (playerDead == dead) return;
            playerDead = dead;
            if (!dead)
            {
                if (TryGetPlayerAnimation(out var animation)) animation.Play(LocomotionPrefix + "stand1", true);
                return;
            }
            ExitDetachedCamera();
            ClearCameraFocus();
            StopSlope();
            StopLauncher();
            StopZipline(detached: true);
            if (PersonalVehicleMounted) SetPersonalVehicle(0);
            autoRun = false;
            MoveDirection = 0;
            Velocity = Vector3.up * Velocity.y;
            vehicleMotion.Reset();
            playerAttackUntil = 0;
            if (avatar) avatar.PlayDeath();
        }

        readonly ConversationCamera conversationCamera = new();
        internal int? ConversationNpcId { get; set; }
        NetworkEntityView ConversationSpeaker
        {
            get
            {
                if (RewardSubject || ConversationNpcId is not int id || !Replicas) return null;
                var speaker = Replicas.FindNpc(id);
                return speaker && speaker.isActiveAndEnabled && !speaker.Entity.Hidden && speaker.Entity.Hp > 0
                    ? speaker : null;
            }
        }
        internal float ConversationHeadTop => conversationCamera.HeadTop;
        internal Transform RewardSubject { get; private set; }
        float rewardBegan;
        internal void SetRewardSubject(Transform reward)
        {
            conversationCamera.Restore();
            RewardSubject = reward;
            rewardBegan = Time.unscaledTime;
        }
        void UpdateLook(bool readMouse, float delta, Vector2 movement)
        {
            int wheel = forcedFocus && !cameraInput.AdminCursor ? GameplayInput.FocusWheelStep() : 0;
            if (wheel != 0) SelectCameraFocus(wheel, cycle: true);
            if (SecretCamera)
            {
                isometric.ReadInput(View, Player, delta, !PersonalVehicleMounted && !Riding && !UsingLauncher && !Ziplining,
                    !cameraInput.AdminCursor, forcedFocus, movement);
                return;
            }
            var (mouse, pad, turn) = ReadLookInput(readMouse, delta, out float horizontal);
            if (forcedFocus)
            {
                int step = cameraInput.FocusStep(horizontal);
                if (wheel == 0 && step != 0) SelectCameraFocus(step);
            }
            Vector3? direction = ValidFocus(focusedEnemy)
                ? focusedEnemy.transform.position + Vector3.up * (.5f * focusedEnemy.TargetHeight) - View.transform.position
                : null;
            if (!cameraInput.UpdateAngles(ref yaw, ref pitch, direction, forcedFocus, mouse, pad, turn, delta, Time.unscaledDeltaTime))
                ClearCameraFocus();
        }

        (Vector2 mouse, Vector2 pad, float turn) ReadLookInput(bool readMouse, float delta, out float horizontal)
        {
            var (mouse, pad) = GameplayInput.Look(readMouse, delta, MouseSensitivity, InvertMouseY,
                (float?)Preferences?["input"]?["pad_sensitivity"] ?? 5,
                (bool?)Preferences?["input"]?["pad_invert_y"] ?? false, out horizontal);
            float turn = ((GameplayInput.Held(GameplayAction.RightTurn) ? 1 : 0) -
                (GameplayInput.Held(GameplayAction.LeftTurn) ? 1 : 0)) * 100 * delta;
            return (mouse, pad, turn);
        }

        void UpdateCamera()
        {
            if (DetachedCameraActive) return;
            bool useIsometric = SecretCamera && !RewardSubject;
            IsometricCamera.SetProjection(View, useIsometric);
            float speed = SecretCamera || ConversationNpcId.HasValue || RewardSubject || Riding
                ? 0 : SpeedEffects.SpeedClass(Velocity);
            var (fieldOfView, blur) = speedEffects.Evaluate(speed, cameraInput.Fov);
            if (projection) projection.SetSpeedBlur(blur);
            if (!StaticDialogue || !ConversationNpcId.HasValue || RewardSubject)
                View.fieldOfView = ConversationNpcId.HasValue || RewardSubject ? 45 : fieldOfView;
            var speaker = ConversationSpeaker;
            bool talking = speaker;
            if (talking)
            {
                var npc = speaker.Definition;
                conversationCamera.Frame(View, Player, speaker.transform, npc?.Height ?? 0, npc?.Radius ?? 0,
                    LocalNano ? LocalNano.Model : null, turnSpeaker: npc?.FixedConversationHeading != true,
                    shot: DialogueMode, model: PlayerRig, shoulder: cameraInput.Shoulder,
                    distanceScale: speaker.NpcAnimator ? speaker.NpcAnimator.DialogueDistanceScale(speaker.Entity.NpcType) : 1,
                    fusionPortal: npc?.IsFusionPortal == true, waist: npc?.IsNanoStation == true && avatar ? avatar.Waist : null);
                if (!useIsometric) return;
            }
            if (useIsometric)
            {
                if (!talking) conversationCamera.Restore();
                isometric.Frame(View, Player, talking, Time.unscaledDeltaTime);
                return;
            }
            if (RewardSubject)
            {
                conversationCamera.FrameReward(View, Player, RewardSubject, LocalNano ? LocalNano.Model : null,
                    Time.unscaledTime - rewardBegan, Replicas ? Replicas.Actors : null);
                return;
            }
            // Keep the entire launcher pose visible even at minimum zoom.
            float distance = launcherFlight ? Mathf.Max(cameraDistance, LegacyGameplayCameraInput.InitialDistance) : cameraDistance;
            float heightAbovePlayer = launcherFlight ? motor.center.y : LegacyGameplayCameraInput.FocusAtDistance(distance);
            var focus = Player.position + Vector3.up * heightAbovePlayer;
            var rotation = Quaternion.Euler(pitch, yaw, 0);
            var offset = rotation * (LegacyGameplayCameraInput.OffsetAtDistance(View, distance) +
                (launcherFlight ? Vector3.zero : cameraInput.Shift(distance)));
            conversationCamera.FollowPlayer(View, Player, focus, offset, rotation);
        }

        public bool RefreshAppearance(CharacterInfo character, out string failure)
        {
            failure = null;
            if (!avatar || !Player || character == null || character.Uid != characterUid)
            { failure = "Equipment appearance does not belong to the active world avatar."; return false; }
            // Same-gender Apply replaces visual parts on the existing rig, retaining its Animator,
            // playback, motor, movement state, camera, and any socket attachments.
            avatar.Apply(character);
            failure = avatar.LastError;
            bool ready = avatar.IsReady && string.IsNullOrEmpty(failure);
            if (ready)
            {
                if (SecretCamera && projection) projection.SetSilhouette(PlayerRig);
                if (AimingLauncher) HideLauncherAvatar();
                weaponEquipType = WorldWeaponCatalog.AnimationEquipType(character);
                int hand = character.Equipment[0].ItemId;
                if (hand != equippedWeaponId)
                {
                    equippedWeaponId = hand;
                    if (!forcedFocus && WorldWeaponCatalog.Load().Find(hand)?.Projectile == true) ClearCameraFocus();
                    DrawWeapon();
                    var animation = avatar.PlayerAnimation;
                    if (animation) animation.CancelUpperMotion();
                    playerAttackUntil = 0;
                    // cnAvatarAnimation.ChangeWpn plays the same upper-body motion for
                    // swapping, drawing and holstering. Locomotion owns the legs.
                    if (animation && !UnarmedConversation && !playerDead && !Riding && !Ziplining && !Sliding && !UsingLauncher &&
                        !PersonalVehicleMounted && !avatar.HasActiveEmote && !InventoryOpen && !BuffMovementBlocked && nanoDashTime <= 0)
                        animation.Play(NativePlayerAnimator.WeaponChangeClip);
                }
            }
            return ready;
        }

        public void SetServerPosition(int x, int y, int z)
        {
            routePreview = null;
            ExitDetachedCamera();
            StopLauncher();
            if (!Player || !motor) return;
            StopZipline();
            ClearCameraFocus();
            autoRun = false;
            LeaveSlider();
            var destination = WorldCoordinates.FromServer(x, y, z);
            if (!HasCoverage(MapNumber, destination))
            { error = $"Server destination has no imported world at {x}, {y}, {z}."; MovementEnabled = false; return; }
            nextPoisonSample = 0;
            var previousPosition = Player.position;
            NativePlayerMotor.Teleport(motor, destination);
            wallRun = default;
            if (LocalNano) LocalNano.MoveWithOwner(Player.position - previousPosition);
            StopSlope();
            vertical = 0; Jumping = false; Velocity = Vector3.zero; MoveDirection = 0;
            windRemainder = default;
            if (PersonalVehicleMounted) vehicleMotion.Reset(heading: Player.eulerAngles.y);
            nanoDashTime = 0; nanoJumpFresh = false;
            ResetJumpPad();
            if (TryGetPlayerAnimation(out var animation)) animation.ResetLocomotion();
            Stream.Anchor = Player.position; UpdateCamera();
        }

        internal void BeginWarpDeparture()
        {
            ExitDetachedCamera();
            MovementEnabled = false;
            cameraPending = false;
            ConversationNpcId = null;
            if (SecretCamera) conversationCamera.Restore();
            else conversationCamera.FrameWarp(View, Player, yaw);
        }

        public void RelocateMap(int map, int x, int y, int z)
        { LeaveSlider(); SetPersonalVehicle(0); MapNumber = map; Stream.MapNumber = map; SetServerPosition(x, y, z); }
        public void SetRiding(bool active)
        {
            if (active == Riding) return;
            ExitDetachedCamera();
            wallRun = default;
            windRemainder = default;
            if (active)
            {
                ResetJumpPad();
                ClearCameraFocus();
                StopLauncher();
                StopZipline();
                autoRun = false;
                LeaveSlider();
                SetPersonalVehicle(0);
                if (LocalNano) LocalNano.SetNano(0);
            }
            if (contacts) contacts.enabled = !active;
            Riding = active; motor.enabled = !active; vertical = 0; Velocity = Vector3.zero;
            StopSlope();
            if (TryGetPlayerAnimation(out var animation)) animation.ResetLocomotion();
            if (avatar) avatar.SetSkywayPresentation(active);
            if (active) { flightFrom = flightTo = Player.position; flightAt = Time.unscaledTime; }
            else { Player.position = flightTo; Stream.Anchor = Player.position; UpdateCamera(); }
        }
        internal static float SkywaySegmentDuration(float distance, int speed)
            => speed > 0 ? Mathf.Clamp(distance * 100f / speed, .01f, 1f) : 1f;

        internal static Quaternion SkywayRotation(Quaternion current, Vector3 segment, float delta)
        {
            segment.y = 0;
            if (segment.sqrMagnitude < .0001f) return current;
            return Quaternion.RotateTowards(current, Quaternion.LookRotation(segment), 360 * delta);
        }

        public void FlyTo(int x, int y, int z, int speed = 0)
        {
            if (!Riding) SetRiding(true);
            var destination = WorldCoordinates.FromServer(x, y, z);
            // Use the previous server waypoint for timing, even if the previous
            // interpolation hasn't quite finished when the next packet arrives.
            flightDuration = SkywaySegmentDuration(Vector3.Distance(flightTo, destination), speed);
            flightFrom = Player.position; flightTo = destination; flightAt = Time.unscaledTime;
            // Admit upcoming scenery before the next path segment arrives.
            Stream.Anchor = flightTo;
        }

        public void StartReplication(WorldEntry entry)
        {
            if (!ownedRoot || Replicas) throw new InvalidOperationException("Replication requires one active world.");
            var owner = new GameObject("Server entities"); owner.transform.SetParent(ownedRoot.transform, false);
            Replicas = owner.AddComponent<NetworkWorldEntities>();
            if (projection) projection.Replicas = Replicas;
            Replicas.ContentError += message => Debug.LogWarning("FFOne replicated content: " + message);
            LocalNano = Player.gameObject.AddComponent<WorldNanoCompanion>();
            LocalNano.Initialize(Replicas, View, false);
            if (SecretCamera && projection) projection.SetSilhouette(PlayerRig);
            projectilePlayerId = entry.PlayerId;
            Replicas.Begin(entry.PlayerId, entry.BootstrapPackets);
        }

        internal Action<NetworkEntityView> LandedOnNpc;
        internal bool AllowsConversation(NetworkEntityView actor)
        {
            bool onHead = actor.Body && motor && vertical <= 0 &&
                NativePlayerMotor.ProbeGround(motor, motor.skinWidth + .08f, out var hit) && hit.collider == actor.Body;
            bool airborne = chatFlight || Riding || Ziplining || launcherFlight || Jumping ||
                motor && !support && !NativePlayerMotor.IsGrounded(motor, vertical);
            return actor.Definition.AllowsConversation(airborne, onHead);
        }

        public NetworkEntityView Target(float range = TargetRange) => Target(out _, range);

        internal NetworkEntityView Target(out Vector3? contact, float range = TargetRange) => Target(out contact, out _, range);

        internal NetworkEntityView Target(out Vector3? contact, out WeaponSelection selection, float range = TargetRange)
        {
            contact = null;
            selection = default;
            if (!View || !Player || !Replicas) return null;
            var weapon = equippedWeaponId > 0 ? WorldWeaponCatalog.Load().Find(equippedWeaponId) : null;
            var direct = SecretCamera ? IsometricTarget(range, weapon, out contact) :
                RayTarget(View.ViewportPointToRay(new Vector3(.5f, .5f)), range, out contact);
            if (!direct || !direct.Hostile || weapon?.Projectile == true) return direct;
            // The cone can add secondary hits only after the crosshair hits a
            // valid primary. A distant direct hit remains available to Nano powers.
            var cone = new WeaponTargetCone(Player.position, AimDirection(direct), weapon, range, assisted: SecretCamera);
            selection = Replicas.SelectEnemies(direct, cone, weapon?.Targets ?? 1);
            if (selection.Primary || cone.CanSee(direct.transform.position, direct.Definition.Height, direct.Definition.Radius))
                return direct;
            contact = null;
            return null;
        }

        NetworkEntityView RayTarget(Ray ray, float range, out Vector3? contact)
        {
            contact = null;
            NetworkEntityView speaker = null;
            Bounds speakerBounds = default;
            foreach (var hit in worldHits.Ray(ray, range + Vector3.Distance(View.transform.position, Player.position), QueryTriggerInteraction.Collide, sorted: true))
            {
                if (hit.collider.transform.IsChildOf(Player) || hit.collider.gameObject.layer == WorldNpcDefinition.BodyLayer) continue;
                var actor = hit.collider.GetComponentInParent<NetworkEntityView>();
                // Dead enemies retain their colliders until their replicas leave the world.
                if (actor && actor.IsNpc && (actor.Definition?.AmbientOnly == true ||
                    actor.Hostile && actor.Entity.Hp <= 0)) continue;
                if (actor && actor.Entity.Kind != WorldEntityKind.Transportation && !actor.Entity.Hidden && (actor.Hostile || actor.CanInteract) &&
                    (actor.Definition?.HiddenMarker != true || actor.Definition.HasLocationService || Missions?.CanInteractWithMissionMarker(actor.Entity.NpcType) == true))
                {
                    if (!actor.IsNpc || actor.Hostile || actor.Definition?.HiddenMarker == true || !hit.collider.isTrigger)
                    {
                        // The third-person camera can see an interaction trigger behind the player.
                        // Keep it available for dialogue unless a live enemy is in front of the player.
                        if (speaker)
                        {
                            var forward = Vector3.ProjectOnPlane(ray.direction, Vector3.up);
                            if (!actor.Hostile || Vector3.Dot(forward, speakerBounds.center - Player.position) >= 0 ||
                                Vector3.Dot(forward, hit.collider.bounds.center - Player.position) <= 0) break;
                        }
                        contact = hit.point;
                        return actor;
                    }
                    var bounds = hit.collider.bounds;
                    if (speaker && !speakerBounds.Contains(bounds.center)) break;
                    if (speaker && !CloserToAim(ray, speakerBounds.center, bounds.center)) continue;
                    speaker = actor;
                    speakerBounds = bounds;
                    contact = hit.point;
                }
                else if (!hit.collider.isTrigger)
                {
                    if (!speaker) contact = hit.point;
                    break;
                }
            }
            return speaker;
        }

        // Some service NPCs stand inside each other's interaction capsules.
        // Compare their vertical axes so looking higher does not switch speakers.
        internal static bool CloserToAim(Ray ray, Vector3 current, Vector3 other)
        {
            float Offset(Vector3 point) => Mathf.Abs(Vector3.Cross(ray.direction, point - ray.origin).y);
            return Offset(other) < Offset(current);
        }

        internal bool InWeaponReach(NetworkEntityView actor, WorldWeaponDefinition weapon)
        {
            var cone = new WeaponTargetCone(Player.position, AimDirection(actor), weapon, assisted: SecretCamera);
            if (actor.Entity.Kind == WorldEntityKind.Player)
                return cone.InRange(actor.transform.position, 2, .5f);
            return actor.TryWeaponDistance(cone, out _);
        }

        public void PlayAttack(int equipType = -1)
        {
            if (playerDead || UsingLauncher || UnarmedConversation) return;
            DrawWeapon();
            if (avatar) avatar.CancelEmote();
            if (Player && !SecretCamera) Player.rotation = Quaternion.Euler(0, yaw, 0);
            string clip = WorldWeaponCatalog.AttackClip(equipType < 0 ? weaponEquipType : equipType);
            if (TryGetPlayerAnimation(out var animation) && animation.Play(clip, true))
                playerAttackUntil = Time.time + animation.Duration(clip);
        }

        // Retrobution uses effects volume for jumps, landings, hits and emotes, including localized clips.
        float AvatarEffectsGain => FrontendController.AudioGain(Preferences, "effects");

        internal (string locale, float voice, float effects) MotionVoiceSettings() =>
            ((string)Preferences["voice_locale"], FrontendController.AudioGain(Preferences, "voice"), AvatarEffectsGain);

        internal void PlayPlayerDamageReaction(AvatarDamage damage)
        {
            if (!avatar) return;
            if (!PhotoMode)
            {
                if (damagePulse) damagePulse.Play(damage);
                if (!playerDead && !Ziplining && !Riding && !UsingLauncher && !PersonalVehicleMounted &&
                    TryGetPlayerAnimation(out var animation)) animation.Play(NativePlayerAnimator.DamageClip, true);
            }
            avatar.PlayDamageVoice(damage, (string)Preferences["voice_locale"], AvatarEffectsGain);
        }

        internal void ApplyAvatarEffectsGain()
        {
            float gain = AvatarEffectsGain;
            if (avatar) avatar.SetEffectsGain(gain);
            if (Replicas)
                foreach (var replica in Replicas.Actors)
                    if (replica.Avatar) replica.Avatar.SetEffectsGain(gain);
        }

        internal Task SendAvatarEmoteAsync(int code, bool repeat, Func<int, Task> send)
            => avatar ? avatar.SendEmoteAsync(code, repeat, send) : Task.CompletedTask;

        public void PlayAvatarEmote(int id, int localId, int code, Action<int> continuation, bool standalone = true)
        {
            if (PhotoMode && id != localId) return;
            bool local = id == localId;
            var actor = avatar;
            var companion = LocalNano;
            if (!local)
            {
                var player = Replicas ? Replicas.FindActor(WorldEntityKind.Player, id) : null;
                if (!player || player.Entity.Hp <= 0) return;
                actor = player.Avatar;
                companion = player.Nano;
            }
            if (!actor) return;
            NativeAvatarPreview.DanceShuffle shuffle = null;
            if (local && standalone && !actor.AcceptEmoteReply(code, out shuffle)) return;
            if (local && (playerDead || Riding || Ziplining || Sliding || UsingLauncher)) return;
            actor.PlayEmote(code, (string)Preferences["voice_locale"], AvatarEffectsGain, local ? continuation : null, shuffle);
            if (actor.HasActiveEmote && companion) companion.ShowEmote(code, actor);
        }

        public void Stop()
        {
            MobSounds.Clear();
            LeaveGameplay();
            routePreview = null;
            ExitDetachedCamera();
            wallRun = default;
            windRemainder = default;
            pendingPoison = null;
            sentPoison = false;
            PoisonContact = false;
            nextPoisonSample = nextPoisonReport = 0;
            DisableNoClip();
            chatFlight = false;
            runSpeed = NativePlayerMotor.RunSpeed;
            jumpSpeed = NativePlayerMotor.JumpSpeed;
            jumpInput = default;
            if (avatar) avatar.ResetEmotes();
            ConversationNpcId = null;
            conversationCamera.Restore();
            ClearComputer();
            ClearCameraFocus();
            cameraInput.Flush();
            cameraInput.Release();
            StopSlope();
            StopLauncher();
            StopZipline();
            ClearProjectiles();
            ClearEruptions();
            LeaveSlider();
            SetPersonalVehicle(0);
            computerLoop = vehicleEngine = null;
            MovementEnabled = false;
            playerDead = false;
            characterUid = 0;
            cameraPending = false;
            suspendedView = null;
            if (ownedRoot) { ownedRoot.SetActive(false); Destroy(ownedRoot); ownedRoot = null; }
            if (Stream && View && Stream.View == View)
            {
                Stream.gameObject.SetActive(false);
                Stream.View = null;
            }
            projection = null;
            ResetJumpPad();
            contacts = null;
            Player = null; Stream = null; View = null; Replicas = null; LocalNano = null;
        }
        void OnDestroy() => Stop();
    }
}
