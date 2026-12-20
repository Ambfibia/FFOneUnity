using System;
using System.Collections.Generic;
using System.Linq;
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
        public Transform Player { get; private set; }
        public Camera View { get; private set; }
        public NetworkWorldEntities Replicas { get; private set; }
        public bool IsReady => Stream && Stream.IsReady && string.IsNullOrEmpty(LastError);
        public string LastError => error ?? (Stream ? Stream.LastError : null);
        public bool InputBlocked { get; set; }
        public bool MovementEnabled { get; set; }
        public int MapNumber { get; private set; }
        public bool Riding { get; private set; }
        Vector3 flightFrom, flightTo;
        float flightAt;
        public float MouseSensitivity { get; set; } = 1;
        public bool InvertMouseY { get; set; }
        public JObject Preferences { get; set; } = SettingsPreferences.Defaults();
        internal bool AllCharacterShadows => (int?)Preferences?["graphics"]?["shadow"] == 1;

        internal void ApplyGraphics()
        {
            if (Stream) Stream.ApplyGraphics(Preferences?["graphics"]);
            if (Replicas)
                foreach (var actor in Replicas.Actors) actor.SetContactShadow(AllCharacterShadows);
        }
        public byte MoveDirection { get; private set; }
        public Vector3 Velocity { get; private set; }
        public float Heading => yaw;
        public bool Jumping { get; private set; }
        public float JumpLaunchVelocity { get; private set; }
        internal event Action<Vector3, Vector3, float> JumpPadLaunched;
        JumpPadContact jumpPadContact;
        float jumpPadPower;
        bool jumpPadFlight;
        public uint JumpKey { get; private set; } = 1073741823;
        public event Action<Vector3, float> Moved;
        public event Action MenuRequested;
        public event Action SettingsRequested;
        readonly List<Camera> previousCameras = new();
        readonly List<AudioListener> previousListeners = new();
        GameObject ownedRoot;
        CharacterController motor;
        NativeAvatarPreview avatar;
        internal WorldNanoCompanion LocalNano { get; private set; }
        long characterUid;
        int weaponEquipType, equippedWeaponId;
        string weaponChangeClip;
        internal WorldCombatState Combat { get; set; }
        float playerAttackUntil;
        string error;
        float yaw, pitch = LegacyGameplayCameraInput.DefaultPitch, vertical, jumpCooldown, jumpAge;
        readonly LegacyGameplayCameraInput cameraInput = new();
        bool freeCamera;
        float cameraDistance = LegacyGameplayCameraInput.InitialDistance;
        bool autoRun, playerDead;
        internal bool InventoryOpen { get; set; }
        internal bool MenuAutoRun { get; set; }
        float MovementYaw => freeCamera && Player ? Player.eulerAngles.y : yaw;
        Color oldFogColor;
        bool oldFog, captured;
        float oldFogDensity;
        FogMode oldFogMode;

        public static bool HasCoverage(WorldCatalog catalog, int mapNumber, Vector3 position) =>
            catalog && (mapNumber == 0 || WorldTravelCatalog.Load().Maps.ContainsKey(mapNumber)) && catalog.Tiles.Any(tile =>
                (mapNumber == 0 || WorldTravelCatalog.Load().Maps.TryGetValue(mapNumber, out var cell) && tile.X == cell.X && tile.Z == cell.Z) && position.x >= tile.Minimum.x &&
                position.x < tile.Maximum.x && position.z >= tile.Minimum.z && position.z < tile.Maximum.z);

        public void Begin(CharacterInfo character, WorldEntry entry)
        {
            if (ownedRoot) throw new InvalidOperationException("World is already running.");
            Vector3 spawn = WorldCoordinates.FromServer(entry.X, entry.Y, entry.Z);
            var catalog = FFOne.Content.ContentAssets.Load<WorldCatalog>("World/Catalog");
            if (!HasCoverage(catalog, entry.MapNumber, spawn))
                throw new InvalidOperationException($"No imported world for map {entry.MapNumber} at {entry.X}, {entry.Y}, {entry.Z}.");
            try
            {
                oldFog = RenderSettings.fog; oldFogColor = RenderSettings.fogColor;
                oldFogDensity = RenderSettings.fogDensity; oldFogMode = RenderSettings.fogMode; captured = true;
                ownedRoot = new GameObject("Network overworld");
                ownedRoot.transform.SetParent(transform, false);
                foreach (var camera in FindObjectsByType<Camera>())
                    if (camera.enabled) { previousCameras.Add(camera); camera.enabled = false; }
                foreach (var listener in FindObjectsByType<AudioListener>())
                    if (listener.enabled) { previousListeners.Add(listener); listener.enabled = false; }
                var cameraObject = new GameObject("World Camera", typeof(Camera), typeof(AudioListener));
                cameraObject.transform.SetParent(ownedRoot.transform, false); cameraObject.tag = "MainCamera";
                View = cameraObject.GetComponent<Camera>(); View.cullingMask = ~(1 << 31);
                View.fieldOfView = 45; View.nearClipPlane = .1f; View.farClipPlane = 340;
                var playerObject = new GameObject("Local player " + entry.PlayerId);
                playerObject.transform.SetParent(ownedRoot.transform, false); Player = playerObject.transform;
                yaw = WorldCoordinates.FromServerHeading(entry.Angle);
                Player.SetPositionAndRotation(spawn, Quaternion.Euler(0, yaw, 0));
                avatar = playerObject.AddComponent<NativeAvatarPreview>(); avatar.Apply(character);
                if (!avatar.IsReady) throw new InvalidOperationException(avatar.LastError);
                characterUid = character.Uid;
                weaponEquipType = WorldWeaponCatalog.AnimationEquipType(character);
                equippedWeaponId = character.Equipment[0].ItemId;
                weaponChangeClip = null;
                if (weaponEquipType != 0)
                    avatar.PlayerAnimation?.Play(WorldWeaponCatalog.AnimationPrefix(weaponEquipType) + "stand1", true);
                playerAttackUntil = 0;
                motor = playerObject.AddComponent<CharacterController>();
                playerObject.AddComponent<SliderGroundContact>().Owner = this;
                playerObject.AddComponent<FFOne.Characters.PlayerContactShadow>();
                NativePlayerMotor.Configure(motor);
                UpdateCamera();
                MapNumber = entry.MapNumber;
                Stream = ownedRoot.AddComponent<WorldStreamer>(); Stream.View = View; Stream.Anchor = spawn; Stream.MapNumber = MapNumber;
                MovementEnabled = false;
            }
            catch (Exception failure) { error = failure.Message; Stop(); throw; }
        }

        void Update()
        {
            UpdateComputer();
            surface = !Player || !Stream || Riding || PersonalVehicleMounted || slider ? NativePlayerMotor.Surface.Other
                : NativePlayerMotor.Contact(Player.position, Stream, waterContacts);
            UpdatePoisonContact();
            bool readMouse = cameraInput.Capture(Stream && Player && MovementEnabled && Stream.CanMove && !InputBlocked && string.IsNullOrEmpty(LastError));
            if (Riding && Player && Stream)
            {
                Player.position = Vector3.Lerp(flightFrom, flightTo, Mathf.Clamp01(Time.unscaledTime - flightAt));
                Stream.Anchor = Player.position; cameraPending = true; return;
            }
            if (!Stream || !Player || !MovementEnabled || !string.IsNullOrEmpty(LastError)) return;
            var keys = Keyboard.current;
            if (TickLauncher()) return;
            if (keys?.escapeKey.wasPressedThisFrame == true || GameplayInput.Pressed(GameplayAction.Escape)) MenuRequested?.Invoke();
            if (keys?.f10Key.wasPressedThisFrame == true || GameplayInput.Pressed(GameplayAction.Option)) SettingsRequested?.Invoke();
            if (TickZipline()) return;
            // Never step into a tile before its authored colliders have arrived.
            CarrySlider();
            if (!Stream.CanMove) return;
            float delta = Mathf.Min(Time.deltaTime, .1f);
            bool canMove = !playerDead && !BuffMovementBlocked && Application.isFocused;
            bool canInput = canMove && !InputBlocked;
            if (canInput) cameraDistance = cameraInput.UpdateDistance(cameraDistance, delta);
            freeCamera = canInput && GameplayInput.Held(GameplayAction.FreeCamera) &&
                !GameplayInput.Held(GameplayAction.RightTurn) && !GameplayInput.Held(GameplayAction.LeftTurn);
            float forward = canInput ? (GameplayInput.Held(GameplayAction.Up) ? 1 : 0) - (GameplayInput.Held(GameplayAction.Down) ? 1 : 0) : 0;
            float side = canInput ? (GameplayInput.Held(GameplayAction.Right) ? 1 : 0) - (GameplayInput.Held(GameplayAction.Left) ? 1 : 0) : 0;
            if (!canMove || InputBlocked && !MenuAutoRun || forward != 0 || side != 0) autoRun = false;
            if (autoRun) forward = 1;
            if (canInput && GameplayInput.Pressed(GameplayAction.AutoRun)) autoRun = !autoRun;
            var mouse = Mouse.current;
            if (canInput && readMouse && mouse != null)
            {
                var look = LegacyGameplayCameraInput.Look(mouse.delta.ReadValue(), MouseSensitivity, InvertMouseY);
                yaw += look.x; pitch = LegacyGameplayCameraInput.ClampPitch(pitch + look.y);
            }
            if (canInput && Gamepad.current != null)
            {
                var pad = GameplayInput.PadLook(delta, (float?)Preferences?["input"]?["pad_sensitivity"] ?? 5,
                    (bool?)Preferences?["input"]?["pad_invert_y"] ?? false);
                yaw += pad.x;
                pitch = LegacyGameplayCameraInput.ClampPitch(pitch + pad.y);
            }
            if (canInput && keys != null)
                yaw += ((GameplayInput.Held(GameplayAction.RightTurn) ? 1 : 0) - (GameplayInput.Held(GameplayAction.LeftTurn) ? 1 : 0)) * 100 * delta;
            jumpCooldown = Mathf.Max(0, jumpCooldown - delta);
            bool jumpPressed = canInput && GameplayInput.Pressed(GameplayAction.Jump);
            if (TickSlope(side, forward, delta, jumpPressed, out bool jumpOffSlope)) return;
            bool grounded = slider || NativePlayerMotor.IsGrounded(motor, vertical);
            if (playerDead) ResetJumpPad();
            else jumpPadContact.Update(Stream.FindJumpPad(motor), Time.time);
            bool bouncing = jumpPadPower > 0;
            bool launched = bouncing || jumpOffSlope || jumpPressed && grounded && jumpCooldown <= 0;
            if (bouncing)
            {
                nanoJump = nanoJumpFresh = false;
                nanoDashTime = 0;
                LaunchJump();
                jumpPadFlight = true;
                vertical = JumpLaunchVelocity = jumpPadPower;
                jumpPadPower = 0;
            }
            else if (launched)
            {
                nanoJump = false; LaunchJump();
                if (jumpOffSlope) vertical = JumpLaunchVelocity = BuffJumpVelocity;
                if (!PersonalVehicleMounted) PlayLocalJumpVoice(true);
            }
            launched |= nanoJumpFresh;
            nanoJumpFresh = false;
            Vector3 horizontal = playerDead ? Vector3.zero : HorizontalMovement(side, forward, delta);
            var before = Player.position;
            bool dashing = nanoDashTime > 0 && !playerDead && !BuffMovementBlocked;
            if (dashing)
            {
                Player.rotation = Quaternion.Euler(0, yaw, 0);
                horizontal = Player.forward * nanoDashSpeed;
                nanoDashTime -= delta;
                nanoDashSpeed = Mathf.Max(0, nanoDashSpeed - 60 * delta);
            }
            else nanoDashTime = 0;
            bool restingOnSlider = slider && !launched && side == 0 && forward == 0;
            bool jumpHeld = canInput && GameplayInput.Held(GameplayAction.Jump);
            var flags = restingOnSlider ? CollisionFlags.Below : NativePlayerMotor.Step(motor, horizontal, ref vertical, ref jumpAge, delta,
                jumpHeld, launched, !PersonalVehicleMounted && !nanoJump &&
                !(jumpPadFlight && WorldJumpPad.KeepImpulse(jumpAge, jumpHeld)));
            if (slider && !restingOnSlider) UpdatePassengerFooting();
            Velocity = delta > 0 ? (Player.position - before) / delta : Vector3.zero;
            MoveDirection = WorldCoordinates.Direction(side, forward);
            if (MoveDirection != 0) Player.rotation = Quaternion.Euler(0, MovementYaw, 0);
            if ((flags & CollisionFlags.Below) != 0 && vertical <= 0)
            {
                if (Jumping && !launched && !PersonalVehicleMounted && horizontal.sqrMagnitude < .01f) PlayLocalJumpVoice(false);
                vertical = 0; Jumping = false; nanoJump = false; jumpPadFlight = false;
                if (PersonalVehicleMounted)
                    avatar.PlayLocomotion(InventoryOpen ? "inven" : horizontal.sqrMagnitude < .01f ? "stand1" : forward < 0 ? "runback" : "run");
            }
            if ((flags & CollisionFlags.Above) != 0 && vertical > 0) vertical = 0;
            if (!dashing && !PersonalVehicleMounted && !Buffs.Has(10) && !Buffs.Has(11))
            {
                if (MoveDirection != 0 || launched) avatar.CancelEmote();
                if (InventoryOpen && !Jumping && !playerDead)
                    avatar.PlayLocomotion("inven");
                else if (!avatar.HasActiveEmote)
                {
                    if (weaponChangeClip != null)
                    {
                        var pose = avatar.PlayerAnimation.Animator.GetCurrentAnimatorStateInfo(0);
                        if (MoveDirection != 0 || Jumping || !pose.IsName(NativePlayerAnimator.BaseLayer + "." + weaponChangeClip) || pose.normalizedTime >= 1)
                            weaponChangeClip = null;
                    }
                    bool ready = weaponChangeClip != null || Time.time < playerAttackUntil || Combat?.Active == true;
                    avatar.PlayerAnimation?.UpdateLocomotion(side, forward, !launched && NativePlayerMotor.IsGrounded(motor, vertical), launched,
                        WorldWeaponCatalog.AnimationPrefix(weaponEquipType), ready, delta, vertical,
                        surface == NativePlayerMotor.Surface.Water);
                }
            }
            if (bouncing)
                JumpPadLaunched?.Invoke(before, horizontal + Vector3.up * JumpLaunchVelocity, Player.eulerAngles.y);
            else if (MoveDirection != 0 || Jumping || (Player.position - before).sqrMagnitude > .000001f)
                Moved?.Invoke(Player.position, Player.eulerAngles.y);
            Stream.Anchor = Player.position;
            cameraPending = true;
        }

        readonly WorldCastBuffer worldHits = new();
        bool cameraPending;

        // A standalone world has no frontend to drive the early LateUpdate pass.
        void LateUpdate() => ResolveCameraFrame();

        internal void ResolveCameraFrame()
        {
            if (!cameraPending) return;
            cameraPending = false;
            if (Player && View && !AimingLauncher) UpdateCamera();
        }

        float nanoDashTime, nanoDashSpeed;
        bool nanoJump, nanoJumpFresh;
        internal bool LaunchNanoMovement(WorldSkillDefinition skill, int slot)
        {
            if (!IsReady || !motor || playerDead || BuffMovementBlocked || PersonalVehicleMounted || Riding || slot < 0 || slot > 2) return false;
            int tier = Buffs.Value(21 + slot);
            if (skill.MovementPower == null || tier < 0 || tier >= skill.MovementPower.Length) return false;
            bool airborne = !NativePlayerMotor.IsGrounded(motor, vertical);
            LaunchJump();
            nanoJump = nanoJumpFresh = true;
            vertical = JumpLaunchVelocity = 5.68f + skill.MovementPower[tier] * .01f;
            PresentSkill(skill.Id, WorldEntityKind.Player, projectilePlayerId,
                new[] { new NanoSkillEffect { Kind = WorldEntityKind.Player, Id = projectilePlayerId } });
            if (skill.Type != 40) return true;
            nanoDashTime = .5555555f;
            nanoDashSpeed = 35;
            string profile = WorldWeaponCatalog.AnimationPrefix(weaponEquipType);
            string clip = airborne ? "rocketsomersault" : profile == "rifle" ? "rifledash" : profile == "pistol" ? "rifletumbling" : "stickdash";
            avatar.PlayerAnimation?.Play(clip, true);
            if (airborne && profile != "bomb")
                avatar.PlayerAnimation?.Play(profile == "rifle" ? "rifledodgeupper" : "stickdodgeupper", true);
            return true;
        }

        void LaunchJump()
        {
            StopSlope();
            jumpPadFlight = false;
            vertical = JumpLaunchVelocity = BuffJumpVelocity * (PersonalVehicleMounted ? 1 : NativePlayerMotor.JumpMultiplier);
            Jumping = true; jumpCooldown = .5f; jumpAge = 0;
            LeaveSlider(); JumpKey = JumpKey == uint.MaxValue ? 1073741823 : JumpKey + 1;
            if (PersonalVehicleMounted) avatar.PlayLocomotion("jumpstart", true);
        }

        void ResetJumpPad()
        {
            jumpPadContact = default;
            jumpPadPower = 0;
            jumpPadFlight = false;
        }

        public void SetPlayerDead(bool dead)
        {
            if (playerDead == dead) return;
            playerDead = dead;
            if (!dead) return;
            StopSlope();
            if (avatar) avatar.CancelEmote();
            StopZipline(detached: true);
            autoRun = false;
            MoveDirection = 0;
            Velocity = Vector3.up * Velocity.y;
            vehicleMotion.Reset();
        }

        readonly ConversationCamera conversationCamera = new();
        internal int? ConversationNpcId { get; set; }
        internal bool RewardCamera { get; set; }
        void UpdateCamera()
        {
            var speaker = !RewardCamera && ConversationNpcId is int id && Replicas ? Replicas.FindNpc(id) : null;
            if (speaker && speaker.isActiveAndEnabled && !speaker.Entity.Hidden && speaker.Entity.Hp > 0)
            {
                float height = (speaker.Definition?.Height ?? 1.8f) * speaker.transform.lossyScale.y;
                conversationCamera.Frame(View, Player, speaker.transform, height, LocalNano ? LocalNano.Model : null);
                return;
            }
            conversationCamera.Restore();
            if (RewardCamera) return;
            var focus = Player.position + Vector3.up * LegacyGameplayCameraInput.FocusHeight;
            var rotation = Quaternion.Euler(pitch, yaw, 0);
            var offset = rotation * (Vector3.back * cameraDistance);
            offset = NativePlayerCamera.ResolveOffset(View, Player, focus, offset);
            View.transform.SetPositionAndRotation(focus + offset, rotation);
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
                weaponEquipType = WorldWeaponCatalog.AnimationEquipType(character);
                int hand = character.Equipment[0].ItemId;
                if (hand != equippedWeaponId)
                {
                    equippedWeaponId = hand;
                    weaponChangeClip = null;
                    var animation = avatar.PlayerAnimation;
                    animation?.CancelUpperMotion();
                    playerAttackUntil = 0;
                    string clip = WorldWeaponCatalog.AnimationPrefix(weaponEquipType) + "ready";
                    if (animation && !playerDead && !Riding && !Ziplining && !Sliding && !PersonalVehicleMounted && !avatar.HasActiveEmote &&
                        !BuffMovementBlocked && MoveDirection == 0 && NativePlayerMotor.IsGrounded(motor, vertical) && animation.Play(clip, true))
                        weaponChangeClip = clip;
                }
            }
            return ready;
        }

        public void SetServerPosition(int x, int y, int z)
        {
            StopLauncher();
            if (!Player || !motor) return;
            StopZipline();
            autoRun = false;
            LeaveSlider();
            var destination = WorldCoordinates.FromServer(x, y, z);
            if (!HasCoverage(Stream.Catalog, MapNumber, destination))
            { error = $"Server destination has no imported world at {x}, {y}, {z}."; MovementEnabled = false; return; }
            NativePlayerMotor.Teleport(motor, destination);
            StopSlope();
            vertical = 0; Jumping = false; Velocity = Vector3.zero; MoveDirection = 0;
            nanoDashTime = 0; nanoJump = nanoJumpFresh = false;
            ResetJumpPad();
            avatar?.PlayerAnimation?.ResetLocomotion();
            Stream.Anchor = Player.position; UpdateCamera();
        }

        public void RelocateMap(int map, int x, int y, int z)
        { LeaveSlider(); SetPersonalVehicle(0); MapNumber = map; Stream.MapNumber = map; SetServerPosition(x, y, z); }
        public void SetRiding(bool active)
        {
            if (active == Riding) return;
            if (active)
            {
                ResetJumpPad();
                StopZipline();
                autoRun = false;
                LeaveSlider();
                SetPersonalVehicle(0);
                LocalNano?.SetNano(0);
            }
            Riding = active; motor.enabled = !active; vertical = 0; Velocity = Vector3.zero;
            StopSlope();
            avatar?.PlayerAnimation?.ResetLocomotion();
            avatar?.SetSkywayPresentation(active);
            if (active) { flightFrom = flightTo = Player.position; flightAt = Time.unscaledTime; }
            else { Player.position = flightTo; Stream.Anchor = Player.position; UpdateCamera(); }
        }
        public void FlyTo(int x, int y, int z)
        {
            if (!Riding) SetRiding(true);
            flightFrom = Player.position; flightTo = WorldCoordinates.FromServer(x, y, z); flightAt = Time.unscaledTime;
            // Admit upcoming scenery before the next path segment arrives.
            Stream.Anchor = flightTo;
        }

        public void StartReplication(WorldEntry entry)
        {
            if (!ownedRoot || Replicas) throw new InvalidOperationException("Replication requires one active world.");
            var owner = new GameObject("Server entities"); owner.transform.SetParent(ownedRoot.transform, false);
            Replicas = owner.AddComponent<NetworkWorldEntities>();
            Replicas.ContentError += message => Debug.LogWarning("FFOne replicated content: " + message);
            LocalNano = Player.gameObject.AddComponent<WorldNanoCompanion>();
            LocalNano.Initialize(Replicas, View, false);
            projectilePlayerId = entry.PlayerId;
            Replicas.Begin(entry.PlayerId, entry.BootstrapPackets);
        }

        internal Func<int, bool> CanInteractWithMissionMarker;

        public NetworkEntityView Target(float range = 50) => Target(out _, range);

        internal NetworkEntityView Target(out Vector3? contact, float range = 50)
        {
            contact = null;
            if (!View || !Player || !Replicas) return null;
            var ray = View.ViewportPointToRay(new Vector3(.5f, .5f));
            NetworkEntityView speaker = null;
            Bounds speakerBounds = default;
            foreach (var hit in worldHits.Ray(ray, range + Vector3.Distance(View.transform.position, Player.position), QueryTriggerInteraction.Collide, sorted: true))
            {
                if (hit.collider.transform.IsChildOf(Player)) continue;
                var actor = hit.collider.GetComponentInParent<NetworkEntityView>();
                // Dead enemies retain their colliders until their replicas leave the world.
                if (actor && actor.IsNpc && actor.Hostile && actor.Entity.Hp <= 0) continue;
                if (actor && actor.Entity.Kind != WorldEntityKind.Transportation && !actor.Entity.Hidden && (actor.Hostile || actor.Entity.Interactable) &&
                    (actor.Definition?.HiddenMarker != true || actor.Definition.IsBank || CanInteractWithMissionMarker?.Invoke(actor.Entity.NpcType) == true))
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

        public void PlayAttack(int equipType = -1)
        {
            avatar?.CancelEmote();
            if (Player) Player.rotation = Quaternion.Euler(0, yaw, 0);
            string clip = WorldWeaponCatalog.AttackClip(equipType < 0 ? weaponEquipType : equipType);
            var animation = avatar?.PlayerAnimation;
            if (animation && animation.Play(clip, true)) playerAttackUntil = Time.time + animation.Duration(clip);
        }

        void PlayLocalJumpVoice(bool launching) => avatar?.PlayJumpVoice(launching,
            (string)Preferences?["voice_locale"], FrontendController.AudioGain(Preferences, "voice"));

        internal void PlayPlayerDamageReaction(bool dead, bool critical)
        {
            if (!avatar) return;
            if (!dead && !Ziplining && !Riding && !PersonalVehicleMounted) avatar.PlayerAnimation?.Play("woundupper", true);
            avatar.PlayDamageVoice(dead, critical, (string)Preferences["voice_locale"], FrontendController.AudioGain(Preferences, "voice"));
        }

        float danceMusicGain = .5f;
        internal void SetDanceMusicGain(float gain)
        {
            danceMusicGain = gain;
            if (avatar) avatar.SetDanceMusicGain(gain);
            if (Replicas)
                foreach (var replica in Replicas.Actors)
                    if (replica.Avatar) replica.Avatar.SetDanceMusicGain(gain);
        }

        internal Task SendAvatarEmoteAsync(int code, bool repeat, Func<int, Task> send)
            => avatar ? avatar.SendEmoteAsync(code, repeat, send) : Task.CompletedTask;

        public void PlayAvatarEmote(int id, int localId, int code, Action<int> continuation, bool standalone = true)
        {
            bool local = id == localId;
            var actor = local ? avatar : Replicas?.Actors.FirstOrDefault(view => view.Entity.Kind == WorldEntityKind.Player && view.Entity.Id == id)?.Avatar;
            if (!actor) return;
            if (local && standalone && !actor.AcceptEmoteReply(code)) return;
            if (local && (playerDead || Riding || Ziplining || Sliding)) return;
            actor.SetDanceMusicGain(danceMusicGain);
            actor.PlayEmote(code, (string)Preferences["voice_locale"], FrontendController.AudioGain(Preferences, "voice"), local ? continuation : null);
        }

        public void Stop()
        {
            if (avatar) avatar.ResetEmotes();
            ConversationNpcId = null;
            conversationCamera.Restore();
            ClearComputer();
            cameraInput.Release();
            StopSlope();
            StopZipline();
            ClearProjectiles();
            ClearEruptions();
            LeaveSlider();
            SetPersonalVehicle(0);
            MovementEnabled = false;
            characterUid = 0;
            if (ownedRoot) { ownedRoot.SetActive(false); Destroy(ownedRoot); ownedRoot = null; }
            foreach (var camera in previousCameras) if (camera) camera.enabled = true;
            foreach (var listener in previousListeners) if (listener) listener.enabled = true;
            previousCameras.Clear(); previousListeners.Clear(); Player = null; Stream = null; View = null; Replicas = null; LocalNano = null;
            if (captured)
            {
                RenderSettings.fog = oldFog; RenderSettings.fogMode = oldFogMode;
                RenderSettings.fogColor = oldFogColor; RenderSettings.fogDensity = oldFogDensity; captured = false;
            }
        }
        void OnDestroy() => Stop();
    }
}
